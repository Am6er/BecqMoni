import os
from pathlib import Path
import sys
import random
import tempfile
import unittest
import struct

import shutil
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.environ.get("CKPA_DIR", HERE))
sys.path.insert(0, os.environ.get("ASWF_SDK", os.path.join(HERE, "..", "sdk", "python")))
import ckpa
import aswf


def row_args(i, seed, code=None):
    rng = random.Random(seed + i)
    c = code if code is not None else rng.choice((1, 2, 4))
    return c, rng.randbytes(c * 16)

def make(path, n, close=True, seed=1, code=None):
    w = ckpa.CkpaWriter.create(path, channels=16)
    for i in range(n):
        c, payload = row_args(i, seed, code)
        w.append(i * 5_000_000, 5_000_000, 7, i + 1, code=c, payload=payload)
    if close:
        w.close()
    else:
        w.abort()
    return w
def cut_copy(src_bytes, n, dst):
    with open(dst, "wb") as f:
        f.write(src_bytes[:n])


def sdk_summary(path):
    try:
        with aswf.AswfReader(path) as r:
            return ("ok", len(r))
    except aswf.AswfError:
        try:
            with aswf.AswfReader.open_live(path) as r:
                return ("ok", len(r))
        except aswf.AswfError as e:
            return ("error", str(e))


class AppendOnly(unittest.TestCase):
    def test_new_file_only_appends(self):
        n = 600
        with tempfile.TemporaryDirectory() as td:
            p = os.path.join(td, "a.ckpa")
            w = ckpa.CkpaWriter.create(p, channels=16)
            prev = Path(p).read_bytes()
            for i in range(n):
                c, payload = row_args(i, 1)
                w.append(i * 5_000_000, 5_000_000, 7, i + 1, code=c, payload=payload)
                curr = Path(p).read_bytes()
                self.assertTrue(curr.startswith(prev))
                prev = curr
            w.close()
            curr = Path(p).read_bytes()
            self.assertTrue(curr.startswith(prev))
            # verify ops
            running_end = 0
            for op in w.ops:
                self.assertEqual(op[0], "w")
                self.assertEqual(op[1], running_end)
                running_end += op[2]

    def test_resume_append_only(self):
        td = tempfile.mkdtemp(); self.addCleanup(shutil.rmtree, td, True)
        p = os.path.join(td, "r.ckpa")
        make(p, 300, close=True)
        img = Path(p).read_bytes()
        w = ckpa.CkpaWriter.resume(p)
        self.assertEqual(Path(p).read_bytes(), img)
        with self.assertRaises(ckpa.CkpaError):
            w.append(0, 1, 8, 999, code=1, payload=b"\x00" * 16)
        w.abort()
        self.assertEqual(Path(p).read_bytes(), img)
        w = ckpa.CkpaWriter.resume(p)
        for i in range(300, 320):
            c, payload = row_args(i, 1)
            w.append(i * 5_000_000, 5_000_000, 7, i + 1, code=c, payload=payload)
        w.close()
        new = Path(p).read_bytes()
        self.assertTrue(new.startswith(img))
        pos = len(img)
        for op in w.ops:
            self.assertEqual(op[0], "w")
            self.assertEqual(op[1], pos)
            pos += op[2]
        self.assertEqual(pos, len(new))

    def test_reopen_read(self):
        for n0 in (300, 512):
            td = tempfile.mkdtemp(); self.addCleanup(shutil.rmtree, td, True)
            p = os.path.join(td, f"o{n0}.ckpa")
            make(p, n0, close=True)
            w = ckpa.CkpaWriter.resume(p)
            for i in range(n0, n0 + 20):
                c, payload = row_args(i, 1)
                w.append(i * 5_000_000, 5_000_000, 7, i + 1, code=c, payload=payload)
            w.close()
            s = ckpa.open_reader(p, strict=True)
            self.assertEqual(s.count, n0 + 20, f"n0={n0}")
            self.assertTrue(s.complete, f"n0={n0}")
            self.assertEqual([r[0] for r in s.rows], list(range(n0 + 20)), f"n0={n0}")
            w = ckpa.CkpaWriter.resume(p)
            for i in range(n0 + 20, n0 + 25):
                c, payload = row_args(i, 1)
                w.append(i * 5_000_000, 5_000_000, 7, i + 1, code=c, payload=payload)
            w.abort()
            s = ckpa.open_reader(p)
            self.assertEqual(s.count, n0 + 25, f"n0={n0}")
            self.assertFalse(s.complete, f"n0={n0}")
            self.assertEqual(s.durable, n0 + 20, f"n0={n0}")
