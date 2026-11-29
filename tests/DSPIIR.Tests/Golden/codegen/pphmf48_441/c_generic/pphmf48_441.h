/* Схема передискретизации «pphmf48_441», сформирована srcsynth. */
#ifndef PPHMF48_441_H
#define PPHMF48_441_H
#ifdef __cplusplus
extern "C" {
#endif
#include "resampler.h"
#define PPHMF48_441_BLOCK 64        /* максимальное число входных отсчетов за вызов */
#define PPHMF48_441_OUT_MAX 75    /* максимальное число выходных отсчетов за вызов */
void pphmf48_441_init(void);
int pphmf48_441_process(const int32_t *in, int n, int32_t *out);
#ifdef __cplusplus
}
#endif
#endif
