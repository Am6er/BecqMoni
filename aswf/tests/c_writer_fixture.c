/* SPDX-License-Identifier: GPL-2.0-only */
#include "aswf7_writer.h"
#include <stdlib.h>

#define CHECK(expr) do { if (!(expr)) { \
    fprintf(stderr, "fixture assertion at %d: %s\n", __LINE__, #expr); \
    exit(EXIT_FAILURE); \
} } while (0)

static int test_sync(FILE *stream, void *context)
{
    (void)stream;
    return *(int *)context;
}

static void start(aswf7_writer *writer, const char *path, uint32_t mask, int *fail_sync)
{
    const uint8_t fixture_id[16] = {1, 2, 3, 4};
    FILE *file = fopen(path, "w+b"); /* private empty fixture directory */
    CHECK(file != NULL);
    CHECK(aswf7_create_native(writer, file, 8, mask,
                             mask == ASWF7_MASK_APPEND ? fixture_id : NULL,
                             test_sync, fail_sync) == ASWF7_OK);
}

static void append(aswf7_writer *writer, unsigned first, unsigned end)
{
    uint8_t work[256];
    for (unsigned i = first; i < end; ++i) {
        uint8_t raw[] = {0, (uint8_t)(i % 250 + 1), 0, 0, 0, 0, 0, 0};
        const uint8_t g64[] = {129, 129}; /* one value 3 in channel 1 */
        aswf7_row row = {
            .t = (int64_t)(i + 1) * 10000000,
            .d_us = 1000000,
            .session = 7,
            .seq = UINT32_MAX - 4u + i,
            .code = i % 2 ? 64 : 1,
            .payload = i % 2 ? g64 : raw,
            .payload_len = i % 2 ? sizeof g64 : sizeof raw
        };
        if (i == 256) {
            --row.payload_len;
            CHECK(aswf7_append(writer, &row, work, sizeof work) == ASWF7_E_ARG);
            ++row.payload_len;
        }
        if (i == 0) {
            CHECK(aswf7_append(writer, &row, work, 87) == ASWF7_E_ARG);
            CHECK(aswf7_append(writer, &row, work, 88) == ASWF7_OK);
            continue;
        }
        CHECK(aswf7_append(writer, &row, work, sizeof work) == ASWF7_OK);
    }
}

static void check_failures(void)
{
    int fail = 0;
    aswf7_writer writer = {0};
    uint8_t work[256];
    aswf7_row next = {.session = 7, .seq = 251};
    start(&writer, "broken-block.aswf", ASWF7_MASK_APPEND, &fail);
    append(&writer, 0, 256);
    /* Flip the CRC of the preceding BLK7. A failed link lookup must
     * prevent a successful closing publication on the damaged chain. */
    long crc_pos = (long)writer.last_block + 28;
    CHECK(fseek(writer.f, crc_pos, SEEK_SET) == 0);
    int byte = fgetc(writer.f);
    CHECK(byte != EOF && fseek(writer.f, crc_pos, SEEK_SET) == 0);
    CHECK(fputc(byte ^ 1, writer.f) != EOF && fflush(writer.f) == 0);
    CHECK(aswf7_append(&writer, &next, work, sizeof work) == ASWF7_E_CRC);
    CHECK(aswf7_close(&writer) == ASWF7_E_BROKEN);

    FILE *stream = fopen("append-mode.aswf", "a+b");
    CHECK(stream && aswf7_create_native(&writer, stream, 8, ASWF7_MASK_HEAD,
                                       NULL, test_sync, &fail) == ASWF7_OK);
    append(&writer, 0, 1);
    CHECK(aswf7_close(&writer) == ASWF7_E_IO);

    start(&writer, "row-sync.aswf", ASWF7_MASK_APPEND, &fail);
    append(&writer, 0, 1);
    CHECK(aswf7_sync(&writer) == ASWF7_OK && writer.generation == 0);
    fail = 1;
    CHECK(aswf7_sync(&writer) == ASWF7_E_SYNC);
    CHECK(aswf7_append(&writer, &next, work, sizeof work) == ASWF7_E_BROKEN);
    CHECK(aswf7_close(&writer) == ASWF7_E_BROKEN);
}

int main(void)
{
    int fail_sync = 0;
    aswf7_writer head = {0}, tail = {0};
    start(&head, "mask15.aswf", ASWF7_MASK_HEAD, &fail_sync);
    start(&tail, "mask31.aswf", ASWF7_MASK_APPEND, &fail_sync);
    append(&head, 0, 257);
    append(&tail, 0, 256);
    CHECK(aswf7_close(&tail) == ASWF7_OK);
    FILE *different = tmpfile();
    aswf7_writer unused = {0};
    CHECK(different != NULL && fputc('X', different) == 'X' && fflush(different) == 0);
    CHECK(aswf7_create_native(&unused, different, 8, ASWF7_MASK_HEAD,
                             NULL, test_sync, &fail_sync) == ASWF7_E_ARG);
    CHECK(aswf7_continue_closed(&tail, different) == ASWF7_E_FORMAT);
    CHECK(fseek(different, 0, SEEK_SET) == 0 && fgetc(different) == 'X');
    CHECK(fgetc(different) == EOF && !ferror(different) && fclose(different) == 0);
    FILE *reopened = fopen("mask31.aswf", "r+b");
    CHECK(reopened != NULL);
    CHECK(aswf7_continue_closed(&tail, reopened) == ASWF7_OK);
    CHECK(aswf7_sync(&tail) == ASWF7_OK);
    CHECK(aswf7_close(&tail) == ASWF7_OK);
    /* A second fingerprint check verifies that sync + close changed no bytes. */
    reopened = fopen("mask31.aswf", "r+b");
    CHECK(reopened != NULL);
    CHECK(aswf7_continue_closed(&tail, reopened) == ASWF7_OK);
    append(&tail, 256, 520);
    append(&head, 257, 520);
    CHECK(aswf7_close(&tail) == ASWF7_OK);
    CHECK(aswf7_close(&head) == ASWF7_OK);

    start(&head, "compact15.aswf", ASWF7_MASK_HEAD, &fail_sync);
    append(&head, 0, 769);
    CHECK(aswf7_close(&head) == ASWF7_OK);
    check_failures();

    start(&head, "partial15.aswf", ASWF7_MASK_HEAD, &fail_sync);
    append(&head, 0, 257);
    aswf7_abort(&head);
    start(&tail, "partial31.aswf", ASWF7_MASK_APPEND, &fail_sync);
    append(&tail, 0, 257);
    aswf7_abort(&tail);

    start(&head, "sync-failure.aswf", ASWF7_MASK_HEAD, &fail_sync);
    append(&head, 0, 1);
    fail_sync = 1;
    CHECK(aswf7_close(&head) == ASWF7_E_SYNC);
    aswf7_abort(&head);
    return EXIT_SUCCESS;
}
