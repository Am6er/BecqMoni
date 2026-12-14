#define _POSIX_C_SOURCE 200809L
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <stdint.h>
#include <inttypes.h>
#include <unistd.h>
#include "lfs.h"
#include "aswf7_writer.h"
#include "bench_data.h"
#include "../../aswf/sdk/c/aswf7_resume.h"

/* ---------- block device ---------- */
static uint8_t disk[3040 * 4096];
typedef struct Cnt { uint64_t erase_blocks, prog_bytes, read_bytes; } Cnt;
static Cnt g_c;
static uint64_t g_violations;
static int g_noerase;

static int bd_read(const struct lfs_config *c, lfs_block_t b, lfs_off_t off, void *buf, lfs_size_t sz) {
    (void)c;
    memcpy(buf, &disk[(size_t)b * 4096 + off], sz);
    g_c.read_bytes += sz;
    return 0;
}
static int bd_prog(const struct lfs_config *c, lfs_block_t b, lfs_off_t off, const void *buf, lfs_size_t sz) {
    (void)c;
    uint8_t *dst = &disk[(size_t)b * 4096 + off];
    const uint8_t *src = (const uint8_t *)buf;
    int viol = 0;
    for (lfs_size_t i = 0; i < sz; i++) { if (dst[i] != 0xFF) { viol = 1; break; } }
    if (viol) g_violations++;
    memcpy(dst, src, sz);
    g_c.prog_bytes += sz;
    return 0;
}
static int bd_erase(const struct lfs_config *c, lfs_block_t b) {
    (void)c;
    g_c.erase_blocks++;
    if (!g_noerase) memset(&disk[(size_t)b * 4096], 0xFF, 4096);
    return 0;
}
static int bd_sync(const struct lfs_config *c) { (void)c; return 0; }

static struct lfs_config lfs_cfg = {
    .read = bd_read, .prog = bd_prog, .erase = bd_erase, .sync = bd_sync,
    .read_size = 128, .prog_size = 128, .block_size = 4096, .block_count = 3040,
    .cache_size = 512, .lookahead_size = 128, .block_cycles = 512,
};

/* ---------- globals ---------- */
static lfs_t lfs;
static int g_mounted = 0;
static uint64_t g_mtime = 0;
static int g_armed = 0;
static uint64_t g_data_start = 0;
enum { SLOT_HEAD = 0, SLOT_END = 1, SLOT_NONE = 2 };
static int g_slot = SLOT_HEAD;
static int g_nosync = 0;
static uint64_t o_free = 11063296; static uint32_t o_rows = 0, o_payload = 273; static int o_k = 0, o_noerase = 0;
static int g_err = 0;
static const char *g_errop = "-";
static Cnt g_rec[4];
static int g_nrec = 0;

/* ---------- shim ---------- */
struct ShimState {
    lfs_file_t f;
    struct lfs_file_config cfg;
    struct lfs_attr attr;
    uint64_t mtime;
    int open;
};
static struct ShimState ss = {0};

static int do_shim_sync(void) {
    g_mtime++;
    ss.mtime = g_mtime;
    int r = lfs_file_sync(&lfs, &ss.f);
    if (r < 0) { g_err = r; g_errop = "sync"; return -1; }
    if (g_nrec < 4) { g_rec[g_nrec] = g_c; g_nrec++; }
    return 0;
}

