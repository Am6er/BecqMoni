from ._version import magic
"""Random access and bounded page streaming for closed ASWF files."""
import math
import os
from struct import unpack, unpack_from
from zlib import crc32

from . import _g64
from ._format import (AswfError, END, MAX_JSON, PREFIX, ROW, Grid, Spectrum,
                      check_units, grids, parse_json, read_fields, require, same_measurement)


class AswfReader:
    """Open one local file per reader. Use as a context manager, one per thread."""

    @classmethod
    def open(cls, path):
        return cls(path)

    def __init__(self, path):
        self.file = open(path, "rb")
        try:
            self._open()
        except BaseException:
            self.file.close()
            raise

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        self.close()

    def close(self):
        self.file.close()

    def _at(self, offset, size):
        if self.file.tell() != offset:
            self.file.seek(offset)
        raw = self.file.read(size)
        require(len(raw) == size, "truncated file")
        return raw

    def _open(self):
        raw = self._at(0, 32)
        magic, major, minor, j, n, b, z, mask, z2, bc, h = PREFIX.unpack(raw)
        self.major = major
        require((magic == b"ASW7" and major == 7) or (magic == b"ASW8" and major == 8), "prefix")
        # Mask 3 is the explicitly selected live v7 layout.  Keep the legacy
        # footer reader unchanged for every existing profile.
        if magic == b"ASW" + str(self.major).encode() and major in (7, 8) and ((minor >= 2 and mask in (3, 7)) or (minor >= 4 and mask in (15, 31))):
            from ._live import open_snapshot
            open_snapshot(self, strict=True)
            return
        require(magic == b"ASW" + str(self.major).encode() and major in (7, 8) and not z and not z2, "prefix")
        require(mask in (0, 1) and (minor >= 1 if mask else 2 <= n <= 8192), "profile")
        require(2 <= j <= MAX_JSON and b <= 2, "header lengths")
        self.minor, self.mask, self.n = minor, mask, n or 65536
        body = self._at(32, j)
        require(crc32(raw[:28]+body) == h, "header CRC")
        self.metadata_json = body
        self.metadata = parse_json(body)
        self.channels = self.n
        self.baseline_type = b
        self.table = grids(self.n, self.metadata, minor, mask)
        self.grids = {i: Grid(*g) for i, g in self.table.items()}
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
        require(magic == b"END" + str(self.major).encode() and not z and not z2 and h == saved_h and
                crc32(end[:36]) == c, "footer")
        require(self.start <= ix <= size-40 and size-40-ix == 8*r and
                48*r <= ix-self.start, "index size")
        self.count, self.index = r, ix
        self.row_count, self.is_complete, self.incomplete_tail_bytes = r, True, 0
        require(self._offset(0) == self.start, "first offset")

    def _offset(self, i):
        if i == self.count:
            return self.index
        return unpack("<Q", self._at(self.index+i*8, 8))[0]

    def _read(self, i, start, stop):
        require(self.start <= start < stop <= self.index and 48 <= stop-start <= (327727 if self.mask else 98351), "offset")
        raw = self._at(start, stop-start)
        return self._decode(i, memoryview(raw) if len(raw) >= 512 else raw)

    def _decode(self, i, raw, materialize=True):
        magic, size, number, t, d, session, seq, code, grid, x = ROW.unpack_from(raw)
        require(magic == b"ROW" + str(self.major).encode() and size == len(raw) and number == i and size >= 48+x, "row")
        require(crc32(raw[:-4]) == unpack_from("<I", raw, size-4)[0], "row CRC %d" % i)
        p = size-4-x
        try:
            # A returned spectrum owns its TLV bytes, even after the next live read.
            extra = bytes(raw[p:-4]) if x else b""
            n, coeff, fields, sensors = read_fields(extra, self.metadata, self.minor,
                                                   self.mask, grid, self.table, self.major)
            require(self.major != 8 or 12 not in fields or d > 0, "dose duration")
            counts = _g64.decode(code, raw[44:p], n, materialize)
        except ValueError as exc:
            raise AswfError("row %d: %s" % (i, exc)) from exc
        if not materialize:
            return None
        result = Spectrum(counts=counts, end_ticks=t, duration_us=d, session=session, sequence=seq,
                        grid=grid, fields=fields, calibration=coeff, code=code, index=i,
                        temperature=unpack("<f", fields[3])[0] if 3 in fields else None,
                        telemetry=sensors)
        result._source_major = self.major
        result._source_provider = fields.get(20) if self.major == 8 else None
        return result

    def __len__(self):
        return self.count

    def __iter__(self):
        return self.read_all()

    def __getitem__(self, key):
        if isinstance(key, slice):
            start, stop, step = key.indices(self.count)
            if step == 1:
                return list(self.iter_slice(start, max(start, stop)))
            return [self.read_row(i) for i in range(start, stop, step)]
        return self.read_row(key + self.count if key < 0 else key)

    def read_slice(self, start, stop):
        """Return a list with strictly checked [start, stop) bounds."""
        return list(self.iter_slice(start, stop))

    def read_row(self, i):
        if not 0 <= i < self.count:
            raise IndexError(i)
        if getattr(self, "_live_reader", False):
            from ._live import _rows_from
            for row in _rows_from(self, i, i+1):
                return row
            raise AswfError("live row missing")
        return self._read(i, self._offset(i), self._offset(i+1))

    def iter_slice(self, start, stop):
        """Read only [start, stop). No global index scan or preceding spectra."""
        require(0 <= start <= stop <= self.count, "slice out of bounds")
        if start == stop:
            return
        if getattr(self, "_live_reader", False):
            from ._live import _rows_from
            yield from _rows_from(self, start, stop)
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
        if getattr(self, "_live_reader", False):
            from ._live import _all_rows, _IdentityState
            state = _IdentityState(self.metadata)
            yield from _all_rows(self, state)
            if self.mask in (7, 15) and self.is_complete:
                saved = self._state_identity
                require(state.intervals == saved.intervals and state.units == saved.units and
                        state.last_session == saved.last_session and
                        state.last_sequence == saved.last_sequence, "STA7 does not match rows")
            return
        checksum = 0
        for p in range(self.index, self.index+8*self.count, 65536):
            checksum = crc32(self._at(p, min(65536, self.index+8*self.count-p)), checksum)
        require(checksum == self.index_crc, "index CRC")
        units, seen = {}, {}
        for row in self.iter_slice(0, self.count):
            check_units(units, row.telemetry)
            first = seen.setdefault((row.session, row.sequence), row.index)
            if first != row.index:
                require(same_measurement(self.read_row(first), row, self.metadata), "conflicting identity")
            yield row

    def verify(self):
        """Consume the full physical stream and return the validated row count."""
        for _ in self.read_all():
            pass
        return self.count

    @classmethod
    def open_live(cls, path):
        """Open a bounded snapshot of an active or completed live recording."""
        obj = cls.__new__(cls)
        obj.file = open(path, "rb")
        try:
            from ._live import open_snapshot
            open_snapshot(obj, strict=False)
        except BaseException:
            obj.file.close()
            raise
        return obj
