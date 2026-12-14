/* Ordinary files, not remount images. Run in a fresh private directory. */
#include "aswf7_writer.h"
#include "bench_data.h"
#include <stdlib.h>
#include <string.h>

#define REQUIRE(test) do { if (!(test)) { \
    fprintf(stderr, "FAIL %s:%d %s\n", __FILE__, __LINE__, #test); exit(1); \
} } while (0)

static uint8_t work[ASWF7_WORK_SIZE], payload[526];
static aswf7_row row = {
    .d_us = 5000000, .session = 1, .code = 64,
    .payload = payload, .payload_len = sizeof payload,
};

static void start(aswf7_writer *w, const char *path) {
    uint8_t json[BENCH_JSON_SIZE];
    REQUIRE(bench_json(json) == 0);
    REQUIRE(aswf7_create(w, path, json, sizeof json, 8192) == 0);
}
static void append_to(aswf7_writer *w, unsigned end) {
    while (w->count < end) {
        row.seq = (uint32_t)w->count + 1;
        row.t = (int64_t)w->count * 50000000;
        REQUIRE(aswf7_append(w, &row, work, sizeof work) == 0);
    }
}
static uint8_t *snapshot(const char *path, size_t expected) {
    FILE *in = fopen(path, "rb");
    REQUIRE(in);
    uint8_t *bytes = malloc(expected);
    REQUIRE(bytes && fread(bytes, 1, expected, in) == expected);
    REQUIRE(fgetc(in) == EOF && !ferror(in) && fclose(in) == 0);
    return bytes;
}
static void checkpoint(aswf7_writer *w, const char *path, unsigned n) {
    append_to(w, n);
    REQUIRE(aswf7_close(w) == 0);
    size_t old_size = (size_t)w->closed_size;
    uint8_t *old = snapshot(path, old_size);
    REQUIRE(memcmp(old + old_size - 124, "STA7", 4) == 0);
    REQUIRE(memcmp(old + old_size - 48, "CKP7", 4) == 0);
    REQUIRE(aswf7_continue_closed(w, path) == 0);
    row.seq = n + 1;
    row.payload_len--; /* short G64 */
    REQUIRE(aswf7_append(w, &row, work, sizeof work) == ASWF7_E_ARG);
    row.payload_len++;
    REQUIRE(aswf7_close(w) == 0);
    uint8_t *same = snapshot(path, old_size);
    REQUIRE(!memcmp(old, same, old_size));
    free(same);
    REQUIRE(aswf7_continue_closed(w, path) == 0);
    append_to(w, n + 1);
    uint8_t *more = snapshot(path, (size_t)w->end);
    REQUIRE(!memcmp(old, more, old_size));
    REQUIRE(!memcmp(more + old_size, n % 256 ? "ROW7" : "BLK7", 4));
    free(old);
    free(more);
}
int main(void) {
    aswf7_writer w, other;
    REQUIRE(bench_payload(payload, sizeof payload) == 0);
    start(&w, "closed.aswf");
    append_to(&w, 600);
    REQUIRE(aswf7_close(&w) == 0 && w.closed_size == 345283);
    start(&other, "open.aswf");
    append_to(&other, 600);
    aswf7_abort(&other);
    REQUIRE(aswf7_continue_closed(&w, "open.aswf") == ASWF7_E_FORMAT);
    start(&w, "empty.aswf");
    REQUIRE(aswf7_close(&w) == 0 && w.closed_size == 527);
    REQUIRE(aswf7_continue_closed(&w, "empty.aswf") == ASWF7_E_UNSUPPORTED);
    start(&w, "resumed.aswf");
    checkpoint(&w, "resumed.aswf", 1);
    checkpoint(&w, "resumed.aswf", 255);
    checkpoint(&w, "resumed.aswf", 256);
    checkpoint(&w, "resumed.aswf", 257);
    append_to(&w, 600);
    REQUIRE(aswf7_close(&w) == 0);
    REQUIRE(w.closed_size == 345283 + 4 * 124 && w.generation == 7);
    uint8_t json[BENCH_JSON_SIZE];
    REQUIRE(bench_json(json) == 0);
    REQUIRE(aswf7_create(&other, "resumed.aswf", json, sizeof json, 8192) != 0);
    REQUIRE(aswf7_continue_closed(&w, "resumed.aswf") == 0);
    REQUIRE(aswf7_close(&w) == 0);
    start(&w, "changed.aswf");
    append_to(&w, 1);
    REQUIRE(aswf7_close(&w) == 0);
    FILE *bad = fopen("changed.aswf", "r+b");
    REQUIRE(bad && fputc('!', bad) != EOF && fclose(bad) == 0);
    REQUIRE(aswf7_continue_closed(&w, "changed.aswf") == ASWF7_E_CRC);
    REQUIRE(remove("changed.aswf") == 0);
    start(&w, "wrapped.aswf");
    row.seq = UINT32_MAX;
    REQUIRE(aswf7_append(&w, &row, work, sizeof work) == 0);
    row.seq = 0;
    REQUIRE(aswf7_append(&w, &row, work, sizeof work) == 0);
    REQUIRE(aswf7_close(&w) == 0);
    uint8_t *wrapped = snapshot("wrapped.aswf", (size_t)w.closed_size);
    size_t state = (size_t)w.closed_size - 48 - 88;
    REQUIRE(aswf7_get_u32(wrapped + state + 4) == 88);
    REQUIRE(aswf7_get_u32(wrapped + state + 52) == 2);
    REQUIRE(aswf7_get_u32(wrapped + state + 64) == 0);
    REQUIRE(aswf7_get_u32(wrapped + state + 68) == 0);
    REQUIRE(aswf7_get_u32(wrapped + state + 76) == UINT32_MAX);
    REQUIRE(aswf7_get_u32(wrapped + state + 80) == UINT32_MAX);
    free(wrapped);
    REQUIRE(aswf7_continue_closed(&w, "wrapped.aswf") == 0);
    row.seq = 1;
    REQUIRE(aswf7_append(&w, &row, work, sizeof work) == 0);
    REQUIRE(aswf7_close(&w) == 0);
    uint8_t full_state[88];
    REQUIRE(aswf7_make_state(full_state, 0, 1, UINT64_C(1) << 32,
                            0, 0, 7, 5, 4) == 76);
    REQUIRE(aswf7_get_u32(full_state + 48) == 4);
    REQUIRE(aswf7_get_u32(full_state + 64) == 0);
    REQUIRE(aswf7_get_u32(full_state + 68) == UINT32_MAX);
    /* Artificial counter boundaries, not multi-billion-row integration runs. */
    start(&w, "counter-boundary.aswf");
    uint64_t initial_end = w.end;
    w.count = UINT64_C(1) << 32;
    REQUIRE(aswf7_append(&w, &row, work, sizeof work) == ASWF7_E_UNSUPPORTED);
    REQUIRE(w.end == initial_end);
    w.count = 0;
    w.generation = INT64_MAX;
    REQUIRE(aswf7_close(&w) == ASWF7_E_UNSUPPORTED);
    REQUIRE(w.end == initial_end);
    aswf7_abort(&w);
    puts("PASS wrap, intervals, counter boundaries");
    puts("PASS resume at 1/255/256/257, invalid row, empty, exclusive create, changed image");
    return 0;
}
