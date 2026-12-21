"""Binary layout, channel grids and extensions shared by the reader and writer."""
import json
import math
from decimal import Decimal
from dataclasses import dataclass, field
from typing import Optional, Sequence
from struct import Struct, pack, unpack, unpack_from
from zlib import crc32


PREFIX = Struct("<4sHHIHBBIIII")
ROW = Struct("<4sIQqQIIBBH")
END = Struct("<4sIQQIIII")
MAX_JSON = 1 << 20
FIELD_SIZES = {1:16, 2:4, 3:4, 4:8, 5:8, 6:20, 7:8}
V8_FIELD_SIZES = {11:4, 12:4, 13:4, 14:8, 15:4, 16:4, 17:4, 18:4, 19:4, 20:1}


class AswfError(ValueError):
    """Invalid or unsupported ASWF data."""


def require(ok, message):
    if not ok:
        raise AswfError(message)


def _object(pairs):
    result = dict(pairs)
    require(len(result) == len(pairs), "duplicate JSON key")
    return result


def _check_json(value, depth=0):
    if isinstance(value, (dict, list)):
        require(depth < 16, "JSON depth")
        if isinstance(value, dict):
            for name in value:
                name.encode("utf-8")
            value = value.values()
        for child in value:
            _check_json(child, depth + 1)
    elif isinstance(value, str):
        value.encode("utf-8")


def _integer(token):
    # Avoid Python's process-wide integer digit limit for descriptive numbers.
    return int(token) if len(token) < 640 else Decimal(token)


def parse_json(raw):
    def invalid(token):
        raise AswfError("invalid JSON number " + token)

    try:
        obj = json.loads(raw.decode("utf-8"), object_pairs_hook=_object,
                         parse_constant=invalid, parse_float=Decimal, parse_int=_integer)
        require(isinstance(obj, dict), "expected a JSON object")
        _check_json(obj)
        return obj
    except (ValueError, RecursionError, ArithmeticError) as exc:
        raise AswfError("invalid ASWF JSON: " + str(exc)) from exc


def json_bytes(value):
    # Decimal sensor readings must stay JSON numbers when edited and re-encoded.
    def emit(item, depth):
        if isinstance(item, Decimal):
            require(item.is_finite(), "JSON number")
            return str(item)
        if isinstance(item, (list, tuple, dict)):
            require(depth < 16, "JSON depth")
            if isinstance(item, dict):
                require(all(isinstance(k, str) for k in item), "JSON keys")
                return "{" + ",".join(emit(k, depth+1) + ":" + emit(v, depth+1)
                                      for k, v in item.items()) + "}"
            return "[" + ",".join(emit(v, depth+1) for v in item) + "]"
        return json.dumps(item, ensure_ascii=False, allow_nan=False)
    return emit(value, 0).encode("utf-8")


def inline_grid(n, coefficients=()):
    return pack("<IB" + "d"*len(coefficients), n, len(coefficients), *coefficients)


def finite(x):
    return type(x) in (float, int, Decimal) and abs(x) <= 1.7976931348623157e308 and math.isfinite(x)


def shape(n, coeff):
    require(type(n) is int and 1 <= n <= 65536, "channel count")
    require(isinstance(coeff, (list, tuple)) and len(coeff) <= 33 and
            all(finite(x) for x in coeff), "calibration")
    return n, tuple(map(float, coeff))


def _check_append_header(meta, has_base):
    for key, limit in (("base_us", (1 << 64)-1), ("start", (1 << 63)-1)):
        if key in meta:
            text = meta[key]
            digits = text[1:] if key == "start" and isinstance(text, str) and text.startswith("-") else text
            require(isinstance(digits, str) and 1 <= len(digits) <= 20 and
                    digits.isascii() and digits.isdecimal() and int(digits) <= limit and
                    str(int(text)) == text, key)
    original = meta.get("original", {})
    require(isinstance(original, dict), "original")
    recovered = "recovered" in meta
    require(recovered == ("recovery_reason" in meta) and
            (not recovered or (meta["recovered"] is True and meta["kind"] == "export" and
                               isinstance(meta["recovery_reason"], str) and meta["recovery_reason"])),
            "invalid recovery metadata")
    v6 = meta["source"] == "aswf6"
    require(not v6 or meta["kind"] != "segment" or has_base, "ASWF6 segment baseline")
    required = v6 and not recovered and meta["kind"] != "stitched"
    require(("aswt_hex" in meta) == required, "ASWT placement")
    if required or (v6 and recovered and "recovered_aswt_hex" in original):
        text = meta["aswt_hex"] if required else original["recovered_aswt_hex"]
        require(isinstance(text, str) and len(text) == 128 and
                all(x in "0123456789abcdef" for x in text), "ASWT hex")
        raw = bytes.fromhex(text)
        require(raw[:8] == b"ASWT\x01\x00\x40\x00" and
                crc32(raw[:60]) == unpack_from("<I", raw, 60)[0], "invalid ASWT")


