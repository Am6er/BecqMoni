/* SPDX-License-Identifier: GPL-2.0-only OR MIT */
#ifndef ASWF7_METADATA_H
#define ASWF7_METADATA_H

#include <stddef.h>
#include <stdint.h>

/* Caller-owned, fixed-size state used while scanning a mask-31 recording.
 * Keep it in the caller's workspace, not on the ESP32 task stack. */
typedef struct {
  uint32_t grid_channels[255];     /* grid 0..254; zero means undeclared */
  uint16_t private_ids[128];       /* the same entries as private_name_hash */
  uint32_t private_name_hash[128]; /* collisions are rejected safely */
  uint16_t private_name_count;
  uint8_t segment;
  uint8_t source_aswf6;
  uint32_t keys[384]; /* JSON members along the current path */
  uint8_t limit;
  uint8_t pending;
  uint16_t humidity_id; /* zero unless declared in fields */
  uint32_t extra_bytes, extra_sensors; /* dry run on a torn row */
} aswf7_meta;

#endif
