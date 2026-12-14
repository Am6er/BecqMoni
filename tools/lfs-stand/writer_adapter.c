#ifndef _POSIX_C_SOURCE
#define _POSIX_C_SOURCE 200809L
#endif
#include "aswf7_writer.h"
#if defined(_WIN32) && !defined(fsync)
#include <io.h>
#define fsync _commit
#define fileno _fileno
#else
#include <unistd.h>
#endif
#undef aswf7_create
#undef aswf7_continue_closed
#ifndef ASWF7_BENCH_MASK
#define ASWF7_BENCH_MASK ASWF7_MASK_APPEND
#endif
static int durable(FILE *f, void *context) {
    (void)context;
    return fsync(fileno(f));
}
int bench_create(aswf7_writer *w, const char *path, const uint8_t *json,
                 uint32_t len, uint32_t channels) {
    FILE *f = fopen(path, "w+bx");
    if (!f) return ASWF7_E_IO;
    int rc = aswf7_create(w, f, json, len, channels, ASWF7_BENCH_MASK, durable, NULL);
    if (rc != ASWF7_OK) fclose(f);
    return rc;
}
int bench_continue_closed(aswf7_writer *w, const char *path) {
    FILE *f = fopen(path, "r+b");
    if (!f) return ASWF7_E_IO;
    int rc = aswf7_continue_closed(w, f);
    if (rc != ASWF7_OK) fclose(f);
    return rc;
}
