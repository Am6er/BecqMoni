"""Export a two-hour window from a private ASWF snapshot, read only."""
import datetime as dt
import struct
import sys
import numpy as np
from aswf import AswfReader

with AswfReader.open_live(sys.argv[1]) as r:
    center = dt.datetime(2026, 12, 20, 7, 52, 48, tzinfo=dt.timezone.utc).timestamp()*1e7
    print("last UTC", dt.datetime.fromtimestamp(r[-1].end_ticks/1e7, dt.timezone.utc))
    if r[-1].end_ticks < center+3600*1e7:
        raise SystemExit("Full control window unavailable")
    def lower(t):
        a, b = 0, len(r)
        while a < b:
            m = (a+b)//2
            if r[m].end_ticks < t:
                a = m+1
            else:
                b = m
        return a
    a, b = lower(center-3600*1e7), lower(center+3600*1e7)
    cal = r[a].calibration
    groups, times, exposures = [], [], []
    with open(sys.argv[2], "wb") as out:
        out.write(struct.pack("<iii", b-a, r.channels, len(cal)))
        out.write(np.asarray(cal, dtype="<f8").tobytes())
        for row in r.iter_slice(a, b):
            groups.append(np.asarray(row.counts, dtype=np.int64).reshape(256, 32).sum(1))
            times.append(row.end_ticks)
            exposures.append(row.duration_us/1e6)
            out.write(struct.pack("<qd", 621355968000000000+row.end_ticks, row.duration_us/1e6))
            out.write(np.asarray(row.counts, dtype="<i4").tobytes())
    print("rows", b-a)
    groups, times, exposures = np.array(groups), np.array(times), np.array(exposures)
    i = int(np.argmin(abs(times-center)))
    near = (abs(times-times[i]) < 900*1e7) & (abs(times-times[i]) > 5*1e7)
    expected = groups[near].sum(0)*exposures[i]/exposures[near].sum()
    score = (groups[i]-expected)/np.sqrt(np.maximum(1, expected))
    j = int(np.argmax(score))
    print("target group", j, "observed", groups[i,j], "expected", expected[j],
          "z approximate", score[j], "empty>=10", ((groups[i]==0)&(expected>=10)).sum())
    minute = (times >= center-48*1e7) & (times < center+12*1e7)
    baseline = (abs(times-center) < 900*1e7) & ~minute
    rate = groups[baseline].sum(0)/exposures[baseline].sum()
    z = (groups[minute]-exposures[minute,None]*rate)/np.sqrt(
        np.maximum(1,exposures[minute,None]*rate))
    k, j = np.unravel_index(np.argmax(z),z.shape)
    print("minute maximum group", j, "observed", groups[minute][k,j],
          "expected", exposures[minute][k]*rate[j], "z", z[k,j],
          "UTC", dt.datetime.fromtimestamp(times[minute][k]/1e7,dt.timezone.utc))
    k = int(np.argmax(groups[minute, 244]))
    print("group 244 minute peak", groups[minute][k,244],
          "expected", exposures[minute][k]*rate[244],
          "UTC", dt.datetime.fromtimestamp(times[minute][k]/1e7,dt.timezone.utc))
