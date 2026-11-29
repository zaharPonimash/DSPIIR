/* Передискретизация в формате с плавающей запятой: та же схема, что в resampler.h, для сравнения затрат.
 * Тип отсчетов и коэффициентов RS_REAL (по умолчанию float, одинарная точность); коэффициенты совпадают
 * с целочисленным вариантом (Q16, деленные на 2^16), поэтому различие вариантов сводится к арифметике.
 * ИГФ в плавающей запятой нельзя вычислять интеграторами: их ошибки округления накапливаются без ограничения.
 * Поэтому ИГФ реализуется эквивалентным полифазным КИХ-фильтром с импульсной характеристикой, равной
 * K-кратной свертке прямоугольного окна длины R (в целочисленном варианте этот фильтр не требует умножений).
 * Код сформирован генератором srcsynth. */
#ifndef RESAMPLER_F_H
#define RESAMPLER_F_H
/* Класс памяти таблиц коэффициентов. По умолчанию таблицы лежат во флеш-памяти (const). Если таблица
   больше кеша флеш-памяти (на RP2040 16 КБ), обращения к ней замедляются; тогда при сборке следует задать
   пустой макрос (-DRS_COEF_STORAGE=), и таблицы будут размещены в ОЗУ. */
#ifndef RS_COEF_STORAGE
#define RS_COEF_STORAGE const
#endif
#include <stdint.h>

#ifndef RS_REAL
#define RS_REAL float
#endif
typedef RS_REAL rs_real;

#define RSF_FARROW_HIST 16
#define RSF_FARROW_MAXP 5

typedef struct {
    int P, Q, J;
    const rs_real *h;          /* длина J*P, дополнена нулями */
    rs_real *hist;             /* кольцевой буфер длины J */
    int pos;
    int64_t nin;               /* число принятых отсчетов */
    int64_t i0;                /* индекс входа для следующего выходного отсчета */
    int r;                     /* фаза полифазного фильтра */
} rsf_fir;

typedef struct {
    int p, lo, hi;
    const int8_t *nodes;
    const rs_real *C;          /* (p+1)*(p+1), C[k*(p+1)+j] */
    uint64_t pos;              /* положение в индексах входа, 32 дробных бита (как в целочисленном варианте) */
    int64_t inc, d2, d3;
    rs_real buf[RSF_FARROW_HIST];
    int64_t nin;
} rsf_farrow;

enum { RSF_FIR = 1, RSF_FARROW };

typedef struct { int type; void *st; } rsf_block;

typedef struct {
    int n;
    rsf_block *blocks;
    rs_real *buf_a, *buf_b;
    int cap;
} rsf_chain;

/* off: индекс входного отсчета, на котором формируется первый выходной (для ИГФ-дециматора R - 1). */
void rsf_fir_init(rsf_fir *s, int P, int Q, int J, const rs_real *h, rs_real *hist, int off);
int  rsf_fir_process(rsf_fir *s, const rs_real *in, int n, rs_real *out);
void rsf_farrow_init(rsf_farrow *s, int p, const int8_t *nodes, const rs_real *C, int64_t inc, int64_t d2, int64_t d3);
int  rsf_farrow_process(rsf_farrow *s, const rs_real *in, int n, rs_real *out);
int  rsf_chain_process(rsf_chain *c, const rs_real *in, int n, rs_real *out);

#endif
