#include "syn384_441.h"
#include "syn384_441_f.h"
/* Замер времени обработки (Arduino: RP2040, STM32, ESP32, AVR): целочисленный вариант и вариант
   с плавающей запятой той же схемы. */
static int32_t in_buf[SYN384_441_BLOCK], out_buf[SYN384_441_OUT_MAX];
static rs_real in_f[SYN384_441_BLOCK], out_f[SYN384_441_F_OUT_MAX];
void setup() {
  Serial.begin(115200);
  delay(2000);
  for (int i = 0; i < SYN384_441_BLOCK; i++) {
    in_buf[i] = (int32_t)((long)i * 2731L % 65536L) - 32768L;
    in_f[i] = in_buf[i] / 65536.0f;
  }
  syn384_441_init();
  long n_out = 0;
  unsigned long t0 = micros();
  for (int rep = 0; rep < 200; rep++) n_out += syn384_441_process(in_buf, SYN384_441_BLOCK, out_buf);
  double c_int = (double)(micros() - t0) * (F_CPU / 1e6) / (double)n_out;
  syn384_441_f_init();
  long n_out_f = 0;
  t0 = micros();
  for (int rep = 0; rep < 200; rep++) n_out_f += syn384_441_f_process(in_f, SYN384_441_BLOCK, out_f);
  double c_flt = (double)(micros() - t0) * (F_CPU / 1e6) / (double)n_out_f;
  Serial.print("syn384_441: cycles/sample int = "); Serial.print(c_int);
  Serial.print(", float = "); Serial.print(c_flt);
  Serial.print(", ratio = "); Serial.println(c_flt / c_int);
}
void loop() {}
