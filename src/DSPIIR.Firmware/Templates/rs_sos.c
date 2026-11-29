/* Реализация БИХ-фильтра Q16 (см. rs_sos.h). */
#include "rs_sos.h"
#include <string.h>

void rs_sos_init(rs_sos *s, int n, const int32_t *c, int64_t *st)
{
    s->n = n;
    s->c = c;
    s->st = st;
    memset(st, 0, sizeof(int64_t) * 4 * (size_t)n);
}

int rs_sos_process(rs_sos *s, const int32_t *in, int n, int32_t *out)
{
    for (int i = 0; i < n; i++) {
        int64_t x = in[i];
        for (int k = 0; k < s->n; k++) {
            const int32_t *c = s->c + 5 * k;
            int64_t *z = s->st + 4 * k;
            int64_t acc = x * c[0] + z[0] * c[1] + z[1] * c[2];
            int64_t fb = z[2] * c[3] + z[3] * c[4];
            int64_t y = ((acc + 32768) >> 16) - ((fb + 32768) >> 16);
            z[1] = z[0];
            z[0] = x;
            z[3] = z[2];
            z[2] = y;
            x = y;
        }
        out[i] = (int32_t)x;
    }
    return n;
}
