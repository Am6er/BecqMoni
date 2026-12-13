"""ASWF 7 examples and checks for synthetic fixtures, not a production importer."""
import json
import math
from struct import pack, unpack_from
import g64
import vectors as v


def require(ok):
    if not ok:
        raise ValueError('invalid fixture')


def tlv(tag, data):
    require(len(data) <= 65531)
    return pack('<HH', tag, len(data)) + data


def telemetry(values):
    return tlv(8, json.dumps(values, allow_nan=False, separators=(',', ':')).encode())


def inline(n, *coeff):
    return tlv(0x8009, pack('<IB', n, len(coeff)) + pack('<%dd' % len(coeff), *coeff))


def build(h, rows):
    offsets, pos = [], len(h)
    for r in rows:
        offsets.append(pos)
        pos += len(r)
    return h + b''.join(rows) + v.finish(h, offsets, pos)


def shape(n, coeff):
    require(type(n) is int and 1 <= n <= 65536 and len(coeff) <= 33)
    require(all(type(x) in (float, int) and math.isfinite(x) for x in coeff))
    return n, tuple(map(float, coeff))


def parse_fields(data, minor, mask, grid, shapes, meta):
    fields, last, p = {}, 0, 0
    while p < len(data):
        require(p+4 <= len(data))
        tag, size = unpack_from('<HH', data, p)
        key = tag & 32767
        p += 4
        require(last < key and p+size <= len(data))
        if minor >= 1 and key in (9, 10):
            require(mask & 1 and tag == key+32768)
        else:
            require(tag == key)  # This example supports no other mandatory tag.
        if key >= 16384:
            require(str(key) in meta.get('fields', {}))
        fields[key] = data[p:p+size]
        last, p = key, p+size
    require((grid == 255) == (minor >= 1 and 9 in fields))
    if grid == 255:
        b = fields[9]
        require(len(b) >= 5 and len(b) == 5+8*b[4])
        n, coeff = shape(unpack_from('<I', b)[0], unpack_from('<%dd' % b[4], b, 5))
    else:
        require(grid in shapes)
        n, coeff = shapes[grid]
    if 4 in fields:
        require(len(fields[4]) == 8 and unpack_from('<H', fields[4], 2)[0] <= n)
    if minor >= 1 and 10 in fields:
        require(4 not in fields and n == 65536 and meta['source'] != 'aswf6')
        require(len(fields[10]) == 10 and unpack_from('<I', fields[10], 2)[0] == 65536)
    if minor >= 1 and 8 in fields:
        sensors = json.loads(fields[8].decode('utf-8'))
        require(isinstance(sensors, dict) and sensors)
        for name, item in sensors.items():
            require(name and name not in meta.get('fields', {}).values())
            require(isinstance(item, dict) and isinstance(item.get('unit'), str) and item['unit'])
            require(type(item.get('value')) in (int, float) and math.isfinite(item['value']))
    return n, coeff, fields


