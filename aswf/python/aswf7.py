"""Indexed ASWF 7 examples. Structural checks, not a full scientific importer."""
import json
import math
import os
from dataclasses import dataclass, field
from struct import Struct, pack, pack_into, unpack, unpack_from
from zlib import crc32

import g64

PREFIX = Struct("<4sHHIHBBIIII")
ROW = Struct("<4sIQqQIIBBH")
END = Struct("<4sIQQIIII")
MAX_JSON = 1 << 20
FIELD_SIZES = {1:16, 2:4, 3:4, 4:8, 5:8, 6:20, 7:8}
V8_FIELD_SIZES = {11:4, 12:4, 13:4, 14:8, 15:4, 16:4, 17:4, 18:4, 19:4, 20:1}


def require(ok, message):
    if not ok:
        raise ValueError(message)


def json_bytes(value):
    return json.dumps(value, ensure_ascii=False, allow_nan=False, separators=(",", ":")).encode()


def inline_grid(n, coefficients=()):
    return pack("<IB" + "d"*len(coefficients), n, len(coefficients), *coefficients)


def shape(n, coeff):
    require(type(n) is int and 1 <= n <= 65536, "channel count")
    require(isinstance(coeff, (list, tuple)) and len(coeff) <= 33 and
            all(type(x) in (float, int) and math.isfinite(x) for x in coeff), "calibration")
    return n, tuple(map(float, coeff))


def grids(n, metadata, minor, mask):
    def cal(desc):
        a = desc.get("calibration", ())
        require(a or "calibration" not in desc, "empty calibration")
        return a

    table = {0: shape(n, cal(metadata))}
    if minor:
        require(mask or "grids" not in metadata, "missing grid capability")
        for key, desc in metadata.get("grids", {}).items():
            require(str(int(key)) == key and 1 <= int(key) <= 254, "grid id")
            table[int(key)] = shape(desc["channels"], cal(desc))
    return table


def read_fields(data, metadata, minor, mask, grid, table, major=7):
    """Parse the tail first. A late-bound grid supplies N before spectrum decoding."""
    fields = {}
    pos = last = 0
    while pos < len(data):
        require(pos + 4 <= len(data), "short TLV")
        tag, size = unpack_from("<HH", data, pos)
        pos += 4
        key = tag & 0x7fff
        require(last < key and pos + size <= len(data), "TLV order or length")
        last = key
        if minor and key in (9, 10):
            require(mask and tag & 0x8000, "mandatory grid tag")
        else:
            require(tag == key, "unknown mandatory TLV")
        if key >= 16384:
            require(str(key) in metadata.get("fields", {}), "undeclared private field")
        require(size == (V8_FIELD_SIZES.get(key, size) if major == 8 and key in V8_FIELD_SIZES else FIELD_SIZES.get(key, size)), "incorrect TLV size")
        fields[tag] = data[pos:pos+size]
        pos += size

    require((grid == 255) == (0x8009 in fields), "inline grid mismatch")
    if grid == 255:
        b = fields[0x8009]
        require(len(b) >= 5 and len(b) == 5 + 8*b[4], "inline calibration")
        n, coeff = shape(unpack_from("<I", b)[0], unpack_from("<%dd" % b[4], b, 5))
    else:
        require(grid in table, "undeclared grid")
        n, coeff = table[grid]
    if 4 in fields:
        require(unpack_from("<H", fields[4], 2)[0] <= n, "sat_ch")
    if 0x800a in fields:
        b = fields[0x800a]
        require(n == 65536 and 4 not in fields and metadata["source"] != "aswf6" and
                len(b) == 10 and unpack_from("<I", b, 2)[0] == n, "wide sat_ch")
    if major == 8:
        for key in range(11, 20):
            if key in fields:
                v = unpack("<q" if key == 14 else "<f", fields[key])[0]
                require(v != -(1 << 63) if key == 14 else math.isfinite(v) and
                        (key == 16 or (v > 0 if key == 18 else v >= 0)), "v8 sensor")
        require(11 not in fields or (2 in fields and unpack("<f", fields[2])[0] > 0), "dose error")
        require(13 not in fields or (12 in fields and unpack("<f", fields[12])[0] > 0), "dose error")
        require(19 not in fields or 17 in fields, "speed accuracy")
        require(not {14, 15, 20}.intersection(fields) or 1 in fields, "location metadata")
    return n, coeff, fields


