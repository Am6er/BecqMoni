"""Cold-open C99 tests. Every operation uses a new process and the same path."""
import os
from pathlib import Path
from struct import pack, pack_into, unpack_from
import subprocess
import sys
import tempfile
import unittest
from zlib import crc32

HERE = Path(__file__).resolve().parent
C = HERE.parent / "sdk/c"
sys.path.insert(0, str(HERE))
from test_c_writer import compile_fixture, aswf


def compile_resume(directory, *flags):
    exe = directory / ("resume.exe" if os.name == "nt" else "resume")
    subprocess.run([os.environ.get("CC", "gcc"), "-std=c99", "-pedantic", "-O2",
                    "-Wall", "-Wextra", "-Werror", "-Wframe-larger-than=3584",
                    *flags, "-I", C, HERE/"c_resume.c", C/"aswf7_resume.c",
                    C/"aswf7_writer.c", "-o", exe], check=True)
    return exe


class Resume(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        tmp = tempfile.TemporaryDirectory()
        cls.addClassCleanup(tmp.cleanup)
        cls.folder = Path(tmp.name)
        cls.exe = compile_resume(cls.folder)
        cls.variants = [cls.exe]
        for cap in (512, 36944):
            target = cls.folder / str(cap)
            target.mkdir()
            flags = ["-include", HERE/"c_resume_io.h"] if cap == 512 else []
            cls.variants.append(compile_resume(target, "-DASWF7_RESUME_CAP=%d" % cap, *flags))
        compile_fixture(C/"aswf7_writer.c", cls.folder)
        cls.path = cls.folder/"cold.aswf"

    def setUp(self):
        if self.path.exists():
            self.path.unlink()

    def call(self, mode, rc=0, unchanged=False):
        before = self.path.read_bytes()
        result = subprocess.run([self.exe, mode, self.path], capture_output=True)
        self.assertEqual(result.returncode, rc, (mode, result.stderr, len(before)))
        if unchanged or rc == 1:
            self.assertEqual(self.path.read_bytes(), before)
        return self.path.read_bytes()

    def create(self, count, **kw):
        with aswf.AswfWriter.create_append_only(self.path, 2, **kw) as w:
            for i in range(count):
                w.write([1, 0], session=7, sequence=(0xfffffffb+i) & 0xffffffff)
        return self.path.read_bytes()

    def test_rollover(self):
        for count in (1, 5, 6, 255, 256, 257, 511, 512, 769):
            with self.subTest(count=count):
                self.setUp()
                image = self.create(count)
                self.call("noop", unchanged=True)
                self.call("reject", unchanged=True)
                self.call("session", 6, unchanged=True)
                for i in range(2):
                    data = self.call("resume")
                    self.assertTrue(data.startswith(image))
                    image = data
                with aswf.AswfReader(self.path) as reader:
                    self.assertEqual(reader.verify(), count+2)
                    for i, row in enumerate(reader):
                        self.assertEqual((row.session, row.sequence, list(row.counts)),
                                         (7, (0xfffffffb+i) & 0xffffffff, [1, 0]))

    def test_c_files(self):
        for prefix, rows, mode in (("mask", 520, "resume"), ("partial", 257, "recover")):
            before = (self.folder/(prefix+"31.aswf")).read_bytes()
            self.path.write_bytes(before)
            self.assertTrue(self.call(mode).startswith(before))
            with aswf.AswfReader(self.path) as reader:
                self.assertEqual(reader.verify(), rows+1)
                self.assertEqual(reader.read_row(rows).sequence, rows-5)
        self.path.write_bytes((self.folder/"mask15.aswf").read_bytes())
        self.call("recover", 1)
        self.call("resume", 1)

    def test_publications(self):
        image = self.create(256)
        for cut in (1, 47, 48, 49, 135, 136, 137, 183, 184):
            self.path.write_bytes(image[:-cut])
            self.call("resume", 1)
            self.call("abort", unchanged=True)
            self.call("reject", unchanged=True)
            if cut not in (136, 184):
                self.call("notrim", 1)
            self.assertEqual(self.call("seal"), image)
        self.path.write_bytes(image[:-150])
        self.assertTrue(self.call("recover").startswith(image[:-136]+b"BLK7"))
        self.call("noop", unchanged=True)

    def test_partial_block(self):
        closed = self.create(256)
        whole = self.call("resume")
        after = whole[len(closed):]
        row = after.index(b"ROW7")
        for size in (1, 30, 32, 35, row-1, row, row+1, row+7, row+15, row+38,
                     row+41, row+45, row+46, row+49):
            self.path.write_bytes(closed+after[:size])
            self.assertEqual(self.call("seal"), closed)
        self.path.write_bytes(closed+after[:row+38])
        self.call("failtrim", 6, unchanged=True)
        self.assertEqual(self.call("recover"), whole)
        self.path.write_bytes(closed+after[:row+50])
        self.assertEqual(self.call("seal"), whole)

    def test_ambiguity_and_corruption(self):
        image = self.create(256)
        after = self.call("resume")
        for i in (0, 29, image.index(b"CKP7")+48, image.index(b"BLK7")+30,
                  image.index(b"ROW7")+20, len(image)-125, len(image)-50,
                  len(image)+34, len(after)-1):
            bad = bytearray(after)
            bad[i] ^= 1
            self.path.write_bytes(bad)
            self.call("recover", 1)
        for at, length, offset in ((-48, 48, 8), (-136, 88, 44),
                                   (image.index(b"ROW7"), 50, 8)):
            bad = bytearray(image)
            if at < 0:
                at += len(bad)
            bad[at+offset] ^= 1
            pack_into("<I", bad, at+length-4, crc32(bad[at:at+length-4]))
            self.path.write_bytes(bad)
            self.call("recover", 1)
        # Inflated size hides a complete row, or another valid nested record.
        self.setUp()
        with aswf.AswfWriter.create_append_only(self.path, 128) as w:
            w.write([0]*128, session=1, sequence=0)
        prefix = self.path.read_bytes()
        header = pack("<4sIQqQIIBBH", b"ROW7", 176, 1, 0, 1, 1, 1, 1, 0, 0)
        row = bytearray(header)
        row[4:8] = pack("<I", 48)
        row[40] = 0
        row += pack("<I", crc32(row))
        for tail in (header+row, header[:8]+row[8:]+b"CKP", header[:36]+b"\0"*4):
            self.path.write_bytes(prefix+tail)
            self.call("recover", 1)
        self.path.write_bytes(prefix+header+b"\0"*12)
        self.assertEqual(self.call("seal"), prefix)

    def test_empty_and_sync(self):
        image = self.create(0)
        self.call("resume", 1)
        self.call("recover", 1)
        self.path.write_bytes(image[:-112])
        self.call("failsync", 6)
        self.call("resume", 1)
        self.call("recover")
        with aswf.AswfReader(self.path) as reader:
            self.assertEqual(reader.verify(), 2)

    def test_sessions(self):
        for kind in ("export", "stitched"):
            self.setUp()
            with aswf.AswfWriter.create_append_only(self.path, 2, calibration=[0, 1],
                    baseline=[1, 2], metadata={"kind": kind, "source": "native"}) as w:
                for seq in (11, 14, 12):
                    w.write([1, 0], session=42, sequence=seq)
                w.write([0, 2, 0], grid=255, calibration=[1, 2], session=7, sequence=0)
            before = self.path.read_bytes()
            self.assertTrue(self.call("session").startswith(before))
            self.call("session", 6, unchanged=True)
            self.call("noop", unchanged=True)
            with aswf.AswfReader(self.path) as reader:
                self.assertEqual(reader.verify(), 5)
                last = reader.read_row(4)
                self.assertEqual((last.session, last.sequence), (42, 13))

    def test_metadata(self):
        # Build an open recording independently. Header and slot CRCs are valid
        # even for bad JSON. No row or closing pair can mask a parser defect.
        def header(extra):
            raw = (b'{"kind":"segment","source":"native","record_id":"' +
                   b'a'*32 + b'"' + extra + b'}')
            head = pack("<4sHHIHBBIII", b"ASW7", 7, 4, len(raw), 2, 0, 0, 31, 0, 0)
            h = crc32(head+raw)
            slot = pack("<4sIQQQQI", b"CKP7", 0, 0, 0, 128+len(raw), 0, h)
            return head+pack("<I", h)+raw+slot+pack("<I", crc32(slot))+bytes(48)

        # Depth counts objects and arrays, including the root, never scalars.
        for arrays in (15, 16):
            raw = header(b',"x":' + b'['*arrays + b'0' + b']'*arrays)
            self.path.write_bytes(raw)
            if arrays == 15:
                self.assertTrue(self.call("recover").startswith(raw))
                self.call("noop", unchanged=True)
                with aswf.AswfReader(self.path) as reader:
                    self.assertEqual(reader.verify(), 1)
            else:
                self.call("recover", 1)

        for extra in (b',', br',"\u006bind":"segment"', b',"title":0',
                      b',"recovered":true', b',"recovery_reason":"missing"',
                      b',"aswt_hex":"00"', br',"x":0,"\u0078":1',
                      b',"original":{"x":[{"a":1,"a":2}]}', b',"original":[]',
                      b',"calibration":[1e400]', b',"grids":{"1":{}}',
                      b',"grids":{"1":{"channels":2,"calibration":[]}}',
                      b',"fields":{"16384":"name","16385":"name"}'):
            with self.subTest(extra=extra):
                self.path.write_bytes(header(extra))
                self.call("recover", 1)
        self.path.write_bytes(header(br',"\u0074itle":"x","original":{"a":[1e400]}'
                                     br',"grids":{"\u0031":{"channels":2}}'
                                     br',"fields":{"\u00316384":"test"}'))
        self.call("recover")
        self.call("noop", unchanged=True)
        with aswf.AswfReader(self.path) as reader:
            self.assertEqual(reader.verify(), 1)

    def test_grid_fields_and_units(self):
        meta = {"kind": "segment", "source": "native", "fields": {"16384": "abc"},
                "grids": {"1": {"channels": 3, "calibration": [0, 1]}}}
        with aswf.AswfWriter.create_append_only(self.path, 2, metadata=meta) as w:
            w.write([1, 0, 0], grid=1, fields={16384: b"xyz"},
                    telemetry={"temp": {"unit": "°C", "value": 21}})
            w.write([0, 0, 2], grid=255, calibration=[0, 1],
                    fields={4: pack("<HHI", 0, 3, 0)})
        before = self.path.read_bytes()
        self.assertTrue(self.call("resume").startswith(before))
        with aswf.AswfReader(self.path) as reader:
            self.assertEqual(reader.verify(), 3)
        pos = before.index(b"ROW7")
        length = unpack_from("<I", before, pos+4)[0]
        bad = bytearray(before[:pos+length])
        tag = bad.index(pack("<HH", 16384, 3)+b"xyz")
        bad[tag+1] |= 128
        pack_into("<I", bad, len(bad)-4, crc32(bad[pos:-4]))
        self.path.write_bytes(bad)
        self.call("recover", 1)

    def test_capacity(self):
        # The default budget fits 336 disjoint session ranges. An overflow
        # must leave the entire input untouched, even during recovery.
        with aswf.AswfWriter.create_append_only(self.path, 2,
                metadata={"kind": "export", "source": "native"}) as w:
            for i in range(337):
                w.write([0, 1], session=i, sequence=0)
        self.call("recover", 1)
        self.call("resume", 1)

    def test_memory_and_io(self):
        for exe, budget in zip(self.variants[:2], (8500, 8000)):
            sizes = subprocess.check_output([exe, "sizes"]).split()
            self.assertLessEqual(sum(map(int, sizes)), budget)
        self.exe = self.variants[1]
        with aswf.AswfWriter.create_append_only(self.path, 8192,
                metadata={"kind": "segment", "source": "native", "title": "a"*3000}) as w:
            w.write([0]*8192)
        closed = self.path.read_bytes()
        result = subprocess.run([self.exe, "failpage", self.path], capture_output=True)
        self.assertEqual((result.returncode, result.stderr.strip()), (1, b"open: -2"))
        self.assertEqual(self.path.read_bytes(), closed)
        complete = self.call("resume")
        self.path.write_bytes(closed)
        partial = self.call("failpayload", 6)
        self.assertEqual(partial, complete[:len(closed)+44+2027])
        self.assertEqual(self.call("recover"), complete)
        # A failed re-read of a partial tail must not authorize truncation.
        self.setUp()
        with aswf.AswfWriter.create_append_only(self.path, 8192) as w:
            w.write([0]*8192)
        closed = self.path.read_bytes()
        self.call("failpayload", 6)
        self.call("failpage", 1)
        self.assertEqual(self.call("seal"), closed)

    def test_paged_resume(self):
        # Both the JSON and the dense payload are much larger than the I/O
        # page. The 128 declared ids span the complete private range.
        fields = {str(16384+i): "private-%d" % i for i in range(127)}
        fields["32767"] = "last"
        metadata = {"kind": "segment", "source": "native", "fields": fields,
                    "title": "X"*30000, "calibration": [0.125, 1.75]}
        with aswf.AswfWriter.create_append_only(self.path, 8192, metadata=metadata,
                baseline=[0.25]*8192, baseline_type=2) as w:
            w.write([0xffffffff]*8192, fields={16384: b"a"*2000, 32767: b"xyz"})
            w.write([i % 16 for i in range(8192)])
        original = self.path.read_bytes()
        first = original.index(b"ROW7")
        second = original.index(b"ROW7", first+4)
        self.assertEqual((original[first+40], original[second+40]), (4, 64))
        self.assertGreater(len(original)-second, 4096)
        for exe in self.variants:
            self.path.write_bytes(original)
            subprocess.run([exe, "resume", self.path], check=True)
            data = self.path.read_bytes()
            self.assertTrue(data.startswith(original))
            with aswf.AswfReader(self.path) as reader:
                self.assertEqual(reader.verify(), 3)
                self.assertEqual(list(reader.read_row(2).counts), [1]+[0]*8191)
            if exe == self.exe:
                reference = data
            else:
                self.assertEqual(data, reference)
        # Recomputed CRC must not hide an invalid G64 descriptor on a later page.
        bad = bytearray(original)
        bad[second+44+40*33] = 127
        length = unpack_from("<I", bad, second+4)[0]
        pack_into("<I", bad, second+length-4, crc32(bad[second:second+length-4]))
        self.path.write_bytes(bad)
        self.call("recover", 1)
        bad = bytearray(original)
        tag = bad.index(pack("<HH", 32767, 3)+b"xyz")
        pack_into("<H", bad, tag, 32766)
        pack_into("<I", bad, second-4, crc32(bad[first:second-4]))
        self.path.write_bytes(bad)
        self.call("recover", 1)

    def test_paged_delta(self):
        # A long prefix in the identity table and a long suffix of sensor
        # units surround a delta whose middle also spans multiple pages.
        sensors = {"sensor-%03d" % i: {"unit": "kelvin", "value": i} for i in range(52)}
        with aswf.AswfWriter.create_append_only(self.path, 2,
                metadata={"kind": "export", "source": "native"}) as w:
            for i in range(256):
                w.write([1, 0], session=i % 180, sequence=i//180,
                        telemetry=sensors if not i else {})
            for i in range(256):
                w.write([1, 0], session=90+i%90, sequence=1+i//90)
            for i in range(256):
                w.write([1, 0], session=179, sequence=4+i)
        image = self.path.read_bytes()
        delta = image.index(b"DIF7")
        self.assertGreater(unpack_from("<I", image, delta+4)[0], 1024)
        for exe in self.variants:
            self.path.write_bytes(image)
            subprocess.run([exe, "resume", self.path], check=True)
            result = self.path.read_bytes()
            self.assertTrue(result.startswith(image+b"BLK7"))
            self.call("noop", unchanged=True)
            with aswf.AswfReader(self.path) as reader:
                self.assertEqual(reader.verify(), 769)
            if exe == self.exe:
                reference = result
            else:
                self.assertEqual(result, reference)
        self.path.write_bytes(image[:delta+1032])
        self.call("seal")
        with aswf.AswfReader(self.path) as reader:
            self.assertEqual(reader.verify(), 512)
        bad = bytearray(image[:delta+1032])
        bad[-1] ^= 1
        self.path.write_bytes(bad)
        self.call("recover", 1)

    def test_paged_tail(self):
        with aswf.AswfWriter.create_append_only(self.path, 8192) as w:
            w.write([0]*8192, session=1, sequence=0)
        prefix = self.path.read_bytes()
        header = pack("<4sIQqQIIBBH", b"ROW7", 8240, 1, 0, 1, 1, 1, 1, 0, 0)
        row = pack("<4sIQqQIIBBH", b"ROW7", 48, 1, 0, 1, 1, 1, 0, 0, 0)
        row += pack("<I", crc32(row))
        self.path.write_bytes(prefix+header+bytes(2002)+row)
        self.call("recover", 1)
        self.path.write_bytes(prefix+header+bytes(2002))
        self.assertEqual(self.call("seal"), prefix)
        with aswf.AswfWriter.resume(self.path) as w:
            w.write([1]*8192, telemetry={"sensor-%d" % i: {"unit": "V", "value": 1}
                                        for i in range(70)})
        image = self.path.read_bytes()
        row = len(prefix)
        end = row + unpack_from("<I", image, row+4)[0]
        self.path.write_bytes(image[:end-2])
        self.assertEqual(self.call("seal"), prefix)
        self.path.write_bytes(image[:end-2]+bytes([image[end-2] ^ 1]))
        self.call("recover", 1)

    def test_wide_reopen(self):
        with aswf.AswfWriter.create_append_only(self.path, 65536) as w:
            w.write([0]*65536)
        original = self.path.read_bytes()
        self.assertTrue(self.call("resume").startswith(original))
        self.call("noop", unchanged=True)
        self.call("resume")
        with aswf.AswfReader(self.path) as reader:
            self.assertEqual(reader.verify(), 3)
            self.assertEqual(list(reader.read_row(2).counts), [1]+[0]*65535)

    def test_sensors(self):
        with aswf.AswfWriter.create_append_only(self.path, 2,
                baseline=[0.25, 4], baseline_type=2) as w:
            for i in range(514):
                w.write([1, 0], session=7, sequence=(i-5) & 0xffffffff,
                        telemetry={"org.example.pressure.v1": {"unit": "Pa", "value": 21}}
                        if i in (0, 513) else {})
        image = self.path.read_bytes()
        self.assertIn(b"DIF7", image)
        self.assertTrue(self.call("resume").startswith(image))
        self.call("noop", unchanged=True)
        with aswf.AswfReader(self.path) as reader:
            self.assertEqual(reader.verify(), 515)
            self.assertEqual(reader.baseline, (0.25, 4))


if __name__ == "__main__":
    unittest.main()
