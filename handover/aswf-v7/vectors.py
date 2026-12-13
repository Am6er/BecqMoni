"""Small independent ASWF7 container fixtures. Run with python -B vectors.py."""
import hashlib
import json
from struct import pack, unpack_from
from zlib import crc32
import g64


def crc(data):
    return pack('<I', crc32(data))


def header(n, meta, b=0, baseline=b'', *, minor=0, mask=0):
    if not (1 <= n <= 65536 if mask & 1 else 2 <= n <= 8192) or (mask and minor < 1):
        raise ValueError('channels or version')
    j = json.dumps(meta, ensure_ascii=False, allow_nan=False, separators=(',', ':')).encode()
    assert len(baseline) == 4*n*b
    p = pack('<4sHHIHBBII', b'ASW7', 7, minor, len(j), n & 65535, b, 0, mask, 0) + crc(baseline)
    return p + crc(p+j) + j + baseline


def row(i, t, d, session, seq, code, payload, extra=b'', *, grid=0):
    p = pack('<4sIQqQIIBBH', b'ROW7', 48+len(payload)+len(extra),
             i, t, d, session, seq, code, grid, len(extra)) + payload + extra
    return p + crc(p)


def finish(h, offsets, pos):
    index = b''.join(pack('<Q', v) for v in offsets)
    tail = pack('<4sIQQ', b'END7', 0, len(offsets), pos) + crc(index) + h[28:32] + bytes(4)
    return index + tail + crc(tail)


def sample():
    h = header(5, dict(kind='export', source='native'))
    r = row(0, -1, 1500000, 1, 0, *g64.encode([1, 0, 3, 4, 0]))
    return h + r + finish(h, [len(h)], len(h)+len(r))


if __name__ == '__main__':
    import random
    rng = random.Random(7)
    for n in [2, 5, 63, 64, 65, 127, 128, 129, 8191, 8192]:
        for peak in [0, 1, 2, 3, 4, 15, 16, 255, 256, 65535, 65536, 2**32-1]:
            for density in [0.03, 0.5, 1]:
                a = [rng.randint(0, peak) if rng.random() < density else 0 for _ in range(n)]
                a[-1] = peak
                assert g64.decode(*g64.encode(a), n) == a
    for hexdata in ['04014300', '830082C304000000']:
        assert g64.decode(64, bytes.fromhex(hexdata), 5) == [1, 0, 3, 4, 0]
    for hexdata in ['', '0000', '0120', '03', '80', '8105', '820000', '81C0',
                    '81C003000000', '86000102030405', '040143F0']:
        try:
            g64.decode(64, bytes.fromhex(hexdata), 5)
        except ValueError:
            continue
        raise AssertionError(hexdata)
    blob = sample()
    assert len(blob) == 167 and hashlib.sha256(blob).hexdigest() == (
        'd7fc9c3c0801c62541b16dfe25a0299008df6905b1abec06ad849ed9c34c9174')
    print(len(blob), hashlib.sha256(blob).hexdigest(), blob.hex())
