/* Схема передискретизации «syn441_48», сформирована srcsynth. */
#ifndef SYN441_48_H
#define SYN441_48_H
#ifdef __cplusplus
extern "C" {
#endif
#include "resampler.h"
#define SYN441_48_BLOCK 64        /* максимальное число входных отсчетов за вызов */
#define SYN441_48_OUT_MAX 86    /* максимальное число выходных отсчетов за вызов */
void syn441_48_init(void);
int syn441_48_process(const int32_t *in, int n, int32_t *out);
#ifdef __cplusplus
}
#endif
#endif