class Cuts(unittest.TestCase):
    def test_cut_after_every_row_and_inside_every_ckp(self):
        with tempfile.TemporaryDirectory() as td:
            p = os.path.join(td, "c.ckpa")
            make(p, 600, close=True)
            img = Path(p).read_bytes()
            s_full = ckpa.open_reader(p)

            points = set()
            # row-based points
            for r in s_full.rows:
                end_r = r[1] + r[2]
                for pt in (end_r - 1, end_r, end_r + 1):
                    points.add(pt)
            # CKP7 record interior points
            k = img.find(b"CKP7", s_full.D)
            while k != -1:
                if k + 48 <= len(img):
                    for pt in range(k, k + 49):
                        points.add(pt)
                k = img.find(b"CKP7", k + 1)
            # closing tail points
            for pt in range(s_full.E, len(img) + 1):
                points.add(pt)

            # filter to [s_full.D, len(img)]
            points = sorted(pt for pt in points if s_full.D <= pt <= len(img))

            for n in points:
                cut_path = os.path.join(td, f"cut_{n}.ckpa")
                cut_copy(img, n, cut_path)
                s = ckpa.open_reader(cut_path)

                full_rows = sum(1 for r in s_full.rows if r[1] + r[2] <= n)
                self.assertEqual(s.count, full_rows, f"n={n}")
                self.assertEqual(s.rows, s_full.rows[:full_rows], f"n={n}")

                self.assertFalse(getattr(s, "tail_ambiguous", False), f"n={n}")
                if n == len(img):
                    self.assertEqual(s.durable, 600, f"n={n}")
                    self.assertTrue(s.complete, f"n={n}")
                else:
                    self.assertFalse(s.complete, f"n={n}")
                    # expected durable
                    expected = 0
                    for m in (256, 512):
                        ckp_off = s_full.rows[m - 1][1] + s_full.rows[m - 1][2]
                        if ckp_off + 48 <= n:
                            expected = m
                    self.assertEqual(s.durable, expected, f"n={n} expected={expected} got={s.durable}")


class Damage(unittest.TestCase):
    def test_damaged_last_ckp_uses_previous(self):
        with tempfile.TemporaryDirectory() as td:
            p = os.path.join(td, "d1.ckpa")
            make(p, 800, close=False)
            img = bytearray(Path(p).read_bytes())
            s_full = ckpa.open_reader(p)

            # CKP positions: after rows 255, 511, 767
            ckp_768_off = s_full.rows[767][1] + s_full.rows[767][2]
            ckp_512_off = s_full.rows[511][1] + s_full.rows[511][2]
            ckp_256_off = s_full.rows[255][1] + s_full.rows[255][2]

            # Flip CRC byte (+44) of the third CKP (768)
            img[ckp_768_off + 44] ^= 0xFF
            p2 = os.path.join(td, "d1_flip3.ckpa")
            with open(p2, "wb") as f:
                f.write(bytes(img))
            s = ckpa.open_reader(p2)
            self.assertEqual(s.durable, 512)
            self.assertEqual(s.count, 800)
            self.assertTrue(any("damaged" in x for x in s.warnings))

            # Also flip the second CKP (512)
            img[ckp_512_off + 44] ^= 0xFF
            p3 = os.path.join(td, "d1_flip23.ckpa")
            with open(p3, "wb") as f:
                f.write(bytes(img))
            s3 = ckpa.open_reader(p3)
            self.assertEqual(s3.durable, 256)
            self.assertEqual(s3.count, 800)

    def test_damaged_closed_ckp_falls_back(self):
        with tempfile.TemporaryDirectory() as td:
            p = os.path.join(td, "d2.ckpa")
            make(p, 800, close=True)
            img = bytearray(Path(p).read_bytes())
            # Flip byte at len-1 (CRC of the closed ckp)
            img[-1] ^= 0xFF
            p2 = os.path.join(td, "d2_flip.ckpa")
            with open(p2, "wb") as f:
                f.write(bytes(img))
            s = ckpa.open_reader(p2)
            self.assertFalse(s.complete)
            self.assertEqual(s.durable, 768)
            self.assertEqual(s.count, 800)
            with self.assertRaises(ckpa.CkpaError):
                ckpa.open_reader(p2, strict=True)


class OldFiles(unittest.TestCase):
    def test_old_profile_files_read_as_before(self):
        with tempfile.TemporaryDirectory() as td:
            files = []
            samples_dir = os.environ.get("ASWF_SAMPLES", os.path.join(HERE, "..", "samples"))
            if samples_dir and os.path.isdir(samples_dir):
                for fn in sorted(os.listdir(samples_dir)):
                    if fn.endswith(".aswf"):
                        files.append(os.path.join(samples_dir, fn))
            # Write one file via aswf.AswfLiveWriter
            sdk_p = os.path.join(td, "sdk_test.aswf")
            w = aswf.AswfLiveWriter.create(sdk_p, 16)
            for i in range(300):
                w.write([i % 5] * 16, end_ticks=(i + 1) * 10, duration_us=1000, session=1)
            w.complete()
            files.append(sdk_p)

            for path in files:
                direct = sdk_summary(path)
                self.assertEqual(direct[0], "ok", f"path={path}: {direct}")
                kind, got = ckpa.open_any(path, sdk_summary)
                self.assertEqual(kind, "sdk", f"path={path}")
                self.assertEqual(got, direct, f"path={path}")


class NativeReaderOnNewFile(unittest.TestCase):
    def test_sdk_reads_mask31(self):
        with tempfile.TemporaryDirectory() as td:
            p_closed = os.path.join(td, "closed.ckpa")
            make(p_closed, 300, close=True, code=1)
            p_aborted = os.path.join(td, "aborted.ckpa")
            make(p_aborted, 300, close=False, code=1)

            # BLK7, one 64-byte RAW row, then the next magic only.
            img = Path(p_closed).read_bytes()
            start = 32 + struct.unpack_from("<I", img, 8)[0] + 96
            p_cut = os.path.join(td, "cut.ckpa")
            cut_copy(img, start + 100, p_cut)

            for path, expected in ((p_closed, (300, 300, True)), (p_aborted, (300, 256, False)),
                                   (p_cut, (1, 0, False))):
                with aswf.AswfReader.open_live(path) as reader:
                    self.assertEqual((reader.count, reader.confirmed_row_count, reader.is_complete),
                                     expected)
                if expected[2]:
                    with aswf.AswfReader(path) as reader:
                        self.assertEqual(reader.verify(), 300)
                else:
                    with self.assertRaises(aswf.AswfError):
                        aswf.AswfReader(path)