class Example:
    """Indexed verification on a small in-memory fixture."""
    def __init__(self, data, supported=1):
        self.data = data
        magic, major, minor, j, n0, b, reserved, mask, zero = unpack_from('<4sHHIHBBII', data)
        require(magic == b'ASW7' and major == 7 and not reserved and not zero)
        require(mask & ~supported == 0 and (not mask or minor >= 1))
        require(2 <= j <= 1048576 and b <= 2 and (mask or 2 <= n0 <= 8192))
        n0 = n0 or 65536
        start = 32+j+4*n0*b
        require(start+40 <= len(data))
        require(v.crc(data[:28]+data[32:32+j]) == data[28:32])
        require(v.crc(data[32+j:start]) == data[24:28])
        self.meta = m = json.loads(data[32:32+j])
        self.shapes = {0: shape(n0, m.get('calibration', ()))}
        self.rules = minor if supported & 1 else 0  # Simulate the base-profile reader without losing minor.
        require(self.rules == 0 or mask or 'grids' not in m)
        grids = m.get('grids', {}) if mask else {}
        for key, desc in grids.items():
            require(str(int(key)) == key and 1 <= int(key) <= 254)
            self.shapes[int(key)] = shape(desc['channels'], desc.get('calibration', ()))
        self.mask, self.minor, self.start = mask, minor, start
        magic, reserved, r, ix = unpack_from('<4sIQQ', data, len(data)-40)
        require(magic == b'END7' and not reserved and data[-8:-4] == bytes(4))
        require(data[-12:-8] == data[28:32] and v.crc(data[-40:-4]) == data[-4:])
        require(start <= ix <= len(data)-40 and len(data)-40-ix == 8*r)
        require(r <= (ix-start)//48 and v.crc(data[ix:-40]) == data[-16:-12])
        self.offsets = unpack_from('<%dQ' % r, data, ix) + (ix,)
        require(self.offsets[0] == start)

    def at(self, i):
        require(0 <= i < len(self.offsets)-1)
        lo, hi = self.offsets[i:i+2]
        require(self.start <= lo < hi <= self.offsets[-1] and 48 <= hi-lo <= 327727)
        r = self.data[lo:hi]
        require(v.crc(r[:-4]) == r[-4:])
        magic, s, ordinal = unpack_from('<4sIQ', r)
        require(magic == b'ROW7' and s == len(r) and ordinal == i)
        code, grid, x = unpack_from('<BBH', r, 40)
        require(s >= 48+x and (self.mask or grid == 0))
        n, coeff, fields = parse_fields(r[s-4-x:-4], self.rules, self.mask,
                                         grid, self.shapes, self.meta)
        return grid, coeff, g64.decode(code, r[44:s-4-x], n), fields


def mixed():
    meta = dict(kind='export', source='native', calibration=[0, 0.05],
                grids={'1':dict(channels=65, calibration=[0, 50]),
                       '2':dict(channels=8192, calibration=[0, 0.375]),
                       '3':dict(channels=8192, calibration=[1, 0.374]),
                       '4':dict(channels=1), '254':dict(channels=1001)},
                fields={'16384':'org.example.humidity.v1'})
    h = v.header(65536, meta, 2, bytes(8*65536), minor=1, mask=1)
    pressure = telemetry({'org.example.pressure.v1':dict(value=101325, unit='Pa')})
    plan = [(1,65,b''), (0,65536,tlv(4,pack('<HHI',1,65535,0))),
            (4,1,b''), (2,8192,tlv(16384,pack('<H',5500))),
            (3,8192,pressure), (255,16384,pressure+inline(16384,1,0.2)),
            (254,1001,b''), (255,65,inline(65)), (0,65536,tlv(0x800a,pack('<HII',1,65536,0))),
            (1,65,b'')]
    rows = []
    for i, (grid, n, extra) in enumerate(plan):
        values = [0]*n
        values[-1] = i+1
        rows.append(v.row(i, (i+1)*10000000, 1000000, 1, i, *g64.encode(values),
                          extra, grid=grid))
    return build(h, rows)


def group_key(grid, n, coeff):
    return grid if grid != 255 else (255, n, coeff)


def check_units(rows):
    units = {}
    for fields in rows:
        if 8 in fields:
            for name, item in json.loads(fields[8]).items():
                require(units.setdefault(name, item['unit']) == item['unit'])
    return units


def copy_version(src, minor, mask):
    require(minor >= src.minor and (mask & src.mask) == src.mask)
    return dict(minor=minor, mask=mask)


def test():
    checked = 0

    def reject(fn):
        nonlocal checked
        try:
            fn()
        except ValueError:
            checked += 1
            return
        raise AssertionError('accepted invalid input')

    old = Example(v.sample())
    assert old.at(0)[2] == [1, 0, 3, 4, 0]
    blob = mixed()
    reject(lambda: Example(blob, supported=0))
    example = Example(blob)
    assert example.start == 32 + unpack_from('<I', blob, 8)[0] + 524288
    expected = [(1,65,(0,50)),(0,65536,(0,0.05)),(4,1,()),(2,8192,(0,0.375)),
                (3,8192,(1,0.374)),(255,16384,(1,0.2)),(254,1001,()),
                (255,65,()),(0,65536,(0,0.05)),(1,65,(0,50))]
    sums = {}
    for i in [8,2,7,5,0,9,3,6,4,1]:
        grid, coeff, counts, fields = example.at(i)
        assert (grid, len(counts), coeff) == expected[i]
        assert counts == [0]*(len(counts)-1) + [i+1]
        key = group_key(grid, len(counts), coeff)
        sums[key] = sums.get(key,0) + sum(counts)
        if i == 1:
            assert fields[4] == pack('<HHI', 1, 65535, 0)
        if i == 8:
            assert fields[10] == pack('<HII', 1, 65536, 0)
        if i == 3:
            assert fields[16384] == pack('<H',5500)
        if i in (4,5):
            assert json.loads(fields[8])['org.example.pressure.v1']['value'] == 101325
    assert len(sums) == 8 and sum(sums.values()) == 55 and sums[2] == 4 and sums[3] == 5

    assert check_units(example.at(i)[3] for i in range(10)) == {'org.example.pressure.v1':'Pa'}
    separate = set()
    for scale in [inline(65,0,1), inline(65,0,2), inline(65), inline(65,0,1)]:
        row = v.row(0,0,1,1,0,0,b'',scale,grid=255)
        grid, coeff, counts, _ = Example(build(blob[:example.start], [row])).at(0)
        separate.add(group_key(grid, len(counts), coeff))
    assert len(separate) == 3

    def single(extra, n=65536, grid=0, minor=1, mask=1, source='native'):
        h = v.header(n, dict(kind='export',source=source), minor=minor, mask=mask)
        return build(h, [v.row(0, 0, 1, 1, 0, 0, b'', extra, grid=grid)])

    def bad(*args, **kw):
        reject(lambda: Example(single(*args, **kw)).at(0))

    four = lambda x: tlv(4,pack('<HHI',1,x,0))
    ten = lambda x: tlv(0x800a,pack('<HII',1,x,0))
    bad(ten(65535))
    bad(ten(65536), n=65535)
    bad(four(2), n=1)
    bad(four(1)+ten(65536))
    bad(ten(65536), n=8192, source='aswf6')
    bad(ten(65536), source='aswf6')
    bad(b'', grid=1)
    bad(b'', grid=255)
    bad(inline(10), grid=0)
    bad(inline(0), grid=255)
    bad(inline(65537), grid=255)
    bad(inline(42,float('nan')), grid=255)
    bad(inline(65)*2, grid=255)
    bad(inline(65)[:-1], grid=255)
    bad(tlv(0x8008,b'{}'))
    bad(tlv(0x8123,b''))
    bad(tlv(16384,b''))
    bad(b'', n=2, mask=0, grid=1)
    # Invalid wire values must reach the reader even if the writer rejects them.
    for wire_n in [0,1,8193,65535]:
        h = bytearray(v.header(2, dict(kind='export',source='native')))
        h[12:14] = pack('<H', wire_n)
        h[28:32] = v.crc(h[:28]+h[32:])
        malformed = build(bytes(h), [v.row(0,0,1,1,0,0,b'')])
        reject(lambda: Example(malformed))
    bad(b'', n=1, mask=0)
    bad(b'', n=65537)
    bad(telemetry({}))
    bad(telemetry({'org.example.a.v1':dict(value=1,unit='')}))
    assert Example(single(tlv(1234, b'opaque'))).at(0)[3][1234] == b'opaque'
    sensor = telemetry({'org.example.temperature.v1':dict(value=0,unit='K')})
    original = single(sensor, n=64, mask=0)
    # A pass-through editor carries the version and the opaque row bytes verbatim.
    src = Example(original, supported=0)
    assert src.at(0)[3][8] == sensor[4:]
    h = v.header(64, dict(src.meta,title='test'), **copy_version(src, src.minor, src.mask))
    copied = build(h, [original[src.start:src.offsets[-1]]])
    assert Example(copied).at(0)[3][8] == sensor[4:]
    # Legacy unknown keys and optional tags must not become interpreted fields.
    oldmeta = dict(kind='export',source='native',grids='legacy')
    unknown = v.row(0,0,1,1,0,0,b'',tlv(8,b'opaque'))
    legacy = Example(build(v.header(2,oldmeta),[unknown]))
    assert legacy.shapes == {0:(2,())} and legacy.at(0)[3][8] == b'opaque'
    reject(lambda: Example(build(v.header(2,oldmeta,minor=1),[unknown])))
    contrast = single(tlv(8,b'opaque'), n=64, mask=0)
    assert Example(contrast, supported=0).at(0)[3][8] == b'opaque'
    reject(lambda: Example(contrast).at(0))
    assert src.minor == Example(copied).minor == 1
    reject(lambda: copy_version(src, 0, 0))
    reject(lambda: copy_version(example, 1, 0))
    changed = telemetry({'org.example.temperature.v1':dict(value=1,unit='mK')})
    pair = Example(build(h, [v.row(0,0,1,1,0,0,b'',sensor), v.row(1,0,0,1,1,0,b'',changed)]))
    fields = [pair.at(i)[3] for i in range(2)]
    reject(lambda: check_units(fields))
    for n in list(range(1,130)) + [1001,8191,8192,8193,16384,32768,65535,65536]:
        for peak in [1, 255, 65535, 4294967295]:
            for values in ([0]*(n-1)+[peak], [peak]*n):
                assert g64.decode(*g64.encode(values),n) == values
    print('10 rows, 8 groups, total 55, rejected', checked, 'codec round trips', 137*8)
    return blob


if __name__ == '__main__':
    import sys
    import hashlib
    data = test()
    assert len(data) == 528007 and hashlib.sha256(data).hexdigest() == (
        'd84998a24a560114c9fac8bdad84e6ce40e01cf3405ae55223ac013e87eef1a5')
    print(len(data),hashlib.sha256(data).hexdigest())
    if len(sys.argv) > 1:
        with open(sys.argv[1], 'xb') as f:
            f.write(data)
