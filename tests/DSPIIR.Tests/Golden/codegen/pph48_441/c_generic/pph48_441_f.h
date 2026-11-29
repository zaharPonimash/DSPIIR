/* Схема «pph48_441» в формате с плавающей запятой, сформирована srcsynth для сравнения затрат. */
#ifndef PPH48_441_F_H
#define PPH48_441_F_H
#ifdef __cplusplus
extern "C" {
#endif
#include "resampler_f.h"
#define PPH48_441_F_BLOCK 64
#define PPH48_441_F_OUT_MAX 75
void pph48_441_f_init(void);
int pph48_441_f_process(const rs_real *in, int n, rs_real *out);
#ifdef __cplusplus
}
#endif
#endif