class Tails(unittest.TestCase):
    def _check(self, n, kind, expect_durable, expect_ambiguous):
        with tempfile.TemporaryDirectory() as td:
            p = os.path.join(td, "own.ckpa")
            make(p, 800, close=False)
            img = Path(p).read_bytes()
            full = ckpa.open_reader(p)

            q = os.path.join(td, "other.ckpa")
            make(q, 40, close=False, seed=99)
            oimg = Path(q).read_bytes()
            other = ckpa.open_reader(q)
            foreign = oimg[other.rows[0][1]:other.rows[39][1] + other.rows[39][2]]

            if kind == "zero":
                garbage = b"\x00" * 4096
            elif kind == "ff":
                garbage = b"\xff" * 4096
            else:
                garbage = foreign

            n = n(full)
            t = os.path.join(td, "t.ckpa")
            with open(t, "wb") as f:
                f.write(img[:n] + garbage)

            s = ckpa.open_reader(t)

            rows_before = sum(1 for r in full.rows if r[1] + r[2] <= n)
            msg = f"kind={kind} n={n}"
            self.assertEqual(s.count, rows_before, msg)
            self.assertEqual(s.rows, full.rows[:rows_before], msg)
            self.assertEqual(s.durable, expect_durable, msg)
            self.assertEqual(s.tail_bytes, len(garbage), msg)
            self.assertFalse(s.complete, msg)
            self.assertEqual(s.tail_ambiguous, expect_ambiguous, msg)

    def test_tail_mid_block(self):
        for kind in ("zero", "ff", "foreign"):
            self._check(
                lambda f: f.rows[299][1] + f.rows[299][2],
                kind,
                256,
                True,
            )

    def test_tail_at_block_boundary(self):
        for kind in ("zero", "ff", "foreign"):
            self._check(
                lambda f: f.rows[255][1] + f.rows[255][2] + 48,
                kind,
                256,
                True,
            )

    def test_tail_at_ckp_position(self):
        for kind in ("zero", "ff", "foreign"):
            self._check(
                lambda f: f.rows[511][1] + f.rows[511][2],
                kind,
                256,
                True,
            )
class Reuse(unittest.TestCase):
    def test_reused_area_old_record(self):
        td = tempfile.mkdtemp(); self.addCleanup(shutil.rmtree, td, True)
        old = os.path.join(td, "old.ckpa")
        make(old, 800, close=True, seed=1, code=2)
        new = os.path.join(td, "new.ckpa")
        w = ckpa.CkpaWriter.create(new, channels=16)
        for i in range(300):
            c, payload = row_args(i, 2, 2)
            w.append(i * 5_000_000, 5_000_000, 8, i + 1, code=c, payload=payload)
        w.abort()
        a = Path(new).read_bytes()
        b = Path(old).read_bytes()
        t = os.path.join(td, "t.ckpa")
        with open(t, "wb") as f:
            f.write(a + b[len(a):])
        s = ckpa.open_reader(t)
        self.assertFalse(s.complete)
        self.assertEqual(s.durable, 256)
        self.assertLessEqual(s.count, 512)
        self.assertGreater(len(s.warnings), 0)
        with self.assertRaises(ckpa.CkpaError):
            ckpa.open_reader(t, strict=True)


class Fallback(unittest.TestCase):
    def test_damaged_row_falls_back_to_earlier_ckp(self):
        td = tempfile.mkdtemp(); self.addCleanup(shutil.rmtree, td, True)
        p = os.path.join(td, "f.ckpa")
        make(p, 800, close=False)
        img = bytearray(Path(p).read_bytes())
        full = ckpa.open_reader(p)
        img[full.rows[600][1] + 50] ^= 0xFF
        q = os.path.join(td, "q.ckpa")
        with open(q, "wb") as f:
            f.write(bytes(img))
        s = ckpa.open_reader(q)
        self.assertEqual(s.durable, 512)
        self.assertEqual(s.count, 600)
        self.assertTrue(any("not on chain" in x for x in s.warnings))
        self.assertTrue(s.tail_ambiguous)


class ClosedChecks(unittest.TestCase):
    def test_closing_sta7_foreign_h(self):
        td = tempfile.mkdtemp(); self.addCleanup(shutil.rmtree, td, True)
        p = os.path.join(td, "c.ckpa")
        make(p, 300, close=True)
        s = ckpa.open_reader(p)
        E = s.E
        img = bytearray(Path(p).read_bytes())
        L = struct.unpack_from("<I", img, E + 4)[0]
        struct.pack_into("<I", img, E + 8, s.H ^ 1)
        struct.pack_into("<I", img, E + L - 4, ckpa.crc(bytes(img[E:E + L - 4])))
        q = os.path.join(td, "q.ckpa")
        with open(q, "wb") as f:
            f.write(bytes(img))
        s2 = ckpa.open_reader(q)
        self.assertFalse(s2.complete)
        with self.assertRaises(ckpa.CkpaError):
            ckpa.open_reader(q, strict=True)

    def test_closed_256_without_open_ckp(self):
        td = tempfile.mkdtemp(); self.addCleanup(shutil.rmtree, td, True)
        p = os.path.join(td, "c256.ckpa")
        make(p, 256, close=True)
        s = ckpa.open_reader(p)
        img = Path(p).read_bytes()
        ck = s.rows[255][1] + s.rows[255][2]
        g = struct.unpack_from("<Q", img, len(img) - 40)[0]
        bad = img[:ck] + ckpa._sta(g, 256, ck, s.last_block, 7, 1, 256, s.H) + ckpa._ckp(1, g, 256, ck, s.last_block, s.H)
        q = os.path.join(td, "q.ckpa")
        with open(q, "wb") as f:
            f.write(bad)
        self.assertTrue(ckpa.open_reader(q).tail_ambiguous)
        with self.assertRaises(ckpa.CkpaError):
            ckpa.open_reader(q, strict=True)


