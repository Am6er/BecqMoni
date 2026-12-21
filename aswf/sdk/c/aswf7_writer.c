/* SPDX-License-Identifier: GPL-2.0-only OR MIT */
#include "aswf7_writer.h"
#if ASWF7_FORMAT_MAJOR == 8
#include "aswf8_fields.h"
#endif
#include <stdio.h>
#include <stdint.h>
#include <string.h>
#include <limits.h>

uint32_t aswf7_crc32_sw(uint32_t crc, const void *ptr, size_t len)
{
    const uint8_t *buf = ptr;
    crc = ~crc;
    for (size_t i = 0; i < len; i++) {
        crc ^= buf[i];
        for (unsigned bit = 0; bit < 8; bit++)
            crc = (crc >> 1) ^ ((crc & 1u) ? 0xEDB88320u : 0u);
    }
    return ~crc;
}

/* ---------- little-endian put / get ---------- */

void aswf7_put_u16(uint8_t *p, uint16_t v)
{
    p[0] = (uint8_t)(v & 0xFFu);
    p[1] = (uint8_t)((v >> 8) & 0xFFu);
}

void aswf7_put_u32(uint8_t *p, uint32_t v)
{
    p[0] = (uint8_t)(v & 0xFFu);
    p[1] = (uint8_t)((v >> 8) & 0xFFu);
    p[2] = (uint8_t)((v >> 16) & 0xFFu);
    p[3] = (uint8_t)((v >> 24) & 0xFFu);
}

void aswf7_put_u64(uint8_t *p, uint64_t v)
{
    p[0] = (uint8_t)(v & 0xFFu);
    p[1] = (uint8_t)((v >> 8) & 0xFFu);
    p[2] = (uint8_t)((v >> 16) & 0xFFu);
    p[3] = (uint8_t)((v >> 24) & 0xFFu);
    p[4] = (uint8_t)((v >> 32) & 0xFFu);
    p[5] = (uint8_t)((v >> 40) & 0xFFu);
    p[6] = (uint8_t)((v >> 48) & 0xFFu);
    p[7] = (uint8_t)((v >> 56) & 0xFFu);
}

uint32_t aswf7_get_u32(const uint8_t *p)
{
    return (uint32_t)p[0]
         | ((uint32_t)p[1] << 8)
         | ((uint32_t)p[2] << 16)
         | ((uint32_t)p[3] << 24);
}

uint64_t aswf7_get_u64(const uint8_t *p)
{
    return (uint64_t)p[0]
         | ((uint64_t)p[1] << 8)
         | ((uint64_t)p[2] << 16)
         | ((uint64_t)p[3] << 24)
         | ((uint64_t)p[4] << 32)
         | ((uint64_t)p[5] << 40)
         | ((uint64_t)p[6] << 48)
         | ((uint64_t)p[7] << 56);
}

/* In-memory FNV-1a over the exact stream written by this process.
 * Deliberately independent of the embedded CRCs. Not authentication. */
uint64_t aswf7_fingerprint(uint64_t value, const uint8_t *p, size_t len)
{
    while (len--) value = (value ^ *p++) * UINT64_C(1099511628211);
    return value;
}

/* ---------- file helpers ---------- */

int aswf7_read_at(FILE *f, uint64_t offset, void *buf, size_t len)
{
    if (offset > LONG_MAX || fseek(f, (long)offset, SEEK_SET) != 0)
        return ASWF7_E_IO;
    if (fread(buf, 1, len, f) != len)
        return ASWF7_E_IO;
    return ASWF7_OK;
}

/* ---------- block read ---------- */