FILE *shim_fopen(const char *path, const char *mode) {
    int flags = LFS_O_RDWR;
    if (mode[0] == 'w') flags |= LFS_O_CREAT | (strchr(mode, 'x') ? LFS_O_EXCL : LFS_O_TRUNC);
    ss.attr.type = 't';
    ss.attr.buffer = &ss.mtime;
    ss.attr.size = 8;
    static uint8_t cache[512];
    ss.cfg.buffer = cache;
    ss.cfg.attrs = &ss.attr;
    ss.cfg.attr_count = 1;
    int r = lfs_file_opencfg(&lfs, &ss.f, path, flags, &ss.cfg);
    if (r < 0) { g_err = r; g_errop = "open"; return NULL; }
    ss.open = 1;
    g_mtime++;
    ss.mtime = g_mtime;
    r = lfs_file_sync(&lfs, &ss.f);
    if (r < 0) {
        g_err = r; g_errop = "open-sync";
        lfs_file_close(&lfs, &ss.f);
        ss.open = 0;
        return NULL;
    }
    return (FILE *)&ss;
}
int shim_fclose(FILE *f) {
    (void)f;
    if (!ss.open) return 0;
    g_mtime++;
    ss.mtime = g_mtime;
    int r = lfs_file_close(&lfs, &ss.f);
    ss.open = 0;
    if (r < 0) { g_err = r; g_errop = "close"; return EOF; }
    return 0;
}
size_t shim_fread(void *p, size_t sz, size_t n, FILE *f) {
    (void)f;
    lfs_ssize_t r = lfs_file_read(&lfs, &ss.f, p, sz * n);
    if (r < 0) { g_err = (int)r; g_errop = "read"; return 0; }
    return (size_t)r / sz;
}
size_t shim_fwrite(const void *p, size_t sz, size_t n, FILE *f) {
    (void)f;
    size_t len = sz * n;
    if (g_armed && len == 48) {
        lfs_ssize_t pos = lfs_file_tell(&lfs, &ss.f);
        if (pos >= 0 && (uint64_t)pos < g_data_start) {
            if (g_slot == SLOT_NONE) return n;
            if (g_slot == SLOT_END) {
                lfs_ssize_t sr = lfs_file_seek(&lfs, &ss.f, 0, LFS_SEEK_END);
                if (sr < 0) { g_err = (int)sr; g_errop = "seek"; return 0; }
            }
        }
    }
    lfs_ssize_t r = lfs_file_write(&lfs, &ss.f, (void *)p, len);
    if (r < 0) { g_err = (int)r; g_errop = "write"; return 0; }
    return (size_t)r / sz;
}
int shim_fseek(FILE *f, long off, int whence) {
    (void)f;
    lfs_ssize_t r = lfs_file_seek(&lfs, &ss.f, (lfs_off_t)off, (int)whence);
    if (r < 0) { g_err = (int)r; g_errop = "seek"; return -1; }
    return 0;
}
int shim_fflush(FILE *f) { (void)f; return 0; }
int shim_fileno(FILE *f) { (void)f; return 3; }
int shim_fsync(int fd) {
    (void)fd;
    if (g_nosync) return 0;
    return do_shim_sync();
}
long shim_ftell(FILE *f) {
    (void)f;
    lfs_soff_t r = lfs_file_tell(&lfs, &ss.f);
    if (r < 0) { g_err = (int)r; g_errop = "tell"; return -1; }
    return (long)r;
}

/* ---------- helpers ---------- */
/* lfs_fs_size is an estimate while a COW write is outstanding. */
static uint64_t used_blocks(void) {
    lfs_ssize_t n = lfs_fs_size(&lfs);
    if (n < 0) { fprintf(stderr, "lfs_fs_size: %d\n", (int)n); exit(1); }
    return (uint64_t)n;
}

static uint64_t ctz_blocks(uint64_t len) {
    if (len <= 0) return 1;
    uint64_t n = 1;
    while (1) {
        uint64_t cap = 4096 * n - 4 * (2 * (n - 1) - __builtin_popcountll(n - 1));
        if (cap >= len) return n;
        n++;
    }
}

