/* SPDX-License-Identifier: GPL-2.0-only OR MIT */
#include "aswf8_resume.h"
#include <stdio.h>
#include <string.h>
static aswf8_resume_state history;
static aswf8_scan_buffer scratch;
static int sync_test(FILE *f, void *ctx) { (void)ctx; return fflush(f); }
static const uint8_t fields[] = {
  0x01,0x00,0x10,0x00,0x00,0x00,0x00,0x00,0x00,0xe0,0x4b,0x40,0x00,0x00,0x00,0x00,
  0x00,0xd0,0x42,0x40,0x02,0x00,0x04,0x00,0x00,0x00,0x00,0x3e,0x0b,0x00,0x04,0x00,
  0x00,0x00,0xa0,0x40,0x0c,0x00,0x04,0x00,0x00,0x00,0x80,0x3e,0x0d,0x00,0x04,0x00,
  0x00,0x00,0x80,0x40,0x0e,0x00,0x08,0x00,0x00,0x80,0x2e,0xf1,0x68,0x65,0x3c,0x00,
  0x0f,0x00,0x04,0x00,0x00,0x00,0x40,0x40,0x10,0x00,0x04,0x00,0x00,0x00,0x16,0x43,
  0x11,0x00,0x04,0x00,0x00,0x00,0x00,0x40,0x12,0x00,0x04,0x00,0x00,0x00,0x3e,0x44,
  0x13,0x00,0x04,0x00,0x00,0x00,0x00,0x3f,0x14,0x00,0x01,0x00,0x01
};
static int no_trim(FILE *file, uint64_t end, void *ctx) {
  (void)file; (void)end; (void)ctx;
  return -1;
}
int main(int argc, char **argv) {
  if(argc==3 && !strcmp(argv[2], "recover")) {
    aswf8_writer writer={0};
    FILE *stream=fopen(argv[1],"r+b");
    if(!stream) return 20;
    int rc=aswf8_recover(&writer,stream,&history,&scratch,sync_test,no_trim,NULL);
    if(rc) { fclose(stream); return 21; }
    int ok=writer.count==301 && writer.tail_bytes>0;
    aswf8_abort(&writer);
    return ok ? 0 : 22;
  }
  if(argc!=2) return 2;
  FILE *f=fopen(argv[1],"w+b");
  aswf8_writer w={0};
  uint8_t id[16]={1}, work[512], raw[2]={1,2};
  aswf8_row r={.t=17000000000000000LL,.d_us=1000000,.session=1,.code=1,.payload=raw,.payload_len=2};
  if(!f || aswf8_create_native(&w,f,2,31,id,sync_test,NULL)) return 3;
  for(unsigned i=0;i<300;i++) {
    r.seq=i;
    int rc=aswf8_append_fields(&w,&r,fields,sizeof fields,work,sizeof work);
    if(rc) { fprintf(stderr,"row %u rc %d\n",i,rc); return 4; }
  }
  r.seq=300; r.d_us=0;
  if(aswf8_append_fields(&w,&r,fields,sizeof fields,work,sizeof work)!=ASWF8_E_ARG) return 5;
  r.d_us=1000000;
  if(aswf8_close(&w)) return 6;
  memset(&w,0,sizeof w);
  f=fopen(argv[1],"r+b");
  if(!f) return 7;
  int rc=aswf8_resume(&w,f,&history,&scratch,sync_test,NULL);
  if(rc) { fprintf(stderr,"resume rc %d\n",rc); return 7; }
  if(aswf8_append_fields(&w,&r,fields,sizeof fields,work,sizeof work)) return 8;
  return aswf8_close(&w) ? 9 : 0;
}
