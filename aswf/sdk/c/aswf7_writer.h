/* SPDX-License-Identifier: GPL-2.0-only OR MIT */
#ifndef ASWF7_WRITER_H
#define ASWF7_WRITER_H
#define ASWF7_FORMAT_MAJOR 7
#define ASWF7_FORMAT_DIGIT ('0' + ASWF7_FORMAT_MAJOR)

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
#define ASWF7_MASK_HEAD 15u
#define ASWF7_MASK_APPEND 31u /* Checkpoints follow rows, old readers reject this mask. */

/* Return zero only after durable synchronization succeeds. */
typedef int (*aswf7_sync_fn)(FILE *stream, void *context);

/* Called only for a proven partial tail during explicit recovery.
 * Truncate this same binary stream to length, return zero on success. */
typedef int (*aswf7_truncate_fn)(FILE *stream, uint64_t length, void *context);

/* The caller retains this state for the lifetime of a cold-opened writer.
 * The ordinary create API does not allocate or require this buffer. */
#ifndef ASWF7_STATE_CAP
#define ASWF7_STATE_CAP 4096u
#endif
#if ASWF7_STATE_CAP < 88 || ASWF7_STATE_CAP > 4194304
#error Invalid ASWF7_STATE_CAP
#endif
typedef struct {
    uint8_t image[ASWF7_STATE_CAP];
    uint32_t intervals, sensors, body_size;
    int segment;
} aswf7_resume_state;

/* ---- CRC ---- */
uint32_t aswf7_crc32_sw(uint32_t crc, const void *ptr, size_t len);
#define ASWF7_CRC32(crc, ptr, len) aswf7_crc32_sw((crc), (ptr), (len))

/* ---- Structures ---- */
typedef struct {
    FILE     *f;
    aswf7_sync_fn sync;
    void *sync_context;
    uint32_t mask;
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
    /* Mask 15: last full two-interval block snapshot, never the closing STA7. */
    uint64_t  base_block;
    uint8_t   base_intervals[24];
    /* Populated only by aswf7_resume / aswf7_recover. */
    aswf7_resume_state *history;
    aswf7_truncate_fn truncate_tail;
    uint64_t tail_bytes;
    int needs_checkpoint;
    int input_only;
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

/* Caller supplies validated segment/native JSON, a single grid0 matching
 * channels, no sensors/extensions, and a fresh record_id for mask31.
 * Payload is already encoded (0/1/2/4/G64); no encoder is provided.
 * Stream must be empty, seekable, readable/writable binary, exclusively owned.
 * Use w+b or r+b, never append mode (a+b). No locking. Caller must open/create it safely; C99 has no exclusive fopen.
 * Ownership transfers only on success. On any error caller closes stream;
 * an I/O/sync failure may leave a partial file which must be discarded.
 * sync is mandatory; fflush alone is not a durability guarantee.
 * Initialize writer to zero; never create over a live writer.
 * File offsets are limited to LONG_MAX by the C99 stdio interface. */
int aswf7_create(aswf7_writer *w, FILE *stream, const uint8_t *json,
                 uint32_t json_len, uint32_t channels, uint32_t mask,
                 aswf7_sync_fn sync, void *sync_context);
/* Convenient validated native-segment metadata. For mask31 supply 16 fresh
 * random bytes per recording; the caller provides their entropy source.
 * mask15 permits NULL record_id. No initial spectrum, sensors or extensions. */
int aswf7_create_native(aswf7_writer *w, FILE *stream, uint32_t channels,
                        uint32_t mask, const uint8_t record_id[16],
                        aswf7_sync_fn sync, void *sync_context);
/* work is caller-owned and separate from payload. ASWF7_WORK_SIZE fits the original
 * 8192-channel native writer. After cold open scratch.bytes or 80 bytes suffice.
 * Single-write capacity: payload_len+48, plus32 at each block start, plus76 (88 after
 * sequence wrap) at noninitial block starts. For a cold-opened writer that
 * state occupies 64 + history->body_size bytes instead. Insufficient capacity is rejected
 * before mutation. */
int aswf7_append(aswf7_writer *w, const aswf7_row *row, uint8_t *work, size_t work_cap);
#if ASWF7_FORMAT_MAJOR == 8
/* Pass an ordered little-endian TLV area (IDs 1, 2, 3 and 11..20).
 * The byte span is borrowed only for this call and cannot overlap work.
 * Increase work_cap by fields_len unless using the cold writer split path. */
int aswf7_append_fields(aswf7_writer *w, const aswf7_row *row,
                        const uint8_t *fields, size_t fields_len,
                        uint8_t *work, size_t work_cap);
#endif
/* Optional row-level durability between checkpoints. Does not publish CKP7.
 * On failure the writer is unusable, just as on a failed checkpoint. */
int aswf7_sync(aswf7_writer *w);
int aswf7_close(aswf7_writer *w);
void aswf7_abort(aswf7_writer *w);
/* Mask31 only: SAME successfully closed writer, nonempty recording.
 * Full-file accidental-change fingerprint scan; 512-byte stack buffer.
 * Not an importer/recovery API or authentication. No truncated tail allowed.
 * Stream ownership transfers only on success; caller closes on failure. */
int aswf7_continue_closed(aswf7_writer *w, FILE *stream);

/* Implementation helpers shared with the optional cold-open module. */
#define ASWF7_FNV_INIT UINT64_C(14695981039346656037)
uint64_t aswf7_fingerprint(uint64_t value, const uint8_t *p, size_t len);
int aswf7_track(aswf7_resume_state *state, uint32_t session, uint32_t seq, int commit);
size_t aswf7_snapshot(const aswf7_writer *w, uint64_t generation, uint64_t end);
void aswf7_slot(const aswf7_writer *w, uint64_t generation, int closed, uint8_t *out);

/* Implementation helpers, exposed for the deterministic format checks. */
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
/* Number of encoded bytes consumed by one group, zero on error.
 * Shared by the contiguous writer and the paged file scanner. */
static inline unsigned aswf7_g64_group(const uint8_t *p, unsigned len, unsigned m) {
    unsigned pos = 0;
    if (pos >= len) return 0;
    unsigned d = p[pos++];
    if (!d) return 1;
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
    return pos;
}

/* Validate pre-encoded single-grid payloads. */
static inline int aswf7_valid_row(const aswf7_row *r, uint32_t channels) {
    if (!r || r->payload_len > 4u * channels || (r->payload_len && !r->payload)) return 0;
    const uint8_t *p = r->payload;
    uint32_t len = r->payload_len;
    if (r->code == 0 || r->code == 1 || r->code == 2 || r->code == 4)
        return len == r->code * channels;
    if (r->code != 64 || !len) return 0;
    uint32_t pos = 0;
    while (channels) {
        unsigned m = channels < 64 ? channels : 64;
        channels -= m;
        unsigned used = aswf7_g64_group(p + pos, len - pos, m);
        if (!used) return 0;
        pos += used;
    }
    return pos == len;
}

#ifdef __cplusplus
}
#endif

#endif /* ASWF7_WRITER_H */