static void reset_fs(uint64_t target_free) {
    if (g_mounted) { lfs_unmount(&lfs); g_mounted = 0; }
    ss.open = 0;
    g_armed = 0;
    g_err = 0;
    g_errop = "-";
    g_nrec = 0;
    g_noerase = 0;
    memset(disk, 0xFF, sizeof(disk));
    if (lfs_format(&lfs, &lfs_cfg) || lfs_mount(&lfs, &lfs_cfg)) {
        fprintf(stderr, "format/mount failed\n");
        exit(1);
    }
    g_mounted = 1;
    if (target_free > 0) {
        uint32_t fill_idx = 0;
        uint64_t previous = sizeof disk + 1u;
        for (;;) {
            uint64_t free_b = (3040 - used_blocks()) * 4096;
            if (free_b >= previous) { fprintf(stderr, "no fill progress\n"); exit(1); }
            previous = free_b;
            if (free_b <= target_free) break;
            uint64_t excess = free_b - target_free;
            uint64_t wlen = excess > 8192 ? excess - 8192 : 4096;
            if (wlen > 65536) wlen = 65536;
            char path[16];
            snprintf(path, sizeof(path), "fill%04u", fill_idx++);
            lfs_file_t ff;
            if (lfs_file_open(&lfs, &ff, path, LFS_O_WRONLY | LFS_O_CREAT | LFS_O_TRUNC) < 0) break;
            static uint8_t wb[65536];
            memset(wb, 0xAA, sizeof(wb));
            uint64_t written = 0;
            while (written < wlen) {
                uint64_t chunk = wlen - written;
                if (chunk > 4096) chunk = 4096;
                lfs_ssize_t wr = lfs_file_write(&lfs, &ff, wb, (lfs_size_t)chunk);
                if (wr <= 0) { fprintf(stderr, "fill write failed\n"); exit(1); }
                written += (uint64_t)wr;
            }
            if (lfs_file_close(&lfs, &ff)) { fprintf(stderr, "fill close failed\n"); exit(1); }
        }
        if ((3040 - used_blocks()) * 4096 != target_free) {
            fprintf(stderr, "requested free space could not be prepared exactly\n");
            exit(1);
        }
    }
    memset(&g_c, 0, sizeof(g_c));
    g_violations = 0;
    g_noerase = o_noerase;
}

static void power_cut_report(const char *path) {
    ss.open = 0;
    lfs_t lfs2;
    int r = lfs_mount(&lfs2, &lfs_cfg);
    if (r < 0) { printf("PERSIST,missing\n"); exit(1); }
    struct lfs_info info;
    if (lfs_stat(&lfs2, path, &info) < 0) {
        printf("PERSIST,missing\n");
        lfs_unmount(&lfs2);
        exit(1);
    }
    uint64_t slot0 = 0, slot1 = 0;
    if (info.size >= g_data_start) {
        uint8_t buf[16];
        lfs_file_t rf;
        if (lfs_file_open(&lfs2, &rf, path, LFS_O_RDONLY) == 0) {
            if (lfs_file_seek(&lfs2, &rf, (lfs_off_t)(g_data_start - 96 + 8), LFS_SEEK_SET) >= 0)
                if (lfs_file_read(&lfs2, &rf, buf, 8) == 8)
                    memcpy(&slot0, buf, 8);
            lfs_file_close(&lfs2, &rf);
        }
    }
    if (info.size >= g_data_start) {
        uint8_t buf[16];
        lfs_file_t rf;
        if (lfs_file_open(&lfs2, &rf, path, LFS_O_RDONLY) == 0) {
            if (lfs_file_seek(&lfs2, &rf, (lfs_off_t)(g_data_start - 48 + 8), LFS_SEEK_SET) >= 0)
                if (lfs_file_read(&lfs2, &rf, buf, 8) == 8)
                    memcpy(&slot1, buf, 8);
            lfs_file_close(&lfs2, &rf);
        }
    }
    printf("PERSIST,size=%" PRIu64 ",slot_g0=%" PRIu64 ",slot_g1=%" PRIu64 "\n",
           (uint64_t)info.size, slot0, slot1);
    lfs_unmount(&lfs2);
}

int shim_fgetc(FILE *f) {
    uint8_t byte;
    return shim_fread(&byte, 1, 1, f) ? byte : EOF;
}
/* The scanner pushes back only the byte it just read. */
int shim_ungetc(int c, FILE *f) {
    long pos = shim_ftell(f);
    return pos <= 0 || shim_fseek(f, pos - 1, SEEK_SET) ? EOF : c;
}

/* ---------- modes ---------- */
static uint8_t payload_buf[33000];
static uint8_t work_buf[ASWF7_WORK_SIZE];

