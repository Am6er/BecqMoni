/* SPDX-License-Identifier: GPL-2.0-only */
/* Forced include for one fault-injection build of the cold-open fixture. */
#include <stdio.h>
size_t test_read(void *, size_t, size_t, FILE *);
size_t test_write(const void *, size_t, size_t, FILE *);
#define fread test_read
#define fwrite test_write
#define ASWF7_TEST_IO 1
