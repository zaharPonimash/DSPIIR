#include <stdio.h>
#include "pico/stdlib.h"
#include "hardware/clocks.h"
#include "farrow48_441.h"
#include "farrow48_441_f.h"
/* Замер времени обработки на RP2040: тестовый сигнал блоками по FARROW48_441_BLOCK отсчетов,
   целочисленный вариант (Q16) и вариант с плавающей запятой той же схемы. */
static int32_t in[FARROW48_441_BLOCK], out[FARROW48_441_OUT_MAX];
static rs_real in_f[FARROW48_441_BLOCK], out_f[FARROW48_441_F_OUT_MAX];
int main(void) {
    stdio_init_all();
    sleep_ms(2000);
    double mhz = clock_get_hz(clk_sys) / 1e6;
    for (int i = 0; i < FARROW48_441_BLOCK; i++) { in[i] = (i * 2731) % 65536 - 32768; in_f[i] = in[i] / 65536.0f; }
    farrow48_441_init();
    long long n_out = 0;
    uint64_t t0 = time_us_64();
    for (int rep = 0; rep < 1000; rep++) n_out += farrow48_441_process(in, FARROW48_441_BLOCK, out);
    double c_int = (double)(time_us_64() - t0) * mhz / (double)n_out;
    farrow48_441_f_init();
    long long n_out_f = 0;
    t0 = time_us_64();
    for (int rep = 0; rep < 1000; rep++) n_out_f += farrow48_441_f_process(in_f, FARROW48_441_BLOCK, out_f);
    double c_flt = (double)(time_us_64() - t0) * mhz / (double)n_out_f;
    printf("farrow48_441: целочисленный %.1f, с плавающей запятой %.1f тактов на вых. отсчет, отношение %.2f\n",
           c_int, c_flt, c_flt / c_int);
    while (1) tight_loop_contents();
}