int aswf7_read_block(FILE *f, uint64_t data_start, uint64_t addr,
                     uint64_t number, uint64_t upper,
                     uint64_t *prev, uint64_t *skip)
{
    if (addr < data_start || addr > upper || upper - addr < 32)
        return ASWF7_E_FORMAT;

    uint8_t buf[32];
    int rc = aswf7_read_at(f, addr, buf, 32);
    if (rc != ASWF7_OK) return rc;

    if (buf[0] != 'B' || buf[1] != 'L' || buf[2] != 'K' || buf[3] != ASWF7_FORMAT_DIGIT)
        return ASWF7_E_FORMAT;

    uint64_t num  = aswf7_get_u64(buf + 4);
    uint64_t pv   = aswf7_get_u64(buf + 12);
    uint64_t sk   = aswf7_get_u64(buf + 20);
    uint32_t crc  = aswf7_get_u32(buf + 28);

    if (num != number) return ASWF7_E_FORMAT;

    uint32_t calc = ASWF7_CRC32(0, buf, 28);
    if (calc != crc) return ASWF7_E_CRC;

    if (number == 0) {
        if (addr != data_start || pv != 0 || sk != 0)
            return ASWF7_E_FORMAT;
    } else {
        if (sk < data_start || sk > pv || pv >= addr)
            return ASWF7_E_FORMAT;
    }

    *prev = pv;
    *skip = sk;
    return ASWF7_OK;
}

/* ---------- block find ---------- */

int aswf7_find_block(FILE *f, uint64_t data_start, uint64_t addr,
                     uint64_t number, uint64_t target,
                     uint64_t upper, uint64_t *out)
{
    uint64_t pv, sk;
    while (number > target) {
        int rc = aswf7_read_block(f, data_start, addr, number, upper, &pv, &sk);
        if (rc != ASWF7_OK) return rc;
        uint64_t s = number & (number - 1);
        if (s >= target) {
            addr   = sk;
            number = s;
        } else {
            addr   = pv;
            number = number - 1;
        }
    }
    {
        int rc = aswf7_read_block(f, data_start, addr, target, upper, &pv, &sk);
        if (rc != ASWF7_OK) return rc;
        *out = addr;
        return ASWF7_OK;
    }
}

/* ---------- block make ---------- */

int aswf7_make_block(FILE *f, uint64_t data_start, uint64_t number,
                     uint64_t prev, uint64_t upper, uint8_t *out)
{
    uint64_t sk = 0;
    if (number > 0) {
        int rc = aswf7_find_block(f, data_start, prev, number - 1,
                                  number & (number - 1), upper, &sk);
        if (rc != ASWF7_OK) return rc;
    } else {
        prev = 0;
    }

    out[0] = 'B'; out[1] = 'L'; out[2] = 'K'; out[3] = ASWF7_FORMAT_DIGIT;
    aswf7_put_u64(out + 4,  number);
    aswf7_put_u64(out + 12, prev);
    aswf7_put_u64(out + 20, sk);

    uint32_t crc = ASWF7_CRC32(0, out, 28);
    aswf7_put_u32(out + 28, crc);
    return ASWF7_OK;
}

/* ---------- state make ---------- */

size_t aswf7_make_state(uint8_t *out, uint32_t hdr_crc, uint64_t generation, uint64_t count,
                        uint64_t end, uint64_t last_block,
                        uint32_t session, uint32_t first_seq, uint32_t last_seq)
{
    uint32_t actual_last_seq = last_seq;
    if (count == (UINT64_C(1) << 32)) { first_seq = 0; last_seq = UINT32_MAX; }
    uint32_t ni = !count ? 0u : first_seq <= last_seq ? 1u : 2u;
    uint32_t L  = 64u + ni * 12u;

    out[0] = 'S'; out[1] = 'T'; out[2] = 'A'; out[3] = ASWF7_FORMAT_DIGIT;
    aswf7_put_u32(out + 4,  L);
    aswf7_put_u32(out + 8,  hdr_crc);
    aswf7_put_u64(out + 12, generation);
    aswf7_put_u64(out + 20, count);
    aswf7_put_u64(out + 28, end);
    aswf7_put_u64(out + 36, (count > 0) ? last_block : 0u);
    aswf7_put_u32(out + 44, (count > 0) ? session : 0u);
    aswf7_put_u32(out + 48, (count > 0) ? actual_last_seq : 0u);
    aswf7_put_u32(out + 52, ni);
    aswf7_put_u32(out + 56, 0u);

    if (ni > 0) {
        aswf7_put_u32(out + 60, session);
        aswf7_put_u32(out + 64, ni == 2 ? 0u : first_seq);
        aswf7_put_u32(out + 68, last_seq);
        if (ni == 2) {
            aswf7_put_u32(out + 72, session);
            aswf7_put_u32(out + 76, first_seq);
            aswf7_put_u32(out + 80, UINT32_MAX);
        }
    }

    uint32_t crc = ASWF7_CRC32(0, out, L - 4);
    aswf7_put_u32(out + L - 4, crc);
    return L;
}

