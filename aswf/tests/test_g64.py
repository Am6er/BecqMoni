"""Focused regression checks for the ASWF G64 codec."""
import unittest

from aswf import _g64


class G64Test(unittest.TestCase):
    def test_sparse_nine_hits_uses_full_positions_and_preserves_wire_choice(self):
        values = [0] * 64
        for i in range(9):
            values[i * 7] = 1 if i < 8 else 0xffffffff
        code, raw = _g64.encode(values)
        self.assertEqual(code, 64)
        self.assertEqual(raw[0], 0x89)
        self.assertEqual(_g64.decode(code, raw, len(values)), values)

    def test_partial_packed_groups_and_raw_widths_round_trip(self):
        cases = []
        for width, top in ((1, 1), (2, 3), (4, 15), (8, 255),
                           (16, 65535), (32, 0xffffffff)):
            for tail in range(1, 65):
                values = [0] * (256 + tail)
                for i in range(8):
                    values[i * 9] = (i % top) + 1
                for i in range(tail):
                    values[256+i] = top - (i % 2)
                cases.append(values)
        for values in cases:
            code, raw = _g64.encode(values)
            self.assertEqual(_g64.decode(code, raw, len(values)), values)

    def test_invalid_count_is_rejected_before_encoding(self):
        for value in (True, -1, 1 << 32):
            with self.assertRaises(ValueError):
                _g64.encode([value])


if __name__ == "__main__":
    unittest.main()
