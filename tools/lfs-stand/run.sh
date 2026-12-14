#!/bin/sh
# Linux/WSL + gcc. LittleFS runs on a private RAM device.
set -eu
cd "$(dirname "$0")"
mkdir -p out build
gcc -O2 -Wall -Wextra -Werror -Ilittlefs -I. -c lfs_bench.c -o build/bench.o
sdk=../../aswf/sdk/c
gcc -std=c99 -O2 -Wall -Wextra -Werror -I"$sdk" -include shim.h \
    -c "$sdk/aswf7_writer.c" -o build/writer.o
gcc -std=c99 -O2 -Wall -Wextra -Werror -I"$sdk" -include shim.h \
    -c "$sdk/aswf7_resume.c" -o build/resume.o
for v in head ckpa; do
    mask=15; if [ "$v" = ckpa ]; then mask=31; fi
    gcc -std=c99 -O2 -Wall -Wextra -Werror -I. -include shim.h \
        -DASWF7_BENCH_MASK=$mask -c writer_adapter.c -o "build/a_$v.o"
    gcc -O2 -DLFS_NO_DEBUG -DLFS_NO_WARN -Ilittlefs -I. build/bench.o \
        littlefs/lfs.c littlefs/lfs_util.c build/writer.o build/resume.o "build/a_$v.o" -o "build/bench_$v"
done

gcc -std=c99 -O2 -Wall -Wextra -Werror -Werror=frame-larger-than=3584 check_resume.c writer_adapter.c "$sdk/aswf7_writer.c" -o build/check_resume
fixtures=$(mktemp -d out/fixtures.XXXXXX)
(cd "$fixtures" && ../../build/check_resume)
echo "Ordinary files for cross-reading: $fixtures"
# Regression controls: each deliberately broken writer must fail check_resume.
for fault in wrap state generation fullcycle; do
    case "$fault" in
        fullcycle) sed 's/if (count == (UINT64_C(1) << 32))/if (0)/' "$sdk/aswf7_writer.c" > build/mutated.c ;;
        wrap) sed '/if (w->count > 0) {/a\        if (w->last_seq == UINT32_MAX) return ASWF7_E_ARG;' "$sdk/aswf7_writer.c" > build/mutated.c ;;
        state) sed 's/first_seq <= last_seq ? 1u : 2u/1u/' "$sdk/aswf7_writer.c" > build/mutated.c ;;
        generation) sed 's/if (w->generation >= INT64_MAX) return ASWF7_E_UNSUPPORTED;/if (0) return ASWF7_E_UNSUPPORTED;/' "$sdk/aswf7_writer.c" > build/mutated.c ;;
    esac
    gcc -std=c99 -O2 -Wall -Wextra -Werror -I"$sdk" check_resume.c writer_adapter.c build/mutated.c -o build/mutated
    controls=$(mktemp -d out/control.XXXXXX)
    if (cd "$controls" && ../../build/mutated) > "out/control-$fault.txt" 2>&1; then
        echo "FAIL survived regression mutation: $fault" >&2
        exit 1
    fi
    grep -q '^FAIL ' "out/control-$fault.txt"
done


expect() {
    grep -Eq "$2" "$1" || { echo "FAIL $1: missing $2" >&2; exit 1; }
}
for payload in 526 3395; do
    for k in 0 1; do
        n=512; if [ "$k" = 1 ]; then n=600; fi
        log="out/reboot-$payload-$k.txt"
        build/bench_ckpa reboot "payload=$payload" rows=600 "k=$k" > "$log"
        expect "$log" "^REBOOT,boot=0,rows=$n,closed=0$"
        expect "$log" "^REBOOT,boot=1,rows=$((n+1)),closed=1$"
    done
