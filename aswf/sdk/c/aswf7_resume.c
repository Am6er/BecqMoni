/* SPDX-License-Identifier: GPL-2.0-only OR MIT */
#include "aswf7_resume.h"
#include <limits.h>
#include <string.h>

/* The canonical STA7 body is also the writer's only identity / unit table.
 * Insert UTF-8 byte strings in unsigned lexicographic order, without relying
 * on NUL terminators, locale, alignment or host byte order. */
static int record_sensor(aswf7_resume_state *s, const uint8_t *name, size_t n,
                         const uint8_t *unit, size_t u, aswf7_meta *meta)
{
    if (!n || !u || n > 65536 || u > 65536) return ASWF7_E_FORMAT;
    uint8_t *p = s->image + 60 + 12*s->intervals;
    uint8_t *end = s->image + 60 + s->body_size;
    while (p < end) {
        size_t a = aswf7_get_u32(p), b = aswf7_get_u32(p + 4);
        int order = memcmp(name, p + 8, n < a ? n : a);
        if (!order && n == a)
            return b == u && !memcmp(unit, p + 8 + a, u) ? ASWF7_OK : ASWF7_E_FORMAT;
        if (order < 0 || (!order && n < a)) break;
        p += 8 + a + b;
    }
    size_t add = 8 + n + u;
    if (s->sensors >= 65536 || add > ASWF7_STATE_CAP - 64 - s->body_size)
        return ASWF7_E_UNSUPPORTED;
    if (meta->pending) {
        /* Keys in one telemetry object have already been checked for
         * duplicates. Charge new entries without altering committed units. */
        if (meta->extra_sensors >= 65536-s->sensors ||
            add > ASWF7_STATE_CAP-64-s->body_size-meta->extra_bytes)
            return ASWF7_E_UNSUPPORTED;
        meta->extra_bytes += (uint32_t)add;
        ++meta->extra_sensors;
        return ASWF7_OK;
    }
    memmove(p + add, p, (size_t)(end - p));
    aswf7_put_u32(p, (uint32_t)n);
    aswf7_put_u32(p + 4, (uint32_t)u);
    memcpy(p + 8, name, n);
    memcpy(p + 8 + n, unit, u);
    ++s->sensors;
    s->body_size += (uint32_t)add;
    return ASWF7_OK;
}

/* pos/hash include tentative bytes. w->end/fingerprint advance only at
 * the end of a whole row (including any block header) or publication. */
typedef struct {
    FILE *file;
    uint64_t size, pos, hash, base;
    uint32_t base_len;
    aswf7_scan_buffer *scratch;
} scan_cursor;

enum { TORN = 1 };
#define TRY_SCAN(expr) do { int scan_rc = (expr); if (scan_rc != ASWF7_OK) return scan_rc; } while (0)

static int take(scan_cursor *s, uint8_t *out, size_t len)
{
    if (len > s->size - s->pos) return ASWF7_E_FORMAT;
    if (len && fread(out, 1, len, s->file) != len) return ASWF7_E_IO;
    s->hash = aswf7_fingerprint(s->hash, out, len);
    s->pos += len;
    return ASWF7_OK;
}

/* The sequential pass owns pos/hash. Parsers can revisit a byte range of
 * the verified record through the same bounded cache. These reads must not
 * advance the fingerprint or leave stdio at a different record. */
typedef struct {
    scan_cursor *scan;
    uint64_t start;
    size_t size, offset, cached;
    int moved, error;
} record_window;

typedef struct {
    record_window *window;
    size_t offset;
} byte_view;

static byte_view subview(byte_view v, size_t offset)
{
    v.offset += offset;
    return v;
}

/* Return a span of at most one page. No pointer survives the next lookup.
 * A sticky I/O error invalidates the entire open, including a tentative
 * TORN result. The zero fallback is only for scalar parser lookups. */
