/* Потоковая целочисленная передискретизация: ИГФ, полифазный КИХ-фильтр, фильтр Фэрроу.
 * Формат отсчетов и коэффициентов Q16 (int32_t), накопители 64 бита, округление к ближайшему.
 * Код сформирован генератором srcsynth; алгоритмы совпадают с эталонной моделью resampler_mpy.py.
 * Требование к компилятору: арифметический сдвиг вправо знаковых чисел (GCC, Clang, MSVC, arm-none-eabi-gcc). */
#ifndef RESAMPLER_H
#define RESAMPLER_H
/* Класс памяти таблиц коэффициентов. По умолчанию таблицы лежат во флеш-памяти (const). Если таблица
   больше кеша флеш-памяти (на RP2040 16 КБ), обращения к ней замедляются; тогда при сборке следует задать
   пустой макрос (-DRS_COEF_STORAGE=), и таблицы будут размещены в ОЗУ. */
#ifndef RS_COEF_STORAGE
#define RS_COEF_STORAGE const
#endif
#include <stdint.h>

#define RS_MAXK 8
#define RS_FARROW_HIST 16
#define RS_FARROW_MAXP 5

typedef struct {
    int R, K, cnt, shift;
    int64_t gain;
    uint64_t integ[RS_MAXK], comb[RS_MAXK];
} rs_cic_dec;

typedef struct {
    int R, K, shift;
    int64_t gain;
    uint64_t integ[RS_MAXK], comb[RS_MAXK];
} rs_cic_int;

typedef struct {
    int P, Q, J;
    const int32_t *h;          /* длина J*P, дополнена нулями */
    int32_t *hist;             /* кольцевой буфер длины J */
    int pos;
    int64_t nin;               /* число принятых отсчетов */
    int64_t i0;                /* (m*Q) div P для следующего выходного отсчета */
    int r;                     /* (m*Q) mod P */
} rs_fir;

typedef struct {
    int p, lo, hi;
    const int8_t *nodes;       /* p+1 узлов */
    const int32_t *C;          /* (p+1)*(p+1), C[k*(p+1)+j], Q16 */
    uint64_t pos;              /* положение в индексах входа, 32 дробных бита */
    int64_t inc, d2, d3;       /* шаг и его рекуррентное изменение (п. 2.6) */
    int32_t buf[RS_FARROW_HIST];
    int64_t nin;
} rs_farrow;

enum { RS_CIC_DEC = 1, RS_CIC_INT, RS_FIR, RS_FARROW };

typedef struct { int type; void *st; } rs_block;

typedef struct {
    int n;
    rs_block *blocks;
    int32_t *buf_a, *buf_b;    /* промежуточные буферы емкостью cap отсчетов */
    int cap;
} rs_chain;

void rs_cic_dec_init(rs_cic_dec *s, int R, int K);
int  rs_cic_dec_process(rs_cic_dec *s, const int32_t *in, int n, int32_t *out);
void rs_cic_int_init(rs_cic_int *s, int R, int K);
int  rs_cic_int_process(rs_cic_int *s, const int32_t *in, int n, int32_t *out);
void rs_fir_init(rs_fir *s, int P, int Q, int J, const int32_t *h, int32_t *hist);
int  rs_fir_process(rs_fir *s, const int32_t *in, int n, int32_t *out);
void rs_farrow_init(rs_farrow *s, int p, const int8_t *nodes, const int32_t *C, int64_t inc, int64_t d2, int64_t d3);
int  rs_farrow_process(rs_farrow *s, const int32_t *in, int n, int32_t *out);
/* Обработка блока отсчетов всей цепочкой; возвращает число выходных отсчетов. */
int  rs_chain_process(rs_chain *c, const int32_t *in, int n, int32_t *out);

#endif