static int mode_run(int do_close) {
    uint32_t rows_max = o_rows, payload_len = o_payload;
    int k = o_k;
    reset_fs(o_free);
    printf("CFG,free_blocks=%" PRIu64 ",rows=%" PRIu32 ",payload=%" PRIu32
           ",slot=%s,nosync=%d,k=%d,noerase=%d\n",
           3040 - used_blocks(), rows_max, payload_len,
           g_slot == SLOT_HEAD ? "head" : g_slot == SLOT_END ? "end" : "none",
           g_nosync, k, g_noerase);

    uint8_t json_buf[BENCH_JSON_SIZE];
    if (bench_json(json_buf)) return 1;

    aswf7_writer w;
    memset(&w, 0, sizeof(w));
    int rc = aswf7_create(&w, "w.aswf", json_buf, sizeof json_buf, 8192);
    if (rc != 0) {
        printf("ERR,stage=create,rc=%d\n", rc);
        return 1;
    }
    g_armed = 1;
    g_data_start = w.data_start;

    Cnt prev_ck = {0, 0, 0};
    uint64_t used_before_ck = used_blocks();
    uint64_t max_append_erase = 0;
    int error_occurred = 0;
    int k_count = 0;

    printf("CKH,rows,file_bytes,data_erase_blk,data_prog_B,slot_erase_blk,slot_prog_B,interval_erase_blk,interval_prog_B,used_blk_before,used_blk_after,ctz_blk\n");

    uint32_t hard_cap = rows_max ? rows_max : 200000;
    for (uint32_t i = 0; i < hard_cap; i++) {
        g_nrec = 0;
        Cnt before = g_c;
        uint64_t cp_prev = w.checkpoints;

        aswf7_row row = {
            .t = (int64_t)i * 10000000,
            .d_us = 1000000,
            .session = 1,
            .seq = i + 1,
            .code = 64,
            .payload = payload_buf,
            .payload_len = payload_len,
        };

        rc = aswf7_append(&w, &row, work_buf, sizeof(work_buf));
        if (rc != 0) {
            printf("ERR,stage=append,rc=%d,lfs_err=%d,op=%s,rows_ok=%" PRIu64 ",file_bytes=%" PRIu64 ",used_blk=%" PRIu64 "\n",
                   rc, g_err, g_errop, w.count, w.end, used_blocks());
            power_cut_report("w.aswf");
            error_occurred = 1;
            break;
        }
        k_count++;

        if (k > 0 && k_count % k == 0) {
            if (do_shim_sync() < 0) {
                fprintf(stderr, "periodic sync failed\n");
                return 1;
            }
        }

        Cnt now = g_c;
        uint64_t d_erase = now.erase_blocks - before.erase_blocks;
        if (d_erase > max_append_erase) max_append_erase = d_erase;

        int ck_condition = (w.checkpoints != cp_prev) || (w.count % 256 == 0);
        if (ck_condition) {
            uint64_t data_e = (g_nrec > 0) ? g_rec[0].erase_blocks - before.erase_blocks : 0;
            uint64_t data_p = (g_nrec > 0) ? g_rec[0].prog_bytes - before.prog_bytes : 0;
            uint64_t slot_e = (g_nrec > 1) ? g_rec[1].erase_blocks - g_rec[0].erase_blocks : 0;
            uint64_t slot_p = (g_nrec > 1) ? g_rec[1].prog_bytes - g_rec[0].prog_bytes : 0;
            uint64_t int_e = now.erase_blocks - prev_ck.erase_blocks;
            uint64_t int_p = now.prog_bytes - prev_ck.prog_bytes;
            uint64_t ub_after = used_blocks();
            printf("CK,%" PRIu64 ",%" PRIu64 ",%" PRIu64 ",%" PRIu64 ",%" PRIu64 ",%" PRIu64
                   ",%" PRIu64 ",%" PRIu64 ",%" PRIu64 ",%" PRIu64 ",%" PRIu64 "\n",
                   w.count, w.end, data_e, data_p, slot_e, slot_p, int_e, int_p,
                   used_before_ck, ub_after, ctz_blocks(w.end));
            prev_ck = now;
            used_before_ck = ub_after;
        }
    }

    if (!error_occurred) {
        if (do_close) {
            g_nrec = 0;
            Cnt before = g_c;
            rc = aswf7_close(&w);
            Cnt after = g_c;
            printf("CLOSE,rc=%d,lfs_err=%d,erase_blk=%" PRIu64 ",prog_B=%" PRIu64 ",file_bytes=%" PRIu64 "\n",
                   rc, g_err, after.erase_blocks - before.erase_blocks,
                   after.prog_bytes - before.prog_bytes, w.end);
            if (rc != 0) {
                power_cut_report("w.aswf");
            } else {
                struct lfs_info si;
                if (lfs_stat(&lfs, "w.aswf", &si) != 0) return 1;
                printf("PERSIST,size=%" PRIu64 "\n", (uint64_t)si.size);
            }
        } else {
            /* cut mode: no close */
            printf("TOTAL,rows=%" PRIu64 ",file_bytes=%" PRIu64 ",erase_blk=%" PRIu64
                   ",prog_B=%" PRIu64 ",max_append_erase_blk=%" PRIu64
                   ",used_blk=%" PRIu64 ",violations=%" PRIu64 "\n",
                   w.count, w.end, g_c.erase_blocks, g_c.prog_bytes,
                   max_append_erase, used_blocks(), g_violations);
            power_cut_report("w.aswf");
            return (!g_noerase && g_violations) ? 1 : 0;
        }
    }

    printf("TOTAL,rows=%" PRIu64 ",file_bytes=%" PRIu64 ",erase_blk=%" PRIu64
           ",prog_B=%" PRIu64 ",max_append_erase_blk=%" PRIu64
           ",used_blk=%" PRIu64 ",violations=%" PRIu64 "\n",
           w.count, w.end,
           g_c.erase_blocks, g_c.prog_bytes, max_append_erase,
           used_blocks(), g_violations);
    if (fflush(stdout) || (!g_noerase && g_violations)) return 1;
    /* Only unbounded runs are expected to hit ENOSPC. */
    if (!rows_max) return !(error_occurred && g_err == LFS_ERR_NOSPC);
    return error_occurred || rc != 0 || g_err != 0;
}

