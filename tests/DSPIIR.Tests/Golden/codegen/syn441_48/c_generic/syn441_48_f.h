/* Схема «syn441_48» в формате с плавающей запятой, сформирована srcsynth для сравнения затрат. */
#ifndef SYN441_48_F_H
#define SYN441_48_F_H
#ifdef __cplusplus
extern "C" {
#endif
#include "resampler_f.h"
#define SYN441_48_F_BLOCK 64
#define SYN441_48_F_OUT_MAX 86
void syn441_48_f_init(void);
int syn441_48_f_process(const rs_real *in, int n, rs_real *out);
#ifdef __cplusplus
}
#endif
#endif
