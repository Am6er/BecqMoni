"""Synthetic input for the three timing probes. Never reads user data."""
import random
from pathlib import Path
from struct import pack
import sys
import g64
from vectors import header, row, finish


def make(directory):
    rng = random.Random(7)
    n, count = 1024, 256
    h = header(n, dict(kind='export', source='native', calibration=[0, 1]))
    offsets = []
    total = 0
    with (directory/'demo.aswf').open('xb') as f, (directory/'demo.dat').open('xb') as b:
        f.write(h)
        b.write(pack('<II', n, count))
        for i in range(count):
            values = [0]*n
            for j in range(0, n, 64):
                mode = (j//64+i) % 8
                if mode == 0:
                    continue
                if mode == 1:
                    values[j+rng.randrange(64)] = rng.randint(1, 4)
                else:
                    peak = (1, 3, 15, 255, 44994, 1)[mode-2]
                    values[j:j+64] = [rng.randint(0, peak) for _ in range(64)]
            code, data = g64.encode(values)
            assert code == 64 and g64.decode(code, data, n) == values
            total += sum(values)
            offsets.append(f.tell())
            f.write(row(i, (i+1)*10000000, 1000000, 1, i, code, data))
            b.write(pack('<II', code, len(data)) + data)
        f.write(finish(h, offsets, f.tell()))
    print('rows', count, 'channels', n, 'total', total)


if __name__ == '__main__':
    target = Path(sys.argv[1])
    target.mkdir(parents=True, exist_ok=False)
    make(target)
