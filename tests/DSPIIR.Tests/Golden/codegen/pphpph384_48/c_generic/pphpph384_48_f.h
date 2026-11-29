/* Схема «pphpph384_48» в формате с плавающей запятой, сформирована srcsynth для сравнения затрат. */
#ifndef PPHPPH384_48_F_H
#define PPHPPH384_48_F_H
#ifdef __cplusplus
extern "C" {
#endif
#include "resampler_f.h"
#define PPHPPH384_48_F_BLOCK 64
#define PPHPPH384_48_F_OUT_MAX 24
void pphpph384_48_f_init(void);
int pphpph384_48_f_process(const rs_real *in, int n, rs_real *out);
#ifdef __cplusplus
}
#endif
#endif
