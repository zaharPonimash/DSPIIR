/* Схема передискретизации «pphpph384_48», сформирована srcsynth. */
#ifndef PPHPPH384_48_H
#define PPHPPH384_48_H
#ifdef __cplusplus
extern "C" {
#endif
#include "resampler.h"
#define PPHPPH384_48_BLOCK 64        /* максимальное число входных отсчетов за вызов */
#define PPHPPH384_48_OUT_MAX 24    /* максимальное число выходных отсчетов за вызов */
void pphpph384_48_init(void);
int pphpph384_48_process(const int32_t *in, int n, int32_t *out);
#ifdef __cplusplus
}
#endif
#endif
