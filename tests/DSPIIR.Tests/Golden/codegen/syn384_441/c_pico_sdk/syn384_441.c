#include "syn384_441.h"

static rs_cic_dec st0;
static RS_COEF_STORAGE int32_t h1[31] = {-95, 322, -702, 1164, -1539, 1554, -886, -759, 3534, -7326, 11633, -15407, 16693, -11384, -11983, 96087, -11983, -11384, 16693, -15407, 11633, -7326, 3534, -759, -886, 1554, -1539, 1164, -702, 322, -95};
static int32_t hist1[31];
static rs_fir st1;
static RS_COEF_STORAGE int8_t n2[4] = {-1, 0, 1, 2};
static RS_COEF_STORAGE int32_t C2[16] = {0, 65536, 0, 0, -21845, -32768, 65536, -10923, 32768, -65536, 32768, 0, -10923, 32768, -32768, 10923};
static rs_farrow st2;
static rs_block blocks[3] = {{RS_CIC_DEC, &st0}, {RS_FIR, &st1}, {RS_FARROW, &st2}};
static int32_t buf_a[24], buf_b[24];
static rs_chain chain = {3, blocks, buf_a, buf_b, 24};

void syn384_441_init(void)
{
    rs_cic_dec_init(&st0, 8, 4);
    rs_fir_init(&st1, 1, 1, 31, h1, hist1);
    rs_farrow_init(&st2, 3, n2, C2, 4674794336LL, 0LL, 0LL);
}

int syn384_441_process(const int32_t *in, int n, int32_t *out)
{
    return rs_chain_process(&chain, in, n, out);
}
