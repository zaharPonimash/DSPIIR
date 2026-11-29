/* Схема «pphmf48_441» в формате с плавающей запятой, сформирована srcsynth для сравнения затрат. */
#ifndef PPHMF48_441_F_H
#define PPHMF48_441_F_H
#ifdef __cplusplus
extern "C" {
#endif
#include "resampler_f.h"
#define PPHMF48_441_F_BLOCK 64
#define PPHMF48_441_F_OUT_MAX 75
void pphmf48_441_f_init(void);
int pphmf48_441_f_process(const rs_real *in, int n, rs_real *out);
#ifdef __cplusplus
}
#endif
#endif