def grids(n, metadata, minor, mask, has_base=False):
    require(metadata.get("kind") in ("export", "segment", "stitched"), "kind")
    require(metadata.get("source") in ("native", "aswf6", "atom3", "rc-ios", "rc-android"), "source")
    for key in ("title", "model", "serial"):
        require(key not in metadata or isinstance(metadata[key], str), key)
    if mask == 31:
        _check_append_header(metadata, has_base)
    fields = metadata.get("fields", {})
    require(isinstance(fields, dict), "fields")
    names = set()
    for key, name in fields.items():
        require(key.isascii() and key.isdecimal() and len(key) == 5 and 16384 <= int(key) <= 32767,
                "private field ID")
        require(isinstance(name, str) and name and name not in names, "private field name")
        names.add(name)

    def cal(desc):
        require(isinstance(desc, dict), "grid descriptor")
        a = desc.get("calibration", ())
        require(a or "calibration" not in desc, "empty calibration")
        return a

    table = {0: shape(n, cal(metadata))}
    if minor:
        require(mask or "grids" not in metadata, "missing grid capability")
        require(isinstance(metadata.get("grids", {}), dict), "grid catalog")
        for key, desc in metadata.get("grids", {}).items():
            require(key.isascii() and key.isdecimal() and len(key) <= 3 and str(int(key)) == key and 1 <= int(key) <= 254, "grid id")
            coeff = cal(desc)
            table[int(key)] = shape(desc.get("channels"), coeff)
    return table


def read_fields(data, metadata, minor, mask, grid, table, major=7):
    """Parse the tail first. A late-bound grid supplies N before spectrum decoding."""
    if not data and grid in table and metadata["source"] != "aswf6":
        n, coeff = table[grid]
        return n, coeff, {}, {}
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
            if mask == 31 and metadata["fields"][str(key)] == "org.example.humidity.v1":
                require(size == 2 and unpack_from("<H", data, pos)[0] <= 10000, "invalid humidity")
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
    if 1 in fields:
        lat, lon = unpack("<dd", fields[1])
        require(abs(lat) <= 90 and abs(lon) <= 180, "GPS")
    for key in (2, 3):
        if key in fields:
            value = unpack("<f", fields[key])[0]
            require(math.isfinite(value) and (key == 3 or value >= 0), "sensor")
    if 5 in fields:
        require(unpack("<q", fields[5])[0] != -(1 << 63), "start ticks")
    if metadata["source"] == "aswf6":
        require(4 in fields and 6 in fields and not {1, 2, 3}.intersection(fields), "ASWF6 fields")
    else:
        require(6 not in fields, "unexpected ASWF6 field")
    if major == 8:
        for key in range(11, 20):
            if key in fields:
                value = unpack("<q" if key == 14 else "<f", fields[key])[0]
                require(value != -(1 << 63) if key == 14 else math.isfinite(value) and
                        (key == 16 or (value > 0 if key == 18 else value >= 0)), "v8 sensor")
        require(11 not in fields or (2 in fields and unpack("<f", fields[2])[0] > 0), "dose error")
        require(13 not in fields or (12 in fields and unpack("<f", fields[12])[0] > 0), "compensated error")
        require(19 not in fields or 17 in fields, "speed accuracy")
        require(not {14, 15, 20}.intersection(fields) or 1 in fields, "location metadata")
    sensors = {}
    if minor and 8 in fields:
        sensors = parse_json(fields[8])
        require(sensors, "empty telemetry")
        for name, reading in sensors.items():
            require(name and name not in metadata.get("fields", {}).values() and
                    isinstance(reading, dict) and finite(reading.get("value")) and
                    isinstance(reading.get("unit"), str) and reading["unit"], "invalid telemetry")
            if name == "org.example.pressure.v1":
                require(reading["unit"] == "Pa", "pressure unit")
    return n, coeff, fields, sensors


def check_units(units, sensors):
    for name, reading in sensors.items():
        require(units.setdefault(name, reading["unit"]) == reading["unit"], "sensor unit changed")


@dataclass(frozen=True)
class Grid:
    """A channel count and polynomial coefficients in ascending order, in keV."""
    channels: int
    calibration: Sequence[float] = ()

    def __post_init__(self):
        _, coeff = shape(self.channels, self.calibration)
        object.__setattr__(self, "calibration", coeff)


@dataclass
class Spectrum:
    """A single physical spectrum. The writer automatically assigns an omitted sequence."""
    counts: Sequence[int]
    duration_us: int = 0
    end_ticks: int = -(1 << 63)
    session: int = 1
    sequence: Optional[int] = None
    grid: int = 0
    calibration: Sequence[float] = ()
    fields: dict = field(default_factory=dict)
    temperature: Optional[float] = None
    telemetry: dict = field(default_factory=dict)
    index: Optional[int] = None
    code: Optional[int] = None

    def energy(self, channel):
        """Energy at a channel center in keV, or None without a usable calibration."""
        if not 0 <= channel < len(self.counts):
            raise IndexError(channel)
        if len(self.calibration) < 2:
            return None
        value = 0.0
        for c in reversed(self.calibration):
            value = value*channel + c
        return value

def same_measurement(a, b, metadata):
    """Compare repeated physical rows, ignoring only the permitted differences."""
    if metadata["kind"] == "segment":
        return False
    if metadata["source"] != "aswf6" and a.end_ticks != b.end_ticks:
        return False
    if a.grid != b.grid or a.duration_us != b.duration_us or a.counts != b.counts:
        return False
    if a.fields.keys() != b.fields.keys():
        return False
    return all(data[2:] == b.fields[tag][2:] if tag in (4, 0x800a) else data == b.fields[tag]
               for tag, data in a.fields.items())
