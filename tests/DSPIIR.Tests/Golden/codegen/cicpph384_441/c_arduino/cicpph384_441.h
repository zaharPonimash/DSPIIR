/* Схема передискретизации «cicpph384_441», сформирована srcsynth. */
#ifndef CICPPH384_441_H
#define CICPPH384_441_H
#ifdef __cplusplus
extern "C" {
#endif
#include "resampler.h"
#define CICPPH384_441_BLOCK 64        /* максимальное число входных отсчетов за вызов */
#define CICPPH384_441_OUT_MAX 24    /* максимальное число выходных отсчетов за вызов */
void cicpph384_441_init(void);
int cicpph384_441_process(const int32_t *in, int n, int32_t *out);
#ifdef __cplusplus
}
#endif
#endif
