#include <stdio.h>
#include "esp_cpu.h"
#include "syn384_441.h"
#include "syn384_441_f.h"
/* Замер тактов на ESP32 по счетчику тактов процессора: целочисленный вариант и вариант с плавающей запятой. */
static int32_t in[SYN384_441_BLOCK], out[SYN384_441_OUT_MAX];
static rs_real in_f[SYN384_441_BLOCK], out_f[SYN384_441_F_OUT_MAX];
void app_main(void) {
    for (int i = 0; i < SYN384_441_BLOCK; i++) { in[i] = (i * 2731) % 65536 - 32768; in_f[i] = in[i] / 65536.0f; }
    syn384_441_init();
    long long n_out = 0;
    uint32_t c0 = esp_cpu_get_cycle_count();
    for (int rep = 0; rep < 100; rep++) n_out += syn384_441_process(in, SYN384_441_BLOCK, out);
    double c_int = (double)(esp_cpu_get_cycle_count() - c0) / (double)n_out;
    syn384_441_f_init();
    long long n_out_f = 0;
    c0 = esp_cpu_get_cycle_count();
    for (int rep = 0; rep < 100; rep++) n_out_f += syn384_441_f_process(in_f, SYN384_441_BLOCK, out_f);
    double c_flt = (double)(esp_cpu_get_cycle_count() - c0) / (double)n_out_f;
    printf("syn384_441: целочисленный %.1f, с плавающей запятой %.1f тактов на вых. отсчет, отношение %.2f\n",
           c_int, c_flt, c_flt / c_int);
}
