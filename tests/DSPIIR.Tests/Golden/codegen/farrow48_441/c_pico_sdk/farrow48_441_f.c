#include "farrow48_441_f.h"

static RS_COEF_STORAGE int8_t n0[4] = {-1, 0, 1, 2};
static RS_COEF_STORAGE rs_real C0[16] = {0.0, 1.0, 0.0, 0.0, -0.3333282470703125, -0.5, 1.0, -0.1666717529296875, 0.5, -1.0, 0.5, 0.0, -0.1666717529296875, 0.5, -0.5, 0.1666717529296875};
static rsf_farrow st0;
static rsf_block blocks[1] = {{RSF_FARROW, &st0}};
static rs_real buf_a[75], buf_b[75];
static rsf_chain chain = {1, blocks, buf_a, buf_b, 75};

void farrow48_441_f_init(void)
{
    rsf_farrow_init(&st0, 3, n0, C0, 4674794336LL, 0LL, 0LL);
}

int farrow48_441_f_process(const rs_real *in, int n, rs_real *out)
{
    return rsf_chain_process(&chain, in, n, out);
}
