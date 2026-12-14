#ifndef ASWF7_WRITER_H
#define ASWF7_WRITER_H

#include <stdio.h>
#include <stdint.h>
#include <stddef.h>

#ifdef __cplusplus
extern "C" {
#endif

/* ---- Return codes ---- */
#define ASWF7_OK            0
#define ASWF7_E_ARG        (-1)
#define ASWF7_E_IO         (-2)
#define ASWF7_E_SYNC       (-3)
#define ASWF7_E_FORMAT     (-4)
#define ASWF7_E_CRC        (-5)
#define ASWF7_E_UNSUPPORTED (-6)
#define ASWF7_E_BROKEN     (-7)

/* ---- Constants ---- */
#define ASWF7_BLOCK_ROWS  256
#define ASWF7_WORK_SIZE   33024

/* ---- CRC ---- */
uint32_t aswf7_crc32_sw(uint32_t crc, const void *ptr, size_t len);
#define ASWF7_CRC32(crc, ptr, len) aswf7_crc32_sw((crc), (ptr), (len))

/* ---- Structures ---- */
typedef struct {
    FILE     *f;
    uint32_t  hdr_crc;
    uint32_t  channels;
    uint64_t  data_start;
    uint64_t  count;
    uint64_t  end;
    uint64_t  last_block;
    uint64_t  generation;
    uint64_t  durable_count;
    uint32_t  session;
    uint32_t  first_seq;
    uint32_t  last_seq;
    uint64_t  closed_size;    /* nonzero after successful mask-31 close */
    uint64_t  fingerprint;    /* same-process accidental change check */
    int       reopened_closed;
    int       broken;
    uint32_t  checkpoints;
} aswf7_writer;

typedef struct {
    int64_t        t;
    uint64_t       d_us;
    uint32_t       session;
    uint32_t       seq;
    uint8_t        code;
    const uint8_t *payload;
    uint32_t       payload_len;
} aswf7_row;

/* Single-writer bench only. Caller supplies validated segment metadata
 * (including a fresh record_id for mask 31), as produced by bench_json.
 * No file locking, arbitrary-file recovery or concurrent writers. */
int  aswf7_create(aswf7_writer *w, const char *path, const uint8_t *json, uint32_t json_len, uint32_t channels);
int  aswf7_append(aswf7_writer *w, const aswf7_row *row, uint8_t *work, size_t work_cap);
int  aswf7_close(aswf7_writer *w);
void aswf7_abort(aswf7_writer *w);
/* Mask 31 only: reuse the SAME writer just closed successfully.
 * Not an importer. Rejects changed bytes and unsupported empty segments. */
int  aswf7_continue_closed(aswf7_writer *w, const char *path);

/* ---- Internal (implemented in aswf7_writer_head.c and aswf7_writer_ckpa.c) ---- */
void     aswf7_put_u16(uint8_t *p, uint16_t v);
void     aswf7_put_u32(uint8_t *p, uint32_t v);
void     aswf7_put_u64(uint8_t *p, uint64_t v);
uint32_t aswf7_get_u32(const uint8_t *p);
uint64_t aswf7_get_u64(const uint8_t *p);
int      aswf7_read_at(FILE *f, uint64_t at, void *buf, size_t len);
int      aswf7_read_block(FILE *f, uint64_t data_start, uint64_t addr, uint64_t number, uint64_t upper, uint64_t *prev, uint64_t *skip);
int      aswf7_find_block(FILE *f, uint64_t data_start, uint64_t addr, uint64_t number, uint64_t target, uint64_t upper, uint64_t *out_addr);
int      aswf7_make_block(FILE *f, uint64_t data_start, uint64_t number, uint64_t prev, uint64_t upper, uint8_t *out);
size_t   aswf7_make_state(uint8_t *out, uint32_t hdr_crc, uint64_t generation, uint64_t count, uint64_t end, uint64_t last_block, uint32_t session, uint32_t first_seq, uint32_t last_seq);
/* Validate single-grid rows supported by these two writers. */
static inline int aswf7_valid_row(const aswf7_row *r, uint32_t channels) {
    if (!r || r->payload_len > 4u * channels || (r->payload_len && !r->payload)) return 0;
    const uint8_t *p = r->payload;
    uint32_t len = r->payload_len;
    if (r->code == 0 || r->code == 1 || r->code == 2 || r->code == 4)
        return len == r->code * channels;
    if (r->code != 64) return 0;
    uint32_t pos = 0;
    while (channels) {
        unsigned m = channels < 64 ? channels : 64;
        channels -= m;
        if (pos >= len) return 0;
        unsigned d = p[pos++];
        if (!d) continue;
        if (d <= 32 && !(d & (d - 1))) {
            unsigned bits = m * d;
            unsigned bytes = (bits + 7) / 8;
            if (bytes > len - pos) return 0;
            pos += bytes;
            if ((bits & 7) && (p[pos - 1] >> (bits & 7))) return 0;
        } else {
            if (d <= 128 || d > 128 + m) return 0;
            int last = -1;
            for (unsigned j = 128; j < d; ++j) {
                if (pos >= len) return 0;
                unsigned v = p[pos++];
                int ix = v & 63;
                if (ix <= last || ix >= (int)m) return 0;
                last = ix;
                if (v >= 192) {
                    if (len - pos < 4 || aswf7_get_u32(p + pos) < 4) return 0;
                    pos += 4;
                }
            }
        }
    }
    return pos == len;
}

#ifdef __cplusplus
}
#endif

#endif /* ASWF7_WRITER_H */
