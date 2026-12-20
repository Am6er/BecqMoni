"""Read-only validation of the local multi20 NumPy snapshot. See archive-validation.md."""
import argparse
import datetime as dt
import pathlib
import struct
import numpy as np

parser = argparse.ArgumentParser()
parser.add_argument("snapshot", type=pathlib.Path)
parser.add_argument("output", type=pathlib.Path)
args = parser.parse_args()
m = np.load(args.snapshot / "meta.npy")
c = np.load(args.snapshot / "cnt.npy", mmap_mode="r")
cal = np.load(args.snapshot / "cal.npy")
energy = np.polynomial.polynomial.polyval(np.arange(c.shape[1]), cal)
lo, mid, hi = np.searchsorted(energy, [2750, 2900, 3000])
a, b = 87623, 88523
assert int(c[a:b, lo:mid].sum()) == 324
assert int(c[a:b, mid:hi].sum()) == 29
print("target rows", b-a, "live", m[a:b, 1].sum()/1e6,
      "2750-2900", c[a:b, lo:mid].sum(), "2750-3000", c[a:b, lo:hi].sum())
seconds = m[:, 0] / 1e7
live = m[:, 1] / 1e6
for width in [150, 300, 450, 600, 750, 900]:
    print("five-minute", width//150, int(c[a+width-150:a+width, lo:hi].sum()))
# Independent local comparison using the stored quality mask.
info = np.load(args.snapshot / "info.npz")
ok = info["ok"]
side = ok & (seconds >= seconds[a]-1800) & (seconds <= seconds[b-1]+1800)
side[a:b] = False
for left, right in [(lo, mid), (lo, hi)]:
    indices = np.flatnonzero(side)
    background = sum(int(c[i:i+1000, left:right][
        side[i:i+1000]].sum()) for i in range(0, len(c), 1000))
    expected = background * live[a:b].sum()/live[side].sum()
    print("local band", left, right, "on", int(c[a:b,left:right].sum()), "expected", expected)

# Conditional Poisson null: scan 30-minute windows on a 5-minute grid
# across the 16 December UTC day, two overlapping bands. Preserve observed
# disjoint-band totals and live exposures. No quality rejection in this scan.
day = dt.datetime(2026, 12, 16, tzinfo=dt.timezone.utc).timestamp()
ix = np.flatnonzero((seconds >= day) & (seconds < day+86400) & (live > 0))
bands = np.stack([c[ix, lo:mid].sum(1), c[ix, mid:hi].sum(1)], axis=1)
times = seconds[ix]
starts = np.arange(day, day+86400-1800+1, 300)
left = np.searchsorted(times, starts)
right = np.searchsorted(times, starts+1800)
exp = np.r_[0, live[ix].cumsum()]
valid = (exp[right]-exp[left] >= 1750) & (exp[right]-exp[left] <= 1810)
left, right = left[valid], right[valid]
fraction = (exp[right]-exp[left])/exp[-1]
def maximum(x):
    p = np.vstack([np.zeros((1, 2)), x.cumsum(0)])
    w = p[right]-p[left]
    totals = p[-1]
    w = np.column_stack([w[:, 0], w.sum(1)])
    totals = np.array([totals[0], totals.sum()])
    mu = fraction[:, None]*totals
    with np.errstate(divide="ignore", invalid="ignore"):
        d = np.where(w > 0, w*np.log(w/mu), 0)
        other = totals-w
        d += np.where(other > 0, other*np.log(other/(totals-mu)), 0)
    return float(np.sqrt(np.maximum(0, 2*d).max()))
observed = maximum(bands)
rng = np.random.default_rng(20261216)
trials = 1000
exceed = 0
for _ in range(trials):
    simulated = np.column_stack([rng.multinomial(int(v), live[ix]/live[ix].sum())
                                 for v in bands.sum(0)])
    exceed += maximum(simulated) >= observed
print("null scan windows", len(left), "bands 2 observed max", observed,
      "exceed", exceed, "trials", trials, "Monte Carlo p", (exceed+1)/(trials+1))

# Raw 32-channel groups around the two reported December 17 times.
for stamp in ["2026-12-17T19:47:00+00:00", "2026-12-17T20:00:00+00:00"]:
    t = dt.datetime.fromisoformat(stamp).timestamp()
    i = int(np.argmin(abs(seconds-t)))
    near = np.flatnonzero((abs(seconds-seconds[i]) < 900) & (abs(seconds-seconds[i]) > 5))
    background = np.zeros(256)
    for j in near:
        background += c[j].reshape(256, 32).sum(1)
    expected = background*live[i]/live[near].sum()
    groups = c[i].reshape(256, 32).sum(1)
    print("raw groups", stamp, "row", i, "empty expected>=10",
          int(((groups == 0) & (expected >= 10)).sum()),
          "surplus >5sqrt(mu)", int(((expected >= 10) &
          (groups-expected > 5*np.sqrt(expected))).sum()))

# Export read-only selected windows for direct Study invocation with original channels.
args.output.mkdir(parents=True, exist_ok=True)
epoch_ticks = 621355968000000000
for label, stamp in [("16", "2026-12-16T17:12:40+00:00"),
                     ("17", "2026-12-17T19:47:00+00:00"),
                     ("20", "2026-12-20T07:52:00+00:00")]:
    center = dt.datetime.fromisoformat(stamp).timestamp()
    rows = np.flatnonzero((seconds >= center-3600) & (seconds < center+3600))
    if not len(rows) or seconds[-1] < center+3600:
        print("slice", label, "unavailable")
        continue
    with (args.output / ("slice"+label+".bin")).open("wb") as out:
        out.write(struct.pack("<ii", len(rows), c.shape[1]))
        out.write(struct.pack("<i", len(cal)))
        out.write(np.asarray(cal, dtype="<f8").tobytes())
        for i in rows:
            out.write(struct.pack("<qd", epoch_ticks+int(m[i, 0]), live[i]))
            out.write(np.asarray(c[i], dtype="<i4").tobytes())
    print("slice", label, "rows", len(rows))
