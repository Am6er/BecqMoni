"""Run directly with Python and a C99 GCC-compatible compiler."""
import os
from pathlib import Path
import re
import struct
import subprocess
import sys
import tempfile
import unittest

HERE = Path(__file__).resolve().parent
SDK = HERE.parent / "sdk"
sys.path[:0] = [str(SDK / "python"), str(HERE)]
import aswf
from aswf._g64 import decode
import ckpa


def counts(index):
    return [0, 3 if index % 2 else index % 250 + 1, 0, 0, 0, 0, 0, 0]


def compile_fixture(source, directory):
    executable = directory / ("fixture.exe" if os.name == "nt" else "fixture")
    subprocess.run(
        [os.environ.get("CC", "gcc"), "-std=c99", "-pedantic", "-O2", "-Wall", "-Wextra",
         "-Werror", "-Wframe-larger-than=3584", "-I", str(SDK / "c"),
         str(HERE / "c_writer_fixture.c"), str(source), "-o", str(executable)], check=True,
    )
    subprocess.run([str(executable)], cwd=directory, check=True)


class Interop(unittest.TestCase):
    def check_sdk(self, path, mask, count=520):
        with aswf.AswfReader(path) as reader:
            self.assertEqual((reader.mask, reader.verify()), (mask, count))
            for index, row in enumerate(reader):
                self.assertEqual((row.index, row.session, row.sequence),
                                 (index, 7, (0xfffffffb + index) & 0xffffffff))
                self.assertEqual((row.end_ticks, row.duration_us), ((index + 1) * 10000000, 1000000))
                self.assertEqual(list(row.counts), counts(index))

    def check_mask31(self, path):
        image = path.read_bytes()
        snapshot = ckpa.open_reader(path, strict=True)
        self.assertEqual((snapshot.count, snapshot.durable, snapshot.warnings), (520, 520, []))
        for i, (index, offset, length, session, seq) in enumerate(snapshot.rows):
            self.assertEqual((index, session, seq), (i, 7, (0xfffffffb + i) & 0xffffffff))
            time, duration = struct.unpack_from("<qQ", image, offset + 16)
            self.assertEqual((time, duration), ((i + 1) * 10000000, 1000000))
            code = image[offset + 40]
            self.assertEqual(list(decode(code, image[offset+44:offset+length-4], 8)), counts(i))
        self.check_sdk(path, 31)

    def test_c99_interoperability(self):
        source = SDK / "c/aswf7_writer.c"
        with tempfile.TemporaryDirectory() as temp:
            folder = Path(temp)
            compile_fixture(source, folder)
            self.check_sdk(folder / "mask15.aswf", 15)
            self.check_mask31(folder / "mask31.aswf")
            compact = folder / "compact15.aswf"
            self.check_sdk(compact, 15, 769)
            image = compact.read_bytes()
            # Both deltas refer to block 1, never to the preceding delta.
            last = struct.unpack_from("<Q", image, len(image)-88+36)[0]
            prev = struct.unpack_from("<Q", image, last+12)[0]
            base = struct.unpack_from("<Q", image, prev+12)[0]
            for block in (prev, last):
                self.assertEqual(struct.unpack_from("<4sI", image, block+32), (b"DIF7", 85))
                self.assertEqual(struct.unpack_from("<Q", image, block+92)[0], base)
            with aswf.AswfReader.open_live(folder / "partial15.aswf") as reader:
                self.assertEqual((reader.count, reader.is_complete), (257, False))
            live = ckpa.open_reader(folder / "partial31.aswf")
            self.assertEqual((live.count, live.durable, live.complete), (257, 256, False))
            for filename in ("partial15.aswf", "partial31.aswf", "sync-failure.aswf",
                             "broken-block.aswf", "append-mode.aswf", "row-sync.aswf"):
                with self.assertRaises(aswf.AswfError):
                    aswf.AswfReader(folder / filename)
            with self.assertRaises(ckpa.CkpaError):
                ckpa.open_reader(folder / "partial31.aswf", strict=True)

    def test_row_time_mutation_is_detected(self):
        source = (SDK / "c/aswf7_writer.c").read_text(encoding="utf-8")
        # Change ROW7's end time before its checksum is calculated.
        source, hits = re.subn(r"(aswf7_put_u64\(wp\s*\+\s*16,\s*[^;]+?)(\);)",
                               r"\g<1> + 1\2", source)
        self.assertEqual(hits, 1)
        with tempfile.TemporaryDirectory() as temp:
            folder = Path(temp)
            mutant = folder / "mutated.c"
            mutant.write_text(source, encoding="utf-8")
            compile_fixture(mutant, folder)
            with self.assertRaises(AssertionError):
                self.check_sdk(folder / "mask15.aswf", 15)
            with self.assertRaises(AssertionError):
                self.check_mask31(folder / "mask31.aswf")


if __name__ == "__main__":
    unittest.main()
