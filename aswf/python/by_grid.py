"""Two kinds of slices and calibrated sums for the synthetic demo."""
from collections import defaultdict
from pathlib import Path

from aswf7 import Reader


def show_example():
    path = Path(__file__).resolve().parents[1] / "samples" / "demo.aswf"
    with Reader(path) as source:
        spectrum = source.row(4)
        channels = spectrum.counts[295:306]
        print("Row 4, channels 295..305:", channels)
        assert channels[5] == 70004

        # A channel number only has meaning within its calibration.
        for i, row in enumerate(source.slice(5, 9), 5):
            if len(row.calibration) >= 2:
                energy = sum(a * 300**power for power, a in enumerate(row.calibration))
                print(f"Row {i}, grid {row.grid}, channel 300: {energy:g} keV")

        # All rows in demo.aswf have distinct identities. Stop on duplicates
        # rather than silently counting them or hiding a conflicting record.
        seen = set()
        sums = {}
        durations = defaultdict(int)
        for row in source.read_all():
            identity = (row.session, row.sequence)
            if identity in seen:
                raise ValueError("Repeated identity, see SPEC.md before summing")
            seen.add(identity)
            if row.duration_us == 0:
                continue
            key = row.grid if row.grid != 255 else (255, len(row.counts), row.calibration)
            if key not in sums:
                sums[key] = [0]*len(row.counts)
            for channel, value in enumerate(row.counts):
                sums[key][channel] += value
            durations[key] += row.duration_us

    for key, counts in sums.items():
        seconds = durations[key]/1_000_000
        print(f"Grid {key}: N={len(counts)} counts={sum(counts)} seconds={seconds:g}")
    assert len(sums) == 4 and len(sums[0]) == len(sums[2]) == 1024
    assert sum(map(sum, sums.values())) == 390000317688


if __name__ == "__main__":
    show_example()
