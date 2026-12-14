/* Test adapter: storage opening and platform sync only. */
#ifndef ASWF7_BENCH_WRITER_H
#define ASWF7_BENCH_WRITER_H
#include "../../aswf/sdk/c/aswf7_writer.h"
int bench_create(aswf7_writer *, const char *, const uint8_t *, uint32_t, uint32_t);
int bench_continue_closed(aswf7_writer *, const char *);
#define aswf7_create bench_create
#define aswf7_continue_closed bench_continue_closed
#endif
