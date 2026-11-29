"""Эталоны генератора кода: схемы design.to_design и файлы codegen.generate Python-версии srcsynth.

Запуск: py tools/export_codegen_golden.py [путь к папке диссертации]
Результат: tests/DSPIIR.Tests/Golden/codegen/<случай>/{case.json, design.json, <язык>/...}.
Файлы пишутся так же, как пишет их Python-версия (текстовый режим), тесты сравнивают их побайтно."""
import json
import os
import shutil
import sys

THESIS = sys.argv[1] if len(sys.argv) > 1 else r'C:\Users\ZZZ\Desktop\Дисертация'
sys.path.insert(0, os.path.join(THESIS, 'tools', 'srcsynth'))
import design as ds  # noqa: E402
import codegen  # noqa: E402

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, '..', 'tests', 'DSPIIR.Tests', 'Golden', 'codegen')
ALL = ['c_pico_sdk', 'c_arduino', 'c_esp_idf', 'c_generic', 'micropython']
CASES = [
    ('syn384_441', 'ИГФ+К+Ф', 384000, 44100, 20000, dict(K=4, O=31, p=3), ALL),
    ('syn441_48', 'ИГФ+К+Ф', 44100, 48000, 20000, dict(K=4, O=31, p=3), ['c_generic', 'micropython']),
    ('syn384_48', 'ИГФ+К+Ф', 384000, 48000, 20000, dict(K=4, O=31, p=3), ['c_generic', 'micropython']),
    ('pph48_441', 'ПФ', 48000, 44100, 20000, dict(A=80), ['c_generic', 'micropython']),
    ('cicpph384_441', 'ИГФ+К+ПФ', 384000, 44100, 4000, dict(K=4, O=31, A=60), ['c_arduino', 'micropython']),
    ('pphpph384_48', 'ПФ+ПФ', 384000, 48000, 4000, dict(A=60), ['c_generic']),
    ('pphmf48_441', 'ПФM+Ф', 48000, 44100, 4000, dict(M=2, L2=31, p=3), ['c_generic', 'micropython']),
    ('farrow48_441', 'Ф', 48000, 44100, 4000, dict(p=3), ['c_pico_sdk']),
]

if os.path.isdir(OUT):
    shutil.rmtree(OUT)
for name, st, fs, ft, band, prm, langs in CASES:
    d = os.path.join(OUT, name)
    os.makedirs(d)
    blocks = ds.to_design(st, prm, fs, ft, band)
    design = {'blocks': blocks}
    json.dump(design, open(os.path.join(d, 'design.json'), 'w', encoding='utf-8'))
    cost = ds.cost(blocks, fs)
    ram, flash = ds.memory_bytes(blocks)
    est = {b: ds.estimate_cycles(cost, b) for b in ('rp2040', 'stm32f4', 'atmega328p')}
    json.dump(dict(name=name, structure=st, Fs=fs, Ft=ft, band=band, prm=prm, languages=langs, cost=cost, cycles=est, ram=ram, flash=flash),
              open(os.path.join(d, 'case.json'), 'w', encoding='utf-8'), ensure_ascii=False)
    for lang in langs:
        codegen.generate(design, name, lang, os.path.join(d, lang))
    print(name, st, [b['type'] for b in blocks])
