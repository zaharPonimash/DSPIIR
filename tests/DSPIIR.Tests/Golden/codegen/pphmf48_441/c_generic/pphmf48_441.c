#include "pphmf48_441.h"

static RS_COEF_STORAGE int32_t h0[32] = {6, 8, -51, -185, -218, 164, 971, 1436, 329, -2638, -5398, -3979, 4576, 18848, 32553, 38229, 32553, 18848, 4576, -3979, -5398, -2638, 329, 1436, 971, 164, -218, -185, -51, 8, 6, 0};
static int32_t hist0[16];
static rs_fir st0;
static RS_COEF_STORAGE int8_t n1[4] = {-1, 0, 1, 2};
static RS_COEF_STORAGE int32_t C1[16] = {0, 65536, 0, 0, -21845, -32768, 65536, -10923, 32768, -65536, 32768, 0, -10923, 32768, -32768, 10923};
static rs_farrow st1;
static rs_block blocks[2] = {{RS_FIR, &st0}, {RS_FARROW, &st1}};
static int32_t buf_a[144], buf_b[144];
static rs_chain chain = {2, blocks, buf_a, buf_b, 144};

void pphmf48_441_init(void)
{
    rs_fir_init(&st0, 2, 1, 16, h0, hist0);
    rs_farrow_init(&st1, 3, n1, C1, 9349588672LL, 0LL, 0LL);
}

int pphmf48_441_process(const int32_t *in, int n, int32_t *out)
{
    return rs_chain_process(&chain, in, n, out);
}
