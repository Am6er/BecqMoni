"""ASWF7 count payload only. No external dependencies."""
from struct import pack, unpack_from


def group(values):
    top = max(values)
    if not top:
        return b'\0'
    width = next(w for w in (1, 2, 4, 8, 16, 32) if top < 1 << w)
    size = (len(values) * width + 7) // 8
    entries = [(j, v) for j, v in enumerate(values) if v]
    if len(entries) + 4 * sum(v >= 4 for _, v in entries) < size:
        out = bytearray([128 + len(entries)])
        for j, v in entries:
            out.append(j | min(v - 1, 3) << 6)
            if v >= 4:
                out.extend(pack('<I', v))
        return bytes(out)
    bits = sum(v << (j * width) for j, v in enumerate(values))
    return bytes([width]) + bits.to_bytes(size, 'little')


def encode(values):
    n = len(values)
    if not 1 <= n <= 65536 or not all(type(v) is int and 0 <= v < 2**32 for v in values):
        raise ValueError('counts')
    top = max(values)
    if not top:
        return 0, b''
    raw = 1 if top < 256 else 2 if top < 65536 else 4
    payload = b''.join(group(values[j:j+64]) for j in range(0, n, 64))
    if len(payload) < n * raw:
        return 64, payload
    return raw, pack('<' + str(n) + {1:'B', 2:'H', 4:'I'}[raw], *values)


def decode(code, data, n):
    def require(ok):
        if not ok:
            raise ValueError('invalid spectrum')
    require(1 <= n <= 65536 and len(data) <= 4*n)
    if code in (0, 1, 2, 4):
        require(len(data) == n*code)
        return ([0]*n if not code else
                list(unpack_from('<' + str(n) + {1:'B', 2:'H', 4:'I'}[code], data)))
    require(code == 64)
    out = [0]*n
    pos = 0
    for start in range(0, n, 64):
        m = min(64, n-start)
        require(pos < len(data))
        w = data[pos]
        pos += 1
        if w in (0, 1, 2, 4, 8, 16, 32):
            size = (m*w+7)//8
            require(pos+size <= len(data))
            bits = int.from_bytes(data[pos:pos+size], 'little')
            pos += size
            for j in range(m):
                out[start+j] = bits & ((1 << w)-1)
                bits >>= w
            require(not bits)
        else:
            require(129 <= w <= 128+m)
            last = -1
            for _ in range(w-128):
                require(pos < len(data))
                e = data[pos]
                pos += 1
                j, v = e & 63, 1+(e >> 6)
                require(last < j < m)
                last = j
                if v == 4:
                    require(pos+4 <= len(data))
                    v = unpack_from('<I', data, pos)[0]
                    pos += 4
                    require(v >= 4)
                out[start+j] = v
    require(pos == len(data))
    return out