static const uint8_t *span(byte_view v, size_t at, size_t n)
{
    record_window *r = v.window;
    uint8_t *buf = r->scan->scratch->bytes;
    size_t pos = v.offset + at;
    if (r->error) return NULL;
    if (pos > r->size || n > r->size-pos || n > ASWF7_RESUME_CAP) {
        r->error = ASWF7_E_FORMAT;
        return NULL;
    }
    if (pos < r->offset || pos+n > r->offset+r->cached) {
        r->offset = pos;
        r->cached = r->size-pos;
        if (r->cached > ASWF7_RESUME_CAP) r->cached = ASWF7_RESUME_CAP;
        r->moved = 1;
        r->error = aswf7_read_at(r->scan->file, r->start+pos, buf, r->cached);
        if (r->error) return NULL;
    }
    return buf + (pos-r->offset);
}

static uint8_t byte_at(byte_view v, size_t pos)
{
    const uint8_t *p = span(v, pos, 1);
    return p ? *p : 0;
}

static int equals(byte_view v, size_t pos, const void *value, size_t length)
{
    const uint8_t *p = span(v, pos, length);
    return p && !memcmp(p, value, length);
}

static uint32_t word_at(byte_view v, size_t pos)
{
    const uint8_t *p = span(v, pos, 4);
    return p ? aswf7_get_u32(p) : 0;
}

static int finish_window(record_window *r, int rc)
{
    if (r->error) return r->error;
    if (r->moved && fseek(r->scan->file, (long)r->scan->pos, SEEK_SET))
        return ASWF7_E_IO;
    return rc;
}

/* The optional prefix has already been consumed into bytes[0..prefix).
 * CRC covers the record except its checksum, FNV covers every byte once. */
static int read_record(scan_cursor *s, record_window *r, size_t prefix,
                       size_t size, size_t covered, uint32_t *crc)
{
    uint8_t *buf = s->scratch->bytes;
    r->scan = s;
    r->start = s->pos-prefix;
    r->size = size;
    for (size_t i = 0; i < size; ) {
        size_t k = size-i < ASWF7_RESUME_CAP ? size-i : ASWF7_RESUME_CAP;
        TRY_SCAN(take(s, buf+prefix, k-prefix));
        prefix = 0;
        if (i < covered)
            *crc = ASWF7_CRC32(*crc, buf, k < covered-i ? k : covered-i);
        r->offset = i;
        r->cached = k;
        i += k;
    }
    return ASWF7_OK;
}

#include "aswf7_metadata.inc"

static int look(scan_cursor *s, int *first)
{
    int c = fgetc(s->file);
    if (c == EOF || ungetc(c, s->file) == EOF) return ASWF7_E_IO;
    *first = c;
    return ASWF7_OK;
}

/* Return TORN only on an exact prefix of the expected structure. */
static int match(scan_cursor *s, const uint8_t *expected, size_t n)
{
    uint8_t part[256];
    while (n) {
        if (s->pos == s->size) return TORN;
        size_t k = n < sizeof part ? n : sizeof part;
        if (s->size - s->pos < k) k = (size_t)(s->size - s->pos);
        TRY_SCAN(take(s, part, k));
        if (memcmp(expected, part, k)) return ASWF7_E_FORMAT;
        expected += k;
        n -= k;
    }
    return ASWF7_OK;
}

