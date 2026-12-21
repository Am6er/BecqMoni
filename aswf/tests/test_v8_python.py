"""ASWF 8 round-trip and validation tests."""
import struct
import tempfile
import unittest
from pathlib import Path
from aswf import AswfReader, AswfWriter, Spectrum, AswfError


def fields():
    p = lambda fmt, v: struct.pack("<" + fmt, v)
    return {1: struct.pack("<dd", 55.75, 37.625), 2: p("f", .125),
            11: p("f", 5), 12: p("f", .25), 13: p("f", 4),
            14: p("q", 16999999995000000), 15: p("f", 3), 16: p("f", 150),
            17: p("f", 2), 18: p("f", 760), 19: p("f", .5), 20: p("B", 1)}


class V8Tests(unittest.TestCase):
    def test_roundtrip(self):
        with tempfile.TemporaryDirectory() as d:
            for major in (7, 8):
                for mode in ("export", "live", "append"):
                    path = Path(d) / (str(major) + mode)
                    w = (AswfWriter(path, 2, major=major) if mode == "export" else
                         (AswfWriter.create_live if mode == "live" else
                          AswfWriter.create_append_only)(path, 2, major=major))
                    with w:
                        w.write(Spectrum([1, 2], duration_us=1000000, fields=fields()))
                    if mode != "export":
                        with AswfWriter.resume(path) as w:
                            w.write(Spectrum([2, 3], duration_us=1000000, fields=fields()))
                    with AswfReader(path) as r:
                        r.verify()
                        self.assertEqual(r.major, major)
                        self.assertEqual(r.read_row(0).fields, fields())

    def test_interleaved(self):
        import subprocess
        import sys
        with tempfile.TemporaryDirectory() as d:
            paths = [Path(d) / str(m) for m in (7, 8)]
            for major, path in zip((7, 8), paths):
                with AswfWriter.create_append_only(path, 2, major=major) as w:
                    for _ in range(260):
                        w.write([1, 2], duration_us=1000000)
            with AswfReader(paths[0]) as a, AswfReader(paths[1]) as b:
                x, y = a.read_all(), b.read_all()
                for _ in range(260):
                    self.assertEqual(list(next(x).counts), [1, 2])
                    self.assertEqual(list(next(y).counts), [1, 2])
            for path in reversed(paths):
                with AswfWriter.resume(path) as w:
                    w.write([3, 4], duration_us=1000000)
            script = "from aswf import AswfReader; import sys; r=AswfReader(sys.argv[1]); r.verify(); assert list(r.read_row(260).counts)==[3,4]; r.close()"
            for path in paths:
                subprocess.run([sys.executable, "-B", "-c", script, str(path)], check=True)

    def test_failed_live_open_and_provider(self):
        import zlib
        with tempfile.TemporaryDirectory() as d:
            p = Path(d) / "live"
            with AswfWriter.create_live(p, 2, major=8) as w:
                w.write(Spectrum([1, 2], duration_us=1000, fields=fields()))
            bad = Path(d) / "bad"
            raw = bytearray(p.read_bytes())
            raw[28] ^= 1
            bad.write_bytes(raw)
            with self.assertRaises(AswfError):
                AswfReader.open_live(bad)
            default = Path(d) / "default"
            with AswfWriter(default, 2) as w:
                w.write([1, 2], duration_us=1000)
            self.assertEqual(default.read_bytes()[:6], b"ASW7\x07\x00")
            with self.assertRaises(AswfError):
                with AswfWriter(Path(d) / "invalid", 2, major=8) as w:
                    f = fields()
                    f[20] = bytes([99])
                    w.write(Spectrum([1, 2], duration_us=1000, fields=f))
            export = Path(d) / "export"
            with AswfWriter(export, 2, major=8) as w:
                w.write(Spectrum([1, 2], duration_us=1000, fields=fields()))
            with AswfReader(export) as r:
                start, stop = r._offset(0), r._offset(1)
            raw = bytearray(export.read_bytes())
            tag = raw.index(bytes.fromhex("1400010001"), start, stop)
            raw[tag+4] = 99
            raw[stop-4:stop] = struct.pack("<I", zlib.crc32(raw[start:stop-4]))
            export.write_bytes(raw)
            with AswfReader(export) as r:
                row = r.read_row(0)
            copied = Path(d) / "copied"
            with AswfWriter(copied, 2, major=8) as w:
                w.write(row)
            with AswfReader(copied) as r:
                self.assertEqual(r.read_row(0).fields[20], bytes([99]))

    def test_invalid(self):
        with tempfile.TemporaryDirectory() as d:
            for key, value in ((18, struct.pack("<f", 0)), (15, struct.pack("<f", -1)),
                               (20, b"\x01\x00"), (14, struct.pack("<q", -(1 << 63)))):
                bad = fields()
                bad[key] = value
                with self.assertRaises(AswfError):
                    with AswfWriter(Path(d) / str(key), 2, major=8) as w:
                        w.write(Spectrum([1, 2], duration_us=1000000, fields=bad))


if __name__ == "__main__":
    unittest.main()