static int mode_thr(uint64_t free_target) {
    uint64_t lo = 0, hi = sizeof disk;
    while (hi - lo > 1) {
        uint64_t mid = lo + (hi - lo) / 2;

        reset_fs(free_target);
        g_err = 0;
        g_errop = "-";

        FILE *fp = shim_fopen("t", "w+b");
        if (!fp) {
            printf("TRY,len=%" PRIu64 ",phase=append,lfs_err=%d,op=%s\n", mid, g_err, g_errop);
            if (g_mounted) { lfs_unmount(&lfs); g_mounted = 0; }
            hi = mid;
            continue;
        }

        int ok = 1;
        const char *phase = "append";
        static uint8_t chunk[321];
        memset(chunk, 0xBB, sizeof(chunk));
        uint64_t written = 0;
        while (written < mid) {
            uint64_t n = mid - written;
            if (n > 321) n = 321;
            if (shim_fwrite(chunk, 1, n, fp) != n) { ok = 0; break; }
            written += n;
        }
        if (ok) {
            if (shim_fsync(3) != 0) ok = 0;
        }
        if (ok) {
            phase = "slot";
            if (shim_fseek(fp, 319, SEEK_SET) != 0) ok = 0;
        }
        if (ok) {
            static uint8_t slot48[48];
            memset(slot48, 0xCC, 48);
            if (shim_fwrite(slot48, 1, 48, fp) != 48) ok = 0;
        }
        if (ok) {
            if (shim_fsync(3) != 0) ok = 0;
        }

        if (!ok && g_err != LFS_ERR_NOSPC) return 1;
        if (shim_fclose(fp) && ok) return 1;
        if (ok) {
            printf("TRY,len=%" PRIu64 ",phase=ok,lfs_err=0,op=-\n", mid);
            if (g_mounted) { lfs_unmount(&lfs); g_mounted = 0; }
            lo = mid;
        } else {
            printf("TRY,len=%" PRIu64 ",phase=%s,lfs_err=%d,op=%s\n", mid, phase, g_err, g_errop);
            if (g_mounted) { lfs_unmount(&lfs); g_mounted = 0; }
            hi = mid;
        }
    }
    printf("THR,free_target=%" PRIu64 ",max_ok=%" PRIu64 ",min_fail=%" PRIu64 "\n",
           free_target, lo, hi);
    return fflush(stdout) != 0 || lo < 319 + 48;
}

static int persist(FILE *f, void *ctx) {
    (void)ctx;
    return shim_fsync(shim_fileno(f));
}

/* Discard RAM, retaining only the simulated flash. Do not close the old
 * stream or flush its cache. A second boot verifies the appended data. */
