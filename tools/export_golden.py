"""Выгрузка эталонов для золотых тестов DSPIIR.

Источники:
  - experiments/results/compare.json и motion.json диссертации (числа таблиц 3.2–3.4 и п. 3.3);
  - scipy.signal: порядок по ТЗ (buttord, cheb1ord, cheb2ord, ellipord) и звенья SOS (butter, cheby1, cheby2, ellip, bessel).
Запуск: py tools/export_golden.py [путь к папке диссертации]
Результат: tests/DSPIIR.Tests/Golden/golden.json. Python при запуске тестов не нужен."""
import hashlib
import json
import os
import sys

import numpy as np
import scipy
from scipy import signal

HERE = os.path.dirname(os.path.abspath(__file__))
THESIS = sys.argv[1] if len(sys.argv) > 1 else r'C:\Users\ZZZ\Desktop\Дисертация'
RESULTS = os.path.join(THESIS, 'experiments', 'results')
OUT = os.path.join(HERE, '..', 'tests', 'DSPIIR.Tests', 'Golden', 'golden.json')


def sha(path):
    return hashlib.sha256(open(path, 'rb').read()).hexdigest()


def load(name):
    p = os.path.join(RESULTS, name)
    return json.load(open(p, encoding='utf-8')), sha(p)


compare, compare_sha = load('compare.json')
motion, motion_sha = load('motion.json')

KEYS = ('Fs', 'Ft', 'K', 'O', 'syn_SNR', 'syn_DN', 'syn_mults', 'syn_ops', 'pph_mults', 'pph_ops', 'pph_DN')
compare_rows = [{k: r[k] for k in KEYS} for r in compare['main']]

c32 = next(r for r in motion['C_recursive'] if r['F'] == 32 and r['B'] == 256)
motion_row = dict(params=motion['params'], F=32, B=256, SNR=c32['SNR'])

ORD = dict(butterworth=signal.buttord, chebyshev1=signal.cheb1ord, chebyshev2=signal.cheb2ord, elliptic=signal.ellipord)


def design(kind, n, wn, btype, fs, rp, rs):
    if kind == 'butterworth':
        return signal.butter(n, wn, btype, fs=fs, output='sos')
    if kind == 'chebyshev1':
        return signal.cheby1(n, rp, wn, btype, fs=fs, output='sos')
    if kind == 'chebyshev2':
        return signal.cheby2(n, rs, wn, btype, fs=fs, output='sos')
    return signal.ellip(n, rp, rs, wn, btype, fs=fs, output='sos')


SPECS = [
    dict(name='ФНЧ 600 Гц 45/55 1/40', btype='lowpass', fs=600.0, wp=[45.0], ws=[55.0], rp=1.0, rs=40.0),
    dict(name='ФВЧ 600 Гц 55/45 1/40', btype='highpass', fs=600.0, wp=[55.0], ws=[45.0], rp=1.0, rs=40.0),
    dict(name='ФНЧ 48 кГц 20/22 0,1/80', btype='lowpass', fs=48000.0, wp=[20000.0], ws=[22000.0], rp=0.1, rs=80.0),
    dict(name='ПФ 8 кГц 1–2/0,8–2,4 1/50', btype='bandpass', fs=8000.0, wp=[1000.0, 2000.0], ws=[800.0, 2400.0], rp=1.0, rs=50.0),
    dict(name='РФ 8 кГц 0,8–2,4/1–2 1/50', btype='bandstop', fs=8000.0, wp=[800.0, 2400.0], ws=[1000.0, 2000.0], rp=1.0, rs=50.0),
]

iir_spec = []
for s in SPECS:
    wp = s['wp'][0] if len(s['wp']) == 1 else s['wp']
    ws = s['ws'][0] if len(s['ws']) == 1 else s['ws']
    for kind, f in ORD.items():
        n, wn = f(wp, ws, s['rp'], s['rs'], fs=s['fs'])
        sos = design(kind, n, wn, s['btype'], s['fs'], s['rp'], s['rs'])
        iir_spec.append(dict(spec=s, family=kind, order=int(n), wn=np.atleast_1d(wn).tolist(), sos=sos.tolist()))