class WriterRows(unittest.TestCase):
    def test_writer_rejects_invalid_rows(self):
        td = tempfile.mkdtemp(); self.addCleanup(shutil.rmtree, td, True)
        p = os.path.join(td, "w.ckpa")
        w = ckpa.CkpaWriter.create(p, channels=16)
        for code, payload in ((1, b"\x00" * 15), (64, b"\x00" * 16), (3, b"\x00" * 48), (0, b"\x00")):
            with self.assertRaises(ckpa.CkpaError):
                w.append(0, 1, 7, 1, code=code, payload=payload)
        w.append(0, 1, 7, 1, code=4, payload=b"\x00" * 64)
        w.abort()
        self.assertEqual(ckpa.open_reader(p).count, 1)


class ShortTail(unittest.TestCase):
    def test_short_garbage_at_ckp(self):
        td = tempfile.mkdtemp(); self.addCleanup(shutil.rmtree, td, True)
        p = os.path.join(td, "s.ckpa")
        make(p, 800, close=False)
        img = Path(p).read_bytes()
        full = ckpa.open_reader(p)
        n = full.rows[511][1] + full.rows[511][2]
        q = os.path.join(td, "q.ckpa")
        with open(q, "wb") as f:
            f.write(img[:n] + b"\xff" * 40)
        s = ckpa.open_reader(q)
        self.assertEqual(s.count, 512)
        self.assertEqual(s.tail_bytes, 40)
        self.assertTrue(s.tail_ambiguous)
class PublicationSafety(unittest.TestCase):
    def test_valid_crc_with_wrong_close_state_is_rejected(self):
        with tempfile.TemporaryDirectory() as td:
            p = os.path.join(td, "state.aswf")
            make(p, 300)
            result = ckpa.open_reader(p, strict=True)
            with open(p, "rb") as file:
                image = bytearray(file.read())
            end = len(image)-48
            struct.pack_into("<I", image, result.E + 48, 999)
            struct.pack_into("<I", image, end-4, ckpa.crc(image[result.E:end-4]))
            with open(p, "wb") as file:
                file.write(image)
            self.assertFalse(ckpa.open_reader(p).complete)

    def test_interleaved_resume_locks_before_reading(self):
        with tempfile.TemporaryDirectory() as td:
            p = os.path.join(td, "lock.aswf")
            make(p, 1)
            with open(p, "rb") as file:
                original = file.read()
            writer = ckpa.CkpaWriter.resume(p)
            try:
                with self.assertRaises(aswf.AswfError):
                    ckpa.CkpaWriter.resume(p)
                writer.abort()
            finally:
                if not writer.closed:
                    writer.abort()
            with open(p, "rb") as file:
                self.assertEqual(file.read(), original)

    def test_invalid_record_id_leaves_destination_untouched(self):
        with tempfile.TemporaryDirectory() as td:
            p = os.path.join(td, "missing.aswf")
            with self.assertRaises(ckpa.CkpaError):
                ckpa.CkpaWriter.create(p, json=b'{"kind":"segment","source":"native"}')
            self.assertFalse(os.path.exists(p))

    def test_closed_marker_embedded_in_unfinished_row(self):
        with tempfile.TemporaryDirectory() as td:
            p = os.path.join(td, "nested.aswf")
            w = ckpa.CkpaWriter.create(p, channels=64)
            w.append(0, 1, 7, 1, code=0, payload=b"")
            pos = w.end + 44
            marks = (ckpa._sta(1, 1, pos, w.last_block, 7, 1, 1, w.H)
                     + ckpa._ckp(1, 1, 1, pos, w.last_block, w.H))
            row = ckpa._row(1, 0, 1, 7, 2, 4, marks.ljust(256, bytes(1)))
            w.abort()
            with open(p, "ab") as file:
                file.write(row[:44 + len(marks)])
            result = ckpa.open_reader(p)
            self.assertEqual(result.count, 1)
            self.assertFalse(result.complete)

    def test_consecutive_closures_rejected(self):
        with tempfile.TemporaryDirectory() as td:
            p = os.path.join(td, "duplicate.aswf")
            make(p, 1)
            r = ckpa.open_reader(p, strict=True)
            args = (r.generation+1, r.count, r.size, r.last_block)
            with open(p, "ab") as file:
                file.write(ckpa._sta(*args, r.session, r.first, r.lastseq, r.H)
                           + ckpa._ckp(1, *args, r.H))
            result = ckpa.open_reader(p)
            self.assertTrue(result.tail_ambiguous)
            self.assertFalse(result.complete)

    def test_corrupt_length_before_checkpoint_prefix_is_ambiguous(self):
        with tempfile.TemporaryDirectory() as td:
            p = os.path.join(td, "length.aswf")
            w = ckpa.CkpaWriter.create(p, channels=64)
            for i in range(256):
                w.append(0, 0, 7, i+1, code=0, payload=b"")
            w.abort()
            result = ckpa.open_reader(p)
            last = result.rows[-1][1]
            with open(p, "r+b") as file:
                file.seek(last+4)
                file.write(struct.pack("<I", 112))
                file.truncate(last+49)
            result = ckpa.open_reader(p)
            self.assertEqual(result.count, 255)
            self.assertTrue(result.tail_ambiguous)
            self.assertTrue(any("damaged row length before record" in w for w in result.warnings))


