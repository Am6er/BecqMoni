"""ASWF7 count payload only. No external dependencies."""
from struct import pack_into, unpack_from

RAW = {1: 'B', 2: 'H', 4: 'I'}
# Each byte contains exactly 8, 4 or 2 low-bit-first samples.
UNPACK = {w: tuple(tuple((b >> shift) & ((1 << w)-1) for shift in range(0, 8, w))
                   for b in range(256)) for w in (1, 2, 4)}


class Encoder:
    """Private plan and output storage. The view is valid until the next encode."""

    def __init__(self):
        self.plan = []
        self.buffer = bytearray()

    def encode(self, values, prefix=0, suffix=0):
        n = len(values)
        if not 1 <= n <= 65536:
            raise ValueError('counts')
        groups = (n+63)//64
        if len(self.plan) < groups:
            self.plan = [None]*groups
        top = 0
        packed = groups
        for g in range(groups):
            start = g*64
            chunk = values[start:start+64]
            hits = large = bits = 0
            positions = []
            for j, v in enumerate(chunk):
                if type(v) is not int or v < 0 or v > 0xffffffff:
                    raise ValueError('counts')
                if v:
                    bits |= v
                    if hits < 8:
                        positions.append(j)
                    hits += 1
                    large += v >= 4
            if not bits:
                self.plan[g] = (0, ())
                continue
            top |= bits
            width = (1 if bits < 2 else 2 if bits < 4 else 4 if bits < 16 else
                     8 if bits < 256 else 16 if bits < 65536 else 32)
            size = (len(chunk)*width+7)//8
            sparse = hits + 4*large
            if sparse < size:
                self.plan[g] = (128+hits, positions if hits <= 8 else range(len(chunk)))
                packed += sparse
            else:
                self.plan[g] = (width, ())
                packed += size

        raw = 0 if not top else 1 if top < 256 else 2 if top < 65536 else 4
        size = prefix + min(n*raw, packed) + suffix
        if len(self.buffer) < size:
            self.buffer = bytearray(max(size, min(327727, len(self.buffer)*2)))
        out = memoryview(self.buffer)[:size]
        if n*raw <= packed:
            if raw:
                pack_into('<%d%s' % (n, RAW[raw]), out, prefix, *values)
            return raw, out

        pos = prefix
        for g in range(groups):
            w, positions = self.plan[g]
            out[pos] = w
            pos += 1
            if not w:
                continue
            start = g*64
            end = min(start+64, n)
            if w > 128:
                for j in positions:
                    v = values[start+j]
                    if not v:
                        continue
                    out[pos] = j | min(v-1, 3) << 6
                    pos += 1
                    if v >= 4:
                        pack_into('<I', out, pos, v)
                        pos += 4
            elif w >= 8:
                pack_into('<%d%s' % (end-start, RAW[w//8]), out, pos, *values[start:end])
                pos += (end-start)*(w//8)
            else:
                per_byte = 8//w
                for i in range(start, end, per_byte):
                    if i+per_byte > end:
                        # Zero padding even after reuse of a longer row.
                        out[pos] = sum(v << (j*w) for j, v in enumerate(values[i:end]))
                    elif w == 4:
                        out[pos] = values[i] | values[i+1] << 4
                    elif w == 2:
                        out[pos] = values[i] | values[i+1] << 2 | values[i+2] << 4 | values[i+3] << 6
                    else:
                        out[pos] = (values[i] | values[i+1] << 1 | values[i+2] << 2 | values[i+3] << 3 |
                                    values[i+4] << 4 | values[i+5] << 5 | values[i+6] << 6 | values[i+7] << 7)
                    pos += 1
        return 64, out


def encode(values):
    code, payload = Encoder().encode(values)
    return code, bytes(payload)


def decode(code, data, n):
    def require(ok):
        if not ok:
            raise ValueError('invalid spectrum')
    require(1 <= n <= 65536 and len(data) <= 4*n)
    if code in (0, 1, 2, 4):
        require(len(data) == n*code)
        return ([0]*n if not code else
                list(unpack_from('<' + str(n) + RAW[code], data)))
    require(code == 64)
    out = [0]*n
    pos = 0
    for start in range(0, n, 64):
        m = min(64, n-start)
        require(pos < len(data))
        w = data[pos]
        pos += 1
        if w == 0:
            continue
        if w in (1, 2, 4, 8, 16, 32):
            size = (m*w+7)//8
            require(pos+size <= len(data))
            if w >= 8:
                out[start:start+m] = unpack_from('<%d%s' % (m, RAW[w//8]), data, pos)
            else:
                used = (m*w) & 7
                require(not used or data[pos+size-1] >> used == 0)
                table = UNPACK[w]
                j = start
                for b in data[pos:pos+size]:
                    part = table[b][:start+m-j]
                    out[j:j+len(part)] = part
                    j += len(part)
            pos += size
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