/* Keep sorted, disjoint inclusive ranges directly in their wire layout.
 * The sensor dictionary follows them. A dry run lets a caller retry a bad
 * row without changing either the state or an interrupted recording. */
int aswf7_track(aswf7_resume_state *s, uint32_t session, uint32_t seq, int commit)
{
    uint8_t *p = s->image + 60;
    uint32_t i = 0;
    for (; i < s->intervals; ++i, p += 12) {
        uint32_t id = aswf7_get_u32(p);
        if (id > session || (id == session && aswf7_get_u32(p + 4) > seq)) break;
        if (id == session && seq <= aswf7_get_u32(p + 8)) return ASWF7_E_FORMAT;
    }
    int left = i && seq && aswf7_get_u32(p - 12) == session &&
               aswf7_get_u32(p - 4) == seq - 1;
    int right = i < s->intervals && seq != UINT32_MAX && aswf7_get_u32(p) == session &&
                aswf7_get_u32(p + 4) == seq + 1;
    if (!left && !right && (s->intervals == 65536 || s->body_size > ASWF7_STATE_CAP - 76))
        return ASWF7_E_UNSUPPORTED;
    if (!commit) return ASWF7_OK;
    size_t rest = s->body_size - 12u*i;
    if (left && right) {
        aswf7_put_u32(p - 4, aswf7_get_u32(p + 8));
        memmove(p, p + 12, rest - 12);
        --s->intervals;
        s->body_size -= 12;
    } else if (left) {
        aswf7_put_u32(p - 4, seq);
    } else if (right) {
        aswf7_put_u32(p + 4, seq);
    } else {
        memmove(p + 12, p, rest);
        aswf7_put_u32(p, session);
        aswf7_put_u32(p + 4, seq);
        aswf7_put_u32(p + 8, seq);
        ++s->intervals;
        s->body_size += 12;
    }
    return ASWF7_OK;
}

size_t aswf7_snapshot(const aswf7_writer *w, uint64_t generation, uint64_t end)
{
    aswf7_resume_state *s = w->history;
    uint8_t *out = s->image;
    uint32_t len = 64 + s->body_size;
    memcpy(out, "STA7", 4);
    aswf7_put_u32(out + 4, len);
    aswf7_put_u32(out + 8, w->hdr_crc);
    aswf7_put_u64(out + 12, generation);
    aswf7_put_u64(out + 20, w->count);
    aswf7_put_u64(out + 28, end);
    aswf7_put_u64(out + 36, w->last_block);
    aswf7_put_u32(out + 44, w->session);
    aswf7_put_u32(out + 48, w->last_seq);
    aswf7_put_u32(out + 52, s->intervals);
    aswf7_put_u32(out + 56, s->sensors);
    aswf7_put_u32(out + len - 4, ASWF7_CRC32(0, out, len - 4));
    return len;
}

void aswf7_slot(const aswf7_writer *w, uint64_t generation, int closed, uint8_t *out)
{
    memcpy(out, "CKP7", 4);
    aswf7_put_u32(out + 4, (uint32_t)closed);
    aswf7_put_u64(out + 8, generation);
    aswf7_put_u64(out + 16, w->count);
    aswf7_put_u64(out + 24, w->end);
    aswf7_put_u64(out + 32, w->last_block);
    aswf7_put_u32(out + 40, w->hdr_crc);
    aswf7_put_u32(out + 44, ASWF7_CRC32(0, out, 44));
}

/* A native segment has at most two sequence intervals. A 12-byte body
 * cannot save the 20-byte DIF7 overhead. Only two wrapped (24-byte)
 * bodies can do so. The full image is already in the caller's buffer. */