class FixedBehaviour(unittest.TestCase):
    def test_strict_reader_rejects_invalid_row_fields(self):
        td = tempfile.mkdtemp(); self.addCleanup(shutil.rmtree, td, True)
        p = os.path.join(td, "a.ckpa")
        make(p, 1, close=True)
        s = ckpa.open_reader(p, strict=True)
        q, S = s.rows[0][1], s.rows[0][2]
        with open(p, "rb") as f: img = f.read()
        for off, val in ((40, 3), (41, 5), (42, 4)):
            b = bytearray(img)
            b[q + off] = val
            struct.pack_into("<I", b, q + S - 4, ckpa.crc(bytes(b[q:q + S - 4])))
            t = os.path.join(td, f"t{off}.ckpa")
            with open(t, "wb") as f: f.write(b)
            with self.assertRaises(ckpa.CkpaError, msg=str(off)):
                ckpa.open_reader(t, strict=True)
            r = ckpa.open_reader(t)
            self.assertEqual(r.count, 0, str(off))
            self.assertTrue(r.tail_ambiguous, str(off))

    def test_empty_closed_file_is_not_resumed(self):
        td = tempfile.mkdtemp(); self.addCleanup(shutil.rmtree, td, True)
        p = os.path.join(td, "e.ckpa")
        make(p, 0, close=True)
        with open(p, "rb") as f: img = f.read()
        s = ckpa.open_reader(p, strict=True)
        self.assertEqual(s.count, 0)
        self.assertTrue(s.complete)
        with self.assertRaises(ckpa.CkpaError):
            ckpa.CkpaWriter.resume(p)
        with open(p, "rb") as f: self.assertEqual(f.read(), img)

    def test_close_without_new_rows_keeps_file(self):
        td = tempfile.mkdtemp(); self.addCleanup(shutil.rmtree, td, True)
        p = os.path.join(td, "c.ckpa")
        make(p, 300, close=True)
        with open(p, "rb") as f: img = f.read()
        w = ckpa.CkpaWriter.resume(p)
        w.close()
        self.assertTrue(w.closed)
        with open(p, "rb") as f: self.assertEqual(f.read(), img)

    def test_checkpoint_after_internal_close(self):
        td = tempfile.mkdtemp(); self.addCleanup(shutil.rmtree, td, True)
        p = os.path.join(td, "k.ckpa")
        make(p, 300, close=True)
        r0 = ckpa.open_reader(p, strict=True)
        size0 = os.path.getsize(p)
        w = ckpa.CkpaWriter.resume(p)
        for i in range(300, 310):
            c, payload = row_args(i, 1)
            w.append(i * 5_000_000, 5_000_000, 7, i + 1, code=c, payload=payload)
        w.abort()
        s = ckpa.open_reader(p)
        self.assertEqual(s.count, 310)
        self.assertEqual(s.durable, 300)
        self.assertEqual(s.generation, r0.generation)
        self.assertEqual(s.E, r0.E)
        self.assertEqual(s.ckp_at, size0 - 48)
        self.assertFalse(s.complete)

    def test_reader_requires_record_id(self):
        td = tempfile.mkdtemp(); self.addCleanup(shutil.rmtree, td, True)
        p = os.path.join(td, "n.ckpa")
        saved = ckpa._metadata
        ckpa._metadata = lambda raw: None
        try:
            w = ckpa.CkpaWriter.create(p, channels=16, json=b'{"kind":"segment","source":"native"}')
            w.append(0, 5_000_000, 7, 1, code=0, payload=b"")
            w.close()
        finally:
            ckpa._metadata = saved
        with self.assertRaises(ckpa.CkpaError):
            ckpa.open_reader(p)

    def test_reused_area_same_session_rejected_by_record_id(self):
        td = tempfile.mkdtemp(); self.addCleanup(shutil.rmtree, td, True)
        old = os.path.join(td, "old.ckpa")
        make(old, 800, close=True, seed=1, code=2)
        new = os.path.join(td, "new.ckpa")
        w = ckpa.CkpaWriter.create(new, channels=16)
        for i in range(300):
            c, payload = row_args(i, 2, 2)
            w.append(i * 5_000_000, 5_000_000, 7, i + 1, code=c, payload=payload)
        w.abort()
        with open(new, "rb") as f: a = f.read()
        with open(old, "rb") as f: b = f.read()
        t = os.path.join(td, "t.ckpa")
        with open(t, "wb") as f: f.write(a + b[len(a):])
        s = ckpa.open_reader(t)
        self.assertFalse(s.complete)
        self.assertEqual(s.durable, 256)
        with self.assertRaises(ckpa.CkpaError):
            ckpa.open_reader(t, strict=True)
def _img(path):
    with open(path, "rb") as f:
        return f.read()


def _put(path, data):
    with open(path, "wb") as f:
        f.write(bytes(data))


def _fix_row(b, q):
    S = struct.unpack_from("<I", b, q + 4)[0]
    struct.pack_into("<I", b, q + S - 4, ckpa.crc(bytes(b[q:q + S - 4])))


class _Tmp(unittest.TestCase):
    def tmp(self, name):
        td = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, td, True)
        return os.path.join(td, name)


