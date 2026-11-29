/* Схема передискретизации «syn384_441», сформирована srcsynth. */
#ifndef SYN384_441_H
#define SYN384_441_H
#ifdef __cplusplus
extern "C" {
#endif
#include "resampler.h"
#define SYN384_441_BLOCK 64        /* максимальное число входных отсчетов за вызов */
#define SYN384_441_OUT_MAX 24    /* максимальное число выходных отсчетов за вызов */
void syn384_441_init(void);
int syn384_441_process(const int32_t *in, int n, int32_t *out);
#ifdef __cplusplus
}
#endif
#endif
