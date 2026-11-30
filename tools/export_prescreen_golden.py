"""Эталоны предварительного отсева по функционалу (2.15) в спектральной форме (п. 4.9, таблица 4.10 диссертации).

Источник — experiments/results/prescreen_eval.json (experiments/prescreen_eval.py Python-версии srcsynth): для 12 ТЗ
число отсеянных по функционалу вариантов, число смоделированных с отсевом и без, оценка ОСШ по функционалу для каждого
варианта (prescreen.predict на сигнале выбора) и оценки результатов проверки (predict_verification: независимый сигнал
и сигнал с внеполосной составляющей) для нескольких вариантов.
Запуск: py tools/export_prescreen_golden.py [путь к папке диссертации]
Результат: tests/DSPIIR.Tests/Golden/synth/prescreen.json."""
import json
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
THESIS = sys.argv[1] if len(sys.argv) > 1 else r'C:\Users\ZZZ\Desktop\Дисертация'
OUT = os.path.join(HERE, '..', 'tests', 'DSPIIR.Tests', 'Golden', 'synth', 'prescreen.json')


def main():
    src = json.load(open(os.path.join(THESIS, 'experiments', 'results', 'prescreen_eval.json'), encoding='utf-8'))
    cases = []
    for i, o in enumerate(src):
        cases.append(dict(
            index=i, Fs=o['Fs'], Ft=o['Ft'], band=o['band'], snr_db=o['req'], n_prescreened=o['n_prescreened'],
            n_sim_on=o['n_sim_on'], n_sim_off=o['n_sim_off'], same_order=o['same_order'],
            pairs=[dict(struct=p['struct'], prm=p['prm'], pred=p['pred']) for p in o['pairs']],
            verify=[dict(struct=v['struct'], prm=v['prm'], pred=v['pred'], pred_oob=v.get('pred_oob')) for v in o['verify']]))
    json.dump(dict(source='experiments/results/prescreen_eval.json', cases=cases), open(OUT, 'w', encoding='utf-8'), ensure_ascii=False, indent=1)
    print(len(cases), 'ТЗ ->', os.path.normpath(OUT))


if __name__ == '__main__':
    main()