class ReaderChecks(_Tmp):
    def test_damaged_internal_closing_pair_keeps_later_rows(self):
        p = self.tmp("a.ckpa")
        t = p + ".t"
        make(p, 300)
        E0 = ckpa.open_reader(p).E
        w = ckpa.CkpaWriter.resume(p)
        for i in range(300, 900):
            c, payload = row_args(i, 1)
            w.append(i * 5_000_000, 5_000_000, 7, i + 1, code=c, payload=payload)
        w.close()
        img = _img(p)
        b = bytearray(img)
        b[E0 + 20] ^= 1
        _put(t, b)
        s = ckpa.open_reader(t)
        self.assertEqual(s.count, 900)
        self.assertEqual(s.durable, 900)
        self.assertTrue(any(x.startswith("damaged closing pair") for x in s.warnings))
        self.assertFalse(s.tail_ambiguous)
        q = s.rows[300][1]
        b[q + 44] ^= 1
        t2 = p + ".t2"
        _put(t2, b)
        s2 = ckpa.open_reader(t2)
        self.assertEqual(s2.count, 300)
        self.assertIn("ambiguous tail: closing pair", s2.warnings)

    def test_sequence_wraps_past_u32(self):
        p = self.tmp("a.ckpa")
        t = p + ".t"
        w = ckpa.CkpaWriter.create(p, channels=16)
        for i in range(300):
            c, payload = row_args(i, 1)
            w.append(i * 5_000_000, 5_000_000, 7, (0xfffffff0 + i) & 0xffffffff, code=c, payload=payload)
        w.close()
        s = ckpa.open_reader(p, strict=True)
        self.assertEqual(s.count, 300)
        self.assertEqual([r[4] for r in s.rows[14:18]], [0xfffffffe, 0xffffffff, 0, 1])
        w = ckpa.CkpaWriter.resume(p)
        for i in range(300, 310):
            c, payload = row_args(i, 1)
            w.append(i * 5_000_000, 5_000_000, 7, (0xfffffff0 + i) & 0xffffffff, code=c, payload=payload)
        w.close()
        self.assertEqual(ckpa.open_reader(p, strict=True).count, 310)

    def test_row_index_checked(self):
        p = self.tmp("a.ckpa")
        t = p + ".t"
        make(p, 300, close=False)
        s = ckpa.open_reader(p)
        q = s.rows[299][1]
        b = bytearray(_img(p))
        b[q + 8] ^= 1
        _fix_row(b, q)
        _put(t, b)
        s = ckpa.open_reader(t)
        self.assertEqual(s.count, 299)
        self.assertIn("ambiguous tail: row index", s.warnings)

    def test_row_session_and_sequence_checked(self):
        p = self.tmp("a.ckpa")
        t = p + ".t"
        make(p, 300, close=False)
        s = ckpa.open_reader(p)
        q = s.rows[299][1]
        img = _img(p)
        for off in (32, 36):
            b = bytearray(img)
            b[q + off] ^= 2
            _fix_row(b, q)
            _put(t, b)
            r = ckpa.open_reader(t)
            self.assertEqual(r.count, 299, off)
            self.assertIn("ambiguous tail: row session or sequence", r.warnings)

    def test_header_crc_checked(self):
        p = self.tmp("a.ckpa")
        t = p + ".t"
        make(p, 10)
        b = bytearray(_img(p))
        at = bytes(b).index(b'"record_id":"') + 13
        b[at] = ord("1") if b[at] == ord("0") else ord("0")
        _put(t, b)
        with self.assertRaises(ckpa.CkpaError):
            ckpa.open_reader(t)

    def test_head_slots_checked(self):
        p = self.tmp("a.ckpa")
        t = p + ".t"
        make(p, 10)
        img = _img(p)
        A = 32 + struct.unpack_from("<I", img, 8)[0]
        for off in (8, 60):
            b = bytearray(img)
            b[A + off] ^= 1
            _put(t, b)
            with self.assertRaises(ckpa.CkpaError, msg=str(off)):
                ckpa.open_reader(t)

    def test_block_header_checked(self):
        p = self.tmp("a.ckpa")
        t = p + ".t"
        make(p, 300, close=False)
        s = ckpa.open_reader(p)
        q = s.blocks[1]
        b = bytearray(_img(p))
        b[q + 12] ^= 1
        _put(t, b)
        s = ckpa.open_reader(t)
        self.assertEqual(s.count, 256)
        self.assertIn("ambiguous tail: block or state", s.warnings)

    def test_damaged_ckp_requires_next_block(self):
        p = self.tmp("a.ckpa")
        t = p + ".t"
        make(p, 300, close=False)
        s = ckpa.open_reader(p)
        c = s.rows[255][1] + s.rows[255][2]
        b = bytearray(_img(p))
        b[c + 46] ^= 1
        b[c + 48 + 12] ^= 1
        _put(t, b)
        s = ckpa.open_reader(t)
        self.assertEqual(s.count, 256)
        self.assertIn("ambiguous tail: ckp", s.warnings)

    def test_damaged_ckp_fields_not_skipped(self):
        p = self.tmp("a.ckpa")
        t = p + ".t"
        make(p, 300, close=False)
        s = ckpa.open_reader(p)
        c = s.rows[255][1] + s.rows[255][2]
        b = bytearray(_img(p))
        b[c + 16] ^= 1
        _put(t, b)
        s = ckpa.open_reader(t)
        self.assertEqual(s.count, 256)
        self.assertIn("ambiguous tail: ckp", s.warnings)

    def test_bytes_after_empty_closure(self):
        p = self.tmp("a.ckpa")
        t = p + ".t"
        make(p, 0)
        _put(t, _img(p) + bytes(10))
        s = ckpa.open_reader(t)
        self.assertTrue(s.tail_ambiguous)
        self.assertIn("ambiguous tail: data after empty closure", s.warnings)

    def test_torn_close_reported(self):
        p = self.tmp("a.ckpa")
        t = p + ".t"
        make(p, 300)
        s = ckpa.open_reader(p)
        _put(t, _img(p)[:s.E + 10])
        r = ckpa.open_reader(t)
        self.assertEqual(r.count, 300)
        self.assertIn("torn close", r.warnings)
        self.assertFalse(r.tail_ambiguous)

    def test_strict_refuses_warnings(self):
        p = self.tmp("a.ckpa")
        t = p + ".t"
        make(p, 300)
        s = ckpa.open_reader(p)
        c = s.rows[255][1] + s.rows[255][2]
        b = bytearray(_img(p))
        b[c + 46] ^= 1
        _put(t, b)
        s = ckpa.open_reader(t)
        self.assertTrue(s.complete)
        self.assertTrue(s.warnings)
        with self.assertRaises(ckpa.CkpaError):
            ckpa.open_reader(t, strict=True)

    def test_partial_block_checked(self):
        p = self.tmp("a.ckpa")
        t = p + ".t"
        make(p, 256, close=False)
        s = ckpa.open_reader(p)
        blk = ckpa._blk(1, s.blocks[0], s.blocks[0])
        img = _img(p)
        _put(t, img + blk[:20])
        r = ckpa.open_reader(t)
        self.assertFalse(r.tail_ambiguous)
        bad = bytearray(blk[:20])
        bad[10] ^= 1
        _put(t, img + bad)
        r = ckpa.open_reader(t)
        self.assertTrue(r.tail_ambiguous)
        self.assertIn("ambiguous tail: block or state", r.warnings)


