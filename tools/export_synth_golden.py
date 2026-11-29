"""Эталоны синтеза тракта ПЧД (методология п. 2.5) из Python-версии srcsynth (tools/srcsynth/design.py, srcsynth.py).

Для каждого из восьми ТЗ диссертации (experiments/srcsynth_runs/spec*.json):
  - сетка структур и параметров me.grid с итогом правил 1 и 2 (vm.admissible);
  - для допустимых вариантов — ОСШ модели относительно стандартной схемы (design.synthesize без предварительного отсева
    по функционалу, чтобы получить ОСШ всех вариантов), операции, память, такты;
  - итог запуска srcsynth.run из report.json (выбранная структура и параметры или причина отказа).
Константы генераторов numpy, которыми Python-версия строит тестовые сигналы: 5 фаз default_rng(42) (выбор) и
6 равномерных чисел default_rng(7) (независимый сигнал проверки: доли полосы, фазы, фаза внеполосной составляющей).
Запуск: py tools/export_synth_golden.py [путь к папке диссертации]
Результат: tests/DSPIIR.Tests/Golden/synth/cases.json."""
import json
import os
import sys

import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
THESIS = sys.argv[1] if len(sys.argv) > 1 else r'C:\Users\ZZZ\Desktop\Дисертация'
sys.path.insert(0, os.path.join(THESIS, 'tools', 'srcsynth'))
import design as ds  # noqa: E402

RUNS = os.path.join(THESIS, 'experiments', 'srcsynth_runs')
OUT = os.path.join(HERE, '..', 'tests', 'DSPIIR.Tests', 'Golden', 'synth', 'cases.json')


def main():
    cases = []
    for i in range(1, 9):
        spec = json.load(open(os.path.join(RUNS, f'spec{i}.json'), encoding='utf-8'))
        report = json.load(open(os.path.join(RUNS, f'run{i}', 'report.json'), encoding='utf-8'))
        res = ds.synthesize(dict(spec, prescreen=False), log=lambda s: None)
        sim = {(r['struct'], json.dumps(r['prm'], sort_keys=True)): r for r in res['all']}
        rej = {(st, json.dumps(prm, sort_keys=True)): why for st, prm, why in res['rejected']}
        grid = []
        for st, prm in ds.me.grid(spec['Fs'], spec['Ft']):
            key = (st, json.dumps(prm, sort_keys=True))
            row = dict(struct=st, prm=prm)
            if key in sim:
                r = sim[key]
                row.update(snr=r['snr'], ram=r['mem']['ram'], flash=r['mem']['flash'], cost=r['cost'], cycles=r['cycles'])
            else:
                row['rejected'] = rej.get(key, '')
            grid.append(row)
        cases.append(dict(run=i, spec=spec, grid=grid, report=dict(
            result=report['result'], struct=report.get('struct'), prm=report.get('prm'), n_rejected=report['n_rejected'],
            n_candidates=report['n_candidates'], n_overloaded=report['n_overloaded'], est_load=report.get('est_load'),
            tried=[dict(struct=t['struct'], prm=t['prm'], snr_model=t['snr_model'], snr=t['SNR'], snr_oob=t.get('SNR_oob'))
                   for t in report.get('tried', [])])))
        print(i, spec['Fs'], spec['Ft'], spec['band'], report['result'], report.get('struct'), report.get('prm'),
              'допустимо', sum(1 for g in grid if 'snr' in g), 'из', len(grid), flush=True)
    consts = dict(selectionPhases=np.random.default_rng(42).uniform(0, 2 * np.pi, 5).tolist(),
                  verificationUniform=np.random.default_rng(7).uniform(0, 1, 6).tolist())
    os.makedirs(os.path.dirname(OUT), exist_ok=True)
    json.dump(dict(constants=consts, cases=cases), open(OUT, 'w', encoding='utf-8'), ensure_ascii=False, indent=1)


if __name__ == '__main__':
    main()