static int scan_header(scan_cursor *s, aswf7_writer *w)
{
    uint8_t raw[32], slots[96] = {0};
    uint8_t *buf = s->scratch->bytes;
    TRY_SCAN(take(s, raw, sizeof raw));
    if (memcmp(raw, "ASW7", 4) || raw[4] != ASWF7_FORMAT_MAJOR || raw[5] ||
        (!raw[7] && raw[6] < 4) || aswf7_get_u32(raw + 16) != ASWF7_MASK_APPEND)
        return ASWF7_E_UNSUPPORTED;
    uint32_t json_len = aswf7_get_u32(raw + 8);
    if (json_len < 2 || json_len > 1048576u || raw[14] > 2 || raw[15] ||
        aswf7_get_u32(raw + 20)) return ASWF7_E_FORMAT;
    w->channels = raw[12] + ((uint32_t)raw[13] << 8);
    if (!w->channels) w->channels = 65536;
    w->mask = ASWF7_MASK_APPEND;
    w->hdr_crc = aswf7_get_u32(raw + 28);
    record_window r = {0};
    byte_view json = {&r, 0};
    uint32_t h = ASWF7_CRC32(0, raw, 28);
    TRY_SCAN(read_record(s, &r, 0, json_len, json_len, &h));
    if (h != w->hdr_crc) return ASWF7_E_CRC;
    int rc = parse_metadata(&s->scratch->metadata, json, json_len, w->channels);
    TRY_SCAN(finish_window(&r, rc));
    w->history->segment = s->scratch->metadata.segment;

    uint32_t crc = 0;
    for (uint32_t remaining = w->channels * raw[14] * 4u; remaining; ) {
        /* Process even a large f64 baseline in bounded whole-value chunks. */
        size_t n = remaining < (ASWF7_RESUME_CAP & ~7u) ? remaining : (ASWF7_RESUME_CAP & ~7u);
        TRY_SCAN(take(s, buf, n));
        crc = ASWF7_CRC32(crc, buf, n);
        if (raw[14] == 2) {
            for (size_t i = 0; i < n; i += 8) {
                uint64_t bits = aswf7_get_u64(buf + i);
                if ((bits << 1 >> 53) == 2047 || (bits >> 63 && (bits << 1)))
                    return ASWF7_E_FORMAT;
            }
        }
        remaining -= (uint32_t)n;
    }
    if (crc != aswf7_get_u32(raw + 24)) return ASWF7_E_CRC;
    if (s->size - s->pos < sizeof slots) return ASWF7_E_FORMAT;
    w->end = w->data_start = s->pos + sizeof slots;
    aswf7_slot(w, 0, 0, slots);
    TRY_SCAN(match(s, slots, sizeof slots));
    w->fingerprint = s->hash;
    return ASWF7_OK;
}

static int scan_publication(scan_cursor *s, aswf7_writer *w, int closed)
{
    uint8_t slot[48];
    if (closed) {
        size_t n = aswf7_snapshot(w, w->generation + 1, w->end);
        TRY_SCAN(match(s, w->history->image, n));
    }
    aswf7_slot(w, w->generation + 1, closed, slot);
    TRY_SCAN(match(s, slot, sizeof slot));
    ++w->generation;
    ++w->checkpoints;
    w->durable_count = w->count;
    w->needs_checkpoint = 0;
    w->reopened_closed = closed;
    w->end = s->pos;
    w->fingerprint = s->hash;
    return ASWF7_OK;
}

/* Derive the only admissible delta from the actual row history and the
 * last full inline state. Closing pairs are never delta bases. */
static int scan_image(scan_cursor *s, aswf7_writer *w)
{
    if (s->pos == s->size) return TORN;
    int first;
    TRY_SCAN(look(s, &first));
    uint8_t *full = w->history->image;
    size_t length = aswf7_snapshot(w, w->count / ASWF7_BLOCK_ROWS, w->end);
    if (first == 'S') {
        TRY_SCAN(match(s, full, length));
        s->base = w->end;
        s->base_len = (uint32_t)length - 64;
        return ASWF7_OK;
    }
    if (first != 'D' || !s->base) return ASWF7_E_FORMAT;
    size_t n = length - 64, m = s->base_len, common = n < m ? n : m;
    size_t left = 0, right = 0;
    const uint8_t *body = full + 60;
    uint8_t *buf = s->scratch->bytes;
    uint64_t base = s->base + 32 + 60;
    /* Compare both ends of the previous body without retaining a second
     * complete state. The suffix must never overlap the common prefix. */
    while (left < common) {
        size_t k = common-left, i = 0;
        if (k > ASWF7_RESUME_CAP) k = ASWF7_RESUME_CAP;
        TRY_SCAN(aswf7_read_at(s->file, base+left, buf, k));
        while (i < k && body[left+i] == buf[i]) ++i;
        left += i;
        if (i != k) break;
    }
    while (right < common-left) {
        size_t k = common-left-right, i = 0;
        if (k > ASWF7_RESUME_CAP) k = ASWF7_RESUME_CAP;
        TRY_SCAN(aswf7_read_at(s->file, base+m-right-k, buf, k));
        while (i < k && body[n-1-right-i] == buf[k-1-i]) ++i;
        right += i;
        if (i != k) break;
    }
    if (fseek(s->file, (long)s->pos, SEEK_SET)) return ASWF7_E_IO;
    if (left + right <= 20) return ASWF7_E_FORMAT;
    size_t middle = n-left-right;
    memcpy(buf, "DIF7", 4);
    aswf7_put_u32(buf+4, (uint32_t)(84+middle));
    memcpy(buf+8, full+8, 52);
    aswf7_put_u64(buf+60, s->base);
    aswf7_put_u32(buf+68, (uint32_t)left);
    aswf7_put_u32(buf+72, (uint32_t)right);
    uint32_t crc = ASWF7_CRC32(0, buf, 76);
    TRY_SCAN(match(s, buf, 76));
    crc = ASWF7_CRC32(crc, body+left, middle);
    TRY_SCAN(match(s, body+left, middle));
    memcpy(buf, full+length-4, 4);
    aswf7_put_u32(buf+4, ASWF7_CRC32(crc, buf, 4));
    return match(s, buf, 8);
}

