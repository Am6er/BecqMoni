"""Independent ASWF and RadiaCode test input. Run in an empty scratch directory."""
import json
from pathlib import Path
import struct
import sys
import zlib


def header(with_baseline=True, **extra):
    fields = []
    offset = 0
    for name, fmt in zip(
        "spectrum duration timestamp latitude longitude dose_rate temperature "
        "rec_session row_seq row_flags sat_ch sat_lost crc32".split(),
        "HHIffffIIHHII",
    ):
        field = dict(name=name, dtype={"H": "uint16", "I": "uint32", "f": "float32"}[fmt], offset=offset)
        if name == "spectrum":
            field.update(channels=8192)
        if name == "crc32":
            field.update(algo="crc32", covers=offset)
        fields.append(field)
        offset += struct.calcsize("<" + fmt) * field.get("channels", 1)
    assert offset == 16426
    data = dict(format="atomspectra-waterfall", version=6, channels=8192,
                dtype="uint16", byte_order="little", row_stride=offset,
                row_fields=fields, compressed=False, interval_sec=1, kind="stitched",
                baseline=dict(dtype="uint32", channels=8192, byte_order="little"),
                calibration=[0, 0.5], serial="TEST")
    data.update(extra)
    if not with_baseline:
        del data["baseline"]
    prefix = b"ASWF" + struct.pack("<I", 4096)
    body = json.dumps(data, separators=(",", ":")).encode()[:-1]
    raw = body + b',"hdr_crc32":' + str(zlib.crc32(prefix + body)).encode() + b"}"
    return prefix + raw.ljust(4096, b" ") + (bytes(32768) if with_baseline else b"")


def row(seq, duration=1, peak=3, flags=0):
    data = bytearray(16426)
    struct.pack_into("<H", data, 200, peak)
    struct.pack_into("<H", data, 16382, 2)
    temp = float("nan") if seq == 0 else 21
    struct.pack_into("<HIffffIIHHI", data, 16384, duration, 1800000000 + seq,
                     0, 0, 0.125, temp, 1, seq, flags, 0, 0)
    struct.pack_into("<I", data, 16422, zlib.crc32(memoryview(data)[:16422]))
    return data


def write(name, rows, prefix):
    with Path(name + ".aswf").open("xb", buffering=2**20) as output:
        output.write(prefix)
        output.writelines(rows)


def old_header(version, stride):
    data = json.loads(header()[8:4104])
    del data["hdr_crc32"], data["kind"]
    data.update(version=version, row_stride=stride, started_at=1800000000, interval_sec=7)
    if version < 3:
        del data["baseline"], data["row_fields"]
        if version == 1:
            del data["row_stride"]
        else:
            data["row_time"] = dict(dtype="uint16", unit="sec", offset=16384)
    elif stride == 16386:
        del data["format"], data["byte_order"], data["dtype"]
        data["row_fields"] = data["row_fields"][:2]
        data["row_fields"][0]["count"] = data["row_fields"][0].pop("channels")
        data["baseline"] = dict(dtype="uint32", count=8192, offset=4104)
    elif version == 3:
        data["row_fields"] = data["row_fields"][:6]
    else:
        crc = dict(name="crc32", dtype="uint32", offset=stride - 4, covers=stride - 4, algo="crc32")
        data["row_fields"] = data["row_fields"][:6 if version == 4 else 7] + [crc]
    body = json.dumps(data).encode()
    baseline = bytes([255]) * 32768 if version >= 3 else b""
    return b"ASWF" + struct.pack("<I", 4096) + body.ljust(4096, b" ") + baseline


def legacy():
    write("v1", [row(0)[:16384], row(1)[:16384]], old_header(1, 16384))
    write("v2", [row(0, 0)[:16386], row(1, 2)[:16386]], old_header(2, 16386))
    write("v3early", (row(i, i % 3 + 1)[:16386] for i in range(260)), old_header(3, 16386))
    write("v3", [row(1)[:16402], row(2)[:16402]], old_header(3, 16402))
    payload = row(1)[:16402]
    v4 = payload + struct.pack("<I", zlib.crc32(payload))
    write("v4", [v4], old_header(4, 16406))
    write("v4bad", [bytes([v4[0] ^ 1]) + v4[1:]], old_header(4, 16406))
    payload = row(1)[:16406]
    checked = payload + struct.pack("<I", zlib.crc32(payload))
    damaged = checked.copy()
    damaged[200] ^= 1
    nominal = row(1, duration=0)[:16406]
    struct.pack_into("<I", nominal, 16386, 3)
    nominal += struct.pack("<I", zlib.crc32(nominal))
    write("v5", [checked, damaged, nominal], old_header(5, 16410))
    write("v5good", [checked, nominal], old_header(5, 16410))
    write("v5cache", [checked] * 4097, old_header(5, 16410))
    write("wrong-stride", [checked], old_header(5, 16409))


