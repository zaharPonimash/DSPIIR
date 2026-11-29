#include "syn441_48.h"

static RS_COEF_STORAGE int32_t h0[31] = {150, -344, 645, -1070, 1627, -2310, 3096, -3936, 4751, -5413, 5719, -5291, 3310, 2482, -20478, 99902, -20478, 2482, 3310, -5291, 5719, -5413, 4751, -3936, 3096, -2310, 1627, -1070, 645, -344, 150};
static int32_t hist0[31];
static rs_fir st0;
static rs_cic_int st1;
static RS_COEF_STORAGE int8_t n2[4] = {-1, 0, 1, 2};
static RS_COEF_STORAGE int32_t C2[16] = {0, 65536, 0, 0, -21845, -32768, 65536, -10923, 32768, -65536, 32768, 0, -10923, 32768, -32768, 10923};
static rs_farrow st2;
static rs_block blocks[3] = {{RS_FIR, &st0}, {RS_CIC_INT, &st1}, {RS_FARROW, &st2}};
static int32_t buf_a[144], buf_b[144];
static rs_chain chain = {3, blocks, buf_a, buf_b, 144};

void syn441_48_init(void)
{
    rs_fir_init(&st0, 1, 1, 31, h0, hist0);
    rs_cic_int_init(&st1, 2, 4);
    rs_farrow_init(&st2, 3, n2, C2, 7892002406LL, 0LL, 0LL);
}

int syn441_48_process(const int32_t *in, int n, int32_t *out)
{
    return rs_chain_process(&chain, in, n, out);
}
