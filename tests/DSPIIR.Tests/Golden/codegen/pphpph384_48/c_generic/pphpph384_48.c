#include "pphpph384_48.h"

static RS_COEF_STORAGE int32_t h0[37] = {17, 20, 0, -59, -166, -316, -482, -610, -627, -448, 0, 762, 1833, 3148, 4583, 5973, 7136, 7911, 8182, 7911, 7136, 5973, 4583, 3148, 1833, 762, 0, -448, -627, -610, -482, -316, -166, -59, 0, 20, 17};
static int32_t hist0[37];
static rs_fir st0;
static RS_COEF_STORAGE int32_t h1[11] = {22, 621, -1790, -3411, 18190, 38271, 18190, -3411, -1790, 621, 22};
static int32_t hist1[11];
static rs_fir st1;
static rs_block blocks[2] = {{RS_FIR, &st0}, {RS_FIR, &st1}};
static int32_t buf_a[24], buf_b[24];
static rs_chain chain = {2, blocks, buf_a, buf_b, 24};

void pphpph384_48_init(void)
{
    rs_fir_init(&st0, 1, 8, 37, h0, hist0);
    rs_fir_init(&st1, 1, 1, 11, h1, hist1);
}

int pphpph384_48_process(const int32_t *in, int n, int32_t *out)
{
    return rs_chain_process(&chain, in, n, out);
}
