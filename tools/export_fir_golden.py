"""Эталоны КИХ-фильтров для золотых тестов DSPIIR (scipy.signal).

Случаи: окно Кайзера по ТЗ (kaiserord + firwin, scale=True) для ФНЧ, ФВЧ, ПФ, РФ; окна Хэмминга и Блэкмана при заданной
длине (firwin); равноволновый синтез (remez) при заданной длине для ФНЧ и ПФ. Для каждого случая — коэффициенты и
измеренные по freqz неравномерность в полосе пропускания и затухание в полосе задерживания.
Запуск: py tools/export_fir_golden.py
Результат: tests/DSPIIR.Tests/Golden/fir/cases.json. Python при запуске тестов не нужен."""
import json
import math
import os

import numpy as np
import scipy
from scipy import signal

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, '..', 'tests', 'DSPIIR.Tests', 'Golden', 'fir', 'cases.json')


def deltas(ripple_db, att_db):
    dp = (10 ** (ripple_db / 20) - 1) / (10 ** (ripple_db / 20) + 1)
    ds = 10 ** (-att_db / 20)
    return dp, ds


def measure(h, fs, band, fp, fst):
    """Неравномерность (дБ, макс − мин в полосах пропускания) и затухание (дБ, −макс в полосах задерживания)."""
    w, H = signal.freqz(h, worN=16384, fs=fs)
    m = 20 * np.log10(np.maximum(np.abs(H), 1e-300))
    if band == 'lowpass':
        p, s = w <= fp[0], w >= fst[0]
    elif band == 'highpass':
        p, s = w >= fp[0], w <= fst[0]
    elif band == 'bandpass':
        p, s = (w >= fp[0]) & (w <= fp[1]), (w <= fst[0]) | (w >= fst[1])
    else:
        p, s = (w <= fp[0]) | (w >= fp[1]), (w >= fst[0]) & (w <= fst[1])
    return float(m[p].max() - m[p].min()), float(-m[s].max())


def kaiser_case(name, band, fs, fp, fst, ripple, att):
    dp, ds = deltas(ripple, att)
    a = -20 * math.log10(min(dp, ds))
    width = min(abs(x - y) for x, y in zip(fp, fst))
    n, beta = signal.kaiserord(a, width / (fs / 2))
    n = n + (1 - n % 2)                                   # нечетная длина: тип I годится для всех видов полосы
    cut = [(x + y) / 2 for x, y in zip(fp, fst)]
    pass_zero = {'lowpass': True, 'highpass': False, 'bandpass': False, 'bandstop': True}[band]
    h = signal.firwin(n, cut if len(cut) > 1 else cut[0], window=('kaiser', beta), pass_zero=pass_zero, scale=True, fs=fs)
    r, s = measure(h, fs, band, fp, fst)
    return dict(name=name, method='kaiser', bandType=band, sampleRate=fs, passEdges=fp, stopEdges=fst, rippleDb=ripple,
                attenuationDb=att, kaiserA=a, taps=int(n), beta=float(beta), cutoff=cut, h=h.tolist(), rippleMeasuredDb=r,
                attenuationMeasuredDb=s)


def window_case(name, window, band, fs, fp, fst, taps):
    cut = [(x + y) / 2 for x, y in zip(fp, fst)]
    pass_zero = {'lowpass': True, 'highpass': False, 'bandpass': False, 'bandstop': True}[band]
    h = signal.firwin(taps, cut if len(cut) > 1 else cut[0], window=window, pass_zero=pass_zero, scale=True, fs=fs)
    r, s = measure(h, fs, band, fp, fst)
    return dict(name=name, method='window', window=window, bandType=band, sampleRate=fs, passEdges=fp, stopEdges=fst,
                taps=taps, cutoff=cut, h=h.tolist(), rippleMeasuredDb=r, attenuationMeasuredDb=s)


def remez_case(name, band, fs, fp, fst, ripple, att, taps):
    dp, ds = deltas(ripple, att)
    if band == 'lowpass':
        bands, desired, weight = [0, fp[0], fst[0], fs / 2], [1, 0], [1, dp / ds]
    else:
        bands, desired, weight = [0, fst[0], fp[0], fp[1], fst[1], fs / 2], [0, 1, 0], [dp / ds, 1, dp / ds]
    h = signal.remez(taps, bands, desired, weight=weight, fs=fs)
    r, s = measure(h, fs, band, fp, fst)
    return dict(name=name, method='equiripple', bandType=band, sampleRate=fs, passEdges=fp, stopEdges=fst, rippleDb=ripple,
                attenuationDb=att, taps=taps, h=h.tolist(), rippleMeasuredDb=r, attenuationMeasuredDb=s)


cases = [
    kaiser_case('kaiser_lp', 'lowpass', 48000.0, [4000.0], [6000.0], 0.1, 60.0),
    kaiser_case('kaiser_hp', 'highpass', 48000.0, [6000.0], [4000.0], 0.1, 60.0),
    kaiser_case('kaiser_bp', 'bandpass', 48000.0, [4000.0, 8000.0], [3000.0, 9000.0], 0.5, 50.0),
    kaiser_case('kaiser_bs', 'bandstop', 48000.0, [3000.0, 9000.0], [4000.0, 8000.0], 0.5, 50.0),
    window_case('hamming_lp', 'hamming', 'lowpass', 48000.0, [4000.0], [6000.0], 51),
    window_case('blackman_bp', 'blackman', 'bandpass', 48000.0, [4000.0, 8000.0], [3000.0, 9000.0], 121),
    remez_case('remez_lp', 'lowpass', 48000.0, [4000.0], [6000.0], 0.5, 40.0, 55),
    remez_case('remez_bp', 'bandpass', 48000.0, [4000.0, 8000.0], [3000.0, 9000.0], 0.5, 40.0, 71),
]
os.makedirs(os.path.dirname(OUT), exist_ok=True)
json.dump(dict(scipy=scipy.__version__, numpy=np.__version__, cases=cases), open(OUT, 'w', encoding='utf-8'), ensure_ascii=False, indent=1)
for c in cases:
    print(c['name'], c['taps'], round(c['rippleMeasuredDb'], 4), round(c['attenuationMeasuredDb'], 2))
