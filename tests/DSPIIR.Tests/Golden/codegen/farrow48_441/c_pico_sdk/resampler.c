/* Реализация блоков передискретизации (см. resampler.h). */
#include "resampler.h"
#include <string.h>

static int64_t floordiv64(int64_t a, int64_t b)
{
    int64_t q = a / b;
    if ((a % b != 0) && ((a < 0) != (b < 0))) q--;
    return q;
}

static int pow2_shift(int64_t g)
{
    int s = 0;
    if (g & (g - 1)) return -1;
    while ((g >> s) > 1) s++;
    return s;
}

static int64_t ipow(int64_t b, int e)
{
    int64_t r = 1;
    while (e-- > 0) r *= b;
    return r;
}

/* ---------------- ИГФ: понижение частоты ---------------- */
void rs_cic_dec_init(rs_cic_dec *s, int R, int K)
{
    memset(s, 0, sizeof(*s));
    s->R = R; s->K = K;
    s->gain = ipow(R, K);
    s->shift = pow2_shift(s->gain);
}

int rs_cic_dec_process(rs_cic_dec *s, const int32_t *in, int n, int32_t *out)
{
    int no = 0;
    for (int i = 0; i < n; i++) {
        uint64_t acc = (uint64_t)(int64_t)in[i];
        for (int k = 0; k < s->K; k++) { s->integ[k] += acc; acc = s->integ[k]; }
        if (++s->cnt == s->R) {
            s->cnt = 0;
            uint64_t c = acc;
            for (int k = 0; k < s->K; k++) { uint64_t y = c - s->comb[k]; s->comb[k] = c; c = y; }
            int64_t v = (int64_t)c;
            out[no++] = (int32_t)(s->shift >= 0 ? (v >> s->shift) : floordiv64(v, s->gain));
        }
    }
    return no;
}

/* ---------------- ИГФ: повышение частоты ---------------- */
void rs_cic_int_init(rs_cic_int *s, int R, int K)
{
    memset(s, 0, sizeof(*s));
    s->R = R; s->K = K;
    s->gain = ipow(R, K - 1);
    s->shift = pow2_shift(s->gain);
}

int rs_cic_int_process(rs_cic_int *s, const int32_t *in, int n, int32_t *out)
{
    int no = 0;
    for (int i = 0; i < n; i++) {
        uint64_t c = (uint64_t)(int64_t)in[i];
        for (int k = 0; k < s->K; k++) { uint64_t y = c - s->comb[k]; s->comb[k] = c; c = y; }
        for (int t = 0; t < s->R; t++) {
            uint64_t acc = (t == 0) ? c : 0;
            for (int k = 0; k < s->K; k++) { s->integ[k] += acc; acc = s->integ[k]; }
            int64_t v = (int64_t)acc;
            out[no++] = (int32_t)(s->shift >= 0 ? (v >> s->shift) : floordiv64(v, s->gain));
        }
    }
    return no;
}

/* ---------------- Полифазный КИХ-фильтр P/Q ---------------- */
void rs_fir_init(rs_fir *s, int P, int Q, int J, const int32_t *h, int32_t *hist)
{
    memset(s, 0, sizeof(*s));
    s->P = P; s->Q = Q; s->J = J; s->h = h; s->hist = hist;
    memset(hist, 0, sizeof(int32_t) * (size_t)J);
}

int rs_fir_process(rs_fir *s, const int32_t *in, int n, int32_t *out)
{
    int no = 0;
    for (int i = 0; i < n; i++) {
        s->hist[s->pos] = in[i];
        int newest = s->pos;
        s->pos = (s->pos + 1 < s->J) ? s->pos + 1 : 0;
        s->nin++;
        while (s->i0 == s->nin - 1) {
            /* Буфер обнулен при инициализации, поэтому проверка числа принятых отсчетов не нужна. */
            int64_t acc = 0;
            int idx = newest;
            const int J = s->J, P = s->P;
            const int32_t *hist = s->hist, *hp = s->h + s->r;
            for (int j = 0; j < J; j++) {
                acc += (int64_t)hist[idx] * *hp;
                hp += P;
                idx = (idx > 0) ? idx - 1 : J - 1;
            }
            out[no++] = (int32_t)((acc + 32768) >> 16);
            s->r += s->Q;                       /* следующий выходной отсчет: m*Q += Q */
            while (s->r >= s->P) { s->r -= s->P; s->i0++; }
        }
    }
    return no;
}

/* ---------------- Фильтр Фэрроу ---------------- */
void rs_farrow_init(rs_farrow *s, int p, const int8_t *nodes, const int32_t *C, int64_t inc, int64_t d2, int64_t d3)
{
    memset(s, 0, sizeof(*s));
    s->p = p; s->nodes = nodes; s->C = C;
    s->lo = -nodes[0]; s->hi = nodes[p];
    s->inc = inc; s->d2 = d2; s->d3 = d3;
    s->pos = (uint64_t)s->lo << 32;
}

int rs_farrow_process(rs_farrow *s, const int32_t *in, int n, int32_t *out)
{
    int no = 0;
    int64_t V[RS_FARROW_MAXP + 1];
    int32_t X[RS_FARROW_MAXP + 1];
    for (int i = 0; i < n; i++) {
        s->buf[s->nin % RS_FARROW_HIST] = in[i];
        s->nin++;
        while ((int64_t)(s->pos >> 32) + s->hi <= s->nin - 1) {
            int64_t base = (int64_t)(s->pos >> 32);
            int64_t mu = (int64_t)((s->pos & 0xFFFFFFFFu) >> 16);
            for (int j = 0; j <= s->p; j++) X[j] = s->buf[(base + s->nodes[j]) % RS_FARROW_HIST];
            for (int k = 0; k <= s->p; k++) {
                int64_t acc = 0;
                for (int j = 0; j <= s->p; j++) {
                    int32_t c = s->C[k * (s->p + 1) + j];
                    if (c) acc += (int64_t)c * X[j];
                }
                V[k] = (acc + 32768) >> 16;
            }
            int64_t y = V[s->p];
            for (int k = s->p - 1; k >= 0; k--) y = ((y * mu + 32768) >> 16) + V[k];
            out[no++] = (int32_t)y;
            s->pos += (uint64_t)s->inc;
            s->inc += s->d2;
            s->d2 += s->d3;
        }
    }
    return no;
}

/* ---------------- Цепочка ---------------- */
int rs_chain_process(rs_chain *c, const int32_t *in, int n, int32_t *out)
{
    const int32_t *src = in;
    int cnt = n;
    for (int b = 0; b < c->n; b++) {
        int32_t *dst = (b == c->n - 1) ? out : ((b % 2 == 0) ? c->buf_a : c->buf_b);
        void *st = c->blocks[b].st;
        switch (c->blocks[b].type) {
        case RS_CIC_DEC: cnt = rs_cic_dec_process((rs_cic_dec *)st, src, cnt, dst); break;
        case RS_CIC_INT: cnt = rs_cic_int_process((rs_cic_int *)st, src, cnt, dst); break;
        case RS_FIR:     cnt = rs_fir_process((rs_fir *)st, src, cnt, dst); break;
        case RS_FARROW:  cnt = rs_farrow_process((rs_farrow *)st, src, cnt, dst); break;
        default: return -1;
        }
        src = dst;
    }
    return cnt;
}
