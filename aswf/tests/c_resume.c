/* SPDX-License-Identifier: GPL-2.0-only */
/* Each invocation begins with empty RAM. Never create or replace a file. */
#define _POSIX_C_SOURCE 200809L
#include "aswf7_resume.h"
#include <string.h>
#ifdef _WIN32
#include <io.h>
#else
#include <unistd.h>
#endif

static aswf7_scan_buffer scratch;
static aswf7_resume_state history;

#ifdef ASWF7_TEST_IO
#undef fread
#undef fwrite
static int fail_page, fail_payload;

size_t test_read(void *buf, size_t size, size_t count, FILE *file)
{
    static long high;
    long pos = ftell(file);
    if (fail_page && pos < high) return 0;
    size_t read = fread(buf, size, count, file);
    high = ftell(file);
    return read;
}

size_t test_write(const void *buf, size_t size, size_t count, FILE *file)
{
    if (fail_payload && count == 8192) count = 2027;
    return fwrite(buf, size, count, file);
}
#endif

static int sync_file(FILE *file, void *ctx)
{
    if (!strcmp(ctx, "failsync")) return -1;
#ifdef _WIN32
    return _commit(_fileno(file));
#else
    return fsync(fileno(file));
#endif
}

static int trim(FILE *file, uint64_t end, void *ctx)
{
    if (!strcmp(ctx, "failtrim")) return -1;
#ifdef _WIN32
    return _chsize_s(_fileno(file), end);
#else
    return ftruncate(fileno(file), (off_t)end);
#endif
}

int main(int argc, char **argv)
{
    if (argc == 2 && !strcmp(argv[1], "sizes")) {
        printf("%zu %zu\n", sizeof history, sizeof scratch);
        return 0;
    }
    if (argc != 3) return 2;
#ifdef ASWF7_TEST_IO
    fail_page = !strcmp(argv[1], "failpage");
    fail_payload = !strcmp(argv[1], "failpayload");
#endif
    char *mode = argv[1];
    FILE *f = fopen(argv[2], "r+b");
    if (!f) return 3;
    aswf7_writer w = {0};
    int strict = !strcmp(mode, "resume") || !strcmp(mode, "noop");
    int rc = strict ? aswf7_resume(&w, f, &history, &scratch, sync_file, mode)
                    : aswf7_recover(&w, f, &history, &scratch, sync_file,
                                    !strcmp(mode, "notrim") ? NULL : trim, mode);
    if (rc) {
        fclose(f);
        fprintf(stderr, "open: %d\n", rc);
        return 1;
    }
    if (!strcmp(mode, "abort")) {
        aswf7_abort(&w);
        return 0;
    }
    if (!strcmp(mode, "noop") || !strcmp(mode, "seal"))
        return aswf7_close(&w) == ASWF7_OK ? 0 : 4;
    static uint8_t counts[65536] = {1};
    aswf7_row row = {0};
    row.t = (int64_t)(w.count+1) * 10000000;
    row.d_us = 1000000;
    row.session = w.count ? w.session : 1;
    row.seq = w.count ? w.last_seq+1u : 0;
    row.code = 1;
    row.payload_len = w.channels;
    row.payload = counts;
    if (!strcmp(mode, "reject")) row.seq = w.last_seq;
    if (!strcmp(mode, "session")) { row.session = 42; row.seq = 13; }
    rc = aswf7_append(&w, &row, scratch.bytes, sizeof scratch.bytes);
    if (!strcmp(mode, "reject")) {
        aswf7_abort(&w);
        return rc == ASWF7_E_ARG ? 0 : 5;
    }
    if (!rc) rc = aswf7_sync(&w);
    if (!rc) rc = aswf7_close(&w);
    if (rc) {
#ifdef ASWF7_TEST_IO
        if (fail_payload && (!w.broken || aswf7_sync(&w) != ASWF7_E_BROKEN)) return 10;
#endif
        fprintf(stderr, "write: %d\n", rc);
        aswf7_abort(&w);
        return 6;
    }
    /* The original warm-open API must also accept the new fingerprint. */
    f = fopen(argv[2], "r+b");
    if (!f) return 7;
    if (aswf7_continue_closed(&w, f)) { fclose(f); return 8; }
    return aswf7_close(&w) == ASWF7_OK ? 0 : 9;
}