static size_t block_state(aswf7_writer *w, uint8_t *out, uint64_t block)
{
    size_t len = aswf7_make_state(out, w->hdr_crc, block, w->count, w->end,
                                  w->last_block, w->session, w->first_seq, w->last_seq);
    if (w->mask != ASWF7_MASK_HEAD || len != 88) return len;

    uint8_t *body = out + 60;
    if (w->base_block) {
        size_t left = 0, right = 0;
        while (left < 24 && body[left] == w->base_intervals[left]) ++left;
        while (right < 24 - left && body[23-right] == w->base_intervals[23-right]) ++right;
        if (left + right > 20) {
            size_t middle = 24 - left - right;
            /* Keep the CRC of the reconstructed STA7 ahead of the DIF7 CRC. */
            uint32_t full_crc = aswf7_get_u32(out + 84);
            memmove(out + 76, body + left, middle);
            len = 84 + middle;
            memcpy(out, "DIF7", 4);
            aswf7_put_u32(out + 4, (uint32_t)len);
            aswf7_put_u64(out + 60, w->base_block);
            aswf7_put_u32(out + 68, (uint32_t)left);
            aswf7_put_u32(out + 72, (uint32_t)right);
            aswf7_put_u32(out + len - 8, full_crc);
            aswf7_put_u32(out + len - 4, ASWF7_CRC32(0, out, len - 4));
            return len;
        }
    }
    w->base_block = w->end;
    memcpy(w->base_intervals, body, sizeof w->base_intervals);
    return len;
}

/* ---------- create ---------- */

int aswf7_create(aswf7_writer *w, FILE *f,
                 const uint8_t *json, uint32_t json_len, uint32_t channels,
                 uint32_t mask, aswf7_sync_fn sync, void *sync_context)
{
    if (!w || !f || !json || !sync) return ASWF7_E_ARG;
    if (mask != ASWF7_MASK_HEAD && mask != ASWF7_MASK_APPEND) return ASWF7_E_ARG;
    if (json_len < 2 || json_len > 1048576u) return ASWF7_E_ARG;
    if (channels < 2 || channels > 8192u) return ASWF7_E_ARG;

    /* Reject nonempty files without changing any bytes or taking ownership. */
    if (fseek(f, 0, SEEK_END) != 0) return ASWF7_E_IO;
    long size = ftell(f);
    if (size < 0) return ASWF7_E_IO;
    if (size != 0) return ASWF7_E_ARG;
    if (fseek(f, 0, SEEK_SET) != 0) return ASWF7_E_IO;
    memset(w, 0, sizeof(*w));
    w->mask = mask;
    w->sync = sync;
    w->sync_context = sync_context;

    uint8_t prefix[32];
    prefix[0] = 'A'; prefix[1] = 'S'; prefix[2] = 'W'; prefix[3] = ASWF7_FORMAT_DIGIT;
    aswf7_put_u16(prefix + 4, ASWF7_FORMAT_MAJOR);
    aswf7_put_u16(prefix + 6,  4u);
    aswf7_put_u32(prefix + 8,  json_len);
    aswf7_put_u16(prefix + 12, channels);
    prefix[14] = 0; /* B=0 */
    prefix[15] = 0;
    aswf7_put_u32(prefix + 16, mask);
    aswf7_put_u32(prefix + 20, 0u);
    aswf7_put_u32(prefix + 24, 0u); /* CRC empty spectrum */

    uint32_t h = ASWF7_CRC32(0, prefix, 28);
    h = ASWF7_CRC32(h, json, json_len);
    aswf7_put_u32(prefix + 28, h);

    w->hdr_crc  = h;
    w->channels = channels;

    if (fwrite(prefix, 1, 32, f) != 32) { return ASWF7_E_IO; }
    if (fwrite(json, 1, json_len, f) != json_len) { return ASWF7_E_IO; }

    uint64_t D = 32u + json_len + 96u;
    w->data_start = D;
    w->end        = D;

    uint8_t ckp[48];
    aswf7_slot(w, 0, 0, ckp);

    if (fwrite(ckp, 1, 48, f) != 48) { return ASWF7_E_IO; }

    uint8_t zeros[48];
    memset(zeros, 0, sizeof(zeros));
    if (fwrite(zeros, 1, 48, f) != 48) { return ASWF7_E_IO; }

    if (fflush(f) != 0) { return ASWF7_E_IO; }
    if (sync(f, sync_context) != 0) { return ASWF7_E_SYNC; }

    w->fingerprint = aswf7_fingerprint(ASWF7_FNV_INIT, prefix, sizeof prefix);
    w->fingerprint = aswf7_fingerprint(w->fingerprint, json, json_len);
    w->fingerprint = aswf7_fingerprint(w->fingerprint, ckp, sizeof ckp);
    w->fingerprint = aswf7_fingerprint(w->fingerprint, zeros, sizeof zeros);
    w->f = f;
    return ASWF7_OK;
}

