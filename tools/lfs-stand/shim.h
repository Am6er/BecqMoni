/* Forced include (gcc -include) for aswf7_writer_head.c and aswf7_writer_ckpa.c: stdio -> LittleFS. */
#define _GNU_SOURCE
#include <stdio.h>
#include <unistd.h>
#include <sys/types.h>
FILE *shim_fopen(const char *path, const char *mode);
int shim_fclose(FILE *f);
size_t shim_fread(void *p, size_t sz, size_t n, FILE *f);
size_t shim_fwrite(const void *p, size_t sz, size_t n, FILE *f);
int shim_fseek(FILE *f, long off, int whence);
int shim_fflush(FILE *f);
int shim_fileno(FILE *f);
int shim_fsync(int fd);
long shim_ftell(FILE *f);
#define fopen shim_fopen
#define fclose shim_fclose
#define fread shim_fread
#define fwrite shim_fwrite
#define fseek shim_fseek
#define fflush shim_fflush
#define fileno shim_fileno
#define fsync shim_fsync
#define ftell shim_ftell
