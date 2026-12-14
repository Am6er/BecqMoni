#ifndef ASWF7_BENCH_DATA_H
#define ASWF7_BENCH_DATA_H

#include <stdint.h>
#include <string.h>
#ifdef _WIN32
#include <windows.h>
#include <bcrypt.h>
#else
#include <sys/random.h>
#include <errno.h>
#endif

/* Keep J fixed for comparisons of byte counts. */
#define BENCH_JSON_SIZE 287u
static int bench_json(uint8_t json[BENCH_JSON_SIZE]) {
    static const char prefix[] = "{\"kind\":\"segment\",\"source\":\"native\",\"record_id\":\"";
    static const char digits[] = "0123456789abcdef";
    uint8_t id[16];
#ifdef _WIN32
    if (BCryptGenRandom(NULL, id, sizeof id, BCRYPT_USE_SYSTEM_PREFERRED_RNG) != 0) return -1;
#else
    size_t got = 0;
    while (got < sizeof id) {
        ssize_t n = getrandom(id + got, sizeof id - got, 0);
        if (n < 0 && errno == EINTR) continue;
        if (n <= 0) return -1;
        got += (size_t)n;
    }
#endif
    memset(json, ' ', BENCH_JSON_SIZE);
    memcpy(json, prefix, sizeof prefix - 1);
    size_t off = sizeof prefix - 1;
    for (size_t i = 0; i < sizeof id; ++i) {
        json[off++] = digits[id[i] >> 4];
        json[off++] = digits[id[i] & 15];
    }
    json[off] = '"';
    json[BENCH_JSON_SIZE - 1] = '}';
    return 0;
}

/* Synthetic G64 for 8192 channels: 128 descriptors followed by their
 * respective dense or sparse data. P is a size scenario, not a measurement. */
static int bench_payload(uint8_t *out, uint32_t size) {
    if (size < 128 || size > 32768) return -1;
    uint32_t extra = size - 128;
    for (unsigned group = 0; group < 128; ++group) {
        if (extra >= 64) {
            unsigned n = extra >= 256 ? 256 : extra >= 128 ? 128 : 64;
            *out++ = (uint8_t)(n / 8);
            memset(out, 0x55, n);
            out += n;
            extra -= n;
        } else if (extra) {
            *out++ = (uint8_t)(128 + extra);
            for (unsigned i = 0; i < extra; ++i) *out++ = (uint8_t)i;
            extra = 0;
        } else {
            *out++ = 0;
        }
    }
    return extra ? -1 : 0;
}
#endif