class PartialRowChecks(_Tmp):
    def cut(self, n, edit=None):
        p = self.tmp("a.ckpa")
        make(p, 300, close=False, code=4)
        s = ckpa.open_reader(p)
        q = s.rows[299][1]
        b = bytearray(_img(p)[:q + n])
        if edit:
            edit(b, q)
        _put(p + ".t", b)
        return ckpa.open_reader(p + ".t")

    def test_partial_row_size(self):
        def edit(b, q):
            b[q + 4:q + 6] = b"\xff\xff"
        r = self.cut(6, edit)
        self.assertEqual(r.count, 299)
        self.assertTrue(r.tail_ambiguous)

    def test_partial_row_index(self):
        def edit(b, q):
            b[q + 8] ^= 1
        r = self.cut(12, edit)
        self.assertEqual(r.count, 299)
        self.assertTrue(r.tail_ambiguous)

    def test_partial_row_session(self):
        def edit(b, q):
            b[q + 32] ^= 1
        r = self.cut(38, edit)
        self.assertEqual(r.count, 299)
        self.assertTrue(r.tail_ambiguous)

    def test_partial_row_spectrum(self):
        def edit(b, q):
            b[q + 40] = 3
        r = self.cut(42, edit)
        self.assertEqual(r.count, 299)
        self.assertTrue(r.tail_ambiguous)

    def test_partial_row_metadata(self):
        def edit(b, q):
            b[q + 41] = 1
        r = self.cut(43, edit)
        self.assertEqual(r.count, 299)
        self.assertTrue(r.tail_ambiguous)

    def test_partial_row_crc(self):
        def edit(b, q):
            b[q + 108] ^= 1
        r = self.cut(110, edit)
        self.assertEqual(r.count, 299)
        self.assertTrue(r.tail_ambiguous)

    def test_partial_row_nested_row(self):
        def edit(b, q):
            b[q + 44:q + 92] = ckpa._row(0, 0, 0, 0, 0, 0, b"")
        r = self.cut(102, edit)
        self.assertEqual(r.count, 299)
        self.assertTrue(r.tail_ambiguous)


class WriterChecks(_Tmp):
    def test_append_requires_end_position(self):
        p = self.tmp("w.ckpa")
        w = ckpa.CkpaWriter.create(p, channels=16)
        c, payload = row_args(0, 1)
        w.append(0, 5_000_000, 7, 1, code=c, payload=payload)
        w.f.seek(0, 2)
        w.f.write(b"x")
        c, payload = row_args(1, 1)
        with self.assertRaises(ckpa.CkpaError):
            w.append(5_000_000, 5_000_000, 7, 2, code=c, payload=payload)
        w.abort()

    def test_sync_around_each_publication(self):
        p = self.tmp("w.ckpa")
        w = ckpa.CkpaWriter.create(p, channels=16)
        calls = []
        real = ckpa.os.fsync
        ckpa.os.fsync = lambda fd: calls.append(len(w.ops))
        try:
            for i in range(256):
                c, payload = row_args(i, 1)
                w.append(i * 5_000_000, 5_000_000, 7, i + 1, code=c, payload=payload)
            w.close()
        finally:
            ckpa.os.fsync = real
        self.assertEqual(calls, [257, 258, 259, 260])

    def test_writer_checks_session_and_sequence(self):
        p = self.tmp("w.ckpa")
        w = ckpa.CkpaWriter.create(p, channels=16)
        c, payload = row_args(0, 1)
        w.append(0, 5_000_000, 7, 1, code=c, payload=payload)
        size = os.path.getsize(p)
        with self.assertRaises(ckpa.CkpaError):
            w.append(1, 5_000_000, 7, 3, code=c, payload=payload)
        with self.assertRaises(ckpa.CkpaError):
            w.append(1, 5_000_000, 8, 2, code=c, payload=payload)
        self.assertEqual(os.path.getsize(p), size)
        w.abort()

