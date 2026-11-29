/* Схема «syn384_441» в формате с плавающей запятой, сформирована srcsynth для сравнения затрат. */
#ifndef SYN384_441_F_H
#define SYN384_441_F_H
#ifdef __cplusplus
extern "C" {
#endif
#include "resampler_f.h"
#define SYN384_441_F_BLOCK 64
#define SYN384_441_F_OUT_MAX 24
void syn384_441_f_init(void);
int syn384_441_f_process(const rs_real *in, int n, rs_real *out);
#ifdef __cplusplus
}
#endif
#endif