@dataclass
class Row:
    end_ticks: int
    duration_us: int
    session: int
    sequence: int
    grid: int
    counts: list
    fields: dict = field(default_factory=dict)  # full tag -> raw bytes
    calibration: tuple = ()  # resolved when reading, derived from metadata on write
    code: int = 0


def write(path, n, metadata, rows, baseline=None, *, minor=1, mask=1, baseline_type=1, major=7):
    """Write an iterable of rows once. Retain only the 8-byte offsets in memory."""
    require(mask in (0, 1) and (minor >= 1 if mask else 2 <= n <= 8192), "profile")
    table = grids(n, metadata, minor, mask)
    b = 0 if baseline is None else baseline_type
    require(b in (0, 1, 2) and (baseline is None or b and len(baseline) == n), "baseline")
    if b == 2:
        require(all(math.isfinite(x) and x >= 0 for x in baseline), "baseline value")
    base = pack("<%d%s" % (n, ("I" if b == 1 else "d")), *baseline) if b else b""
    j = json_bytes(metadata)
    require(2 <= len(j) <= MAX_JSON, "header size")
    require(major in (7, 8), "major")
    prefix = PREFIX.pack(("ASW%d" % major).encode(), major, minor, len(j), n & 65535, b, 0, mask, 0, crc32(base), 0)
    h = crc32(prefix[:28] + j)
    encoder = g64.Encoder()
    index = bytearray()
    with open(path, "xb") as out:  # no overwrite
        out.write(prefix[:28] + pack("<I", h) + j + base)
        for i, row in enumerate(rows):
            x = b"".join(pack("<HH", tag, len(val)) + val
                         for tag, val in sorted(row.fields.items(), key=lambda p: p[0] & 32767)) if row.fields else b""
            require(len(x) <= 65535, "TLV area")
            width, _, _ = read_fields(x, metadata, minor, mask, row.grid, table, major)
            require(major != 8 or 12 not in row.fields or row.duration_us > 0, "dose duration")
            require(len(row.counts) == width, "row size disagrees with grid")
            code, data = encoder.encode(row.counts, 44, len(x)+4)
            ROW.pack_into(data, 0, ("ROW%d" % major).encode(), len(data), i, row.end_ticks, row.duration_us,
                          row.session, row.sequence, code, row.grid, len(x))
            if x:
                data[-4-len(x):-4] = x
            pack_into("<I", data, len(data)-4, crc32(data[:-4]))
            index.extend(pack("<Q", out.tell()))
            out.write(data)
        tail = END.pack(("END%d" % major).encode(), 0, len(index)//8, out.tell(), crc32(index), h, 0, 0)
        out.write(index)
        out.write(tail[:36] + pack("<I", crc32(tail[:36])))
        out.flush()
        os.fsync(out.fileno())


class Reader:
    def __init__(self, path):
        self.file = open(path, "rb")
        try:
            self._scratch = bytearray(4096)
            self._open()
        except BaseException:
            self.file.close()
            raise

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        self.file.close()

    def _at(self, offset, size):
        if self.file.tell() != offset:
            self.file.seek(offset)
        b = self.file.read(size)
        require(len(b) == size, "truncated file")
        return b

    def _open(self):
        raw = self._at(0, 32)
        magic, major, minor, j, n, b, z, mask, z2, bc, h = PREFIX.unpack(raw)
        require(major in (7, 8) and magic == ("ASW%d" % major).encode() and not z and not z2, "prefix")
        require(mask in (0, 1) and (minor >= 1 if mask else 2 <= n <= 8192), "profile")
        require(2 <= j <= MAX_JSON and b <= 2, "header lengths")
        self.major = major
        self.minor, self.mask, self.n = minor, mask, n or 65536
        body = self._at(32, j)
        require(crc32(raw[:28]+body) == h, "header CRC")
        self.metadata = json.loads(body.decode("utf-8"))
        self.table = grids(self.n, self.metadata, minor, mask)
        base = self._at(32+j, 4*b*self.n)
        require(crc32(base) == bc, "baseline CRC")
        self.baseline = unpack("<%d%s" % (self.n, ("I" if b == 1 else "d")), base) if b else None
        if b == 2:
            require(all(math.isfinite(x) and x >= 0 for x in self.baseline), "baseline value")
        self.start = 32+j+len(base)
        size = os.fstat(self.file.fileno()).st_size
        require(self.start+40 <= size <= 2**63-1, "file length")
        end = self._at(size-40, 40)
        magic, z, r, ix, self.index_crc, saved_h, z2, c = END.unpack(end)
        require(magic == ("END%d" % self.major).encode() and not z and not z2 and h == saved_h and
                crc32(end[:36]) == c, "footer")
        require(self.start <= ix <= size-40 and size-40-ix == 8*r and
                48*r <= ix-self.start, "index size")
        self.count, self.index = r, ix
        require(self._offset(0) == self.start, "first offset")

    def _offset(self, i):
        if i == self.count:
            return self.index
        return unpack("<Q", self._at(self.index+i*8, 8))[0]

    def _read(self, i, start, stop):
        require(self.start <= start < stop <= self.index and 48 <= stop-start <= 327727, "offset")
        if self.file.tell() != start:
            self.file.seek(start)
        length = stop-start
        raw = memoryview(self._scratch)[:length] if length <= len(self._scratch) else memoryview(bytearray(length))
        pos = 0
        while pos < len(raw):
            got = self.file.readinto(raw[pos:])
            require(got, "truncated row")
            pos += got
        magic, size, number, t, d, session, seq, code, grid, x = ROW.unpack_from(raw)
        require(magic == ("ROW%d" % self.major).encode() and size == len(raw) and number == i and size >= 48+x, "row")
        require(crc32(raw[:-4]) == unpack_from("<I", raw, size-4)[0], "row CRC %d" % i)
        p = size-4-x
        n, coeff, fields = read_fields(bytes(raw[p:-4]), self.metadata, self.minor, self.mask, grid, self.table, self.major)
        require(self.major != 8 or 12 not in fields or d > 0, "dose duration")
        counts = g64.decode(code, raw[44:p], n)
        return Row(t, d, session, seq, grid, counts, fields, coeff, code)

    def row(self, i):
        require(0 <= i < self.count, "row out of bounds")
        return self._read(i, self._offset(i), self._offset(i+1))

    def slice(self, start, stop):
        """Read only [start, stop). No global index scan or preceding spectra."""
        require(0 <= start <= stop <= self.count, "slice out of bounds")
        if start == stop:
            return
        # Read offsets a page at a time, then consume adjacent spectra in order.
        for first in range(start, stop, 8192):
            end = min(first+8192, stop)
            length = min(end+1, self.count)-first
            offsets = unpack("<%dQ" % length, self._at(self.index+8*first, 8*length))
            if end == self.count:
                offsets += (self.index,)
            for j in range(end-first):
                yield self._read(first+j, offsets[j], offsets[j+1])

    def read_all(self):
        """Validate index CRC and stream physical rows, including zero duration."""
        checksum = 0
        for p in range(self.index, self.index+8*self.count, 65536):
            checksum = crc32(self._at(p, min(65536, self.index+8*self.count-p)), checksum)
        require(checksum == self.index_crc, "index CRC")
        yield from self.slice(0, self.count)