int aswf7_create_native(aswf7_writer *w, FILE *stream, uint32_t channels,
                        uint32_t mask, const uint8_t record_id[16],
                        aswf7_sync_fn sync, void *sync_context)
{
    static const char base[] = "{\"kind\":\"segment\",\"source\":\"native\"}";
    static const char prefix[] = "{\"kind\":\"segment\",\"source\":\"native\",\"record_id\":\"";
    static const char hex[] = "0123456789abcdef";
    uint8_t json[sizeof prefix + 34u];
    if (mask == ASWF7_MASK_APPEND && !record_id) return ASWF7_E_ARG;
    if (!record_id)
        return aswf7_create(w, stream, (const uint8_t *)base, sizeof base - 1u,
                            channels, mask, sync, sync_context);
    size_t n = sizeof prefix - 1u;
    memcpy(json, prefix, n);
    for (unsigned i = 0; i < 16; ++i) {
        json[n++] = (uint8_t)hex[record_id[i] >> 4];
        json[n++] = (uint8_t)hex[record_id[i] & 15u];
    }
    json[n++] = '"'; json[n++] = '}';
    return aswf7_create(w, stream, json, (uint32_t)n, channels, mask, sync, sync_context);
}

/* Reuse only this writer's checked state, never untrusted checkpoint fields.
 * Under exclusive ownership, verify the whole previous image before appending. */
int aswf7_continue_closed(aswf7_writer *w, FILE *f)
{
    if (!w || !f || w->f || !w->closed_size || w->broken) return ASWF7_E_ARG;
    if (w->mask != ASWF7_MASK_APPEND) return ASWF7_E_UNSUPPORTED;
    if (!w->count || w->closed_size > LONG_MAX) return ASWF7_E_UNSUPPORTED;
    int rc = ASWF7_E_IO;
    if (fseek(f, 0, SEEK_END) != 0) goto failed;
    long size = ftell(f);
    if (size < 0) goto failed;
    if ((uint64_t)size != w->closed_size) { rc = ASWF7_E_FORMAT; goto failed; }
    if (fseek(f, 0, SEEK_SET) != 0) goto failed;
    uint8_t buf[512];
    uint64_t hash = ASWF7_FNV_INIT;
    for (uint64_t left = w->closed_size; left; ) {
        size_t n = left < sizeof buf ? (size_t)left : sizeof buf;
        if (fread(buf, 1, n, f) != n) goto failed;
        hash = aswf7_fingerprint(hash, buf, n);
        left -= n;
    }
    if (hash != w->fingerprint) { rc = ASWF7_E_CRC; goto failed; }
    w->end = w->closed_size;
    w->reopened_closed = 1;
    w->f = f;
    return ASWF7_OK;
failed:
    return rc;
}

/* ---------- checkpoint ---------- */

int aswf7_sync(aswf7_writer *w)
{
    if (!w || !w->f) return ASWF7_E_ARG;
    if (w->broken) return ASWF7_E_BROKEN;
    /* continue_closed just verified the image with fread. There are no
     * pending writes, and C99 does not permit fflush after input. */
    if (w->reopened_closed) return ASWF7_OK;
    if (!w->input_only && fflush(w->f) != 0) { w->broken = 1; return ASWF7_E_IO; }
    if (w->sync(w->f, w->sync_context) != 0) { w->broken = 1; return ASWF7_E_SYNC; }
    return ASWF7_OK;
}

