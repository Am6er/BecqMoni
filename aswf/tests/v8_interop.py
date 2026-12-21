"""Packaged v8 writers and readers, including two block transitions and reopened files."""
import os
from pathlib import Path
import struct
import subprocess
import sys
import zlib
from aswf import AswfReader, AswfWriter, Spectrum

root = Path(__file__).resolve().parents[1]
work = Path(sys.argv[1])
ref = work / "standard.aswf"
data = bytes.fromhex((root / "SPEC-v8.md").read_text(encoding="utf-8").split("~~~text")[1].split("~~~")[0])
ref.write_bytes(data)
with AswfReader(ref) as reader:
    sample = reader.read_row(0)
    assert reader.major == 8 and len(sample.fields) == 12
peers = {
    "cs": [work / "V8Interop.exe"],
    "java": ["java", "-cp", os.pathsep.join(map(str, (work/"classes", root/"packages/java/aswf-8.0.0.jar"))), "V8Interop"],
    "py": None,
}


def run(name, path, mode, n, invalid=False):
    cmd = peers[name]
    if cmd:
        result = subprocess.run([*cmd, ref, path, mode, str(n)], capture_output=True, timeout=60)
        if bool(result.returncode) != invalid:
            raise RuntimeError((name, path, mode, result.stderr))
        return
    if mode in ("read", "validate"):
        try:
            with AswfReader(path) as src:
                assert src.major == 8 and src.row_count == n
                for row in src.read_all():
                    if mode == "validate":
                        continue
                    assert list(row.counts) == [1, 2] and row.fields == sample.fields
        except ValueError:
            if invalid:
                return
            raise
        assert not invalid
        return
    if mode in ("resume", "recover"):
        dst = getattr(AswfWriter, mode)(path)
    else:
        dst = {"1": AswfWriter, "15": AswfWriter.create_live,
               "31": AswfWriter.create_append_only}[mode](path, 2, major=8)
    with dst:
        for i in range(n):
            dst.write(Spectrum([1, 2], duration_us=sample.duration_us, end_ticks=sample.end_ticks, fields=sample.fields))


opaque = work / "opaque7.aswf"
with AswfWriter(opaque, 2) as dst:
    dst.write(Spectrum([1, 2], fields=sample.fields, duration_us=sample.duration_us, end_ticks=sample.end_ticks))
for source, target in ((opaque, 8), (ref, 7)):
    with AswfReader(source) as src, AswfWriter(work/f"cross-py{target}.aswf", 2, major=target) as dst:
        try:
            dst.write(src.read_row(0))
        except ValueError as exc:
            assert "11-20" in str(exc)
        else:
            raise AssertionError("Implicit field mapping")
    subprocess.run([*peers["cs"], source, work/f"cross-cs{target}.aswf", "cross", str(target)], check=True)


for name in peers:
    for producer in peers:
        run(name, work/f"{producer}-demo8.aswf", "read", 1)
    run(name, ref, "read", 1)
    run(name, ref, "validate", 1)
    for mask in ("1", "15", "31"):
        path = work / f"{name}-{mask}.aswf"
        run(name, path, mask, 513)
        n = 513
        for other in peers:
            run(other, path, "read", n)
            if mask != "1":
                run(other, path, "resume", 1)
                n += 1
        run(name, path, "read", n)
        if mask == "31":
            for other in peers:
                # A cut during the next ROW8 header, after a valid close.
                with path.open("ab") as f:
                    f.write(b"ROW8" + struct.pack("<IQ", 159, n))
                run(other, path, "recover", 1)
                n += 1
                run(name, path, "read", n)
for old, new in (("0b000400", "0b800400"), ("1200040000003e44", "1200040000000000"),
                 ("524f5738", "524f5737"), ("0c0004000000803e", "0c00040000000000")):
    bad = bytearray(data.replace(bytes.fromhex(old), bytes.fromhex(new)))
    assert bad != data
    struct.pack_into("<I", bad, 222, zlib.crc32(bad[67:222]))
    path = work / "invalid.aswf"
    path.write_bytes(bad)
    for name in peers:
        run(name, path, "validate", 1, invalid=True)
print("PASS v8: reference, 3 writers x 3 readers x 3 profiles, resume, invalid fields")