static int scan_block(scan_cursor *s, aswf7_writer *w)
{
    uint8_t expected[32];
    uint64_t number = w->count / ASWF7_BLOCK_ROWS;
    TRY_SCAN(aswf7_make_block(s->file, w->data_start, number, w->last_block, w->end, expected));
    if (number && fseek(s->file, (long)s->pos, SEEK_SET)) return ASWF7_E_IO;
    TRY_SCAN(match(s, expected, sizeof expected));
    return number ? scan_image(s, w) : ASWF7_OK;
}

static int record_crc(byte_view v, size_t pos, size_t len, uint32_t crc)
{
    while (len) {
        size_t k = len < ASWF7_RESUME_CAP ? len : ASWF7_RESUME_CAP;
        const uint8_t *p = span(v, pos, k);
        if (!p) return v.window->error;
        crc = ASWF7_CRC32(crc, p, k);
        len -= k;
        pos += k;
    }
    return crc == word_at(v, pos) ? ASWF7_E_FORMAT : ASWF7_OK;
}

/* A corrupt length may hide a complete row. Refuse ambiguous boundaries
 * and nested rows. Bound the total CRC work on hostile repetitive data. */
static int check_tail(byte_view v, size_t n)
{
    size_t budget = 8u * 1024u * 1024u;
    for (size_t i = 1; i + 48 <= n; ++i) {
        if (!equals(v, i, "ROW7", 4)) continue;
        size_t size = word_at(v, i+4);
        if (size < 48 || size > n-i) continue;
        if (size > budget) return ASWF7_E_UNSUPPORTED;
        budget -= size;
        TRY_SCAN(record_crc(v, i, size-4, 0));
    }
    for (size_t end = 48; end <= n; ++end) {
        size_t k = n-end < 4 ? n-end : 4;
        if (k && !equals(v, end, "ROW7", k) && !equals(v, end, "BLK7", k) &&
            !equals(v, end, "STA7", k) && !equals(v, end, "CKP7", k)) continue;
        if (end > budget) return ASWF7_E_UNSUPPORTED;
        budget -= end;
        uint8_t prefix[8] = {'R','O','W',ASWF7_FORMAT_DIGIT};
        aswf7_put_u32(prefix+4, (uint32_t)end);
        TRY_SCAN(record_crc(v, 8, end-12, ASWF7_CRC32(0, prefix, sizeof prefix)));
    }
    return ASWF7_OK;
}