static int aswf7_checkpoint(aswf7_writer *w, uint32_t sta_len)
{
    int rc = aswf7_sync(w);
    if (rc != ASWF7_OK) return rc;
    int state = sta_len != 0;
    w->generation += 1;
    /* CKPA: open CKP7 sits at E (rows continue after it); closed CKP7 follows STA7 at E. */
    uint64_t addr = w->mask == ASWF7_MASK_APPEND ? w->end + sta_len
                    : w->data_start - 96u + (w->generation % 2u) * 48u;

    uint8_t ckp[48];
    aswf7_slot(w, w->generation, state, ckp);

    if (fseek(w->f, (long)addr, SEEK_SET) != 0) { w->broken = 1; return ASWF7_E_IO; }
    if (fwrite(ckp, 1, 48, w->f) != 48)        { w->broken = 1; return ASWF7_E_IO; }
    w->input_only = 0;
    rc = aswf7_sync(w);
    if (rc != ASWF7_OK) return rc;
    /* An append-mode stream can silently ignore SEEK_SET on writes. */
    if (w->mask == ASWF7_MASK_HEAD && ftell(w->f) != (long)(addr + 48u)) {
        w->broken = 1;
        return ASWF7_E_IO;
    }

    if (w->mask == ASWF7_MASK_APPEND) {
        w->fingerprint = aswf7_fingerprint(w->fingerprint, ckp, sizeof ckp);
        if (!state) w->end += 48u;
    }
    w->durable_count = w->count;
    w->checkpoints  += 1;
    return ASWF7_OK;
}

/* Deferred until all checks on the first new row have passed, or close.
 * Never remove an accepted row, a previous close, or a complete slot. */
static int repair_tail(aswf7_writer *w)
{
    if (w->tail_bytes) {
        if (fseek(w->f, 0, SEEK_END) || ftell(w->f) != (long)(w->end + w->tail_bytes) ||
            w->truncate_tail(w->f, w->end, w->sync_context) ||
            fseek(w->f, 0, SEEK_END) || ftell(w->f) != (long)w->end) {
            w->broken = 1;
            return ASWF7_E_IO;
        }
        w->tail_bytes = 0;
        if (w->sync(w->f, w->sync_context)) {
            w->broken = 1;
            return ASWF7_E_SYNC;
        }
    }
    if (w->needs_checkpoint) {
        int rc = aswf7_checkpoint(w, 0);
        if (rc != ASWF7_OK) return rc;
        w->needs_checkpoint = 0;
    }
    return ASWF7_OK;
}

/* ---------- append ---------- */

static int write_part(aswf7_writer *w, const uint8_t *p, size_t n)
{
    if (fwrite(p, 1, n, w->f) != n) {
        w->broken = 1;
        return 0;
    }
    w->fingerprint = aswf7_fingerprint(w->fingerprint, p, n);
    return 1;
}

#if ASWF7_FORMAT_MAJOR == 8
int aswf7_append(aswf7_writer *w, const aswf7_row *row, uint8_t *work, size_t work_cap)
{
    return aswf7_append_fields(w, row, NULL, 0, work, work_cap);
}

int aswf7_append_fields(aswf7_writer *w, const aswf7_row *row,
                        const uint8_t *fields, size_t fields_len,
                        uint8_t *work, size_t work_cap)
