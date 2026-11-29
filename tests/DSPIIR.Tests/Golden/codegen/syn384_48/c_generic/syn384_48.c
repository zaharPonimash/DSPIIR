#include "syn384_48.h"

static rs_cic_dec st0;
static RS_COEF_STORAGE int32_t h1[31] = {-145, 202, -147, -122, 719, -1743, 3251, -5230, 7562, -9986, 12043, -12941, 11161, -3124, -22124, 106900, -22124, -3124, 11161, -12941, 12043, -9986, 7562, -5230, 3251, -1743, 719, -122, -147, 202, -145};
static int32_t hist1[31];
static rs_fir st1;
static rs_block blocks[2] = {{RS_CIC_DEC, &st0}, {RS_FIR, &st1}};
static int32_t buf_a[24], buf_b[24];
static rs_chain chain = {2, blocks, buf_a, buf_b, 24};

void syn384_48_init(void)
{
    rs_cic_dec_init(&st0, 8, 4);
    rs_fir_init(&st1, 1, 1, 31, h1, hist1);
}

int syn384_48_process(const int32_t *in, int n, int32_t *out)
{
    return rs_chain_process(&chain, in, n, out);
}
