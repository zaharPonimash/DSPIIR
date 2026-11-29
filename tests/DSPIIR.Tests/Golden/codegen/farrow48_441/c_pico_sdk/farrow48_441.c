#include "farrow48_441.h"

static RS_COEF_STORAGE int8_t n0[4] = {-1, 0, 1, 2};
static RS_COEF_STORAGE int32_t C0[16] = {0, 65536, 0, 0, -21845, -32768, 65536, -10923, 32768, -65536, 32768, 0, -10923, 32768, -32768, 10923};
static rs_farrow st0;
static rs_block blocks[1] = {{RS_FARROW, &st0}};
static int32_t buf_a[75], buf_b[75];
static rs_chain chain = {1, blocks, buf_a, buf_b, 75};

void farrow48_441_init(void)
{
    rs_farrow_init(&st0, 3, n0, C0, 4674794336LL, 0LL, 0LL);
}

int farrow48_441_process(const int32_t *in, int n, int32_t *out)
{
    return rs_chain_process(&chain, in, n, out);
}
