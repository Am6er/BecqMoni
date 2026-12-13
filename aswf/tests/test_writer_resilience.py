"""Resilience tests for the single-file ASWF writer."""
import errno
import io
import os
import tempfile
import unittest
from pathlib import Path
from unittest import mock

from aswf import AswfError, AswfReader, AswfWriter
from aswf.writer import _write_all


class FlakyOut:
    def __init__(self, real, limit):
        self.real, self.limit = real, limit

    def write(self, data):
        if self.limit is None:
            return self.real.write(data)
        n = min(self.limit, len(data))
        self.real.write(data[:n])
        self.limit = None
        raise OSError(errno.ENOSPC, "disk full")

    def __getattr__(self, name):
        return getattr(self.real, name)


class ResilienceTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.dir = Path(self.tmp.name)
        self.path = self.dir / "run.aswf"

    def files(self):
        return sorted(p.name for p in self.dir.iterdir())

    def counts(self, path=None):
        with AswfReader(path or self.path) as reader:
            self.assertEqual(reader.verify(), len(reader))
            return [list(row.counts) for row in reader]

    def test_rejected_row_keeps_writer_and_file(self):
        writer = AswfWriter(self.path, 1)
        self.assertTrue(self.path.exists())
        before = self.path.read_bytes()
        writer.write([1], sequence=0)
        good = self.path.read_bytes()
        with self.assertRaises(AswfError):
            writer.write([2], sequence=0)
        self.assertEqual(self.path.read_bytes(), good)
        writer.write([3], sequence=1)
        writer.close()
        self.assertEqual(self.counts(), [[1], [3]])
        self.assertEqual(self.files(), ["run.aswf"])
        self.assertNotEqual(before, good)

    def test_rejected_unit_does_not_change_sensor_state(self):
        writer = AswfWriter(self.path, 1)
        writer.write([1], telemetry={"org.example.distance.v1": {"unit": "m", "value": 1}})
        with self.assertRaises(AswfError):
            writer.write([2], telemetry={"org.example.distance.v1": {"unit": "cm", "value": 1}})
        writer.write([3], telemetry={"org.example.distance.v1": {"unit": "m", "value": 2}})
        writer.close()
        self.assertEqual(self.counts(), [[1], [3]])

    def test_partial_disk_write_keeps_committed_prefix(self):
        writer = AswfWriter(self.path, 1024)
        values = [(i * 7919) % 65521 for i in range(1024)]
        writer.write(values, sequence=0)
        writer._out = FlakyOut(writer._out, 600)
        with self.assertRaises(OSError):
            writer.write(values, sequence=1)
        with self.assertRaises(AswfError):
            writer.write(values, sequence=2)
        writer.close()
        self.assertEqual(self.counts(), [values])
        self.assertEqual(self.files(), ["run.aswf"])

    def test_exception_in_context_keeps_raw_prefix_without_footer(self):
        with self.assertRaisesRegex(RuntimeError, "interrupted"):
            with AswfWriter(self.path, 1) as writer:
                writer.write([7])
                writer.write([8])
                raise RuntimeError("interrupted")
        self.assertTrue(self.path.exists())
        self.assertEqual(self.files(), ["run.aswf"])
        self.assertEqual(self.path.stat().st_size, writer._good)
        self.assertGreaterEqual(self.path.read_bytes().rfind(b"ROW7"), 0)
        with self.assertRaises(AswfError):
            AswfReader(self.path)

    def test_exception_after_partial_row_truncates_to_committed_prefix(self):
        with self.assertRaises(OSError):
            with AswfWriter(self.path, 1024) as writer:
                values = [(i * 7919) % 65521 for i in range(1024)]
                writer.write(values, sequence=0)
                writer._out = FlakyOut(writer._out, 600)
                writer.write(values, sequence=1)
        self.assertEqual(self.path.stat().st_size, writer._good)
        self.assertEqual(self.path.read_bytes().rfind(b"ROW7"), writer._start)
        with self.assertRaises(AswfError):
            AswfReader(self.path)

    def test_explicit_abort_keeps_recording(self):
        writer = AswfWriter(self.path, 1)
        writer.write([1])
        writer.abort()
        writer.abort()
        self.assertEqual(self.path.stat().st_size, writer._good)
        self.assertEqual(self.files(), ["run.aswf"])

    def test_abort_does_not_delete_replacement(self):
        writer = AswfWriter(self.path, 1)
        writer.write([1])
        foreign = self.dir / "foreign"
        foreign.write_bytes(b"other writer")
        writer._out.close()
        os.replace(foreign, self.path)
        writer.abort()
        self.assertEqual(self.path.read_bytes(), b"other writer")

    def test_failed_context_close_rolls_back_footer_and_releases_handle(self):
        with mock.patch("aswf.writer.os.fsync", side_effect=OSError(errno.EIO, "fsync")):
            with self.assertRaises(OSError):
                with AswfWriter(self.path, 1) as writer:
                    writer.write([1])
                    before = self.path.read_bytes()
        self.assertTrue(writer._out.closed)
        self.assertEqual(self.path.read_bytes(), before)
        self.assertEqual(self.files(), ["run.aswf"])

    def test_lost_data_is_never_zero_filled(self):
        writer = AswfWriter(self.path, 1)
        writer.write([1])
        writer._out.truncate(writer._start)
        with self.assertRaises(AswfError):
            writer.close()
        writer.abort()
        self.assertEqual(self.path.stat().st_size, writer._start)

    def test_close_retries_after_fsync_failure(self):
        writer = AswfWriter(self.path, 1)
        writer.write([1])
        with mock.patch("aswf.writer.os.fsync", side_effect=OSError(errno.EIO, "fsync")):
            with self.assertRaises(OSError):
                writer.close()
        self.assertTrue(self.path.exists())
        writer.close()
        self.assertEqual(self.counts(), [[1]])
        self.assertEqual(self.files(), ["run.aswf"])

    def test_close_rebuilds_index_in_pages(self):
        writer = AswfWriter(self.path, 2)
        for i in range(8195):
            writer.write([i & 255, (i >> 8) & 255])
        writer.close()
        with AswfReader(self.path) as reader:
            self.assertEqual(reader.verify(), 8195)
            self.assertEqual(reader[8194].counts, [2, 32])
        self.assertEqual(self.files(), ["run.aswf"])

    def test_existing_target_is_never_overwritten(self):
        self.path.write_bytes(b"other writer")
        with self.assertRaises(FileExistsError):
            AswfWriter(self.path, 1)
        self.assertEqual(self.path.read_bytes(), b"other writer")
        self.assertEqual(self.files(), ["run.aswf"])

    def test_short_writes_are_completed(self):
        target = io.BytesIO()
        class Short:
            def write(self, data):
                return target.write(data[:max(1, len(data)//3)])
        _write_all(Short(), b"abcdefghij")
        target.seek(0)
        self.assertEqual(target.read(), b"abcdefghij")

    def test_index_write_failure_can_be_retried(self):
        writer = AswfWriter(self.path, 1)
        writer.write([1])
        from aswf import writer as module
        real = module._write_all
        calls = 0
        def fail_once(stream, data):
            nonlocal calls
            calls += 1
            if calls == 1:
                stream.write(data[:3])
                raise OSError(errno.ENOSPC, "index full")
            return real(stream, data)
        with mock.patch.object(module, "_write_all", side_effect=fail_once):
            with self.assertRaises(OSError):
                writer.close()
        writer.close()
        self.assertEqual(self.counts(), [[1]])
        self.assertEqual(self.files(), ["run.aswf"])


if __name__ == "__main__":
    unittest.main()
