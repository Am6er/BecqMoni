from ._version import magic
"""Streaming ASWF writer that stores data and its final index in one file."""
import os
from array import array
from pathlib import Path
from struct import pack, pack_into
from zlib import crc32

from . import _g64
from ._format import (END, MAX_JSON, PREFIX, ROW, Grid, Spectrum, check_units, finite,
                      grids as parse_grids, inline_grid, json_bytes, parse_json, read_fields,
                      require, shape)


def _header(channels, calibration, grids, metadata, minor, mask, has_base=False):
    require(type(minor) is int and 0 <= minor <= 65535, "minor")
    require(mask in (0, 1, 3, 7, 15, 31) and
            ((minor >= (4 if mask in (15, 31) else 3 if mask == 7 else 2 if mask == 3 else 1)) if mask else 2 <= channels <= 8192),
            "profile")
    if isinstance(metadata, bytes):
        require(not calibration and not grids, "raw JSON already defines grids")
        raw = metadata
    else:
        meta = {"kind": "export", "source": "native", **(metadata or {})}
        if calibration:
            require("calibration" not in meta, "duplicate calibration")
            meta["calibration"] = list(calibration)
        if grids:
            require("grids" not in meta and minor, "duplicate or unsupported grids")
            meta["grids"] = {}
            for key, grid in grids.items():
                require(type(key) is int and isinstance(grid, Grid), "expected int -> Grid")
                desc = {"channels": grid.channels}
                if grid.calibration:
                    desc["calibration"] = grid.calibration
                meta["grids"][str(key)] = desc
        raw = json_bytes(meta)
    require(2 <= len(raw) <= MAX_JSON, "header size")
    meta = parse_json(raw)
    return raw, meta, parse_grids(channels, meta, minor, mask, has_base)


def _encode_fields(row, minor, major=7):
    if (type(row.fields) is dict and not row.fields and row.grid != 255
            and row.temperature is None and not row.telemetry):
        return b""
    fields = dict(row.fields)
    if getattr(row, "_source_major", major) != major:
        require(not any(11 <= (tag & 0x7fff) <= 20 for tag in fields),
                "map fields 11-20 explicitly into a new Spectrum before changing versions")
    if major == 8 and 20 in fields:
        provider = fields[20]
        require(len(provider) == 1 and (provider[0] <= 2 or
                provider == getattr(row, "_source_provider", None)), "unknown coordinate provider")
    if row.grid == 255 and 0x8009 not in fields:
        shape(len(row.counts), row.calibration)
        fields[0x8009] = inline_grid(len(row.counts), row.calibration)
    if row.temperature is not None:
        temp = pack("<f", row.temperature)
        require(fields.setdefault(3, temp) == temp, "conflicting temperature")
    if row.telemetry:
        require(minor > 0, "telemetry requires extended profile")
        if 8 in fields:
            require(parse_json(fields[8]) == row.telemetry, "conflicting telemetry")
        else:
            fields[8] = json_bytes(row.telemetry)
    result = bytearray()
    for tag in sorted(fields, key=lambda x: x & 32767):
        data = fields[tag]
        require(type(tag) is int and 1 <= tag <= 65535 and isinstance(data, bytes), "TLV")
        require(len(result)+4+len(data) <= 65535, "TLV area")
        result.extend(pack("<HH", tag, len(data)))
        result.extend(data)
    return bytes(result)


def _write_all(stream, data):
    view = memoryview(data)
    written = 0
    while written < len(view):
        count = stream.write(view[written:])
        if count is None or count <= 0:
            raise OSError("short write while writing ASWF file")
        written += count


def _encode_row(encoder, index, row, sequence, extra, prefix=b"", major=7):
    at = len(prefix)
    code, view = encoder.encode(row.counts, at + ROW.size, len(extra) + 4)
    if prefix:
        view[:at] = prefix
    ROW.pack_into(view, at, magic("ROW", major), len(view)-at, index, row.end_ticks,
                  row.duration_us, row.session, sequence, code, row.grid, len(extra))
    if extra:
        view[-4-len(extra):-4] = extra
    pack_into("<I", view, len(view)-4, crc32(view[at:-4]))
    return view


