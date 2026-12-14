"""Focused checks for the ASWF v7 live API."""
from pathlib import Path
import io
import tempfile
import unittest
from unittest.mock import patch
from struct import pack, pack_into, unpack_from
from zlib import crc32

from aswf import AswfError, AswfReader, AswfWriter
from aswf._live import _read_at


class LiveTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.path = Path(self.tmp.name) / "live.aswf"

    def test_recover_closed_state_is_unchanged(self):
        for count in (0, 1):
            with AswfWriter.create_live(self.path, 1) as writer:
                if count:
                    writer.write([10], sequence=100)
            original = self.path.read_bytes()
            with AswfWriter.recover(self.path) as recovered:
                self.assertEqual(recovered.count, count)
                self.assertEqual(recovered.incomplete_tail_bytes, 0)
            self.assertEqual(self.path.read_bytes(), original)
            self.path.unlink()

    def test_mask31_raw_metadata_and_empty_close(self):
        raw = (b'{"kind":"segment","source":"native","original":{"record_id":"keep",'
               b'"v":1.230000000000000001},"record_id":"old"}  ')
        with AswfWriter.create_append_only(self.path, 2, metadata=raw) as writer:
            rid = writer.metadata["record_id"]
        with AswfReader(self.path) as reader:
            self.assertEqual(reader.metadata_json, raw.replace(b'"old"', b'"'+rid.encode()+b'"'))
            self.assertEqual(reader.verify(), 0)
        before = self.path.read_bytes()
        for action in (AswfWriter.resume, AswfWriter.recover):
            with self.assertRaises(AswfError):
                action(self.path)
            self.assertEqual(self.path.read_bytes(), before)

    def test_mask31_interrupted_sync_and_retry(self):
        writer = AswfWriter.create_append_only(self.path, 1)
        with patch("aswf._live.os.fsync", side_effect=OSError("sync")):
            with self.assertRaises(OSError):
                writer.write([3])
        with self.assertRaises(AswfError):
            writer.complete()
        writer.abort()
        with AswfReader.open_live(self.path) as reader:
            self.assertEqual((reader.count, reader.confirmed_row_count), (1, 0))
        with AswfWriter.recover(self.path) as writer:
            writer.write([4])
        with AswfReader(self.path) as reader:
            self.assertEqual([row.counts for row in reader], [[3], [4]])

    def test_mask31_recovery_append_after_incomplete_boundary(self):
        with AswfWriter.create_append_only(self.path, 2) as writer:
            for _ in range(256):
                writer.write([1, 0])
        before = self.path.read_bytes()
        self.path.write_bytes(before[:-149])
        with AswfWriter.recover(self.path) as writer:
            self.assertEqual(writer.incomplete_tail_bytes, 23)
            with self.assertRaises(AswfError):
                writer.write([2])
            self.assertEqual(self.path.read_bytes(), before[:-149])
            writer.write([2, 0])
        self.assertTrue(self.path.read_bytes().startswith(before[:-124]+b"BLK7"))
        with AswfReader(self.path) as reader:
            self.assertEqual(reader.verify(), 257)
            self.assertEqual(reader[256].counts, [2, 0])

    def test_mask31_append_only_create_resume_and_snapshot_status(self):
        with AswfWriter.create_append_only(self.path, 1) as writer:
            self.assertEqual(writer.mask, 31)
            self.assertEqual(writer.metadata["kind"], "segment")
            self.assertEqual(len(writer.metadata["record_id"]), 32)
            writer.write([10], sequence=0)
        original = self.path.read_bytes()
        header_len = unpack_from("<I", original, 8)[0]
        slots_at = 32 + header_len + 96
        initial_slots = original[slots_at:slots_at+96]
        with AswfReader.open_live(self.path) as snapshot:
            self.assertEqual(snapshot.count, 1)
            self.assertEqual(snapshot.confirmed_row_count, 1)
            self.assertFalse(snapshot.has_ambiguous_tail)
            self.assertEqual(snapshot[0].counts, [10])
        with AswfWriter.resume(self.path) as writer:
            writer.write([11], sequence=1)
        self.assertTrue(self.path.read_bytes().startswith(original[:32]))
        self.assertEqual(self.path.read_bytes()[slots_at:slots_at+96], initial_slots)
        with AswfReader(self.path) as reader:
            self.assertEqual(reader.verify(), 2)
            self.assertEqual(reader[1].counts, [11])

    def test_snapshot_and_closed_reader(self):
        writer = AswfWriter.create_live(self.path, 1)
        writer.write([10], sequence=100)
        with AswfReader.open_live(self.path) as snapshot:
            self.assertEqual(snapshot.row_count, 1)
            self.assertFalse(snapshot.is_complete)
            self.assertEqual(snapshot.read_row(0).counts, [10])
        writer.write([11], sequence=101)
        self.assertEqual(snapshot.count, 1)
        writer.complete()
        with AswfReader(self.path) as closed:
            self.assertTrue(closed.is_complete)
            self.assertEqual(closed.read_row(1).sequence, 101)

    def test_selected_live_slice_skips_payload_decode_before_range(self):
        with AswfWriter.create_live(self.path, 1024) as writer:
            for i in range(260):
                writer.write([i] * 1024, sequence=i)
        with AswfReader.open_live(self.path) as reader:
            decoded = []
            decode = reader._decode
            def tracked(index, raw, materialize=True):
                decoded.append((index, materialize))
                return decode(index, raw, materialize=materialize)
            reader._decode = tracked
            rows = reader.read_slice(250, 254)
            self.assertEqual([row.sequence for row in rows], [250, 251, 252, 253])
            self.assertEqual(decoded, [(i, i >= 250) for i in range(254)])

    def test_live_slice_still_checks_crc_of_skipped_rows(self):
        with AswfWriter.create_live(self.path, 1) as writer:
            for i in range(260):
                writer.write([i+1], sequence=i)
        data = bytearray(self.path.read_bytes())
        row_at = 32 + unpack_from("<I", data, 8)[0] + 96 + 32
        data[row_at+44] ^= 1
        self.path.write_bytes(data)
        with AswfReader.open_live(self.path) as reader:
            with self.assertRaises(AswfError):
                reader.read_slice(1, 2)

    def test_live_exact_read_handles_short_reads(self):
        class ShortReads(io.BytesIO):
            def read(self, size):
                return super().read(min(7, size))
            def readinto(self, target):
                return super().readinto(target[:7])
        stream = ShortReads(b"0123456789abcdef")
        self.assertEqual(_read_at(stream, 0, 16), b"0123456789abcdef")
        self.assertEqual(stream.tell(), 16)

        with self.assertRaises(AswfError):
            _read_at(stream, 0, 17)

    def test_live_scratch_does_not_escape_to_caller(self):
        with AswfWriter.create_live(self.path, 1033) as writer:
            for i in range(260):
                writer.write([0xffffffff if i == 2 else i]*1033, temperature=float(i))
        with AswfReader.open_live(self.path) as reader:
            it = reader.iter_slice(1, 4)
            first = next(it)
            second = reader.read_row(259)
            self.assertEqual(next(it).counts[0], 0xffffffff)
            self.assertEqual(next(it).counts[0], 3)
            self.assertEqual(first.counts[0], 1)
            self.assertEqual(first.fields[3], pack("<f", 1.0))
            self.assertEqual(second.fields[3], pack("<f", 259.0))
            self.assertIsInstance(first.fields[3], bytes)

    def test_resume_replays_checkpoint_rows_once(self):
        from aswf import _live
        with AswfWriter.create_live(self.path, 2) as writer:
            for i in range(520):
                writer.write([1, 0], sequence=i)
        original = self.path.read_bytes()
        with patch.object(_live, "_parse_row", wraps=_live._parse_row) as parse:
            with AswfWriter.resume(self.path) as resumed:
                self.assertEqual(resumed.count, 520)
            self.assertEqual([call.args[3] for call in parse.call_args_list], list(range(512, 520)))
        self.assertEqual(self.path.read_bytes(), original)

    def test_mask15_dif7_snapshots_and_strict_derived_state(self):
        with AswfWriter.create_live(self.path, 1) as writer:
            for i in range(1100):
                writer.write([i], sequence=i, telemetry={
                    "org.example.very.long.sensor.name.for.dif7": {
                        "value": 1, "unit": "very long engineering unit text"}})
        data = self.path.read_bytes()
        header_len = unpack_from("<I", data, 8)[0]
        channels = unpack_from("<H", data, 12)[0] or 65536
        baseline_type = data[14]
        start = 32 + header_len + 4*channels*baseline_type + 96
        pos = start + 32
        for i in range(256):
            pos += unpack_from("<I", data, pos+4)[0]
        self.assertEqual(data[pos+32:pos+36], b"STA7")
        snapshot_len = unpack_from("<I", data, pos+36)[0]
        pos += 32 + snapshot_len
        for i in range(256, 512):
            pos += unpack_from("<I", data, pos+4)[0]
        self.assertEqual(data[pos+32:pos+36], b"DIF7")
        with AswfReader(self.path) as reader:
            self.assertEqual(reader.verify(), 1100)
            self.assertEqual(reader.read_row(1099).counts, [1099])

    def test_recover_all_prefixes_of_inline_snapshot_and_first_row(self):
        writer = AswfWriter.create_live(self.path, 1)
        for i in range(513):
            writer.write([i], sequence=i, telemetry={
                "org.example.very.long.sensor.name.for.dif7": {
                    "value": 1, "unit": "very long engineering unit text"}})
        block = writer._last_block
        self.assertEqual(self.path.read_bytes()[block+32:block+36], b"DIF7")
        writer.abort()
        raw = self.path.read_bytes()
        snap_len = unpack_from("<I", raw, block+36)[0]
        first_row = block+32+snap_len
        row_len = unpack_from("<I", raw, first_row+4)[0]
        stop = first_row+row_len-1
        for cut in range(block, stop+1):
            self.path.write_bytes(raw[:cut])
            with AswfWriter.recover(self.path) as recovered:
                self.assertEqual(recovered.count, 512)
                recovered.abort()
            self.assertEqual(self.path.read_bytes(), raw[:cut])

    def test_checkpoint_boundary_random_access_and_resume(self):
        writer = AswfWriter.create_live(self.path, 1)
        for i in range(257):
            writer.write([i], sequence=i)
        with AswfReader.open_live(self.path) as snapshot:
            self.assertEqual(snapshot.row_count, 257)
            self.assertEqual(snapshot[0].counts, [0])
            self.assertEqual(snapshot[255].counts, [255])
            self.assertEqual(snapshot[256].counts, [256])
        writer.complete()
        closed_bytes = self.path.read_bytes()
        resumed = AswfWriter.resume(self.path)
        resumed.complete()
        self.assertEqual(self.path.read_bytes(), closed_bytes)
        resumed = AswfWriter.resume(self.path)
        resumed.write([257], sequence=257)
        resumed.complete()
        with AswfReader(self.path) as reader:
            self.assertEqual(reader.count, 258)
            self.assertEqual(reader.verify(), 258)
            self.assertEqual([r.sequence for r in reader.read_slice(255, 257)], [255, 256])
            self.assertEqual(reader[256].counts, [256])

    def test_resume_rejects_bad_last_block_skip_link(self):
        with AswfWriter.create_live(self.path, 1) as writer:
            for i in range(513):
                writer.write([i], sequence=i)
        data = bytearray(self.path.read_bytes())
        header_len = unpack_from("<I", data, 8)[0]
        slots = 32 + header_len
        last_block = unpack_from("<Q", data, slots+48+32)[0]
        previous = unpack_from("<Q", data, last_block+12)[0]
        pack_into("<Q", data, last_block+20, previous+1)
        pack_into("<I", data, last_block+28, crc32(data[last_block:last_block+28]))
        self.path.write_bytes(data)
        with self.assertRaises(AswfError):
            AswfWriter.resume(self.path)
        self.assertEqual(self.path.read_bytes(), bytes(data))

    def test_recover_closed_scans_all_rows_against_state(self):
        with AswfWriter.create_live(self.path, 1) as writer:
            for i in range(513):
                writer.write([i], sequence=i)
        data = bytearray(self.path.read_bytes())
        header_len = unpack_from("<I", data, 8)[0]
        slots = 32 + header_len
        end = unpack_from("<Q", data, slots+48+24)[0]
        pack_into("<II", data, end+64, 1, 513)
        pack_into("<I", data, len(data)-4, crc32(data[end:-4]))
        self.path.write_bytes(data)
        # Mask 15 Resume and Recover both compare the closed state against the
        # independently derived rows in its final checkpoint window.
        with self.assertRaises(AswfError):
            AswfWriter.resume(self.path)
        with AswfReader(self.path) as reader:
            with self.assertRaises(AswfError):
                reader.verify()
        with self.assertRaises(AswfError):
            AswfWriter.recover(self.path)
        self.assertEqual(self.path.read_bytes(), bytes(data))

    def test_writer_lock_survives_reader_close(self):
        with AswfWriter.create_live(self.path, 1) as writer:
            writer.write([3])
            with AswfReader.open_live(self.path) as reader:
                self.assertEqual(reader[0].counts, [3])
            with self.assertRaises(AswfError):
                AswfWriter.recover(self.path)
        with AswfWriter.resume(self.path) as writer:
            writer.write([4])

    def test_all_prefixes_of_new_block_and_row(self):
        writer = AswfWriter.create_live(self.path, 1)
        start = writer.start
        writer.write([6])
        writer.abort()
        self.assertFalse(writer.is_complete)
        raw = self.path.read_bytes()
        for stop in range(start, len(raw)):
            self.path.write_bytes(raw[:stop])
            with AswfReader.open_live(self.path) as reader:
                self.assertEqual(reader.incomplete_tail_bytes, stop-start)
                self.assertEqual(len(reader), 0)
            with AswfWriter.recover(self.path) as writer:
                self.assertEqual(writer.incomplete_tail_bytes, stop-start)
                writer.write([7])
                self.assertEqual(writer.incomplete_tail_bytes, 0)
            with AswfReader(self.path) as reader:
                self.assertEqual(reader.verify(), 1)
                self.assertEqual(reader[0].counts, [7])

    def test_sync_failure_requires_reopen(self):
        writer = AswfWriter.create_live(self.path, 1)
        self.addCleanup(writer.abort)
        writer.write([3])
        with patch("os.fsync", side_effect=OSError("sync failure")):
            with self.assertRaises(OSError):
                writer.complete()
        with self.assertRaises(AswfError):
            writer.complete()
        writer.abort()
        with AswfWriter.recover(self.path) as writer:
            self.assertEqual(writer.count, 1)

    def test_wide_flags_and_sequence_wrap(self):
        with AswfWriter.create_live(self.path, 65536, metadata={"kind": "segment"}) as writer:
            writer.write([0]*65536, session=17, sequence=0xffffffff)
        with AswfWriter.resume(self.path) as writer:
            with self.assertRaises(AswfError):
                writer.write([0]*65536, fields={0x800a: pack("<HII", 16, 65536, 0)})
            writer.write([0]*65536)
        with AswfReader(self.path) as reader:
            self.assertEqual(reader.verify(), 2)
            self.assertEqual((reader[1].session, reader[1].sequence), (17, 0))

    def test_recover_complete_tail(self):
        writer = AswfWriter.create_live(self.path, 1)
        writer.write([1], sequence=0)
        writer.abort()
        recovered = AswfWriter.recover(self.path)
        self.assertEqual(recovered.count, 1)
        recovered.write([2], sequence=1)
        recovered.complete()
        with AswfReader(self.path) as reader:
            self.assertEqual([row.sequence for row in reader], [0, 1])

    def test_recover_after_resume_before_checkpoint(self):
        writer = AswfWriter.create_live(self.path, 1)
        writer.write([1], sequence=0)
        writer.complete()
        writer = AswfWriter.resume(self.path)
        writer.write([2], sequence=1)
        writer.abort()
        writer = AswfWriter.recover(self.path)
        self.assertEqual(writer.count, 2)
        writer.complete()
        with AswfReader(self.path) as reader:
            self.assertEqual([row.sequence for row in reader], [0, 1])

    def test_interrupted_resume_validates_old_state_prefix(self):
        with AswfWriter.create_live(self.path, 1) as writer:
            writer.write([1], sequence=0)
        writer = AswfWriter.resume(self.path)
        with patch.object(writer._out, "truncate", side_effect=OSError("simulated crash")):
            with self.assertRaises(OSError):
                writer.write([2], sequence=1)
        writer.abort()
        # OPEN was published, but truncation had not removed its previous STA7.
        with AswfWriter.recover(self.path) as recovered:
            self.assertEqual(recovered.count, 1)

    def test_recover_stale_closed_slot_after_open_slot_damage(self):
        with AswfWriter.create_live(self.path, 1) as writer:
            writer.write([1], sequence=0)
        writer = AswfWriter.resume(self.path)
        writer.write([2], sequence=1)
        writer.abort()
        data = bytearray(self.path.read_bytes())
        header_len = unpack_from("<I", data, 8)[0]
        slots = 32 + header_len
        # Latest generation is slot 0 (OPEN); leave the preceding CLOSED slot.
        data[slots+44] ^= 0x80
        self.path.write_bytes(data)
        with AswfWriter.recover(self.path) as recovered:
            self.assertEqual(recovered.count, 2)
        with AswfReader(self.path) as reader:
            self.assertEqual(reader.verify(), 2)

    def test_recover_rejects_nonmatching_state_tail(self):
        writer = AswfWriter.create_live(self.path, 1)
        writer.write([1], sequence=0)
        with patch("os.fsync", side_effect=OSError("simulated interrupted close")):
            with self.assertRaises(OSError):
                writer.complete()
        writer.abort()
        data = bytearray(self.path.read_bytes())
        data[-1] ^= 0x80
        self.path.write_bytes(data)
        with self.assertRaises(AswfError):
            AswfWriter.recover(self.path)
        self.assertEqual(self.path.read_bytes(), bytes(data))

    def test_resume_snapshot_verify_uses_captured_state(self):
        with AswfWriter.create_live(self.path, 1) as writer:
            writer.write([1], session=4, sequence=10)
        snapshot = AswfReader.open_live(self.path)
        writer = AswfWriter.resume(self.path)
        self.assertEqual(writer.incomplete_tail_bytes, 0)
        writer.write([2], session=4, sequence=11)
        writer.complete()
        self.assertEqual(snapshot.verify(), 1)
        snapshot.close()

    def test_strict_reader_rejects_open_live(self):
        writer = AswfWriter.create_live(self.path, 1)
        with self.assertRaises(AswfError):
            AswfReader(self.path)
        writer.abort()

    def test_duplicate_identity_is_retryable(self):
        writer = AswfWriter.create_live(self.path, 1)
        writer.write([1], session=3, sequence=5)
        with self.assertRaises(AswfError):
            writer.write([2], session=3, sequence=5)
        writer.write([2], session=3, sequence=6)
        writer.complete()
        with AswfReader(self.path) as reader:
            self.assertEqual(reader.count, 2)

    def test_incomplete_row_is_hidden_and_recoverable(self):
        writer = AswfWriter.create_live(self.path, 1)
        writer.write([7], sequence=0)
        writer.abort()
        data = self.path.read_bytes()
        self.path.write_bytes(data[:-2])
        with AswfReader.open_live(self.path) as snapshot:
            self.assertEqual(snapshot.count, 0)
        writer = AswfWriter.recover(self.path)
        writer.write([8], sequence=0)
        writer.complete()
        with AswfReader(self.path) as reader:
            self.assertEqual(reader.count, 1)
            self.assertEqual(reader[0].counts, [8])

    def test_corrupt_partial_block_prefix_is_rejected(self):
        writer = AswfWriter.create_live(self.path, 1)
        writer.abort()
        with self.path.open("ab") as stream:
            stream.write(b"NOPE")
        with self.assertRaises(AswfError):
            AswfReader.open_live(self.path)


if __name__ == "__main__":
    unittest.main()