#else
int aswf7_append(aswf7_writer *w, const aswf7_row *row, uint8_t *work, size_t work_cap)
#endif
{
#if ASWF7_FORMAT_MAJOR == 7
    const size_t fields_len = 0;
    const uint8_t *fields = NULL;
#endif
    if (!w || !w->f) return ASWF7_E_ARG;
    if (w->broken)   return ASWF7_E_BROKEN;

    int segment = !w->history || w->history->segment;
    if ((segment && w->count >= (UINT64_C(1) << 32)) ||
        w->generation >= (uint64_t)INT64_MAX - 1 - w->needs_checkpoint) return ASWF7_E_UNSUPPORTED;

    /* --- validation (no file mutation) --- */
    if (!work || !aswf7_valid_row(row, w->channels)) return ASWF7_E_ARG;
#if ASWF7_FORMAT_MAJOR == 8
    if (!aswf8_valid_measurements(fields, fields_len, row->d_us)) return ASWF7_E_ARG;
#endif
    size_t required = 48u + row->payload_len + fields_len;
    if (w->count % ASWF7_BLOCK_ROWS == 0) {
        required += 32u;
        if (w->count) required += w->history ? 64 + w->history->body_size :
                                   (w->first_seq <= w->last_seq ? 76u : 88u);
    }
    /* Cold writers already own the snapshot and the encoded payload.
     * With only 80 bytes of work, emit those spans directly after all
     * validation. Keep the original single-write path when it fits. */
    int split = work_cap < required;
    if (split && (!w->history || work_cap < 80u)) return ASWF7_E_ARG;
    if (w->count > 0) {
        if (segment && (row->session != w->session || row->seq != w->last_seq + 1u))
            return ASWF7_E_ARG;
    }
    if (w->history) {
        int rc = aswf7_track(w->history, row->session, row->seq, 0);
        if (rc != ASWF7_OK) return rc == ASWF7_E_FORMAT ? ASWF7_E_ARG : rc;
    }
    uint64_t old_end = w->end + (w->needs_checkpoint ? 48u : 0u);
    size_t reserve = w->history ? w->history->body_size + 172u : 248u;
    if (old_end > (uint64_t)LONG_MAX - required - reserve) return ASWF7_E_UNSUPPORTED;

    /* --- build piece in work --- */
    uint32_t P = row->payload_len;
    uint32_t S = 48u + P + (uint32_t)fields_len;
    uint32_t piece_len = 0;
    uint8_t *wp = work;
    int had_block = 0;
    size_t snapshot_size = 0;

    if (w->count % ASWF7_BLOCK_ROWS == 0) {
        uint64_t b = w->count / ASWF7_BLOCK_ROWS;
        int rc = aswf7_make_block(w->f, w->data_start, b,
                                  w->last_block, w->end, wp);
        if (rc != ASWF7_OK) { w->broken = 1; return rc; }
        piece_len += 32u;
        wp += 32;
        had_block = 1;

        if (b > 0) {
            size_t sl;
            if (w->history) {
                sl = aswf7_snapshot(w, b, old_end);
                if (split) snapshot_size = sl;
                else memcpy(wp, w->history->image, sl);
            } else {
                sl = block_state(w, wp, b);
            }
            piece_len += (uint32_t)sl;
            if (!split) wp += sl;
        }
    }

    /* ROW7 */
    wp[0] = 'R'; wp[1] = 'O'; wp[2] = 'W'; wp[3] = ASWF7_FORMAT_DIGIT;
    aswf7_put_u32(wp + 4,  S);
    aswf7_put_u64(wp + 8,  w->count);
    aswf7_put_u64(wp + 16, (uint64_t)row->t);
    aswf7_put_u64(wp + 24, row->d_us);
    aswf7_put_u32(wp + 32, row->session);
    aswf7_put_u32(wp + 36, row->seq);
    wp[40] = row->code;
    wp[41] = 0;
    aswf7_put_u16(wp + 42, (uint16_t)fields_len);
    if (split) {
        uint32_t crc = ASWF7_CRC32(0, wp, 44);
        crc = ASWF7_CRC32(crc, row->payload, P);
        if (fields_len) crc = ASWF7_CRC32(crc, fields, fields_len);
        aswf7_put_u32(wp + 44, crc);
    } else {
        if (P > 0) memcpy(wp + 44, row->payload, P);
#if ASWF7_FORMAT_MAJOR == 8
        if (fields_len) memcpy(wp + 44 + P, fields, fields_len);
#endif
        aswf7_put_u32(wp + S - 4, ASWF7_CRC32(0, wp, S - 4));
    }
    piece_len += S;

    /* --- write --- */
    int repair = repair_tail(w);
    if (repair != ASWF7_OK) return repair;
    if (fseek(w->f, (long)old_end, SEEK_SET) != 0) { w->broken = 1; return ASWF7_E_IO; }
    if (split) {
        if ((had_block && !write_part(w, work, 32)) ||
            (snapshot_size && !write_part(w, w->history->image, snapshot_size)) ||
            !write_part(w, wp, 44) ||
            (P && !write_part(w, row->payload, P)) ||
            (fields_len && !write_part(w, fields, fields_len)) ||
            !write_part(w, wp+44, 4)) return ASWF7_E_IO;
    } else if (!write_part(w, work, piece_len)) {
        return ASWF7_E_IO;
    }
    if (fflush(w->f) != 0) { w->broken = 1; return ASWF7_E_IO; }

    /* --- update state --- */
    w->input_only = 0;
    if (w->history) {
        int rc = aswf7_track(w->history, row->session, row->seq, 1);
        if (rc != ASWF7_OK) { w->broken = 1; return rc; }
    }
    w->closed_size = 0;
    if (had_block) w->last_block = old_end;
    w->end = old_end + piece_len;

    if (w->count == 0) {
        w->first_seq = row->seq;
    }
    w->session = row->session;
    w->last_seq = row->seq;
    w->count   += 1;
    w->reopened_closed = 0;

    /* --- checkpoint on block boundary --- */
    if (w->count % ASWF7_BLOCK_ROWS == 0) {
        int rc = aswf7_checkpoint(w, 0);
        if (rc != ASWF7_OK) { w->broken = 1; return rc; }
    }

    return ASWF7_OK;
}

