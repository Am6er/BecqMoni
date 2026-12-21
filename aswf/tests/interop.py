"""Verify installed SDK consumers. Invoked from verify-sdk.ps1."""
import argparse
from contextlib import contextmanager
from hashlib import sha256
import os
from pathlib import Path
import subprocess
from struct import pack, pack_into, unpack_from
from zlib import crc32
import sys
import tempfile
import uuid

from aswf import AswfReader, AswfWriter

ROOT = Path(__file__).resolve().parents[1]
# Use the original reference writer for independent positive and negative fixtures.
sys.path.insert(0, str(ROOT))
from verify import DEMO, EMPTY, FULL, MIDDLE, SAMPLES, check, fixtures, invoke

SDK_FULL = "rows=3 total=4294967347"
SDK_MIDDLE = "rows=2 total=4294967339"
SDK_ROW = "rows=1 total=4294967297"


def check_content(path):
    with AswfReader(path) as src:
        check(src.metadata.get("title") == "SDK" and src.metadata["kind"] == "export"
              and src.metadata["source"] == "native", "wrong header")
        check(src.baseline == (17, 0, 0, 0, 0) and src.baseline_type == 1, "wrong baseline")
        rows = list(src.read_all())
        check(len(rows) == 3, "missing row")
        for i, row in enumerate(rows):
            check((row.session, row.sequence, row.duration_us, row.end_ticks) ==
                  (7, i, 1000000, (i+1)*10000000), f"wrong timing/identity #{i}")
        check([r.grid for r in rows] == [0, 1, 255], "wrong grids")
        check([r.calibration for r in rows] == [(0, 3), (1, 2.5), (0.25, 4)], "wrong calibration")
        check([r.counts for r in rows] == [[1, 0, 3, 4, 0], [0, 4294967295, 2], [0]*64+[42]],
              "wrong channel values")
        check(rows[0].temperature == 21.5 and rows[2].telemetry["org.example.pressure.v1"] ==
              {"value": 101325, "unit": "Pa"}, "wrong sensors")


def check_copy(source, target):
    with AswfReader(source) as a, AswfReader(target) as b:
        for key in ("channels", "minor", "mask", "metadata_json", "baseline_type", "baseline", "count"):
            check(getattr(a, key) == getattr(b, key), f"{target}: different {key}")
        for old, new in zip(a, b):
            # Writers may choose different lossless encodings of the same channels.
            old.code = new.code = None
            check(old == new, f"{target}: different row {old.index}")


def invalid_rows(folder):
    """Preserve the checksums so these exercise the decoder, not just CRC rejection."""
    results = []
    def mutate(name, source, i, update):
        data = bytearray(source.read_bytes())
        index = unpack_from("<Q", data, len(data)-24)[0]
        start = unpack_from("<Q", data, index+i*8)[0]
        size = unpack_from("<I", data, start+4)[0]
        end = start+size-4
        update(data, start)
        pack_into("<I", data, end, crc32(data[start:end]))
        file = folder/(name+".aswf")
        file.write_bytes(data)
        results.append(file)
    mutate("reserved_code", DEMO, 0, lambda b, p: pack_into("B", b, p+40, 17))
    mutate("bad_grid", DEMO, 0, lambda b, p: pack_into("B", b, p+41, 12))
    mutate("missing_inline", DEMO, 0, lambda b, p: pack_into("B", b, p+41, 255))
    mutate("unexpected_inline", DEMO, 6, lambda b, p: pack_into("B", b, p+41, 0))
    mutate("unordered", DEMO, 0, lambda b, p: pack_into("<H", b, p+52, 2))
    mutate("undeclared", DEMO, 0, lambda b, p: pack_into("<H", b, p+52, 16501))
    mutate("invalid_payload", DEMO, 0, lambda b, p: pack_into("<H", b, p+42, 0xffff))
    mutate("bad_padding", SAMPLES/"sample.aswf", 0, lambda b, p: pack_into("B", b, p+47, 0xf0))
    mutate("conflict", DEMO, 1, lambda b, p: pack_into("<I", b, p+36, 0))
    # The first demo row has code 0 and begins with a four-byte temperature TLV.
    mutate("temperature_nan", DEMO, 0, lambda b, p: pack_into("<f", b, p+48, float("nan")))
    mutate("negative_dose", DEMO, 0, lambda b, p: pack_into("<HHf", b, p+44, 2, 4, -1.0))
    # Header edits have the same encoded length so the offsets remain valid.
    for name, old, new in [
        ("declared_sensor", b"org.example.humidity.v1", b"org.example.pressure.v1"),
        ("duplicate_key", b'"title":"SDK"', b'"kind":"x"'),
        ("grid_key", b'"1":{"channels"', b'"x":{"channels"'),
        ("float_channels", b'"channels":3,"calibration":[1.0,', b'"channels":3.0,"calibration":[1,'),
        ("lone_surrogate", b'"title":"SDK"', br'"k":"\ud800"'),
    ]:
        source = DEMO if name == "declared_sensor" else SAMPLES/"sdk.aswf"
        data = bytearray(source.read_bytes())
        size = unpack_from("<I", data, 8)[0]
        header = data[32:32+size]
        check(header.count(old) == 1 and len(new) <= len(old), name)
        data[32:32+size] = header.replace(old, new.ljust(len(old)))
        h = crc32(data[:28]+data[32:32+size])
        pack_into("<I", data, 28, h)
        pack_into("<I", data, len(data)-12, h)
        pack_into("<I", data, len(data)-4, crc32(data[-40:-4]))
        path = folder/(name+".aswf")
        path.write_bytes(data)
        results.append(path)
    return results


