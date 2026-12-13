"""Black-box checks against an installed wheel. No checkout imports."""
from pathlib import Path
import tempfile
import unittest
from struct import pack

from aswf import AswfError, AswfReader, AswfWriter, Grid, Spectrum

SAMPLES = Path(__file__).resolve().parents[1] / "samples"


class ApiTest(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.path = Path(directory.name) / "спектры test.aswf"

    def test_examples(self):
        with AswfReader.open(SAMPLES / "demo.aswf") as src:
            self.assertEqual(len(src), 16)
            self.assertEqual(src.verify(), 16)
            self.assertEqual(src[5].energy(300), 871)
            self.assertEqual(src[6].energy(300), 938)
            self.assertEqual(src[7].energy(300), 900)
            self.assertEqual(src[-1].index, 15)
            self.assertEqual([x.index for x in src[7:4:-1]], [7, 6, 5])
            self.assertEqual(src[5:9], src.read_slice(5, 9))
            self.assertEqual(src[5].fields[16384], pack("<H", 5005))
            self.assertEqual(src[6].telemetry["org.example.pressure.v1"]["unit"], "Pa")
            with self.assertRaises(IndexError):
                src.read_row(-1)
            with self.assertRaises(AswfError):
                src.read_slice(4, 3)

    def test_roundtrip(self):
        for name in ("sample.aswf", "mixed.aswf", "demo.aswf"):
            path = self.path.with_name(name)
            with AswfReader(SAMPLES / name) as src:
                with AswfWriter(path, src.channels, metadata=src.metadata_json,
                                baseline=src.baseline, baseline_type=src.baseline_type,
                                minor=src.minor, mask=src.mask) as dst:
                    for row in src:
                        dst.write(row)
                with AswfReader(path) as restored:
                    self.assertEqual(src.metadata_json, restored.metadata_json)
                    self.assertEqual(src.baseline, restored.baseline)
                    self.assertEqual(list(src), list(restored))

    def test_custom(self):
        meta = {"title": "Измерение", "fields": {"16500": "org.example.custom.v1"}}
        with AswfWriter(self.path, 1, metadata=meta, baseline_type=2, baseline=[0.25],
                        grids={2: Grid(65, [1, 0.125])}) as writer:
            self.assertTrue(self.path.exists())
            writer.write([0], fields={16500: b"xyz"}, duration_us=2**64-1)
            writer.write(Spectrum([2**32-1]*65, grid=2, end_ticks=-1))
            writer.write([0]*65536, grid=255, fields={0x800A: pack("<HII", 0, 65536, 0)})
        with AswfReader(self.path) as reader:
            self.assertEqual(reader.metadata["title"], meta["title"])
            self.assertEqual(reader.baseline, (0.25,))
            self.assertEqual(reader[0].fields[16500], b"xyz")
            self.assertEqual(reader[0].end_ticks, -(1 << 63))
            self.assertEqual(reader[0].duration_us, 2**64-1)
            self.assertEqual(reader[1].energy(64), 9)
            self.assertEqual(reader[1].end_ticks, -1)
            self.assertEqual(reader[1].counts[0], 2**32-1)
            self.assertIsNone(reader[2].energy(0))
            self.assertEqual(reader.verify(), 3)

    def test_no_partial_output(self):
        for bad in ([1, 2], [-1], [1 << 32], [1.5]):
            with self.assertRaises(ValueError):
                with AswfWriter(self.path, 1) as writer:
                    writer.write([1])
                    writer.write(bad)
            self.assertTrue(self.path.exists())
            self.assertEqual(self.path.stat().st_size, writer._good)
            self.assertEqual(sorted(p.name for p in self.path.parent.iterdir()),
                             [self.path.name])
            self.path.unlink()
        with self.assertRaises(RuntimeError):
            with AswfWriter(self.path, 1) as writer:
                writer.write([1])
                raise RuntimeError("interrupted")
        self.assertTrue(self.path.exists())
        self.assertEqual(self.path.stat().st_size, writer._good)
        self.assertEqual(self.path.read_bytes().rfind(b"ROW7"), writer._offsets[0])
        self.path.unlink()
        self.path.write_bytes(b"other writer")
        with self.assertRaises(FileExistsError):
            AswfWriter(self.path, 1)
        self.assertEqual(self.path.read_bytes(), b"other writer")

    def test_invalid_metadata(self):
        for data in (b'{"kind":"export","source":"native","kind":"segment"}',
                     b'{"kind":"export","source":"native","calibration":[NaN]}',
                     b'{"kind":"export","source":"native","grids":{"0":{"channels":3}}}'):
            with self.assertRaises(AswfError):
                AswfWriter(self.path, 5, metadata=data)
        self.assertFalse(self.path.exists())

    def test_numeric_extensions(self):
        raw = b'{"kind":"export","source":"native","future":' + b'9'*4500 + b'}'
        with AswfWriter(self.path, 1, metadata=raw) as dst:
            dst.write([1], telemetry={"org.example.v1": {"unit": "V", "value": 1.5}})
        with AswfReader(self.path) as src:
            self.assertEqual(src.metadata_json, raw)
            row = src[0]
            del row.fields[8]
            with AswfWriter(self.path.with_suffix(".copy"), 1) as dst:
                dst.write(row)
        with AswfReader(self.path.with_suffix(".copy")) as src:
            self.assertEqual(src[0].telemetry["org.example.v1"]["value"], 1.5)

    def test_duplicate_identity(self):
        with self.assertRaises(AswfError):
            with AswfWriter(self.path, 1) as dst:
                dst.write([1], sequence=0)
                dst.write([2], sequence=0)
        self.assertTrue(self.path.exists())
        self.assertEqual(self.path.stat().st_size, dst._good)

    def test_sensor_units(self):
        with self.assertRaises(AswfError):
            with AswfWriter(self.path, 1) as dst:
                for unit in ("m", "cm"):
                    dst.write([1], telemetry={"org.example.distance.v1": {"unit": unit, "value": 23}})
        self.assertTrue(self.path.exists())
        self.assertEqual(self.path.stat().st_size, dst._good)


if __name__ == "__main__":
    unittest.main()
