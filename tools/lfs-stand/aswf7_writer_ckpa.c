#ifndef _POSIX_C_SOURCE
#define _POSIX_C_SOURCE 200809L
#endif
#include "aswf7_writer.h"
#include <sys/types.h>
#include <stdio.h>
#include <stdint.h>
#include <string.h>
#include <unistd.h>
#include <limits.h>

uint32_t aswf7_crc32_sw(uint32_t crc, const void *ptr, size_t len)
{
    const uint8_t *buf = ptr;
    static uint32_t table[256];
    static int init = 0;
    if (!init) {
        for (uint32_t i = 0; i < 256; i++) {
            uint32_t c = i;
            for (int k = 0; k < 8; k++) {
                if (c & 1) c = (c >> 1) ^ 0xEDB88320u;
                else       c >>= 1;
            }
            table[i] = c;
        }
        init = 1;
    }
    crc = ~crc;
    for (size_t i = 0; i < len; i++)
        crc = table[(crc ^ buf[i]) & 0xFFu] ^ (crc >> 8);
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
#define FNV_INIT UINT64_C(14695981039346656037)
static uint64_t fingerprint(uint64_t value, const uint8_t *p, size_t len)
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

    if (buf[0] != 'B' || buf[1] != 'L' || buf[2] != 'K' || buf[3] != '7')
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

    out[0] = 'B'; out[1] = 'L'; out[2] = 'K'; out[3] = '7';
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

    out[0] = 'S'; out[1] = 'T'; out[2] = 'A'; out[3] = '7';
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

/* ---------- create ---------- */

int aswf7_create(aswf7_writer *w, const char *path,
                 const uint8_t *json, uint32_t json_len,
                 uint32_t channels)
{
    if (!w || !path || !json) return ASWF7_E_ARG;
    if (json_len < 2 || json_len > 1048576u) return ASWF7_E_ARG;
    if (channels < 2 || channels > 8192u) return ASWF7_E_ARG;

    memset(w, 0, sizeof(*w));

    FILE *f = fopen(path, "w+bx");
    if (!f) return ASWF7_E_IO;

    uint8_t prefix[32];
    prefix[0] = 'A'; prefix[1] = 'S'; prefix[2] = 'W'; prefix[3] = '7';
    aswf7_put_u16(prefix + 4,  7u);
    aswf7_put_u16(prefix + 6,  4u);
    aswf7_put_u32(prefix + 8,  json_len);
    aswf7_put_u16(prefix + 12, channels);
    prefix[14] = 0; /* B=0 */
    prefix[15] = 0;
    aswf7_put_u32(prefix + 16, 31u); /* CKPA: mask 15 | 16 (tail checkpoints) */
    aswf7_put_u32(prefix + 20, 0u);
    aswf7_put_u32(prefix + 24, 0u); /* CRC empty spectrum */

    uint32_t h = ASWF7_CRC32(0, prefix, 28);
    h = ASWF7_CRC32(h, json, json_len);
    aswf7_put_u32(prefix + 28, h);

    w->hdr_crc  = h;
    w->channels = channels;

    if (fwrite(prefix, 1, 32, f) != 32) { fclose(f); return ASWF7_E_IO; }
    if (fwrite(json, 1, json_len, f) != json_len) { fclose(f); return ASWF7_E_IO; }

    uint64_t D = 32u + json_len + 96u;
    w->data_start = D;
    w->end        = D;

    uint8_t ckp[48];
    ckp[0] = 'C'; ckp[1] = 'K'; ckp[2] = 'P'; ckp[3] = '7';
    aswf7_put_u32(ckp + 4,  0u);   /* state open */
    aswf7_put_u64(ckp + 8,  0u);   /* g */
    aswf7_put_u64(ckp + 16, 0u);   /* R */
    aswf7_put_u64(ckp + 24, D);    /* E */
    aswf7_put_u64(ckp + 32, 0u);   /* last */
    aswf7_put_u32(ckp + 40, h);    /* H */
    aswf7_put_u32(ckp + 44, ASWF7_CRC32(0, ckp, 44));

    if (fwrite(ckp, 1, 48, f) != 48) { fclose(f); return ASWF7_E_IO; }

    uint8_t zeros[48];
    memset(zeros, 0, sizeof(zeros));
    if (fwrite(zeros, 1, 48, f) != 48) { fclose(f); return ASWF7_E_IO; }

    if (fflush(f) != 0) { fclose(f); return ASWF7_E_IO; }
    if (fsync(fileno(f)) != 0) { fclose(f); return ASWF7_E_SYNC; }

    w->fingerprint = fingerprint(FNV_INIT, prefix, sizeof prefix);
    w->fingerprint = fingerprint(w->fingerprint, json, json_len);
    w->fingerprint = fingerprint(w->fingerprint, ckp, sizeof ckp);
    w->fingerprint = fingerprint(w->fingerprint, zeros, sizeof zeros);
    w->f = f;
    return ASWF7_OK;
}

/* Reuse only this writer's checked state, never untrusted checkpoint fields.
 * Under exclusive ownership, verify the whole previous image before appending. */
int aswf7_continue_closed(aswf7_writer *w, const char *path)
{
    if (!w || !path || w->f || !w->closed_size || w->broken) return ASWF7_E_ARG;
    if (!w->count || w->closed_size > LONG_MAX) return ASWF7_E_UNSUPPORTED;
    FILE *f = fopen(path, "r+b");
    if (!f) return ASWF7_E_IO;
    int rc = ASWF7_E_IO;
    if (fseek(f, 0, SEEK_END) != 0) goto failed;
    long size = ftell(f);
    if (size < 0) goto failed;
    if ((uint64_t)size != w->closed_size) { rc = ASWF7_E_FORMAT; goto failed; }
    if (fseek(f, 0, SEEK_SET) != 0) goto failed;
    uint8_t buf[4096];
    uint64_t hash = FNV_INIT;
    for (uint64_t left = w->closed_size; left; ) {
        size_t n = left < sizeof buf ? (size_t)left : sizeof buf;
        if (fread(buf, 1, n, f) != n) goto failed;
        hash = fingerprint(hash, buf, n);
        left -= n;
    }
    if (hash != w->fingerprint) { rc = ASWF7_E_CRC; goto failed; }
    w->end = w->closed_size;
    w->reopened_closed = 1;
    w->f = f;
    return ASWF7_OK;
failed:
    fclose(f);
    return rc;
}

/* ---------- checkpoint ---------- */

static int aswf7_checkpoint(aswf7_writer *w, uint32_t sta_len)
{
    if (!w || !w->f) return ASWF7_E_ARG;

    int state = sta_len != 0;

    if (fflush(w->f) != 0) { w->broken = 1; return ASWF7_E_IO; }
    if (fsync(fileno(w->f)) != 0) { w->broken = 1; return ASWF7_E_SYNC; }


    w->generation += 1;
    /* CKPA: open CKP7 sits at E (rows continue after it); closed CKP7 follows STA7 at E. */
    uint64_t addr = w->end + sta_len;

    uint8_t ckp[48];
    ckp[0] = 'C'; ckp[1] = 'K'; ckp[2] = 'P'; ckp[3] = '7';
    aswf7_put_u32(ckp + 4,  (uint32_t)state);
    aswf7_put_u64(ckp + 8,  w->generation);
    aswf7_put_u64(ckp + 16, w->count);
    aswf7_put_u64(ckp + 24, w->end);
    aswf7_put_u64(ckp + 32, w->last_block);
    aswf7_put_u32(ckp + 40, w->hdr_crc);
    aswf7_put_u32(ckp + 44, ASWF7_CRC32(0, ckp, 44));

    if (fseek(w->f, (long)addr, SEEK_SET) != 0) { w->broken = 1; return ASWF7_E_IO; }
    if (fwrite(ckp, 1, 48, w->f) != 48)        { w->broken = 1; return ASWF7_E_IO; }
    if (fflush(w->f) != 0)                     { w->broken = 1; return ASWF7_E_IO; }
    if (fsync(fileno(w->f)) != 0)              { w->broken = 1; return ASWF7_E_SYNC; }


    w->fingerprint = fingerprint(w->fingerprint, ckp, sizeof ckp);
    if (!state) w->end += 48u;
    w->durable_count = w->count;
    w->checkpoints  += 1;
    return ASWF7_OK;
}

/* ---------- append ---------- */

int aswf7_append(aswf7_writer *w, const aswf7_row *row,
                 uint8_t *work, size_t work_cap)
{
    if (!w || !w->f) return ASWF7_E_ARG;
    if (w->broken)   return ASWF7_E_BROKEN;

    if (w->count >= (UINT64_C(1) << 32) || w->generation >= INT64_MAX - 1) return ASWF7_E_UNSUPPORTED;

    /* --- validation (no file mutation) --- */
    if (!work || work_cap < ASWF7_WORK_SIZE || !aswf7_valid_row(row, w->channels))
        return ASWF7_E_ARG;

    if (w->count > 0) {
        if (row->session != w->session) return ASWF7_E_ARG;
        if (row->seq != w->last_seq + 1u) return ASWF7_E_ARG;
    }

    /* --- build piece in work --- */
    uint32_t P = row->payload_len;
    uint32_t S = 48u + P;
    uint32_t piece_len = 0;
    uint8_t *wp = work;
    int had_block = 0;

    if (w->count % ASWF7_BLOCK_ROWS == 0) {
        uint64_t b = w->count / ASWF7_BLOCK_ROWS;
        int rc = aswf7_make_block(w->f, w->data_start, b,
                                  w->last_block, w->end, wp);
        if (rc != ASWF7_OK) return rc;
        piece_len += 32u;
        wp += 32;
        had_block = 1;

        if (b > 0) {
            size_t sl = aswf7_make_state(wp, w->hdr_crc, b, w->count, w->end,
                                         w->last_block, w->session,
                                         w->first_seq, w->last_seq);
            piece_len += (uint32_t)sl;
            wp += sl;
        }
    }

    /* ROW7 */
    wp[0] = 'R'; wp[1] = 'O'; wp[2] = 'W'; wp[3] = '7';
    aswf7_put_u32(wp + 4,  S);
    aswf7_put_u64(wp + 8,  w->count);
    aswf7_put_u64(wp + 16, (uint64_t)row->t);
    aswf7_put_u64(wp + 24, row->d_us);
    aswf7_put_u32(wp + 32, row->session);
    aswf7_put_u32(wp + 36, row->seq);
    wp[40] = row->code;
    wp[41] = 0;
    aswf7_put_u16(wp + 42, 0u);
    if (P > 0) memcpy(wp + 44, row->payload, P);
    aswf7_put_u32(wp + S - 4, ASWF7_CRC32(0, wp, S - 4));
    piece_len += S;

    /* --- write --- */
    uint64_t old_end = w->end;
    if (old_end > (uint64_t)LONG_MAX - piece_len - 248u) return ASWF7_E_UNSUPPORTED;
    if (fseek(w->f, (long)old_end, SEEK_SET) != 0) { w->broken = 1; return ASWF7_E_IO; }
    if (fwrite(work, 1, piece_len, w->f) != piece_len) { w->broken = 1; return ASWF7_E_IO; }
    if (fflush(w->f) != 0) { w->broken = 1; return ASWF7_E_IO; }

    /* --- update state --- */
    w->fingerprint = fingerprint(w->fingerprint, work, piece_len);
    w->closed_size = 0;
    if (had_block) w->last_block = old_end;
    w->end = old_end + piece_len;

    if (w->count == 0) {
        w->session   = row->session;
        w->first_seq = row->seq;
    }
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

    if (w->reopened_closed) {
        int failed = fclose(w->f);
        w->f = NULL;
        if (failed) { w->broken = 1; return ASWF7_E_IO; }
        return ASWF7_OK;
    }

    if (w->generation >= INT64_MAX) return ASWF7_E_UNSUPPORTED;

    /* STA7 */
    uint8_t sta[88];
    size_t L = aswf7_make_state(sta, w->hdr_crc, w->generation + 1, w->count,
                                w->end, w->last_block,
                                w->session, w->first_seq, w->last_seq);

    if (fseek(w->f, (long)w->end, SEEK_SET) != 0) { w->broken = 1; fclose(w->f); w->f = NULL; return ASWF7_E_IO; }
    if (fwrite(sta, 1, L, w->f) != L)             { w->broken = 1; fclose(w->f); w->f = NULL; return ASWF7_E_IO; }
    if (fflush(w->f) != 0)                        { w->broken = 1; fclose(w->f); w->f = NULL; return ASWF7_E_IO; }
    /* checkpoint first syncs the data (including STA7), then the slot. */
    w->fingerprint = fingerprint(w->fingerprint, sta, L);
    int rc = aswf7_checkpoint(w, (uint32_t)L);
    if (rc != ASWF7_OK) { w->broken = 1; fclose(w->f); w->f = NULL; return rc; }

    int failed = fclose(w->f);
    w->f = NULL;
    if (failed) { w->broken = 1; return ASWF7_E_IO; }
    w->closed_size = w->end + L + 48u;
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