def radiacode():
    def output(name, text):
        with Path(name).open("x", encoding="utf-8-sig") as file:
            file.write(text)
    # A trimmed second row must have zeros in the tail. The baseline must never be added.
    pulses = [70000] + [0] * 1022 + [5]
    start = 1800000000000
    data = dict(spectrums=[dict(timestamp=start + 2000, collectTime=2, pulses=pulses),
                           dict(timestamp=start + 3000, collectTime=1, pulses=[3]),
                           dict(timestamp=start + 4000, collectTime=1, pulses=[])],
                channelCount=1024, coefficients=[1, 0.5, 0], deviceId="TEST",
                startTimeTimestamp=start - 86400000, ignored=[{"nested": True}])
    output("ios.rcpg", json.dumps(data))
    for name, bad in [("negative", [-1]), ("wide", [0] * 1025)]:
        data["spectrums"][0]["pulses"] = bad
        output(name + ".rcspg", json.dumps(data))
    del data["spectrums"][0]["pulses"]
    output("missing.rcspg", json.dumps(data))
    start = (start + 11644473600000) * 10000
    baseline = struct.pack("<Ifff", 99, 1, 0.5, 0) + bytes([255]) * 4096
    pre = f"Spectrogram: TEST\tTimestamp: {start}\tChannels: 1024\tDevice serial: TEST\n"
    output("android.rcspg", pre + "Spectrum: " + baseline.hex(" ") + "\n" +
           f"{start + 20000000}\t2\t" + "\t".join(map(str, pulses)) +
           f"\n{start + 30000000}\t1\t3\n{start + 40000000}\t1\n")


if __name__ == "__main__":
    legacy()
    radiacode()
    start = header()
    for arg in sys.argv[1:] or ["1000", "8192"]:
        write(arg, (row(i, peak=97 if i == 17 else 3) for i in range(int(arg))), start)
    write("changed-flags", [row(0, flags=4), row(1)], start)
    damaged = row(2)
    damaged[1] ^= 1
    write("issues", [row(0), row(1, 0, flags=8), damaged, row(3), row(3, flags=32), row(4)[:300]], start)
    write("conflict", [row(1), row(1, peak=4)], start)
    write("duplicates", [row(1), row(1)], start)
    write("mixed-duplicates", [row(1, peak=8), row(1, peak=8), row(2, peak=88)], start)
    write("wrong-device", [row(1)], start)
    Path("wrong-device.segments.jsonl").write_text(json.dumps(dict(
        file_row_index=0, rows=1, hdr=dict(serial="OTHER", calibration=[0, 0.5]))), encoding="utf-8")
    # All CRCs and the general ASWT boundaries match, even in the two negative cases.
    for name, first, interval in [("own-ok", 0, 5), ("own-seq", 3, 5), ("own-interval", 0, 0)]:
        own = header(False, kind="export", rec_session=1, interval_sec=interval,
                     becqmoni_recording=True, becqmoni_channels=8192)
        trailer = bytearray(64)
        struct.pack_into("<4sHHIIIIII", trailer, 0, b"ASWT", 1, 64, 1, first, first, 0, 1,
                         json.loads(own[8:4104])["hdr_crc32"])
        struct.pack_into("<I", trailer, 60, zlib.crc32(trailer[:60]))
        write(name, [row(first), trailer], own)
    segment = header(kind="segment", rec_session=1, row_seq_first=1, seg_seq=1,
                     baseline_crc32=zlib.crc32(bytes(32768)))
    trailer = bytearray(64)
    struct.pack_into("<4sHHIIIIII", trailer, 0, b"ASWT", 1, 64, 1, 1, 1, 1, 1,
                     json.loads(segment[8:4104])["hdr_crc32"])
    struct.pack_into("<I", trailer, 48, 1)
    struct.pack_into("<I", trailer, 60, zlib.crc32(trailer[:60]))
    write("segment-good", [row(1), trailer], segment)
    write("segment-bad", [row(1), trailer], segment[:-1] + bytes([1]))
    write("zero-conflict", [row(1, 0, flags=8), row(1)], start)
    write("badheader", [row(0)], start.replace(b"TEST", b"BAD!"))
    write("live", [row(0)], start)
    write("append", [row(1)], b"")