def live_corruption_cases(original):
    """Corrupt structural fields while repairing local CRCs."""
    a = 32 + unpack_from("<I", original, 8)[0]
    h = a+48  # 513 rows, generation 3
    block = unpack_from("<Q", original, h+32)[0]
    first = a+96
    def changed(start, crc_offset, field, value):
        data = bytearray(original)
        pack_into("<Q", data, start+field, value)
        pack_into("<I", data, start+crc_offset, crc32(data[start:start+crc_offset]))
        return data
    yield "wrong-slot", changed(h, 44, 8, 4)
    yield "past-eof", changed(h, 44, 24, len(original)+1)
    yield "wrong-count", changed(h, 44, 16, 512)
    yield "wrong-link", changed(block, 28, 20, first+1)
    yield "loop", changed(block, 28, 12, block)
    # Alter just the last row sequence to repeat a previously committed ID.
    data = bytearray(original)
    image = block + 32
    length = unpack_from("<I", original, image+4)[0]
    row = image + length
    yield "snapshot-number", changed(image, length-4, 12, 17)
    yield "snapshot-position", changed(image, length-4, 28, first)
    pack_into("<I", data, row+36, 1)
    end = unpack_from("<Q", data, h+24)[0]
    pack_into("<I", data, end-4, crc32(data[row:end-4]))
    yield "duplicate", data
    yield "state-truncated", original[:-1]
    yield "state-excess", original + b"!"
    yield "wrong-generation", changed(end, len(original)-end-4, 12, 1)
    yield "wrong-last-sequence", changed(end, len(original)-end-4, 44, 1 | (511 << 32))
    # Keep the number of used identities but shift the range above the latest row.
    yield "state-interval", changed(end, len(original)-end-4, 64, 514 | (1026 << 32))
    data = bytearray(original)
    data[a+44] ^= 1
    data[a+48+44] ^= 1
    yield "both-slots", data


def verify_segment_state(programs, path):
    # The only row in the last block still matches. Corrupt just the
    # historical segment summary and recompute its length and checksum.
    with AswfWriter.create_live(path, 2, metadata={"kind": "segment"}) as writer:
        for i in range(257):
            writer.write([1, 0], session=1, sequence=i)
    original = path.read_bytes()
    end = len(original) - 76
    check(original[end:end+4] == b"STA7", "unexpected segment summary")
    bad = bytearray(original[:end+60])
    bad.extend(pack("<IIIIII", 0, 0, 255, 1, 256, 256))
    pack_into("<I", bad, end+4, 88)
    pack_into("<I", bad, end+52, 2)
    bad.extend(pack("<I", crc32(bad[end:])))
    for program in programs.values():
        path.write_bytes(original)
        invoke(program, "resume", path)
        invoke(program, "read", path, expected="rows=258 total=258")
        path.write_bytes(bad)
        invoke(program, "resume", path, reject=True)
        check(path.read_bytes() == bad, "invalid segment summary modified")
    path.unlink()