static int check_payload(byte_view v, uint32_t len, unsigned code, uint32_t channels)
{
    if (len > 4u*channels) return ASWF7_E_FORMAT;
    if (code != 64) {
        if (code != 0 && code != 1 && code != 2 && code != 4) return ASWF7_E_FORMAT;
        return len == code*channels ? ASWF7_OK : ASWF7_E_FORMAT;
    }
    /* A sparse group has at most 64 escapes of five bytes each. */
    size_t pos = 0;
    while (channels) {
        unsigned m = channels < 64 ? channels : 64;
        size_t k = len-pos;
        if (k > 321) k = 321;
        if (!k) return ASWF7_E_FORMAT;
        const uint8_t *p = span(v, pos, k);
        if (!p) return v.window->error;
        unsigned used = aswf7_g64_group(p, (unsigned)k, m);
        if (!used) return ASWF7_E_FORMAT;
        pos += used;
        channels -= m;
    }
    return pos == len ? ASWF7_OK : ASWF7_E_FORMAT;
}

static int check_row(byte_view v, const uint8_t *p, uint32_t length, size_t n,
                     uint32_t crc, aswf7_writer *w)
{
    uint8_t expected[8];
    aswf7_put_u64(expected, w->count);
    if (n > 8 && memcmp(p+8, expected, n < 16 ? n-8 : 8)) return ASWF7_E_FORMAT;
    if (w->count && w->history->segment && n > 32) {
        aswf7_put_u32(expected, w->session);
        aswf7_put_u32(expected+4, w->last_seq+1u);
        if (memcmp(p+32, expected, n < 40 ? n-32 : 8)) return ASWF7_E_FORMAT;
    }
    if (n >= 40)
        TRY_SCAN(aswf7_track(w->history, aswf7_get_u32(p+32), aswf7_get_u32(p+36), 0));
    if (n < length) TRY_SCAN(check_tail(v, n));
    if (n <= 40) {
        const unsigned codes[] = {0, 1, 2, 4};
        for (size_t i = 0; i < sizeof codes / sizeof codes[0]; i++) {
            uint32_t base = 48 + codes[i] * w->channels;
            if (length == base || (ASWF7_FORMAT_MAJOR == 8 &&
                length >= base + 4 && length <= base + 65535u)) return TORN;
        }
        return ASWF7_E_FORMAT;
    }
    if (n < length - 4) {
        unsigned code = p[40];
        uint32_t base = 48 + code*w->channels;
        if ((code != 0 && code != 1 && code != 2 && code != 4) ||
            length < base || n > base - 4 || (n > 41 && p[41])) return ASWF7_E_FORMAT;
        uint32_t x = length - base;
        if (x && (ASWF7_FORMAT_MAJOR != 8 || x < 4 || x > 65535u)) return ASWF7_E_FORMAT;
        if ((n > 42 && p[42] != (uint8_t)x) || (n > 43 && p[43] != (uint8_t)(x >> 8)))
            return ASWF7_E_FORMAT;
        return TORN;
    }
    aswf7_put_u32(expected, crc);
    if (!equals(v, length-4, expected, n-(length-4))) return ASWF7_E_CRC;
    uint32_t tlv = p[42] + ((uint32_t)p[43] << 8), channels;
    if (tlv > length-48) return ASWF7_E_FORMAT;
    aswf7_meta *meta = &v.window->scan->scratch->metadata;
    meta->pending = n < length;
    TRY_SCAN(parse_fields(meta, subview(v, length-4-tlv), tlv, aswf7_get_u64(p+24), p[41],
                          w->count, &channels, w->history));
    TRY_SCAN(check_payload(subview(v, 44), length-48-tlv, p[40], channels));
    return n < length ? TORN : ASWF7_OK;
}

