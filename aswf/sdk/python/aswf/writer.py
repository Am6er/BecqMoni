"""Streaming ASWF writer. Publish the closed file without replacing an existing path."""
import os
import shutil
import tempfile
from pathlib import Path
from struct import pack
from zlib import crc32

from . import _g64
from ._format import (END, MAX_JSON, PREFIX, ROW, Grid, Spectrum, check_units, finite,
                      grids as parse_grids, inline_grid, json_bytes, parse_json, read_fields,
                      require, shape)


def _header(channels, calibration, grids, metadata, minor, mask):
    require(type(minor) is int and 0 <= minor <= 65535, "minor")
    require(mask in (0, 1) and (minor >= 1 if mask else 2 <= channels <= 8192), "profile")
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
    return raw, meta, parse_grids(channels, meta, minor, mask)


def _encode_fields(row, minor):
    fields = dict(row.fields)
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


class AswfWriter:
    """Write spectra one by one. A successful close publishes a new, indexed file."""

    def __init__(self, path, channels, *, calibration=(), grids=None, metadata=None,
                 baseline=None, baseline_type=1, minor=1, mask=None):
        self.path = Path(path).absolute()
        if self.path.exists():
            raise FileExistsError(self.path)
        self.minor = minor
        self.mask = int(minor > 0) if mask is None else mask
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
        prefix = PREFIX.pack(b"ASW7", 7, minor, len(raw), channels & 65535, b, 0,
                             self.mask, 0, crc32(base), 0)
        self._h = crc32(prefix[:28] + raw)
        self._units = {}
        self._seen = set()
        self.count = self._index_crc = 0
        self._index = tempfile.SpooledTemporaryFile(max_size=1 << 20, dir=self.path.parent)
        self._out = tempfile.NamedTemporaryFile(dir=self.path.parent, suffix=".part", delete=False)
        self.closed = False
        try:
            self._out.write(prefix[:28] + pack("<I", self._h) + raw + base)
        except BaseException:
            self.abort()
            raise

    def __enter__(self):
        return self

    def __exit__(self, exc_type, exc, tb):
        if exc_type is None:
            self.close()
        else:
            self.abort()

    def write(self, spectrum, **kwargs):
        """Pass Spectrum or a channel sequence with Spectrum keywords."""
        require(not self.closed, "writer closed")
        try:
            if isinstance(spectrum, Spectrum):
                require(not kwargs, "pass a Spectrum or counts with keywords")
            else:
                spectrum = Spectrum(spectrum, **kwargs)
            self._append(spectrum)
        except BaseException:
            self.abort()
            raise

    def _append(self, row):
        seq = self.count if row.sequence is None else row.sequence
        require(type(row.grid) is int and 0 <= row.grid <= 255, "grid")
        for value, low, high in ((row.end_ticks, -(1 << 63), 1 << 63),
                                 (row.duration_us, 0, 1 << 64), (row.session, 0, 1 << 32),
                                 (seq, 0, 1 << 32)):
            require(type(value) is int and low <= value < high, "timestamp/duration/identity range")
        identity = (row.session, seq)
        require(identity not in self._seen, "duplicate session and sequence in new recording")
        self._seen.add(identity)
        extra = _encode_fields(row, self.minor)
        n, coeff, _, sensors = read_fields(extra, self._metadata, self.minor, self.mask,
                                           row.grid, self._table)
        check_units(self._units, sensors)
        require(len(row.counts) == n, "row size disagrees with grid")
        if row.calibration:
            require(shape(n, row.calibration)[1] == coeff, "calibration disagrees with grid")
        code, data = _g64.encode(row.counts)
        header = ROW.pack(b"ROW7", 48+len(data)+len(extra), self.count, row.end_ticks,
                          row.duration_us, row.session, seq, code, row.grid, len(extra))
        offset = pack("<Q", self._out.tell())
        self._index.write(offset)
        self._index_crc = crc32(offset, self._index_crc)
        body = header + data + extra
        self._out.write(body + pack("<I", crc32(body)))
        self.count += 1

    def abort(self):
        """Discard the unpublished file. Safe to call more than once."""
        if not self.closed:
            self.closed = True
            try:
                self._index.close()
            finally:
                try:
                    self._out.close()
                finally:
                    Path(self._out.name).unlink(missing_ok=True)

    def close(self):
        if self.closed:
            return
        try:
            tail = END.pack(b"END7", 0, self.count, self._out.tell(), self._index_crc, self._h, 0, 0)
            self._index.seek(0)
            shutil.copyfileobj(self._index, self._out)
            self._out.write(tail[:36] + pack("<I", crc32(tail[:36])))
            self._out.flush()
            os.fsync(self._out.fileno())
            self._out.close()
            # Windows rename and POSIX link both fail if another writer won the race.
            if os.name == "nt":
                os.rename(self._out.name, self.path)
            else:
                os.link(self._out.name, self.path)
        finally:
            self.abort()
