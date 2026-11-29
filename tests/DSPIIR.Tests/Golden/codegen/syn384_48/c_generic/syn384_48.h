/* Схема передискретизации «syn384_48», сформирована srcsynth. */
#ifndef SYN384_48_H
#define SYN384_48_H
#ifdef __cplusplus
extern "C" {
#endif
#include "resampler.h"
#define SYN384_48_BLOCK 64        /* максимальное число входных отсчетов за вызов */
#define SYN384_48_OUT_MAX 24    /* максимальное число выходных отсчетов за вызов */
void syn384_48_init(void);
int syn384_48_process(const int32_t *in, int n, int32_t *out);
#ifdef __cplusplus
}
#endif
#endif