static int scan_row(scan_cursor *s, aswf7_writer *w, int block)
{
    uint8_t *buf = s->scratch->bytes;
    uint8_t p[44] = {0};
    uint64_t avail = s->size - s->pos;
    size_t head = avail < sizeof p ? (size_t)avail : sizeof p;
    TRY_SCAN(take(s, p, head));
    if (memcmp(p, "ROW7", head < 4 ? head : 4)) return ASWF7_E_FORMAT;
    if (head < 7) return TORN;
    uint32_t length = aswf7_get_u32(p+4);
    if (length < 48 || length > 327727) return ASWF7_E_FORMAT;
    size_t n = avail < length ? (size_t)avail : length;
    memcpy(buf, p, head);
    uint32_t crc = 0;
    record_window r = {0};
    byte_view row = {&r, 0};
    TRY_SCAN(read_record(s, &r, head, n, length-4, &crc));
    int rc = check_row(row, p, length, n, crc, w);
    TRY_SCAN(finish_window(&r, rc));
    w->session = aswf7_get_u32(p+32);
    w->last_seq = aswf7_get_u32(p+36);
    TRY_SCAN(aswf7_track(w->history, w->session, w->last_seq, 1));
    if (!w->count) w->first_seq = w->last_seq;
    if (block) w->last_block = w->end;
    ++w->count;
    w->needs_checkpoint = w->count % ASWF7_BLOCK_ROWS == 0;
    w->reopened_closed = 0;
    w->end = s->pos;
    w->fingerprint = s->hash;
    return ASWF7_OK;
}

static int scan_rows(scan_cursor *s, aswf7_writer *w)
{
    while (s->pos < s->size) {
        if (w->needs_checkpoint) {
            TRY_SCAN(scan_publication(s, w, 0));
            continue;
        }
        if (w->reopened_closed && !w->count) return ASWF7_E_FORMAT;
        int first;
        TRY_SCAN(look(s, &first));
        if (first == 'S' && !w->reopened_closed) {
            TRY_SCAN(scan_publication(s, w, 1));
            continue;
        }
        int block = w->count % ASWF7_BLOCK_ROWS == 0;
        if (block) TRY_SCAN(scan_block(s, w));
        TRY_SCAN(scan_row(s, w, block));
    }
    return ASWF7_OK;
}

static int open_existing(aswf7_writer *out, FILE *file, aswf7_resume_state *history,
                         aswf7_scan_buffer *scratch, aswf7_sync_fn sync,
                         aswf7_truncate_fn truncate_tail, void *context, int recover)
{
    if (!out || out->f || !file || !history || !scratch || !sync) return ASWF7_E_ARG;
    if (fseek(file, 0, SEEK_END)) return ASWF7_E_IO;
    long size = ftell(file);
    if (size < 0 || fseek(file, 0, SEEK_SET)) return ASWF7_E_IO;
    scan_cursor s = {file, (uint64_t)size, 0, ASWF7_FNV_INIT, 0, 0, scratch};
    aswf7_writer w = {0};
    memset(history, 0, sizeof *history);
    memset(&scratch->metadata, 0, sizeof scratch->metadata);
    w.history = history;
    TRY_SCAN(scan_header(&s, &w));
    int rc = scan_rows(&s, &w);
    if (rc != ASWF7_OK && rc != TORN) return rc;
    if (w.reopened_closed && !w.count) return ASWF7_E_FORMAT;
    if (!recover && (rc == TORN || !w.reopened_closed)) return ASWF7_E_FORMAT;
    w.tail_bytes = s.size - w.end;
    if (w.tail_bytes && !truncate_tail) return ASWF7_E_UNSUPPORTED;
    if (fseek(file, 0, SEEK_END) || ftell(file) != size ||
        fseek(file, (long)w.end, SEEK_SET)) return ASWF7_E_IO;
    if (w.reopened_closed) w.closed_size = w.end;
    w.f = file;
    w.input_only = 1;
    w.sync = sync;
    w.sync_context = context;
    w.truncate_tail = truncate_tail;
    *out = w;
    return ASWF7_OK;
}

int aswf7_resume(aswf7_writer *w, FILE *file, aswf7_resume_state *history,
                 aswf7_scan_buffer *scratch, aswf7_sync_fn sync, void *context)
{
    return open_existing(w, file, history, scratch, sync, NULL, context, 0);
}

int aswf7_recover(aswf7_writer *w, FILE *file, aswf7_resume_state *history,
                  aswf7_scan_buffer *scratch, aswf7_sync_fn sync,
                  aswf7_truncate_fn truncate_tail, void *context)
{
    return open_existing(w, file, history, scratch, sync, truncate_tail, context, 1);
}