done
limit() {
    # writer P free rows persisted_bytes erases max_erases_per_append
    log="out/$1_p$2_free$3.txt"
    "build/bench_$1" run "payload=$2" "free=$3" > "$log" 2>&1
    blocks=$(($3 / 4096))
    if [ "$3" = 0 ]; then blocks=3038; fi
    expect "$log" "^CFG,free_blocks=$blocks,"
    if [ "$1" = head ]; then op=sync; else op=write; fi
    expect "$log" "^ERR,stage=append,rc=-[23],lfs_err=-28,op=$op,rows_ok=$4,"
    expect "$log" "^PERSIST,size=$5,"
    expect "$log" "^TOTAL,rows=$4,file_bytes=[0-9]+,erase_blk=$6,prog_B=[0-9]+,max_append_erase_blk=$7,.*violations=0$"
    grep -E '^(CFG|ERR|TOTAL|PERSIST),' "$log"
}
# P is the G64 payload. Each complete row is 48 + P bytes.
limit head 526  11063296 9728  5588315  28051 1333
limit ckpa 526  11063296 19208 11032839 2855 3
limit head 3395 11063296 1792  6170951  7239 1294
limit ckpa 3395 11063296 3205  10579107 2725 3
limit head 526  0        11008 6323575  35587 1511
limit ckpa 526  0        21605 12356739 3210 3
limit head 3395 0        2048  7052467  9086 1511
limit ckpa 3395 0        3605  12342235 3066 3
limit head 3395 7688192  1280  4407919  4040 865

for p in 526 3395; do
    closed="out/ckpa_p${p}_close600.txt"
    cut="out/ckpa_p${p}_cut600.txt"
    build/bench_ckpa run "payload=$p" rows=600 > "$closed" 2>&1
    build/bench_ckpa cut "payload=$p" rows=600 > "$cut" 2>&1
    expect "$closed" '^CLOSE,rc=0,lfs_err=0,erase_blk=1,'
    expect "$closed" "^PERSIST,size=$((415+32+2*156+600*(48+p)+124))$"
    expect "$cut" "^PERSIST,size=$((415+32+156+512*(48+p)+48)),"
    expect "$cut" '^TOTAL,rows=600,.*violations=0$'
    grep -E '^(CLOSE|TOTAL|PERSIST),' "$closed" "$cut"
done

# The last append that fits need not leave room for the closing pair.
build/bench_ckpa run payload=526 rows=19207 > out/close19207.txt 2>&1
expect out/close19207.txt '^PERSIST,size=11037089$'
if build/bench_ckpa run payload=526 rows=19208 > out/close19208.txt 2>&1; then
    echo "FAIL unexpected close at 19208" >&2
    exit 1
fi
expect out/close19208.txt '^CLOSE,rc=-2,lfs_err=-28,'
expect out/close19208.txt '^PERSIST,size=11037615,'
build/bench_head thr > out/threshold.txt 2>&1
expect out/threshold.txt '^THR,free_target=11063296,max_ok=5518828,min_fail=5518829$'

# These controls deliberately violate the format or the medium model.
build/bench_head run payload=526 rows=1024 slot=head > out/head.txt 2>&1
expect out/head.txt '^TOTAL,rows=1024,file_bytes=[0-9]+,erase_blk=654,'
# The writer now detects a redirected or missing slot after the first flush.
for slot in end none; do
    if build/bench_head run payload=526 rows=1024 "slot=$slot" > "out/$slot.txt" 2>&1; then
        echo "FAIL undetected slot=$slot" >&2
        exit 1
    fi
    expect "out/$slot.txt" '^ERR,stage=append,rc=-2,lfs_err=0,op=-,rows_ok=256,'
done
expect out/end.txt  '^PERSIST,size=147439,slot_g0=0,slot_g1=0$'
expect out/none.txt '^PERSIST,size=147391,slot_g0=0,slot_g1=0$'
for flag in 0 1; do
    build/bench_head cut payload=526 rows=600 "nosync=$flag" > "out/nosync$flag.txt" 2>&1
    build/bench_head run payload=526 rows=4096 free=0 "noerase=$flag" > "out/noerase$flag.txt" 2>&1
done
expect out/nosync0.txt '^PERSIST,size=294443,'
expect out/nosync1.txt '^PERSIST,size=0,'
expect out/noerase0.txt '^TOTAL,.*violations=0$'
expect out/noerase1.txt '^TOTAL,.*violations=24163$'
echo 'PASS LittleFS limits, close, cut, threshold, controls'
