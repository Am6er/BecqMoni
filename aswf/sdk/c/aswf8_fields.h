/* SPDX-License-Identifier: GPL-2.0-only OR MIT */
#ifndef ASWF8_FIELDS_H
#define ASWF8_FIELDS_H
#include <stdint.h>
#include <string.h>
#include <math.h>
/* Track the optional measurement fields independently of the row codec. */
static int aswf8_field_value(unsigned id, const uint8_t *p, unsigned n,
                             uint32_t *seen, uint32_t *positive)
{
    static const unsigned sizes[] = {4,4,4,8,4,4,4,4,4,1};
    if (id < 11 || id > 20) return 1;
    if (sizeof(float) != 4 || n != sizes[id-11]) return 0;
    *seen |= UINT32_C(1) << id;
    if (id != 14 && id != 20) {
        uint32_t bits = (uint32_t)p[0] | (uint32_t)p[1]<<8 |
                        (uint32_t)p[2]<<16 | (uint32_t)p[3]<<24;
        float value;
        memcpy(&value, &bits, 4);
        if (!isfinite(value) || (id != 16 && value < 0) || (id == 18 && value <= 0)) return 0;
        if (value > 0) *positive |= UINT32_C(1) << id;
    }
    if (id == 14 && p[7] == 128 && !(p[0]|p[1]|p[2]|p[3]|p[4]|p[5]|p[6])) return 0;
    return 1;
}
static int aswf8_field_links(uint32_t s, uint32_t positive)
{
    return (!(s & (1u<<11)) || (positive & (1u<<2))) &&
           (!(s & (1u<<13)) || (positive & (1u<<12))) &&
           (!(s & ((1u<<14)|(1u<<15)|(1u<<20))) || (s & (1u<<1))) &&
           (!(s & (1u<<19)) || (s & (1u<<17)));
}
/* Only new observations use this path. Readers keep unknown provider codes. */
static inline int aswf8_valid_measurements(const uint8_t *data, size_t size, uint64_t duration)
{
    uint32_t seen = 0, positive = 0;
    unsigned previous = 0;
    if (size > 65535u || (size && !data)) return 0;
    for (size_t i = 0; i < size; ) {
        if (size - i < 4) return 0;
        unsigned id = data[i] | (unsigned)data[i+1] << 8;
        unsigned n = data[i+2] | (unsigned)data[i+3] << 8;
        i += 4;
        if (id <= previous || n > size - i) return 0;
        previous = id;
        if (id == 1) {
            uint64_t a = 0, b = 0;
            double lat, lon;
            if (n != 16 || sizeof(double) != 8) return 0;
            seen |= 1u << 1;
            for (unsigned j = 0; j < 8; j++) {
                a |= (uint64_t)data[i+j] << (8*j);
                b |= (uint64_t)data[i+8+j] << (8*j);
            }
            memcpy(&lat, &a, 8);
            memcpy(&lon, &b, 8);
            if (!(fabs(lat) <= 90 && fabs(lon) <= 180)) return 0;
        } else if (id == 2 || id == 3) {
            uint32_t bits = 0;
            float f;
            if (n != 4 || sizeof(float) != 4) return 0;
            for (unsigned j = 0; j < 4; j++) bits |= (uint32_t)data[i+j] << (8*j);
            memcpy(&f, &bits, 4);
            if (!isfinite(f) || (id == 2 && f < 0)) return 0;
            if (id == 2 && f > 0) positive |= 1u << 2;
        } else if (id < 11 || id > 20 || !aswf8_field_value(id, data+i, n, &seen, &positive) ||
                   (id == 20 && data[i] > 2)) return 0;
        i += n;
    }
    return aswf8_field_links(seen, positive) && (!(seen & (1u << 12)) || duration);
}
#endif
