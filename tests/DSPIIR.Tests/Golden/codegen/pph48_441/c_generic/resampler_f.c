/* Реализация блоков передискретизации с плавающей запятой (см. resampler_f.h). */
#include "resampler_f.h"
#include <string.h>

/* ---------------- Полифазный КИХ-фильтр P/Q ---------------- */
void rsf_fir_init(rsf_fir *s, int P, int Q, int J, const rs_real *h, rs_real *hist, int off)
{
    memset(s, 0, sizeof(*s));
    s->P = P; s->Q = Q; s->J = J; s->h = h; s->hist = hist;
    s->i0 = off;
    memset(hist, 0, sizeof(rs_real) * (size_t)J);
}

int rsf_fir_process(rsf_fir *s, const rs_real *in, int n, rs_real *out)
{
    int no = 0;
    for (int i = 0; i < n; i++) {
        s->hist[s->pos] = in[i];
        int newest = s->pos;
        s->pos = (s->pos + 1 < s->J) ? s->pos + 1 : 0;
        s->nin++;
        while (s->i0 == s->nin - 1) {
            rs_real acc = 0;
            int idx = newest;
            const int J = s->J, P = s->P;
            const rs_real *hist = s->hist, *hp = s->h + s->r;
            for (int j = 0; j < J; j++) {
                acc += hist[idx] * *hp;
                hp += P;
                idx = (idx > 0) ? idx - 1 : J - 1;
            }
            out[no++] = acc;
            s->r += s->Q;
            while (s->r >= s->P) { s->r -= s->P; s->i0++; }
        }
    }
    return no;
}

/* ---------------- Фильтр Фэрроу ---------------- */
void rsf_farrow_init(rsf_farrow *s, int p, const int8_t *nodes, const rs_real *C, int64_t inc, int64_t d2, int64_t d3)
{
    memset(s, 0, sizeof(*s));
    s->p = p; s->nodes = nodes; s->C = C;
    s->lo = -nodes[0]; s->hi = nodes[p];
    s->inc = inc; s->d2 = d2; s->d3 = d3;
    s->pos = (uint64_t)s->lo << 32;
}

int rsf_farrow_process(rsf_farrow *s, const rs_real *in, int n, rs_real *out)
{
    int no = 0;
    rs_real V[RSF_FARROW_MAXP + 1], X[RSF_FARROW_MAXP + 1];
    const rs_real scale = (rs_real)(1.0 / 4294967296.0);
    for (int i = 0; i < n; i++) {
        s->buf[s->nin % RSF_FARROW_HIST] = in[i];
        s->nin++;
        while ((int64_t)(s->pos >> 32) + s->hi <= s->nin - 1) {
            int64_t base = (int64_t)(s->pos >> 32);
            rs_real mu = (rs_real)(uint32_t)(s->pos & 0xFFFFFFFFu) * scale;
            for (int j = 0; j <= s->p; j++) X[j] = s->buf[(base + s->nodes[j]) % RSF_FARROW_HIST];
            for (int k = 0; k <= s->p; k++) {
                rs_real acc = 0;
                for (int j = 0; j <= s->p; j++) {
                    rs_real c = s->C[k * (s->p + 1) + j];
                    if (c != 0) acc += c * X[j];
                }
                V[k] = acc;
            }
            rs_real y = V[s->p];
            for (int k = s->p - 1; k >= 0; k--) y = y * mu + V[k];
            out[no++] = y;
            s->pos += (uint64_t)s->inc;
            s->inc += s->d2;
            s->d2 += s->d3;
        }
    }
    return no;
}

/* ---------------- Цепочка ---------------- */
int rsf_chain_process(rsf_chain *c, const rs_real *in, int n, rs_real *out)
{
    const rs_real *src = in;
    int cnt = n;
    for (int b = 0; b < c->n; b++) {
        rs_real *dst = (b == c->n - 1) ? out : ((b % 2 == 0) ? c->buf_a : c->buf_b);
        void *st = c->blocks[b].st;
        switch (c->blocks[b].type) {
        case RSF_FIR:    cnt = rsf_fir_process((rsf_fir *)st, src, cnt, dst); break;
        case RSF_FARROW: cnt = rsf_farrow_process((rsf_farrow *)st, src, cnt, dst); break;
        default: return -1;
        }
        src = dst;
    }
    return cnt;
}
