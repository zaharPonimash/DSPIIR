#include "syn441_48_f.h"

static RS_COEF_STORAGE rs_real h0[31] = {0.002288818359375, -0.0052490234375, 0.0098419189453125, -0.016326904296875, 0.0248260498046875, -0.035247802734375, 0.0472412109375, -0.06005859375, 0.0724945068359375, -0.0825958251953125, 0.0872650146484375, -0.0807342529296875, 0.050506591796875, 0.037872314453125, -0.312469482421875, 1.524383544921875, -0.312469482421875, 0.037872314453125, 0.050506591796875, -0.0807342529296875, 0.0872650146484375, -0.0825958251953125, 0.0724945068359375, -0.06005859375, 0.0472412109375, -0.035247802734375, 0.0248260498046875, -0.016326904296875, 0.0098419189453125, -0.0052490234375, 0.002288818359375};
static rs_real hist0[31];
static rsf_fir st0;
static RS_COEF_STORAGE rs_real h1[6] = {0.125, 0.5, 0.75, 0.5, 0.125, 0.0};
static rs_real hist1[3];
static rsf_fir st1;
static RS_COEF_STORAGE int8_t n2[4] = {-1, 0, 1, 2};
static RS_COEF_STORAGE rs_real C2[16] = {0.0, 1.0, 0.0, 0.0, -0.3333282470703125, -0.5, 1.0, -0.1666717529296875, 0.5, -1.0, 0.5, 0.0, -0.1666717529296875, 0.5, -0.5, 0.1666717529296875};
static rsf_farrow st2;
static rsf_block blocks[3] = {{RSF_FIR, &st0}, {RSF_FIR, &st1}, {RSF_FARROW, &st2}};
static rs_real buf_a[144], buf_b[144];
static rsf_chain chain = {3, blocks, buf_a, buf_b, 144};

void syn441_48_f_init(void)
{
    rsf_fir_init(&st0, 1, 1, 31, h0, hist0, 0);
    rsf_fir_init(&st1, 2, 1, 3, h1, hist1, 0);
    rsf_farrow_init(&st2, 3, n2, C2, 7892002406LL, 0LL, 0LL);
}

int syn441_48_f_process(const rs_real *in, int n, rs_real *out)
{
    return rsf_chain_process(&chain, in, n, out);
}
