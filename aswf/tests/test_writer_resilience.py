"""Writer resilience: a rejected row or a failed write must not destroy the recording."""
from pathlib import Path
import errno, os, tempfile, unittest
from unittest import mock
from aswf import AswfError, AswfReader, AswfWriter


class FlakyOut:
    """Wraps the real file object and raises OSError after a partial write."""

    def __init__(self, real):
        self.real = real
        self.limit = None

    def write(self, data):
        if self.limit is None:
            return self.real.write(data)
        part = data[: self.limit]
        self.real.write(part)
        raise OSError(errno.ENOSPC, "disk full")

    def __getattr__(self, name):
        return getattr(self.real, name)


class ResilienceTest(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.dir = Path(tmp.name)
        self.path = self.dir / "run.aswf"

    def parts(self):
        return sorted(self.dir.glob("*.part"))

    def counts(self, path):
        with AswfReader(path) as r:
            self.assertEqual(r.verify(), len(r))
            return [list(x.counts) for x in r]

    def test_rejected_row_keeps_writer(self):
        w = AswfWriter(self.path, 1)
        w.write([1], sequence=0)
        with self.assertRaises(AswfError):
            w.write([2], sequence=0)
        w.write([3], sequence=1)
        w.close()
        self.assertTrue(self.path.exists())
        self.assertEqual(self.counts(self.path), [[1], [3]])
        self.assertEqual(self.parts(), [])

    def test_rejected_unit_change_keeps_writer(self):
        w = AswfWriter(self.path, 1)
        w.write([1], telemetry={"org.example.distance.v1": {"unit": "m", "value": 1}})
        with self.assertRaises(AswfError):
            w.write([2], telemetry={"org.example.distance.v1": {"unit": "cm", "value": 1}})
        w.write([3], telemetry={"org.example.distance.v1": {"unit": "m", "value": 2}})
        w.close()
        self.assertEqual(self.counts(self.path), [[1], [3]])
        self.assertEqual(self.parts(), [])

    def test_disk_error_keeps_prefix(self):
        w = AswfWriter(self.path, 1)
        w.write([1], sequence=0)
        w.write([2], sequence=1)
        flaky = FlakyOut(w._out)
        w._out = flaky
        flaky.limit = 7
        with self.assertRaises(OSError):
            w.write([3], sequence=2)
        self.assertEqual(len(self.parts()), 1)
        with self.assertRaises(AswfError):
            w.write([4], sequence=3)
        w.close()
        self.assertEqual(self.counts(self.path), [[1], [2]])
        self.assertEqual(self.parts(), [])

    def test_abort_still_discards(self):
        w = AswfWriter(self.path, 1)
        w.write([1])
        w.abort()
        self.assertFalse(self.path.exists())
        self.assertEqual(self.parts(), [])

    def test_link_failure_falls_back(self):
        w = AswfWriter(self.path, 1)
        w.write([1], sequence=0)
        w.write([2], sequence=1)
        with mock.patch.object(os, "link", side_effect=OSError(errno.EPERM, "no link"), create=True), \
             mock.patch.object(os, "rename", side_effect=OSError(errno.EPERM, "no rename")):
            w.close()
        self.assertEqual(self.counts(self.path), [[1], [2]])
        self.assertEqual(self.parts(), [])

    def test_publish_failure_keeps_part(self):
        w = AswfWriter(self.path, 1)
        w.write([1])
        def deny(src, dst):
            raise OSError(errno.EPERM, "denied", str(src), None, str(dst))
        with mock.patch.object(os, "link", side_effect=deny, create=True), \
             mock.patch.object(os, "rename", side_effect=deny), \
             mock.patch.object(os, "replace", side_effect=deny):
            with self.assertRaises(OSError) as ctx:
                w.close()
        p = self.parts()
        self.assertEqual(len(p), 1)
        self.assertFalse(self.path.exists())
        self.assertIn(p[0].name, str(ctx.exception))
        w.close()
        self.assertEqual(self.counts(self.path), [[1]])
        self.assertEqual(self.parts(), [])

    def test_target_taken_keeps_part(self):
        w = AswfWriter(self.path, 1)
        w.write([1])
        self.path.write_bytes(b"other writer")
        with self.assertRaises(FileExistsError):
            w.close()
        self.assertEqual(self.path.read_bytes(), b"other writer")
        p = self.parts()
        self.assertEqual(len(p), 1)
        self.assertEqual(self.counts(p[0]), [[1]])


BIG = [(i * 7919) % 65521 for i in range(1024)]
UNIT = "org.example.distance.v1"


class InterruptedOut(FlakyOut):
    def write(self, data):
        if self.limit is None:
            return self.real.write(data)
        self.real.write(data[: self.limit])
        raise KeyboardInterrupt


class StuckOut(FlakyOut):
    def __init__(self, real):
        super().__init__(real)
        self.stuck = True

    def close(self):
        if self.stuck:
            raise OSError(errno.EIO, "stuck")
        self.real.close()


class InterruptingSet(set):
    def add(self, item):
        raise KeyboardInterrupt


class FailurePointTest(unittest.TestCase):
    setUp = ResilienceTest.setUp
    parts = ResilienceTest.parts
    counts = ResilienceTest.counts

    def reference(self, channels, rows):
        p = self.dir / "ref.aswf"
        w = AswfWriter(p, channels)
        for i, row in enumerate(rows):
            w.write(row, sequence=i)
        w.close()
        data = p.read_bytes()
        p.unlink()
        return data

    def test_partial_long_row_is_cut(self):
        w = AswfWriter(self.path, 1024)
        w.write(BIG, sequence=0)
        flaky = FlakyOut(w._out)
        w._out = flaky
        flaky.limit = 600
        with self.assertRaises(OSError):
            w.write(BIG, sequence=1)
        w.close()
        self.assertEqual(self.path.read_bytes(), self.reference(1024, [BIG]))

    def test_header_and_rows_reach_disk(self):
        w = AswfWriter(self.path, 1)
        part = self.parts()[0]
        self.assertEqual(os.path.getsize(part), w._good)
        w.write([1])
        self.assertEqual(os.path.getsize(part), w._good)
        w.write([2])
        self.assertEqual(os.path.getsize(part), w._good)
        w.close()

    def test_first_row_failure_keeps_header(self):
        w = AswfWriter(self.path, 1)
        fd = os.open(self.parts()[0], os.O_RDONLY)
        os.dup2(fd, w._out.fileno())
        os.close(fd)
        with self.assertRaises(OSError):
            w.write([1])
        w.close()
        self.assertEqual(self.counts(self.path), [])

    def test_lost_data_is_not_published(self):
        w = AswfWriter(self.path, 1)
        w.write([1], sequence=0)
        flaky = FlakyOut(w._out)
        w._out = flaky
        flaky.limit = 0
        with self.assertRaises(OSError):
            w.write([2], sequence=1)
        part = self.parts()[0]
        os.truncate(part, 10)
        with self.assertRaises(AswfError):
            w.close()
        self.assertFalse(self.path.exists())
        self.assertEqual(self.parts(), [part])
        self.assertEqual(os.path.getsize(part), 10)
        w.abort()

    def test_partial_index_entry_is_cut(self):
        w = AswfWriter(self.path, 1)
        w.write([1], sequence=0)
        flaky = FlakyOut(w._index)
        w._index = flaky
        flaky.limit = 3
        with self.assertRaises(OSError):
            w.write([2], sequence=1)
        w.close()
        self.assertEqual(self.path.read_bytes(), self.reference(1, [[1]]))

    def test_interrupt_before_commit_drops_row(self):
        w = AswfWriter(self.path, 1)
        w.write([1], sequence=0)
        w._seen = InterruptingSet(w._seen)
        with self.assertRaises(KeyboardInterrupt):
            w.write([2], sequence=1)
        self.assertEqual(w.count, 1)
        w.close()
        self.assertEqual(self.path.read_bytes(), self.reference(1, [[1]]))

    def test_interrupt_mid_row(self):
        w = AswfWriter(self.path, 1024)
        w.write(BIG, sequence=0)
        out = InterruptedOut(w._out)
        w._out = out
        out.limit = 600
        with self.assertRaises(KeyboardInterrupt):
            w.write(BIG, sequence=1)
        out.limit = None  # only the first write is interrupted
        with self.assertRaises(AswfError):
            w.write(BIG, sequence=2)
        w.close()
        self.assertEqual(self.path.read_bytes(), self.reference(1024, [BIG]))

    def test_fallback_keeps_foreign_target(self):
        w = AswfWriter(self.path, 1)
        w.write([1])
        self.path.write_bytes(b"other writer")
        with mock.patch.object(os, "link", side_effect=OSError(errno.EPERM, "no link"), create=True), \
             mock.patch.object(os, "rename", side_effect=OSError(errno.EPERM, "no rename")):
            with self.assertRaises(FileExistsError):
                w.close()
        self.assertEqual(self.path.read_bytes(), b"other writer")
        self.assertEqual(len(self.parts()), 1)

    def test_rejected_row_does_not_fix_unit(self):
        w = AswfWriter(self.path, 1)
        with self.assertRaises(AswfError):
            w.write([1, 2], telemetry={UNIT: {"unit": "cm", "value": 1}})
        w.write([3], telemetry={UNIT: {"unit": "m", "value": 1}})
        w.close()
        self.assertEqual(self.counts(self.path), [[3]])

    def test_failed_close_releases_part(self):
        w = AswfWriter(self.path, 1)
        w.write([1], sequence=0)
        with mock.patch.object(os, "fsync", side_effect=OSError(errno.EIO, "fsync")):
            with self.assertRaises(OSError):
                w.close()
        self.assertTrue(w._out.closed)
        w.close()
        self.assertEqual(self.path.read_bytes(), self.reference(1, [[1]]))

    def test_retry_opens_no_second_handle(self):
        w = AswfWriter(self.path, 1)
        w.write([1], sequence=0)
        stuck = StuckOut(w._out)
        w._out = stuck
        stuck.limit = 0
        with self.assertRaises(OSError):
            w.write([2], sequence=1)
        with mock.patch("builtins.open", side_effect=AssertionError("second handle")):
            with self.assertRaises(OSError):
                w.close()
        stuck.stuck = False
        w.close()
        self.assertEqual(self.path.read_bytes(), self.reference(1, [[1]]))


if __name__ == "__main__":
    unittest.main()