_SIMPLE_ROW_KEYS = frozenset(("duration_us", "end_ticks", "session", "sequence"))


def _simple_row(row, counts, kwargs):
    # Reuse only the common scalar options. Keep arbitrary metadata and all
    # constructor validation with Spectrum, never on a long-lived writer.
    if not kwargs.keys() <= _SIMPLE_ROW_KEYS:
        return Spectrum(counts, **kwargs)
    row.counts = counts
    row.duration_us = kwargs.get("duration_us", 0)
    row.end_ticks = kwargs.get("end_ticks", -(1 << 63))
    row.session = kwargs.get("session", 1)
    row.sequence = kwargs.get("sequence")
    return row


class AswfWriter:
    """Write spectra into one file and build its index when closed."""

    @classmethod
    def create_live(cls, path, channels, **kwargs):
        """Create an explicitly selected ASWF v7 live recording."""
        from ._live import AswfLiveWriter
        return AswfLiveWriter.create(path, channels, **kwargs)

    @classmethod
    def create_append_only(cls, path, channels, **kwargs):
        """Create a mask-31 recording whose checkpoint slots never change."""
        from ._live import AswfLiveWriter
        return AswfLiveWriter.create_append_only(path, channels, **kwargs)

    @classmethod
    def resume(cls, path):
        from ._live import AswfLiveWriter
        return AswfLiveWriter.resume(path)

    @classmethod
    def recover(cls, path):
        from ._live import AswfLiveWriter
        return AswfLiveWriter.recover(path)

    def __init__(self, path, channels, *, calibration=(), grids=None, metadata=None,
                 baseline=None, baseline_type=1, minor=1, mask=None, major=7):
        require(major in (7, 8), "major")
        self.major = major
        self.path = Path(path).absolute()
        self.minor = minor
        self.mask = int(minor > 0) if mask is None else mask
        require(self.mask in (0, 1), "mask 3 is reserved for create_live()")
        raw, self._metadata, self._table = _header(
            channels, calibration, grids, metadata, minor, self.mask)
        b = 0 if baseline is None else baseline_type
        base = b""
        if baseline is not None:
            require(b in (1, 2) and len(baseline) == channels, "baseline dimensions")
            if b == 2:
                require(all(finite(x) and x >= 0 for x in baseline), "baseline value")
            else:
                require(all(type(x) is int and 0 <= x < 2**32 for x in baseline), "baseline u32")
            base = pack("<%d%s" % (channels, "I" if b == 1 else "d"), *baseline)
        prefix = PREFIX.pack(magic("ASW", self.major), self.major, minor, len(raw), channels & 65535, b, 0,
                             self.mask, 0, crc32(base), 0)
        self._h = crc32(prefix[:28] + raw)
        self._units = {}
        self._seen = set()
        self._encoder = _g64.Encoder()
        self._simple_row = Spectrum(())
        self.count = 0
        self._offsets = array("Q")
        self._start = len(prefix) + len(raw) + len(base)
        self._out = open(self.path, "xb+", buffering=0)
        stat = os.fstat(self._out.fileno())
        self._identity = (stat.st_dev, stat.st_ino)
        self._good = 0
        self._broken = False
        self.closed = False
        try:
            _write_all(self._out, prefix[:28] + pack("<I", self._h) + raw + base)
            self._out.flush()
            self._good = self._out.tell()
        except BaseException:
            self._out.close()
            raise

    def __enter__(self):
        return self

    def __exit__(self, exc_type, exc, tb):
        try:
            if exc_type is None:
                self.close()
        finally:
            if not self.closed:
                self.abort()

    def write(self, spectrum, **kwargs):
        """Pass Spectrum or a channel sequence with Spectrum keywords.

        A rejected row raises and leaves the writer usable.
        """
        require(not self.closed, "writer closed")
        require(not self._broken, "writer failed after a partial write; close() keeps the rows")
        if isinstance(spectrum, Spectrum):
            require(not kwargs, "pass a Spectrum or counts with keywords")
        else:
            row = _simple_row(self._simple_row, spectrum, kwargs)
            try:
                self._append(row)
            finally:
                row.counts = None
            return
        self._append(spectrum)

    def _append(self, row):
        seq = self.count if row.sequence is None else row.sequence
        require(type(row.grid) is int and 0 <= row.grid <= 255, "grid")
        for value, low, high in (
            (row.end_ticks, -(1 << 63), 1 << 63),
            (row.duration_us, 0, 1 << 64),
            (row.session, 0, 1 << 32),
            (seq, 0, 1 << 32),
        ):
            require(type(value) is int and low <= value < high, "timestamp/duration/identity range")
        identity = (row.session, seq)
        require(identity not in self._seen, "duplicate session and sequence in new recording")
        extra = _encode_fields(row, self.minor, self.major)
        n, coeff, _, sensors = read_fields(extra, self._metadata, self.minor, self.mask,
                                           row.grid, self._table, self.major)
        units = dict(self._units)
        check_units(units, sensors)
        require(len(row.counts) == n, "row size disagrees with grid")
        if row.calibration:
            require(shape(n, row.calibration)[1] == coeff, "calibration disagrees with grid")
        require(self.major != 8 or 12 not in row.fields or row.duration_us > 0, "dose duration")
        body = _encode_row(self._encoder, self.count, row, seq, extra, major=self.major)
        start, count = self._good, self.count
        identity_added = False
        offset_added = False
        try:
            if self._out.tell() != start:
                self._out.seek(start)
            _write_all(self._out, body)
            self._out.flush()
            self._seen.add(identity)
            identity_added = True
            self._offsets.append(start)
            offset_added = True
            self._units = units
            self.count = count + 1
            self._good = start + len(body)
        except BaseException:
            if offset_added:
                self._offsets.pop()
            if identity_added:
                self._seen.discard(identity)
            self._good, self.count = start, count
            self._fail()
            raise

    def _fail(self):
        """Keep the original error if the disk also rejects rollback."""
        self._broken = True
        if not self._out.closed:
            try:
                if os.fstat(self._out.fileno()).st_size > self._good:
                    self._out.truncate(self._good)
            except OSError:
                pass

    def abort(self):
        """Stop without a footer. Never unlink the path of a live recording."""
        if not self.closed:
            self.closed = True
            self._out.close()

    def close(self):
        """Append a bounded-memory index and END7 to the accepted rows."""
        if self.closed:
            return
        try:
            require(not self._out.closed, "recording handle is no longer available")
            stat = os.fstat(self._out.fileno())
            require((stat.st_dev, stat.st_ino) == self._identity,
                    "recording path was replaced; preserving both files")
            path_stat = self.path.stat()
            require((path_stat.st_dev, path_stat.st_ino) == self._identity,
                    "recording path was replaced; preserving both files")
            require(stat.st_size >= self._good,
                    "written data lost; recording prefix kept at %s" % self.path)
            self._out.truncate(self._good)
            require(len(self._offsets) == self.count,
                    "index disagrees with accepted rows")
            self._out.seek(self._good)
            index_crc = 0
            page_rows = 8192
            for first in range(0, self.count, page_rows):
                values = self._offsets[first:first + page_rows]
                if values.itemsize != 8:
                    raise OSError("host u64 array has unexpected item size")
                if os.sys.byteorder != "little":
                    values.byteswap()
                page = values.tobytes()
                _write_all(self._out, page)
                index_crc = crc32(page, index_crc)
            self._out.seek(self._good + self.count * 8)
            tail = END.pack(magic("END", self.major), 0, self.count, self._good, index_crc, self._h, 0, 0)
            _write_all(self._out, tail[:36] + pack("<I", crc32(tail[:36])))
            self._out.flush()
            os.fsync(self._out.fileno())
            self._out.close()
        except BaseException:
            self._fail()
            raise
        self.closed = True
