# Destructive test on a synthetic LiveYear crash fixture in a test directory only.
import hashlib
import sys
import time
from aswf import AswfWriter,AswfReader
p, step = sys.argv[1],int(sys.argv[2])
n=31536000//step


def original_rows(end):
    # Exclude mutable checkpoint slots and the torn row. Hash outside timings.
    digest = hashlib.sha256()
    with open(p, "rb") as stream:
        stream.seek(8)
        stream.seek(32 + int.from_bytes(stream.read(4), "little") + 96)
        while stream.tell() < end:
            block = stream.read(min(1024*1024, end-stream.tell()))
            assert block, "missing original rows"
            digest.update(block)
    return digest.digest()


times=[]
for i in range(-1,11):
    t=time.perf_counter_ns()
    w=AswfWriter.recover(p)
    if i>=0: times.append((time.perf_counter_ns()-t)//1000)
    assert w.count==n and w.last_session==1 and w.next_sequence==n and w.incomplete_tail_bytes==31
    w.abort()
with open(p, "rb") as source:
    original_end = source.seek(0, 2) - 31
before = original_rows(original_end)
with AswfWriter.recover(p) as w:
    w.write([0]*7+[1]+[0]*1016,duration_us=step*1000000)
assert original_rows(original_end) == before, "recovery modified existing blocks"
with AswfReader(p) as r:
    assert r.count==n+1 and r[n].counts[7]==1
print("Python PASS step",step,"median_us",sorted(times)[5],"max_us",max(times))