iir_order = []
for btype, wn, fs in (('lowpass', [50.0], 600.0), ('highpass', [50.0], 600.0), ('bandpass', [1000.0, 2000.0], 8000.0)):
    for n in (2, 5, 8):
        sos = signal.bessel(n, wn if len(wn) > 1 else wn[0], btype, fs=fs, output='sos', norm='phase')
        iir_order.append(dict(family='bessel', btype=btype, order=n, wn=wn, fs=fs, norm='phase', sos=sos.tolist()))
for kind in ('butterworth', 'chebyshev1', 'chebyshev2', 'elliptic'):
    sos = design(kind, 6, 100.0, 'lowpass', 1000.0, 0.5, 60.0)
    iir_order.append(dict(family=kind, btype='lowpass', order=6, wn=[100.0], fs=1000.0, rp=0.5, rs=60.0, sos=sos.tolist()))

# Этап 2: анализ по scipy.signal (sosfreqz, group_delay, sos2zpk, sosfilt) и квантование Q16 (numpy)
def analysis_case(name, sos, fs, n=64):
    sos = np.asarray(sos)
    f = np.linspace(0, fs / 2, n)
    _, h = signal.sosfreqz(sos, worN=f, fs=fs)
    b, a = signal.sos2tf(sos)
    _, gd = signal.group_delay((b, a), w=f, fs=fs)
    z, p, k = signal.sos2zpk(sos)
    imp = np.zeros(64); imp[0] = 1
    q = np.round(sos * 65536)
    qp = np.concatenate([np.roots(r[3:]) for r in q / 65536])
    with np.errstate(divide='ignore'):
        mag = 20 * np.log10(np.abs(h))
    return dict(name=name, fs=fs, sos=sos.tolist(), freqs=f.tolist(), mag_db=np.where(np.isfinite(mag), mag, -400).tolist(),
                phase=np.unwrap(np.angle(h)).tolist(), group_delay=gd.tolist(),
                zeros=[[c.real, c.imag] for c in z], poles=[[c.real, c.imag] for c in p], gain=float(k),
                impulse=signal.sosfilt(sos, imp).tolist(), step=signal.sosfilt(sos, np.ones(64)).tolist(),
                q16=q.astype(np.int64).tolist(), q16_max_pole_radius=float(np.max(np.abs(qp))))


analysis = [
    analysis_case('эллиптический ФНЧ 600 Гц 45/55 1/40', signal.ellip(5, 1, 40, 45, 'lowpass', fs=600, output='sos'), 600.0),
    analysis_case('Чебышев I ПФ 8 кГц', signal.cheby1(4, 1, [1000, 2000], 'bandpass', fs=8000, output='sos'), 8000.0),
    analysis_case('Баттерворт ФВЧ 6-го порядка 1 кГц', signal.butter(6, 100, 'highpass', fs=1000, output='sos'), 1000.0),
]

# WAV для моделирования: тон 1 кГц, 8 кГц, 0,5 с, 16 бит
from scipy.io import wavfile
wav_path = os.path.join(os.path.dirname(OUT), 'tone_1k_8k.wav')
t = np.arange(4000) / 8000.0
wavfile.write(wav_path, 8000, np.round(0.5 * np.sin(2 * np.pi * 1000 * t) * 32767).astype(np.int16))

out = dict(analysis=analysis, wav=dict(file='tone_1k_8k.wav', fs=8000, n=4000, tone=1000.0),

    provenance=dict(compare_json_sha256=compare_sha, motion_json_sha256=motion_sha, scipy=scipy.__version__, numpy=np.__version__,
                    thesis=THESIS.replace('\\', '/').split('/')[-1]),
    compare_main=compare_rows, motion=motion_row, iir_spec=iir_spec, iir_order=iir_order)
os.makedirs(os.path.dirname(OUT), exist_ok=True)
json.dump(out, open(OUT, 'w', encoding='utf-8'), ensure_ascii=False, indent=1)
print('записано', os.path.normpath(OUT), len(compare_rows), 'сценариев,', len(iir_spec), 'фильтров по ТЗ,', len(iir_order), 'по порядку')
