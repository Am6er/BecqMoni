"""ASWF7 count payload only. No external dependencies."""
import sys
from struct import calcsize, pack_into, unpack_from

RAW = {1: 'B', 2: 'H', 4: 'I'}
UNPACK = {width: tuple(tuple((value >> shift) & ((1 << width)-1)
                             for shift in range(0, 8, width))
                       for value in range(256)) for width in (1, 2, 4)}


def _read_raw(data, width):
    fmt = RAW[width]
    if width == 1:
        return list(data)
    if sys.byteorder == "little" and calcsize(fmt) == width and len(data) >= 128:
        # tolist avoids the intermediate tuple, including for large RAW32 rows.
        return memoryview(data).cast(fmt).tolist()
    return list(unpack_from("<%d%s" % (len(data)//width, fmt), data))


class Encoder:
    """Private reusable G64 plan and output storage for a single writer."""

    def __init__(self):
        self.plan = []
        self.buffer = bytearray()

    def encode(self, values, prefix=0, suffix=0):
        n = len(values)
        if not 1 <= n <= 65536:
            raise ValueError('counts')
        groups = (n + 63) // 64
        if len(self.plan) < groups:
            self.plan = [None] * groups
        top = 0
        packed = groups
        for g in range(groups):
            start = g * 64
            chunk = values[start:start+64]
            hits = large = bits = 0
            positions = []
            for j, value in enumerate(chunk):
                if type(value) is not int or value < 0 or value > 0xffffffff:
                    raise ValueError('counts')
                if value:
                    bits |= value
                    if hits < 8:
                        positions.append(j)
                    hits += 1
                    large += value >= 4
            if not bits:
                self.plan[g] = (0, ())
                continue
            top |= bits
            width = (1 if bits < 2 else 2 if bits < 4 else 4 if bits < 16 else
                     8 if bits < 256 else 16 if bits < 65536 else 32)
            dense_size = (len(chunk) * width + 7) // 8
            sparse_size = hits + 4 * large
            if sparse_size < dense_size:
                self.plan[g] = (128 + hits, positions if hits <= 8 else range(len(chunk)))
                packed += sparse_size
            else:
                self.plan[g] = (width, ())
                packed += dense_size

        raw = 0 if not top else 1 if top < 256 else 2 if top < 65536 else 4
        size = prefix + min(n * raw, packed) + suffix
        if len(self.buffer) < size:
            self.buffer = bytearray(max(size, min(327727, len(self.buffer) * 2)))
        out = memoryview(self.buffer)[:size]
        if n * raw <= packed:
            if raw:
                pack_into("<%d%s" % (n, RAW[raw]), out, prefix, *values)
            return raw, out

        pos = prefix
        for g in range(groups):
            width, positions = self.plan[g]
            out[pos] = width
            pos += 1
            if not width:
                continue
            start = g * 64
            end = min(start + 64, n)
            if width > 128:
                for j in positions:
                    value = values[start+j]
                    if not value:
                        continue
                    out[pos] = j | min(value-1, 3) << 6
                    pos += 1
                    if value >= 4:
                        pack_into('<I', out, pos, value)
                        pos += 4
            elif width >= 8:
                byte_width = width // 8
                pack_into('<%d%s' % (end-start, RAW[byte_width]), out, pos,
                          *values[start:end])
                pos += (end-start) * byte_width
            else:
                per_byte = 8 // width
                for i in range(start, end, per_byte):
                    if i + per_byte > end:
                        value = 0
                        for j, item in enumerate(values[i:end]):
                            value |= item << (j * width)
                        out[pos] = value
                    elif width == 4:
                        out[pos] = values[i] | values[i+1] << 4
                    elif width == 2:
                        out[pos] = (values[i] | values[i+1] << 2 |
                                    values[i+2] << 4 | values[i+3] << 6)
                    else:
                        out[pos] = (values[i] | values[i+1] << 1 | values[i+2] << 2 |
                                    values[i+3] << 3 | values[i+4] << 4 | values[i+5] << 5 |
                                    values[i+6] << 6 | values[i+7] << 7)
                    pos += 1
        if pos != size-suffix:
            raise ValueError('inconsistent G64 size')
        return 64, out


def encode(values):
    """Encode a row and return its selected code and independent payload bytes."""
    code, payload = Encoder().encode(values)
    return code, bytes(payload)


def decode(code, data, n, materialize=True):
    """Validate all descriptors and escapes even when the caller skips the counts."""
    def require(ok):
        if not ok:
            raise ValueError('invalid spectrum')
    require(1 <= n <= 65536 and len(data) <= 4*n)
    if code in (0, 1, 2, 4):
        require(len(data) == n*code)
        if not materialize:
            return None
        return [0]*n if not code else _read_raw(data, code)
    require(code == 64)
    out = [0]*n if materialize else None
    pos = 0
    for start in range(0, n, 64):
        m = min(64, n-start)
        require(pos < len(data))
        width = data[pos]
        pos += 1
        if width == 0:
            continue
        if width in (1, 2, 4, 8, 16, 32):
            size = (m*width + 7) // 8
            require(pos+size <= len(data))
            used = (m*width) & 7
            require(not used or data[pos+size-1] >> used == 0)
            if not materialize:
                pos += size
                continue
            if width >= 8:
                out[start:start+m] = _read_raw(data[pos:pos+size], width // 8)
            else:
                table = UNPACK[width]
                index = start
                for value in data[pos:pos+size]:
                    part = table[value][:start+m-index]
                    out[index:index+len(part)] = part
                    index += len(part)
            pos += size
        else:
            require(129 <= width <= 128+m)
            last = -1
            for _ in range(width-128):
                require(pos < len(data))
                entry = data[pos]
                pos += 1
                j, value = entry & 63, 1 + (entry >> 6)
                require(last < j < m)
                last = j
                if value == 4:
                    require(pos+4 <= len(data))
                    value = unpack_from('<I', data, pos)[0]
                    pos += 4
                    require(value >= 4)
                if materialize:
                    out[start+j] = value
    require(pos == len(data))
    return out