static int mode_reboot(void) {
    static aswf7_scan_buffer scratch;
    static aswf7_resume_state history;
    if (o_rows != 600 || (o_k != 0 && o_k != 1) || mode_run(0)) return 1;
    unsigned expected = o_k ? 600 : 512;
    for (unsigned boot = 0; boot < 2; ++boot) {
        if (lfs_unmount(&lfs)) return 1;
        memset(&lfs, 0, sizeof lfs);
        memset(&ss, 0, sizeof ss);
        memset(&history, 0, sizeof history);
        memset(&scratch, 0, sizeof scratch);
        if (lfs_mount(&lfs, &lfs_cfg)) return 1;
        aswf7_writer w = {0};
        FILE *f = shim_fopen("w.aswf", "r+b");
        if (!f) return 1;
        uint64_t before = g_c.prog_bytes;
        int rc = boot ? aswf7_resume(&w, f, &history, &scratch, persist, NULL)
                      : aswf7_recover(&w, f, &history, &scratch, persist, NULL, NULL);
        if (rc || w.count != expected + boot || w.last_seq != w.count ||
            w.session != 1 || g_c.prog_bytes != before) return 1;
        printf("REBOOT,boot=%u,rows=%" PRIu64 ",closed=%d\n", boot, w.count, w.reopened_closed);
        if (!boot) {
            aswf7_row row = { (int64_t)w.count*10000000, 1000000, w.session,
                              w.last_seq+1, 64, payload_buf, o_payload };
            if (aswf7_append(&w, &row, scratch.bytes, sizeof scratch.bytes) ||
                aswf7_sync(&w)) return 1;
        }
        if (aswf7_close(&w)) return 1;
    }
    return g_violations ? 1 : 0;
}

/* ---------- main ---------- */
int main(int argc, char *argv[]) {
    if (argc < 2) { printf("BAD_ARGS\n"); return 2; }
    const char *mode = argv[1];
    int is_mode = 0;
    if (!strcmp(mode, "run")) is_mode = 1;
    else if (!strcmp(mode, "cut")) is_mode = 1;
    else if (!strcmp(mode, "reboot")) is_mode = 1;
    else if (!strcmp(mode, "thr")) is_mode = 1;
    if (!is_mode) { printf("BAD_ARGS\n"); return 2; }

    uint64_t free_target = 11063296;
    uint32_t rows_max = 0;
    uint32_t payload_len = 273;
    int nosync = 0, k = 0, noerase = 0;

    for (int i = 2; i < argc; i++) {
        char *eq = strchr(argv[i], '=');
        if (!eq) { printf("BAD_ARGS\n"); return 2; }
        *eq = 0;
        const char *key = argv[i];
        const char *val = eq + 1;
        if (strcmp(key, "slot")) {
            if (!*val || strspn(val, "0123456789") != strlen(val)
                || strtoull(val, NULL, 10) > INT32_MAX) return 2;
        }
        if (!strcmp(key, "free")) free_target = (uint64_t)strtoull(val, 0, 10);
        else if (!strcmp(key, "rows")) rows_max = (uint32_t)strtoul(val, 0, 10);
        else if (!strcmp(key, "payload")) payload_len = (uint32_t)strtoul(val, 0, 10);
        else if (!strcmp(key, "slot")) {
            if (!strcmp(val, "head")) g_slot = SLOT_HEAD;
            else if (!strcmp(val, "end")) g_slot = SLOT_END;
            else if (!strcmp(val, "none")) g_slot = SLOT_NONE;
            else { printf("BAD_ARGS\n"); return 2; }
        }
        else if (!strcmp(key, "nosync")) nosync = (int)strtol(val, 0, 10);
        else if (!strcmp(key, "k")) k = (int)strtol(val, 0, 10);
        else if (!strcmp(key, "noerase")) { noerase = (int)strtol(val, 0, 10); g_noerase = noerase; }
        else { printf("BAD_ARGS\n"); return 2; }
    }
    if (free_target > sizeof disk - 8192u || free_target % 4096
            || nosync > 1 || noerase > 1 || bench_payload(payload_buf, payload_len)) {
        fprintf(stderr, "invalid dimensions or unsupported synthetic G64 size\n");
        return 2;
    }
    g_nosync = nosync;
    o_free = free_target; o_rows = rows_max; o_payload = payload_len; o_k = k; o_noerase = noerase;

    if (!strcmp(mode, "run")) return mode_run(1);
    if (!strcmp(mode, "cut")) return mode_run(0);
    if (!strcmp(mode, "reboot")) return mode_reboot();
    return mode_thr(free_target);
}