class FinalRegressionChecks(_Tmp):
    def test_damaged_closing_magic(self):
        for n in (256, 300):
            p = self.tmp("magic.ckpa")
            make(p, n)
            first = ckpa.open_reader(p)
            w = ckpa.CkpaWriter.resume(p)
            for i in range(n, n+20):
                c, payload = row_args(i, 1)
                w.append(i, 1, 7, i+1, c, payload)
            w.close()
            original = _img(p)
            for off in range(4):
                image = bytearray(original)
                image[first.E+off] ^= 1
                _put(p, image)
                result = ckpa.open_reader(p)
                self.assertEqual(result.count, n+20)
                self.assertTrue(result.warnings)
                with self.assertRaises(ckpa.CkpaError): ckpa.open_reader(p, strict=True)
                with self.assertRaises(ckpa.CkpaError): ckpa.CkpaWriter.resume(p)
                # Losing the internal pair does not confirm its rows: remove only
                # the valid final closing pair and retain all resumed rows.
                final_E = ckpa._read(original, True).E
                _put(p, image[:final_E])
                opened = ckpa.open_reader(p)
                self.assertEqual(opened.count, n+20)
                self.assertEqual(opened.durable, 256)
                self.assertFalse(opened.complete)
                self.assertFalse(opened.tail_ambiguous)
                with self.assertRaises(ckpa.CkpaError): ckpa.open_reader(p, strict=True)
                with self.assertRaises(ckpa.CkpaError): ckpa.CkpaWriter.resume(p)
                if n == 300:
                    bad_crc = bytearray(image)
                    row_length = struct.unpack_from("<I", bad_crc, first.size+4)[0]
                    bad_crc[first.size+row_length-1] ^= 1
                    _put(p, bad_crc)
                    self.assertEqual(ckpa.open_reader(p).count, n)
                # Invalid following structure cannot justify skipping the lost pair.
                image[first.size] ^= 1
                _put(p, image)
                self.assertEqual(ckpa.open_reader(p).count, n)
                # Nor can a damaged checkpoint or a truncated pair.
                image = bytearray(original)
                image[first.E+off] ^= 1
                image[first.size-1] ^= 1
                _put(p, image)
                self.assertEqual(ckpa.open_reader(p).count, n)
                _put(p, image[:first.size-10])
                self.assertEqual(ckpa.open_reader(p).count, n)

    def test_short_write_breaks_writer(self):
        p = self.tmp("short.ckpa")
        w = ckpa.CkpaWriter.create(p, channels=16)
        real = w.f
        class ShortFile:
            def __getattr__(self, name): return getattr(real, name)
            def write(self, data): return real.write(data[:1])
        w.f = ShortFile()
        with self.assertRaises(OSError): w.append(0, 1, 7, 1)
        self.assertTrue(w.broken)
        with self.assertRaises(ckpa.CkpaError): w.append(0, 1, 7, 1)
        with self.assertRaises(ckpa.CkpaError): w.close()
        w.abort()

    def test_sync_failure_breaks_writer(self):
        p = self.tmp("sync.ckpa")
        w = ckpa.CkpaWriter.create(p, channels=16)
        real = ckpa.os.fsync
        def fail(fd): raise OSError("injected sync failure")
        ckpa.os.fsync = fail
        try:
            with self.assertRaises(OSError): w.close()
        finally:
            ckpa.os.fsync = real
        self.assertTrue(w.broken)
        with self.assertRaises(ckpa.CkpaError): w.append(0, 1, 7, 1)
        with self.assertRaises(ckpa.CkpaError): w.close()
        w.abort()

    def test_sequence_capacity_precheck(self):
        full = ckpa._sta(1, 1 << 32, 0, 0, 7, 5, 4, 0)
        self.assertEqual(struct.unpack_from("<III", full, 60), (7, 0, 0xffffffff))
        self.assertEqual(struct.unpack_from("<I", full, 52)[0], 1)
        # Boundary injection; this does not generate billions of rows.
        p = self.tmp("capacity.ckpa")
        w = ckpa.CkpaWriter.create(p, channels=16)
        before = _img(p)
        w.count = 1 << 32
        # A complete cycle would next repeat (session=7, seq=0). Keep the
        # sequence/session valid so an unrelated error cannot satisfy this test.
        w.session, w.first, w.lastseq = 7, 0, 0xffffffff
        try:
            with self.assertRaisesRegex(ckpa.CkpaError, "^sequence space exhausted$"):
                w.append(0, 1, 7, 0)
            self.assertEqual(_img(p), before)
        finally:
            w.abort()
        with self.assertRaises(ckpa.CkpaError):
            ckpa._sta(1, (1 << 32)+1, 0, 0, 7, 0, 0, 0)

    def test_close_generation_precheck(self):
        # Artificial counter boundary, not a reachable small-file history.
        p = self.tmp("generation.ckpa")
        w = ckpa.CkpaWriter.create(p, channels=16)
        before = _img(p)
        w.generation = (1 << 63)-1
        with self.assertRaises(ckpa.CkpaError): w.close()
        self.assertEqual(_img(p), before)
        w.abort()

if __name__ == "__main__":
    unittest.main()
