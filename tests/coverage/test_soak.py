"""Positive and negative controls for recording-soak resource limits."""
import contextlib
import io
import unittest

from check_soak import assess


class SoakControls(unittest.TestCase):
    def run_log(self, private=0, handles=0, gap=0, rows=120):
        log = [(i + (gap if i >= 60 else 0), 16 * 1024**2 + (private if i >= 60 else 0),
                220 + (handles if i >= 60 else 0), 23000000) for i in range(120)]
        # Ignore the startup cost and final readback when checking sustained growth.
        log[0] = (0, 100000000, 900, 110000000)
        log[-1] = (119, 100000000, 900, 110000000)
        with contextlib.redirect_stdout(io.StringIO()):
            assess(log, 120, 120.5, rows, 1000)

    def test_limits(self):
        self.run_log(private=32 * 1024**2, handles=16)
        with self.assertRaisesRegex(ValueError, "private growth"):
            self.run_log(private=32 * 1024**2 + 1)
        with self.assertRaisesRegex(ValueError, "handles growth"):
            self.run_log(handles=17)

    def test_missing_data(self):
        with self.assertRaisesRegex(ValueError, "sampler clock"):
            self.run_log(gap=11)
        with self.assertRaisesRegex(ValueError, "cadence"):
            self.run_log(rows=100)


if __name__ == "__main__":
    unittest.main()