def verify_crash_state(programs, path):
    # The long-lived sensor table forces a compact snapshot in block 2.
    # Record one more full block so the recovery anchor itself is a DIF7.
    writer = AswfWriter.create_live(path, 2, metadata={"kind": "stitched"})
    for i in range(769):
        if i == 0:
            writer.write([1, 0], sequence=i, telemetry={
                "org.example.temperature": {"value": 20, "unit": "°C"}})
        else:
            writer.write([1, 0], sequence=i)
    writer.abort()
    data = path.read_bytes()
    a = 32 + unpack_from("<I", data, 8)[0]
    end, block2 = unpack_from("<QQ", data, a+48+24)
    diff = block2+32
    check(data[diff:diff+4] == data[end+32:end+36] == b"DIF7", "missing compact states")
    length = unpack_from("<I", data, diff+4)[0]
    base = unpack_from("<Q", data, diff+60)[0]
    check(data[base+32:base+36] == b"STA7", "invalid full-state reference")
    for program in programs.values():
        for raw, rows in ((data+b"ROW7", 769), (data[:end+32+length//2], 768)):
            path.write_bytes(raw)
            invoke(program, "recover", path)
            invoke(program, "read", path, expected=f"rows={rows} total={rows}")
            with AswfReader(path) as r:
                check(r.verify() == rows, "recovered DIF7")
        for field in (8, 12, 60, 68, 72, length-8):
            bad = bytearray(data)
            bad[diff+field] ^= 1
            pack_into("<I", bad, diff+length-4, crc32(bad[diff:diff+length-4]))
            path.write_bytes(bad)
            invoke(program, "recover", path, reject=True)
            check(path.read_bytes() == bad, "damaged difference was removed")
        bad = bytearray(data[:end+32+length//2])
        bad[-1] ^= 1
        path.write_bytes(bad)
        invoke(program, "recover", path, reject=True)
        check(path.read_bytes() == bad, "altered partial state was removed")
        bad = bytearray(data)
        bad[base+32+60] ^= 1
        path.write_bytes(bad)
        invoke(program, "recover", path, reject=True)
        check(path.read_bytes() == bad, "bad reference was accepted")
        # A bad historical row is detected by full verification only.
        old = bytearray(data)
        old[a+96+32+44] ^= 1
        path.write_bytes(old)
        invoke(program, "recover", path)
        invoke(program, "read", path, reject=True)
        check(path.read_bytes()[a+96:len(old)] == old[a+96:], "old bytes modified")
    path.unlink()


def verify_long_recovery(programs, path):
    # Simulate both slots lagging behind data that made it to the medium.
    writer = AswfWriter.create_live(path, 2)
    header = path.read_bytes()
    for i in range(513):
        writer.write([1, 0], sequence=i)
    writer.abort()
    data = path.read_bytes()
    end = unpack_from("<Q", data, len(header)-96+24)[0]  # 512th row
    stale = header + data[len(header):]
    damaged = bytearray(stale)
    damaged[-1] ^= 1  # CRC of the complete 513th row

    def bad_length(raw, fragment):
        buf = bytearray(raw)
        last = buf.rindex(b"ROW7")
        buf[last+4] ^= 128
        return buf + fragment

    for program in programs.values():
        for raw, n, stop in ((stale[:end+10], 512, end),
                             (stale, 513, len(stale)),
                             (stale+b"ROW7", 513, len(stale))):
            path.write_bytes(raw)
            invoke(program, "recover", path)
            check(path.read_bytes()[len(header):stop] == stale[len(header):stop],
                  "recovery changed valid rows")
            invoke(program, "read", path, expected=f"rows={n} total={n}")
        for bad in (damaged, bad_length(stale, b"R"), bad_length(stale, b"ROW7"),
                    bad_length(stale[:end], b"BL"), bad_length(stale, b"STA7")):
            path.write_bytes(bad)
            invoke(program, "recover", path, reject=True)
            check(path.read_bytes() == bad, "corrupt full row was truncated")
    path.unlink()


def verify_demo(programs, files):
    # All SDKs must reproduce the canonical live recording byte for byte.
    golden = (SAMPLES/"live.aswf").read_bytes()
    check(sha256(golden).hexdigest() == "2bf41b9d6f41de26be6f2df75a586a30d9acce080d8c74acb8078e089b140506",
          "live demo hash")
    with AswfReader(SAMPLES/"live.aswf") as reader:
        check(reader.verify() == 513 and reader.is_complete and reader.mask == 15, "live demo")
        rows = list(reader.iter_slice(0, 5))
        check([r.code for r in rows] == [0, 1, 2, 4, 64], "live demo codecs")
        for r, value in zip(rows, (0, 255, 65535, 0xffffffff)):
            check(list(r.counts) == [value]*1033, "live demo raw counts")
        expected = [v for v in (1, 3, 15, 255, 65535, 0xffffffff) for _ in range(64)] + [0]*649
        expected[384:392] = [0xffffffff]+[1]*7
        expected[448:457] = [0xffffffff]+[1]*8
        expected[-9:] = [1]*9
        check(list(rows[4].counts) == expected, "G64 groups, sparse fallback or padding")
        # A second read must not disturb a suspended traversal or a returned spectrum.
        it = reader.iter_slice(254, 259)
        first = next(it)
        check(reader.read_row(3).counts[-1] == 0xffffffff and first.counts[7] == 1
              and [r.index for r in it] == [255, 256, 257, 258], "interleaved demo slice")
    for name, program in programs.items():
        path = files/(name+".demo")
        invoke(program, "demo", path)
        check(path.read_bytes() == golden, name+" changed live demo bytes")
        invoke(program, "slice", path, 255, 258, expected="rows=3 total=3")
        invoke(program, "slice", path, 510, 513, expected="rows=3 total=3")
    print("PASS live demo: 513 rows, all codecs, byte-identical across desktop packages", flush=True)


def verify_live(programs, files):
    """Use a different process to read and then extend each new recording."""
    for name, program in programs.items():
        path = files/(name+".live")
        invoke(program, "live", path)
        with AswfReader(path) as reader:
            check(reader.is_complete and reader.mask == 15 and reader.minor == 4, "live profile")
            check(len(reader) == 513 and reader.verify() == 513, "live row count")
        for peer, consumer in programs.items():
            invoke(consumer, "read", path, expected="rows=513 total=513")
            invoke(consumer, "peek", path, expected="visible=513 closed=1")
            trial = files/(name+"-"+peer+".aswf")
            original = path.read_bytes()
            trial.write_bytes(original)
            invoke(consumer, "resume", trial)
            start = 32 + unpack_from("<I", original, 8)[0] + 96
            end = unpack_from("<Q", original, start-48+24)[0]
            check(original[end:end+4] == b"STA7", "missing writer state")
            check(trial.read_bytes()[start:end] == original[start:end], "old blocks changed")
            invoke(program, "read", trial, expected="rows=514 total=514")
            trial.unlink()

    verify_segment_state(programs, files/"segment.aswf")
    verify_crash_state(programs, files/"compact.aswf")
    verify_long_recovery(programs, files/"long-recovery.aswf")
    path = files/"observed.aswf"
    # Continue a recorder whose session and counters do not match physical
    # indices. Preserve the baseline, per-row scale and original diagnostics.
    diagnostic = pack("<HHI", 0x10, 2, 9)
    with AswfWriter.create_live(path, 2, metadata={"kind": "stitched", "serial": "test"},
                                calibration=[0, 3], baseline=[0.25, 4], baseline_type=2) as w:
        w.write([3, 0], session=5, sequence=14, fields={4: diagnostic},
                telemetry={"org.example.\U00010000": {"unit": "°C", "value": 21},
                           "org.example.\ue000": {"unit": "м", "value": 15}})
        w.write([2, 0], session=17, sequence=0xffffffff, grid=255, calibration=[1, 4])
    initial = path.read_bytes()
    for program in programs.values():
        path.write_bytes(initial)
        invoke(program, "resume", path)
        with AswfReader(path) as r:
            rows = list(r.read_all())
            check(r.baseline == (0.25, 4) and r.metadata["serial"] == "test", "baseline or device")
            check([row.calibration for row in rows] == [(0, 3), (1, 4), (0, 3)], "live grids")
            check(rows[0].fields[4] == diagnostic, "live diagnostics")
            check((rows[2].session, rows[2].sequence) == (17, 0), "resumed session or wrap")
    original = (files/"csharp.live").read_bytes()
    # Remove the two inline snapshots from the 513-row fixture. The three
    # block links still point at the same first and second block addresses.
    a = 32 + unpack_from("<I", original, 8)[0]
    e, block2 = unpack_from("<QQ", original, a+48+24)
    block1 = unpack_from("<Q", original, block2+12)[0]
    for mask, minor in ((3, 2), (7, 3)):
        legacy = bytearray(original[:e] if mask == 3 else original)
        for block in (block2, block1):
            check(legacy[block+32:block+36] == b"STA7", "legacy fixture state")
            del legacy[block+32:block+32+76]
        pack_into("<H", legacy, 6, minor)
        pack_into("<I", legacy, 16, mask)
        h = crc32(legacy[:28] + legacy[32:a])
        pack_into("<I", legacy, 28, h)
        for pos in (a, a+48):
            end = unpack_from("<Q", legacy, pos+24)[0]
            pack_into("<QQI", legacy, pos+24, end-76*(1 if pos == a else 2),
                      block1 if pos == a else block2-76, h)
            pack_into("<I", legacy, pos+44, crc32(legacy[pos:pos+44]))
        if mask == 7:
            trailer = e-152
            pack_into("<I", legacy, trailer+8, h)
            pack_into("<QQ", legacy, trailer+28, trailer, block2-76)
            pack_into("<I", legacy, len(legacy)-4, crc32(legacy[trailer:-4]))
        for program in programs.values():
            path.write_bytes(legacy)
            invoke(program, "read", path, expected="rows=513 total=513")
            invoke(program, "recover", path)
            check(path.read_bytes() == legacy, "closed legacy file modified")
            invoke(program, "resume", path)
            invoke(program, "read", path, expected="rows=514 total=514")
    for case, bad in live_corruption_cases(original):
        path.write_bytes(bad)
        for program in programs.values():
            invoke(program, "read", path, reject=True)
            invoke(program, "resume", path, reject=True)
            invoke(program, "recover", path, reject=True)
            check(path.read_bytes() == bad, f"unsafe repair of {case}")
    path.unlink()
    # The producer runs in a separate process, answers through pipes, and
    # exits without __exit__, close or any clean shutdown handler.
    child = """
import os, sys
from aswf import AswfWriter
w = AswfWriter.create_live(sys.argv[1], 2)
for i in range(257):
    w.write([1, 0], sequence=i)
print("ready", flush=True)
if sys.stdin.readline().strip() != "continue":
    os._exit(2)
w.write([1, 0], sequence=257)
os._exit(0)
"""
    with subprocess.Popen([sys.executable, "-I", "-B", "-c", child, path],
                          stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True) as producer:
        try:
            check(producer.stdout.readline().strip() == "ready", "producer failed")
            with AswfReader.open_live(path) as old:
                for program in programs.values():
                    invoke(program, "peek", path, expected="visible=257 closed=0")
                    invoke(program, "read", path, reject=True)
                    invoke(program, "recover", path, reject=True)
                producer.communicate("continue\n", timeout=30)
                check(producer.returncode == 0, "producer exit")
                check(len(old) == 257 and old[256].index == 256, "mutable snapshot")
        finally:
            if producer.poll() is None:
                producer.kill()
    unclosed = path.read_bytes()
    for program in programs.values():
        path.write_bytes(unclosed)
        invoke(program, "peek", path, expected="visible=258 closed=0")
        invoke(program, "recover", path)
        invoke(program, "read", path, expected="rows=258 total=258")
    closed = path.read_bytes()
    # Recovery closed generation 2 at the end of row 257. Reproduce the
    # actual crash boundaries with and without the old writer trailer.
    a = 32 + unpack_from("<I", closed, 8)[0]
    closed_end = unpack_from("<Q", closed, a+24)[0]
    check(closed[closed_end:closed_end+4] == b"STA7", "missing state after recovery")
    opened = bytearray(closed)
    opened[a+48:a+96] = opened[a:a+48]
    pack_into("<IQ", opened, a+48+4, 0, 3)
    pack_into("<I", opened, a+48+44, crc32(opened[a+48:a+48+44]))
    path.write_bytes(closed)
    with AswfWriter.resume(path) as writer:
        writer.write([1, 0], sequence=258)
        writer.abort()
    stale = bytearray(path.read_bytes())
    stale[a+48+44] ^= 1
    for program in programs.values():
        path.write_bytes(closed)
        invoke(program, "recover", path)
        check(path.read_bytes() == closed, "recovery changed valid closed data")
        for damaged in (stale[:closed_end+4], stale[:closed_end+12], stale + b"STA7"):
            path.write_bytes(damaged)
            invoke(program, "recover", path, reject=True)
            check(path.read_bytes() == damaged, "ambiguous successor to a stale slot was removed")
        path.write_bytes(stale)
        invoke(program, "resume", path, reject=True)
        invoke(program, "recover", path)
        invoke(program, "read", path, expected="rows=259 total=259")
        for torn in (opened, opened[:closed_end], opened[:closed_end] + b"ROW7",
                     unclosed + closed[closed_end:closed_end+17], unclosed + closed[closed_end:]):
            path.write_bytes(torn)
            invoke(program, "resume", path, reject=True)
            check(path.read_bytes() == torn, "resume modified torn data")
            invoke(program, "recover", path)
            invoke(program, "read", path, expected="rows=258 total=258")
        for suffix in (b"ROW7" + bytes([255, 255, 255]), b"ROW7" + bytes(3)):
            bad = opened[:closed_end] + suffix
            path.write_bytes(bad)
            invoke(program, "recover", path, reject=True)
            check(path.read_bytes() == bad, "impossible partial length removed")
        bad = bytearray(opened)
        bad[-1] ^= 1
        path.write_bytes(bad)
        invoke(program, "recover", path, reject=True)
        check(path.read_bytes() == bad, "damaged state silently discarded")
        bad = bytearray(unclosed)
        # 256 committed rows, then BLK7 and two rows. A corrupted size in
        # row 256 must not turn row 257 into supposedly disposable bytes.
        a = 32 + unpack_from("<I", bad, 8)[0]
        end = unpack_from("<Q", bad, a+48+24)[0]
        row_at = end + 32 + unpack_from("<I", bad, end+36)[0]
        pack_into("<I", bad, row_at+4, 9000)
        path.write_bytes(bad)
        invoke(program, "recover", path, reject=True)
        check(path.read_bytes() == bad, "later valid row lost")
        # The row claims more bytes than remain, but its own TLVs cannot
        # fit even in that declared length. This is not a valid torn prefix.
        bad = bytearray(unclosed)
        del bad[row_at+48:]
        pack_into("<I", bad, row_at+4, 60)
        pack_into("<H", bad, row_at+42, 30)
        path.write_bytes(bad)
        invoke(program, "recover", path, reject=True)
        check(path.read_bytes() == bad, "invalid field length was truncated")
        bad = bytearray(unclosed[:end+32])
        bad[a+48+44] ^= 1
        path.write_bytes(bad)
        invoke(program, "recover", path)
        invoke(program, "read", path, expected="rows=256 total=256")
        check(path.read_bytes()[a+96:end] == unclosed[a+96:end], "valid rows lost after slot failure")
        bad = bytearray(unclosed)
        last = row_at + unpack_from("<I", bad, row_at+4)[0]
        pack_into("<I", bad, last+4, len(bad)-last+2)
        path.write_bytes(bad)
        invoke(program, "recover", path, reject=True)
        check(path.read_bytes() == bad, "damaged length silently lost last row")
        bad = bytearray(closed)
        bad[len(unclosed)-1] ^= 1
        path.write_bytes(bad)
        invoke(program, "recover", path, reject=True)
        check(path.read_bytes() == bad, "damaged row was truncated")
    path.unlink()
    print("PASS live snapshots, writer exclusion, recovery and cross-SDK resume", flush=True)


@contextmanager
def android_consumer(build, serial):
    """Run the same cases against the D8-compiled AAR on ART, with private files."""
    adb = [str(Path(os.environ["LOCALAPPDATA"])/"Android/Sdk/platform-tools/adb.exe"), "-s", serial]
    remote = "/data/local/tmp/aswf31_" + uuid.uuid4().hex

    def transfer(*args):
        subprocess.run([*adb, *args], check=True, stdout=subprocess.DEVNULL, timeout=60)

    def run(action, path, *args, **kwargs):
        # Never pass a host path through the device shell.
        name = remote + "/test.aswf"
        if action != "live31":
            transfer("push", path, name)
        invoke([*adb, "shell", "dalvikvm", "-Xmx64m", "-cp", remote+"/app.jar", "Example"],
               action, name, *args, **kwargs)
        if action in ("live31", "resume", "recover"):
            transfer("pull", name, path)
        transfer("shell", "rm", "-f", name)

    transfer("shell", "mkdir", remote)
    try:
        transfer("push", build/"android/app.jar", remote+"/app.jar")
        yield run
    finally:
        transfer("shell", "rm", "-f", remote+"/test.aswf", remote+"/app.jar")
        transfer("shell", "rmdir", remote)


def metadata_cases():
    """Independent OPEN records. No closing pair can hide a header validation gap."""
    def image(extra, kind="segment", source="native"):
        raw = ('{"kind":"%s","source":"%s","record_id":"%s",%s}' %
               (kind, source, "a"*32, extra)).encode()
        head = pack("<4sHHIHBBIII", b"ASW7", 7, 4, len(raw), 2, 0, 0, 31, 0, 0)
        h = crc32(head+raw)
        slot = pack("<4sIQQQQI", b"CKP7", 0, 0, 0, 128+len(raw), 0, h)
        return head+pack("<I", h)+raw+slot+pack("<I", crc32(slot))+bytes(48)

    yield "limits", image('"base_us":"18446744073709551615","start":"-9223372036854775807",'
                          '"x":' + "["*15 + "0" + "]"*15), True
    yield "recovered", image('"recovered":true,"recovery_reason":"truncated"', "export"), True
    for extra in ('"base_us":"-1"', '"base_us":"18446744073709551616"', '"start":"-0"',
                  '"start":"-9223372036854775808"', '"base_us":"01"', '"start":"+1"',
                  '"recovered":true,"recovery_reason":"wrong kind"', '"recovery_reason":"x"',
                  '"aswt_hex":"00"', '"fields":{"16384":"x","32767":"x"}',
                  '"fields":{"016384":"x"}', '"x":' + "["*16 + "0" + "]"*16):
        yield extra, image(extra), False
    yield "empty reason", image('"recovered":true,"recovery_reason":""', "export"), False
    yield "missing ASWT", image('"title":"x"', "export", "aswf6"), False
    yield "bad ASWT", image('"aswt_hex":"' + "0"*128 + '"', "export", "aswf6"), False


def verify_metadata(name, run, path):
    for case, raw, valid in metadata_cases():
        path.write_bytes(raw)
        run("recover", path, reject=not valid)
        if valid:
            check(path.read_bytes().startswith(raw+b"STA7"), name+" valid header: "+case)
        else:
            check(path.read_bytes() == raw, name+" changed invalid header: "+case)
    path.unlink()
    with AswfWriter.create_append_only(path, 2, metadata={
            "kind": "segment", "source": "native", "fields": {"32767": "org.example.humidity.v1"}}) as w:
        w.write([1, 0], fields={32767: pack("<H", 10000)})
    raw = path.read_bytes()
    run("resume", path)
    check(path.read_bytes().startswith(raw+b"ROW7"), name+" humidity limit")
    at = raw.index(b"ROW7")
    end = at + unpack_from("<I", raw, at+4)[0]
    bad = bytearray(raw[:end])
    pack_into("<H", bad, end-6, 10001)
    pack_into("<I", bad, end-4, crc32(bad[at:end-4]))
    path.write_bytes(bad)
    run("recover", path, reject=True)
    check(path.read_bytes() == bad, name+" accepted humidity above 100%")


def verify_append_only(programs, folder, device_fixture=None):
    """Verify every ordered producer / appender pair, including self-resume."""
    for name, create in programs.items():
        path = folder/(name+".31")
        create("live31", path)
        before = path.read_bytes()
        with AswfReader(path) as reader:
            check(reader.mask == 31 and reader.minor == 4 and reader.verify() == 256, name+" profile")
            check(reader.metadata["kind"] == "segment" and reader.metadata["source"] == "native",
                  name+" default metadata")
        check(before[-172:-168] == b"CKP7" and before[-124:-120] == b"STA7", name+" close order")
        for peer, run in programs.items():
            label = name+" -> "+peer
            trial = folder/(name+"-"+peer+".31")
            trial.write_bytes(before)
            run("read", trial, expected="rows=256 total=256")
            run("resume", trial)
            after = trial.read_bytes()
            check(after.startswith(before+b"BLK7"), label+" changed old bytes or missed BLK7")
            create("slice", trial, 255, 257, expected="rows=2 total=2")
            run("resume", trial)
            check(trial.read_bytes().startswith(after+b"ROW7"), label+" rewrote an internal pair")
            create("read", trial, expected="rows=258 total=258")
            create("status", trial, expected="visible=258 confirmed=258 tail=0 ambiguous=0")
            with AswfReader(trial) as reader:
                check([(r.session, r.sequence, r.duration_us, list(r.counts)) for r in reader] ==
                      [(1, i, 1000000, [1, 0]) for i in range(258)], label+" data mismatch")
        print("PASS mask 31", name, "->", ", ".join(programs), flush=True)

    # A nontrivial snapshot, two identity ranges after wrap, and a double baseline.
    rich = folder/"rich.31"
    with AswfWriter.create_append_only(rich, 2, baseline=[0.25, 4], baseline_type=2) as w:
        w.write([1, 0], session=7, sequence=0xfffffffb,
                telemetry={"org.example.pressure.v1": {"unit": "Pa", "value": 21}})
        for _ in range(512):
            w.write([1, 0], duration_us=1000000)
    original = rich.read_bytes()
    check(b"DIF7" in original, "missing compact state fixture")
    # Keep a valid CRC on a publication with a false generation.
    closed = (folder/"python.31").read_bytes()
    bad = bytearray(closed)
    bad[-40] ^= 1
    pack_into("<I", bad, len(bad)-4, crc32(bad[-48:-4]))
    wide = folder/"wide.31"
    with AswfWriter.create_append_only(wide, 1024) as w:
        w.write([0]*1024, session=1, sequence=0)
    prefix = wide.read_bytes()
    # Make the same overflowing token legal inside original, then put it
    # directly in known typed fields with consistent header and CKP7 CRCs.
    meta_path = folder/"json.31"
    raw = (b'{"kind":"segment","source":"native","serial":"abc",'
           b'"original":{"nested":[1e400],"id":9007199254740993}}')
    with AswfWriter.create_append_only(meta_path, 2, metadata=raw) as w:
        w.write([1, 0])
    meta = meta_path.read_bytes()
    slots = 32 + unpack_from("<I", meta, 8)[0]
    for name, run in programs.items():
        path = folder/(name+"-tail.31")
        verify_metadata(name, run, path)
        path.write_bytes(meta)
        run("resume", path)
        check(path.read_bytes().startswith(meta+b"ROW7"), name+" changed original JSON")
        for value in (b'"abc"', b'{"nested":[1e400],"id":9007199254740993}'):
            invalid = bytearray(meta[:slots+96])
            offset = invalid.index(value)
            invalid[offset:offset+len(value)] = b"1e400".ljust(len(value))
            h = crc32(invalid[:28]+invalid[32:slots])
            pack_into("<I", invalid, 28, h)
            pack_into("<I", invalid, slots+40, h)
            pack_into("<I", invalid, slots+44, crc32(invalid[slots:slots+44]))
            path.write_bytes(invalid)
            run("status", path, reject=True)
            run("recover", path, reject=True)
            check(path.read_bytes() == invalid, name+" changed invalid metadata")
        path.write_bytes(original)
        run("slice", path, 510, 513, expected="rows=3 total=3")
        run("resume", path)
        check(path.read_bytes().startswith(original), name+" rich prefix")
        with AswfReader(path) as reader:
            last = reader.read_row(513)
            check(reader.verify() == 514 and reader.baseline == (0.25, 4) and
                  (last.session, last.sequence) == (7, 508), name+" lost state")
        # Losing the first row of a resumed block must preserve its preceding close.
        path.write_bytes(closed + (folder/"python-python.31").read_bytes()[len(closed):len(closed)+24])
        run("status", path, expected="visible=256 confirmed=256 tail=24 ambiguous=0")
        run("recover", path)
        check(path.read_bytes() == closed, name+" lost or repeated the previous close")
        for cut, visible, tail in ((-1, 256, 123), (-150, 0, 22), (-172, 0, 0)):
            path.write_bytes(closed[:cut])
            run("status", path, expected=f"visible=256 confirmed={visible} tail={tail} ambiguous=0")
            run("resume", path, reject=True)
            check(path.read_bytes() == closed[:cut], name+" modified incomplete recording")
            run("recover", path)
            check(path.read_bytes() == closed, name+" recovery did not restore exact publications")
        path.write_bytes(bad)
        run("status", path, expected="visible=256 confirmed=256 tail=124 ambiguous=1")
        for action in ("read", "resume", "recover"):
            run(action, path, reject=True)
            check(path.read_bytes() == bad, name+" damaged data changed")
        # At 1024 channels one byte cannot hold RAW, a G64 stream or any TLV.
        # A plain one-byte-per-channel payload is a positive control.
        for size in (49, 48+1024):
            tail = pack("<4sIQqQII", b"ROW7", size, 1, 0, 1000000, 1, 1)
            path.write_bytes(prefix + tail)
            run("recover", path, reject=size == 49)
            check(path.read_bytes() == (prefix+tail if size == 49 else prefix),
                  name+" unsafe partial header recovery")
        if device_fixture:
            source = device_fixture.read_bytes()
            path.write_bytes(source)
            run("read", path, expected="rows=520 total=32130")
            run("slice", path, 511, 513, expected="rows=2 total=16")
            run("resume", path, 8)
            check(path.read_bytes().startswith(source+b"ROW7"), name+" C fixture prefix")
            with AswfReader(path) as reader:
                last = reader.read_row(520)
                check(reader.verify() == 521 and (last.session, last.sequence) == (7, 515)
                      and list(last.counts) == [1]+[0]*7, name+" C fixture wrap")
    print("PASS mask 31: DIF7, sequence wrap, recovery, corruption" +
          (", C writer fixture" if device_fixture else ""), flush=True)


def verify_c_writer(programs, folder):
    """Compile the shipped C99 sources and consume fresh files with installed SDKs."""
    sys.path.insert(0, str(ROOT/"tests"))
    from test_c_writer import compile_fixture, counts
    import ckpa
    fixtures_dir = folder/"c99"
    fixtures_dir.mkdir()
    compile_fixture(ROOT/"sdk/c/aswf7_writer.c", fixtures_dir)
    from test_c_resume import compile_resume
    cold = [compile_resume(fixtures_dir)]
    def cold_check(action, path, reject=False):
        invoke(cold, "seal" if action == "recover" else action, path, reject=reject)
    verify_metadata("C99", cold_check, fixtures_dir/"metadata.31")
    for producer in programs:
        source = (folder/(producer+".31")).read_bytes()
        path = fixtures_dir/(producer+"-cold.31")
        for mode, prefix in (("resume", source), ("recover", source[:-150])):
            path.write_bytes(prefix)
            invoke(cold, mode, path)
            # Even the torn open slot must be reproduced byte for byte.
            retained = source if mode == "resume" else source[:-124]
            check(path.read_bytes().startswith(retained+b"BLK7"), producer+" cold prefix")
            invoke(cold, "noop", path)
            with AswfReader(path) as reader:
                check(reader.verify() == 257 and
                      [(r.session, r.sequence, r.duration_us, list(r.counts)) for r in reader] ==
                      [(1, i, 1000000, [1, 0]) for i in range(257)], producer+" cold data")
            for run in programs.values():
                run("read", path, expected="rows=257 total=257")
        print("PASS", producer, "-> cold C99 resume + recovery ->", ", ".join(programs), flush=True)
    for name, count in (("rich", 513), ("python-python", 258), ("json", 1)):
        source = (folder/(name+".31")).read_bytes()
        path = fixtures_dir/(name+"-rich.31")
        path.write_bytes(source)
        invoke(cold, "resume", path)
        check(path.read_bytes().startswith(source+b"ROW7"), name+" cold internal close")
        for run in programs.values():
            run("read", path, expected=f"rows={count+1} total={count+1}")
    for mask in (15, 31):
        source = (fixtures_dir/f"mask{mask}.aswf").read_bytes()
        partial = (fixtures_dir/f"partial{mask}.aswf").read_bytes()
        data = 32 + unpack_from("<I", source, 8)[0] + 96
        repaired = None
        for name, run in programs.items():
            label = f"C99 mask {mask} -> {name}"
            path = folder/(name+"-c.aswf")
            path.write_bytes(source)
            run("read", path, expected="rows=520 total=32130")
            run("slice", path, 511, 513, expected="rows=2 total=16")
            run("resume", path, 8)
            result = path.read_bytes()
            if mask == 31:
                check(result.startswith(source+b"ROW7"), label+" prior close changed")
                check(ckpa.open_reader(path, strict=True).count == 521, label+" probe")
            else:
                # The two slots and closing STA7 may change, the rows may not.
                check(result[data:len(source)-88] == source[data:-88], label+" row bytes changed")
                run("read", fixtures_dir/"compact15.aswf",
                    expected=f"rows=769 total={sum(sum(counts(i)) for i in range(769))}")
            with AswfReader(path) as reader:
                check(reader.mask == mask and reader.verify() == 521, label+" profile")
                for i, row in enumerate(reader):
                    check((row.session, row.sequence, row.duration_us) ==
                          (7, (0xfffffffb+i) & 0xffffffff, 1000000), label+" identity")
                    check(list(row.counts) == (counts(i) if i < 520 else [1]+[0]*7), label+" counts")
                    if i < 520:
                        check(row.end_ticks == (i+1)*10000000, label+" timestamp")
            path.write_bytes(partial)
            run("status", path, expected="visible=257 confirmed=256 tail=0 ambiguous=0")
            run("resume", path, 8, reject=True)
            check(path.read_bytes() == partial, label+" changed incomplete file")
            run("recover", path)
            image = path.read_bytes()
            if repaired is None:
                repaired = image
            check(image == repaired, label+" different recovery")
            if mask == 31:
                check(image.startswith(partial+b"STA7"), label+" repair rewrote prefix")
                check(ckpa.open_reader(path, strict=True).count == 257, label+" repaired probe")
            with AswfReader(path) as reader:
                check(reader.verify() == 257 and reader.mask == mask, label+" lost rows")
                check(all(list(row.counts) == counts(i) for i, row in enumerate(reader)),
                      label+" changed counts during recovery")
            print("PASS", label, "read, slice, resume, recovery", flush=True)


def verify(build, folder):
    programs = {
        "python": [sys.executable, "-I", "-B", ROOT/"examples/python/example.py"],
        "java": ["java", "-Xmx64m", "-cp", os.pathsep.join(map(str, [
            build/"classes", ROOT/"packages/java/aswf-8.0.0.jar"])), "Example"],
        "csharp": [build/"Example.exe"],
    }
    if (build/"modern/Consumer.dll").exists():
        programs["nuget"] = ["dotnet", build/"modern/Consumer.dll"]
    files = build/"files"
    files.mkdir(exist_ok=True)
    fixtures(folder, DEMO.read_bytes())
    invalid = invalid_rows(folder)
    # All six G64 bit widths, sparse escapes, non-64 tail and uint32 extremes.
    values = sum(([n]*64 for n in (1, 3, 15, 255, 65535, 4294967295)), []) + [0]*130
    values[-1] = 4294967295
    with AswfWriter(folder/"groups.aswf", len(values)) as dst:
        dst.write(values)
    for name, program in programs.items():
        path = files/(name+".aswf")
        invoke(program, "write", path)
        check_content(path)
        original = path.read_bytes()
        invoke(program, "write", path, reject=True)
        check(path.read_bytes() == original, "overwrote file")
        print(name, "write, fields and overwrite protection OK", flush=True)

    for name, program in programs.items():
        for sample in SAMPLES.glob("*.aswf"):
            target = folder/(name+"-"+sample.name)
            invoke(program, "copy", sample, target)
            check_copy(sample, target)
        for path in files.glob("*.aswf"):
            invoke(program, "read", path, expected=SDK_FULL)
            invoke(program, "slice", path, 1, 3, expected=SDK_MIDDLE)
            invoke(program, "row", path, 1, expected=SDK_ROW)
        for path, result in [(DEMO, FULL), (SAMPLES/"sample.aswf", "rows=1 total=8"),
                             (SAMPLES/"mixed.aswf", "rows=10 total=55"),
                             (folder/"empty.aswf", EMPTY), (folder/"optional.aswf", FULL),
                             (folder/"pages.aswf", "rows=8194 total=4097"),
                             (folder/"groups.aswf", f"rows=1 total={sum(values)}"),
                             (folder/"wide.aswf", "rows=1 total=274877906880")]:
            invoke(program, "read", path, expected=result)
        invoke(program, "slice", DEMO, 5, 9, expected=MIDDLE)
        invoke(program, "slice", DEMO, 16, 16, expected=EMPTY)
        invoke(program, "row", DEMO, 15, expected="rows=1 total=7680")
        for args in [("row", DEMO, -1), ("row", DEMO, 16), ("slice", DEMO, 9, 5),
                     ("slice", DEMO, 15, 17)]:
            invoke(program, *args, reject=True)
        for malformed in invalid:
            invoke(program, "read", malformed, reject=True)
        for case in ["header", "baseline", "footer", "short", "index", "index_crc",
                     "row0", "row6", "required"]:
            invoke(program, "read", folder/(case+".aswf"), reject=True)
        for case in ["row0", "index", "required"]:
            invoke(program, "slice", folder/(case+".aswf"), 5, 9, expected=MIDDLE)
        invoke(program, "slice", folder/"row6.aswf", 5, 9, reject=True)
        print(name, "read, slice, row, edge cases and corruption checks OK", flush=True)
    verify_demo(programs, files)
    verify_live(programs, files)
    return programs


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("build", type=Path)
    parser.add_argument("serial", nargs="?")
    parser.add_argument("--device-fixture", type=Path)
    parser.add_argument("--c99", action="store_true")
    args = parser.parse_args()
    build_dir = args.build.resolve()
    with tempfile.TemporaryDirectory(dir=build_dir) as tmp:
        programs = verify(build_dir, Path(tmp))
        consumers = {name: (lambda *a, cmd=cmd, **kw: invoke(cmd, *a, **kw))
                     for name, cmd in programs.items()}
        if args.serial:
            subprocess.run(["pwsh", "-NoProfile", "-File", ROOT/"tests/android.ps1",
                            "-Build", build_dir, "-Serial", args.serial], check=True)
            path = build_dir/"files/android.aswf"
            check_content(path)
            for stem in ("sample", "mixed", "demo"):
                check_copy(SAMPLES/(stem+".aswf"), build_dir/"android"/(stem+".copy"))
            for program in programs.values():
                invoke(program, "read", path, expected=SDK_FULL)
                invoke(program, "slice", path, 1, 3, expected=SDK_MIDDLE)
                invoke(program, "row", path, 1, expected=SDK_ROW)
            for program in programs.values():
                invoke(program, "read", build_dir/"files/android.live", expected="rows=513 total=513")
                invoke(program, "peek", build_dir/"files/android.live", expected="visible=513 closed=1")
            programs["android"] = None
            with android_consumer(build_dir, args.serial) as run:
                consumers["android"] = run
                verify_append_only(consumers, Path(tmp), args.device_fixture)
                if args.c99:
                    verify_c_writer(consumers, Path(tmp))
        else:
            verify_append_only(consumers, Path(tmp), args.device_fixture)
            if args.c99:
                verify_c_writer(consumers, Path(tmp))
    print(f"PASS: {len(programs)} x {len(programs)} SDK consumers (export and live)")
