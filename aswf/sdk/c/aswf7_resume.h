/* SPDX-License-Identifier: GPL-2.0-only OR MIT */
#ifndef ASWF7_RESUME_H
#define ASWF7_RESUME_H

#include "aswf7_writer.h"
#include "aswf7_metadata.h"

#ifdef __cplusplus
extern "C" {
#endif

/* Use the same settings in every translation unit. The I/O page does not
 * bound a record, a spectrum or a snapshot. Reuse bytes for cold append. */
#ifndef ASWF7_RESUME_CAP
#define ASWF7_RESUME_CAP 1024u
#endif
#if ASWF7_RESUME_CAP < 512
#error ASWF7_RESUME_CAP must fit one G64 group and small fixed fields
#endif
typedef struct {
    aswf7_meta metadata;
    uint8_t bytes[ASWF7_RESUME_CAP];
} aswf7_scan_buffer;

/* Cold-open a nonempty, strictly closed mask-31 recording. Use a fresh
 * writer, an existing binary r+b stream and exclusive access throughout.
 * No global state, file creation, header rewrite or sidecar. On failure
 * the caller still owns the stream. On success retain history (unmodified)
 * until the writer is discarded, including any continue_closed calls.
 * Scratch is required only during this call. All buffers must be distinct.
 * Use w->session and (uint32_t)(w->last_seq + 1u) to continue the last
 * session. Never use a duplicate pair, including after rollover. */
int aswf7_resume(aswf7_writer *w, FILE *stream, aswf7_resume_state *history,
                 aswf7_scan_buffer *scratch, aswf7_sync_fn sync, void *context);

/* As above, also accept interrupted recordings. No bytes change on open,
 * rejected input or abort before the first write. A complete row is kept
 * even if its CKP7 is missing. Only a proven partial suffix can be discarded,
 * at the first accepted write or close. Supply a platform truncate callback
 * on the SAME stream for this case (same context as sync). NULL disables
 * truncation and rejects files requiring it. Never fall back to creation. */
int aswf7_recover(aswf7_writer *w, FILE *stream, aswf7_resume_state *history,
                  aswf7_scan_buffer *scratch, aswf7_sync_fn sync,
                  aswf7_truncate_fn truncate_tail, void *context);

#ifdef __cplusplus
}
#endif
#endif
