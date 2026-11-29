# Потоковая целочисленная реализация блоков передискретизации.
# Один и тот же код служит эталонной моделью (CPython) и модулем для MicroPython (RP2040, ESP32).
# Используются только целые числа: формат Q16 для отсчетов и коэффициентов,
# 64-битные накопители (в MicroPython целые произвольной длины), округление к ближайшему.
# Реализация на C (resampler.c) повторяет эти алгоритмы операция в операцию.

MASK64 = (1 << 64) - 1


def _wrap64(v):
    """Приведение к знаковому 64-битному целому (как uint64 -> int64 в C)."""
    v &= MASK64
    return v - (1 << 64) if v >> 63 else v


def _floordiv(a, b):
    return a // b


class CicDecimator:
    """K каскадов ИГФ (интеграторы на входной частоте, гребенки на выходной), коэффициент R, M = 1.
    Нормировка на R^K: сдвигом, если R^K является степенью двойки, иначе целочисленным делением с округлением вниз."""

    def __init__(self, R, K):
        self.R, self.K = R, K
        self.integ = [0] * K
        self.comb = [0] * K
        self.cnt = 0
        g = R ** K
        self.shift = g.bit_length() - 1 if g & (g - 1) == 0 else -1
        self.gain = g

    def process(self, xs):
        out = []
        R, K = self.R, self.K
        integ, comb = self.integ, self.comb
        for x in xs:
            acc = x
            for k in range(K):
                integ[k] = _wrap64(integ[k] + acc)
                acc = integ[k]
            self.cnt += 1
            if self.cnt == R:
                self.cnt = 0
                c = acc
                for k in range(K):
                    y = _wrap64(c - comb[k])
                    comb[k] = c
                    c = y
                out.append(c >> self.shift if self.shift >= 0 else _floordiv(c, self.gain))
        return out


class CicInterpolator:
    """K каскадов ИГФ для повышения частоты в R раз (гребенки на входной частоте, вставка нулей, интеграторы).
    Нормировка на R^(K-1)."""

    def __init__(self, R, K):
        self.R, self.K = R, K
        self.integ = [0] * K
        self.comb = [0] * K
        g = R ** (K - 1)
        self.shift = g.bit_length() - 1 if g & (g - 1) == 0 else -1
        self.gain = g

    def process(self, xs):
        out = []
        R, K = self.R, self.K
        integ, comb = self.integ, self.comb
        for x in xs:
            c = x
            for k in range(K):
                y = _wrap64(c - comb[k])
                comb[k] = c
                c = y
            for i in range(R):
                acc = c if i == 0 else 0
                for k in range(K):
                    integ[k] = _wrap64(integ[k] + acc)
                    acc = integ[k]
                out.append(acc >> self.shift if self.shift >= 0 else _floordiv(acc, self.gain))
        return out


class PolyphaseFir:
    """Полифазный КИХ-фильтр преобразования в P/Q раз (P = Q = 1 — обычный КИХ-фильтр).
    h — коэффициенты Q16 длины L (с учетом усиления P). Выход m использует отсчеты x[i0 - j],
    i0 = (m*Q) // P, и коэффициенты h[r + j*P], r = (m*Q) % P. Накопление в 64 битах, одно округление."""

    def __init__(self, P, Q, h):
        self.P, self.Q = P, Q
        self.J = (len(h) + P - 1) // P
        self.h = list(h) + [0] * (self.J * P - len(h))
        self.hist = [0] * self.J          # кольцевой буфер последних J входных отсчетов
        self.pos = 0                      # позиция записи
        self.nin = 0                      # число принятых отсчетов
        self.m = 0                        # номер следующего выходного отсчета

    def process(self, xs):
        out = []
        P, Q, J, h, hist = self.P, self.Q, self.J, self.h, self.hist
        for x in xs:
            hist[self.pos] = x
            newest = self.pos
            self.pos = self.pos + 1 if self.pos + 1 < J else 0
            self.nin += 1
            while (self.m * Q) // P == self.nin - 1:
                r = (self.m * Q) % P
                acc = 0
                idx = newest
                for j in range(J):
                    if j < self.nin:
                        acc += hist[idx] * h[r + j * P]
                    idx = idx - 1 if idx > 0 else J - 1
                out.append((acc + 32768) >> 16)
                self.m += 1
        return out


class Farrow:
    """Фильтр Фэрроу степени p (полином Лагранжа по узлам nodes) с фазовым накопителем.
    pos — положение выходного отсчета в индексах входа с 32 дробными битами.
    Шаг inc (32 дробных бита) может меняться рекуррентно: inc += d2, d2 += d3 (п. 2.6)."""

    def __init__(self, nodes, C, inc, d2=0, d3=0, hist=16):
        self.nodes = list(nodes)
        self.C = [list(r) for r in C]     # C[k][j], Q16
        self.p = len(self.C) - 1
        self.lo, self.hi = -self.nodes[0], self.nodes[-1]
        self.inc, self.d2, self.d3 = inc, d2, d3
        self.pos = self.lo << 32
        self.H = hist
        self.buf = [0] * hist
        self.nin = 0

    def process(self, xs):
        out = []
        H, buf, C, p = self.H, self.buf, self.C, self.p
        for x in xs:
            buf[self.nin % H] = x
            self.nin += 1
            while (self.pos >> 32) + self.hi <= self.nin - 1:
                base = self.pos >> 32
                mu = (self.pos & 0xFFFFFFFF) >> 16
                X = [buf[(base + o) % H] for o in self.nodes]
                V = []
                for k in range(p + 1):
                    acc = 0
                    row = C[k]
                    for j in range(p + 1):
                        if row[j]:
                            acc += row[j] * X[j]
                    V.append((acc + 32768) >> 16)
                y = V[p]
                for k in range(p - 1, -1, -1):
                    y = ((y * mu + 32768) >> 16) + V[k]
                out.append(y)
                self.pos += self.inc
                self.inc += self.d2
                self.d2 += self.d3
        return out


class Chain:
    def __init__(self, blocks):
        self.blocks = blocks

    def process(self, xs):
        for b in self.blocks:
            xs = b.process(xs)
        return xs


def build(design):
    """Создание цепочки по описанию схемы (словарь, формируемый синтезатором)."""
    blocks = []
    for b in design['blocks']:
        t = b['type']
        if t == 'cic_dec':
            blocks.append(CicDecimator(b['R'], b['K']))
        elif t == 'cic_int':
            blocks.append(CicInterpolator(b['R'], b['K']))
        elif t == 'fir':
            blocks.append(PolyphaseFir(b['P'], b['Q'], b['h']))
        elif t == 'farrow':
            blocks.append(Farrow(b['nodes'], b['C'], b['inc'], b.get('d2', 0), b.get('d3', 0), b.get('hist', 16)))
    return Chain(blocks)
