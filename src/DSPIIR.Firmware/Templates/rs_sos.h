/* БИХ-фильтр звеньями второго порядка в целочисленной арифметике Q16.
 * Прямая форма I, произведения накапливаются в 64 битах, округление к ближайшему:
 *   y = ((b0 x + b1 x1 + b2 x2 + 2^15) >> 16) - ((a1 y1 + a2 y2 + 2^15) >> 16).
 * Те же правила, что у модели DSPIIR (AI.DSP.IIR.SosFilter, Q16Options.Recommended): выход совпадает побитно.
 * Код сформирован генератором DSPIIR. Требование к компилятору: арифметический сдвиг вправо знаковых чисел. */
#ifndef RS_SOS_H
#define RS_SOS_H
#ifndef RS_COEF_STORAGE
#define RS_COEF_STORAGE const
#endif
#include <stdint.h>

typedef struct {
    int n;                 /* число звеньев */
    const int32_t *c;      /* n*5 коэффициентов Q16: b0, b1, b2, a1, a2 (a0 = 1) */
    int64_t *st;           /* n*4: x1, x2, y1, y2 */
} rs_sos;

void rs_sos_init(rs_sos *s, int n, const int32_t *c, int64_t *st);
/* Обработка блока; возвращает число выходных отсчетов (равно n). */
int  rs_sos_process(rs_sos *s, const int32_t *in, int n, int32_t *out);

#endif
