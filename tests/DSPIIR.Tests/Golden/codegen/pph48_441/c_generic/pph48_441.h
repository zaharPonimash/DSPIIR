/* Схема передискретизации «pph48_441», сформирована srcsynth. */
#ifndef PPH48_441_H
#define PPH48_441_H
#ifdef __cplusplus
extern "C" {
#endif
#include "resampler.h"
#define PPH48_441_BLOCK 64        /* максимальное число входных отсчетов за вызов */
#define PPH48_441_OUT_MAX 75    /* максимальное число выходных отсчетов за вызов */
void pph48_441_init(void);
int pph48_441_process(const int32_t *in, int n, int32_t *out);
#ifdef __cplusplus
}
#endif
#endif