/* ---------- close ---------- */

int aswf7_close(aswf7_writer *w)
{
    if (!w) return ASWF7_E_ARG;
    if (!w->f) return ASWF7_OK;

    if (w->broken) {
        fclose(w->f);
        w->f = NULL;
        return ASWF7_E_BROKEN;
    }

    if (w->history && !w->reopened_closed) {
        size_t remaining = 112u + w->history->body_size + (w->needs_checkpoint ? 48u : 0u);
        if (w->end > (uint64_t)LONG_MAX - remaining ||
            w->generation >= (uint64_t)INT64_MAX - w->needs_checkpoint)
            return ASWF7_E_UNSUPPORTED;
    }
    int repair = repair_tail(w);
    if (repair != ASWF7_OK) { aswf7_abort(w); return repair; }
    if (w->reopened_closed) {
        int failed = fclose(w->f);
        w->f = NULL;
        if (failed) { w->broken = 1; return ASWF7_E_IO; }
        return ASWF7_OK;
    }

    if (w->generation >= INT64_MAX) return ASWF7_E_UNSUPPORTED;

    /* STA7 */
    uint8_t simple[88];
    uint8_t *sta = w->history ? w->history->image : simple;
    size_t L = w->history ? aswf7_snapshot(w, w->generation + 1, w->end) :
               aswf7_make_state(sta, w->hdr_crc, w->generation + 1, w->count,
                                w->end, w->last_block,
                                w->session, w->first_seq, w->last_seq);

    if (fseek(w->f, (long)w->end, SEEK_SET) != 0) { w->broken = 1; fclose(w->f); w->f = NULL; return ASWF7_E_IO; }
    if (fwrite(sta, 1, L, w->f) != L)             { w->broken = 1; fclose(w->f); w->f = NULL; return ASWF7_E_IO; }
    if (fflush(w->f) != 0)                        { w->broken = 1; fclose(w->f); w->f = NULL; return ASWF7_E_IO; }
    w->input_only = 0;
    /* checkpoint first syncs the data (including STA7), then the slot. */
    w->fingerprint = aswf7_fingerprint(w->fingerprint, sta, L);
    int rc = aswf7_checkpoint(w, (uint32_t)L);
    if (rc != ASWF7_OK) { w->broken = 1; fclose(w->f); w->f = NULL; return rc; }

    int failed = fclose(w->f);
    w->f = NULL;
    if (failed) { w->broken = 1; return ASWF7_E_IO; }
    w->closed_size = w->mask == ASWF7_MASK_APPEND ? w->end + L + 48u : 0;
    return ASWF7_OK;
}

/* ---------- abort ---------- */

void aswf7_abort(aswf7_writer *w)
{
    if (!w) return;
    if (w->f) {
        fclose(w->f);
        w->f = NULL;
    }
}
