"""C99 writer, cold resume and partial v8 row headers, validated against the wheel."""
import os
from pathlib import Path
import struct
import subprocess
import sys
from aswf import AswfReader


work = Path(sys.argv[1])
src = work / "generated/c"
for first, second in ((7, 8), (8, 7)):
    subprocess.run([os.environ.get("CC", "gcc"), "-std=c99", "-Wall", "-Werror", "-fsyntax-only",
                    "-I", src, "-I", Path(__file__).resolve().parents[1]/"sdk/c", "-x", "c", "-"],
                   input=f'#include "aswf{first}_writer.h"\n#include "aswf{second}_writer.h"\n',
                   text=True, check=True)
exe = work / "c_v8.exe"
file = work / "c_v8.aswf"
subprocess.run([os.environ.get("CC", "gcc"), "-std=c99", "-pedantic", "-O2", "-Wall", "-Wextra",
                "-Werror", "-I", src, src/"aswf8_writer.c", src/"aswf8_resume.c",
                Path(__file__).with_name("c_v8.c"), "-o", exe], check=True)
subprocess.run([exe, file], check=True)
with AswfReader(file) as r:
    assert r.major == 8 and r.mask == 31 and r.row_count == 301
    for i, row in enumerate(r.read_all()):
        assert row.sequence == i and list(row.counts) == [1, 2]
        assert set(row.fields) == {1, 2, *range(11, 21)} and row.fields[18] == struct.pack("<f", 760)
original = file.read_bytes()
header = struct.pack("<4sIQqQIIBBH", b"ROW8", 159, 301, 17000000000000000, 1000000, 1, 301, 1, 0, 109)
for end in range(1, len(header)+1):
    image = original + header[:end]
    file.write_bytes(image)
    subprocess.run([exe, file, "recover"], check=True)
    assert file.read_bytes() == image
file.write_bytes(original + header[:-2] + bytes(2))
assert subprocess.run([exe, file, "recover"]).returncode == 21
print("PASS C99 v8: all fields, block transition, resume, 44 partial headers, bad X")
