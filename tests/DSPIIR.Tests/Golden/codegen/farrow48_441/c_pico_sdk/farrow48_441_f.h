/* Схема «farrow48_441» в формате с плавающей запятой, сформирована srcsynth для сравнения затрат. */
#ifndef FARROW48_441_F_H
#define FARROW48_441_F_H
#ifdef __cplusplus
extern "C" {
#endif
#include "resampler_f.h"
#define FARROW48_441_F_BLOCK 64
#define FARROW48_441_F_OUT_MAX 75
void farrow48_441_f_init(void);
int farrow48_441_f_process(const rs_real *in, int n, rs_real *out);
#ifdef __cplusplus
}
#endif
#endif
