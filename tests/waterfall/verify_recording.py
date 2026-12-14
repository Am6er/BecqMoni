"""Independently verify BecqMoni ASWF v7 recordings and v6 exports.

Usage: python -I tests/waterfall/verify_recording.py recording.aswf [...]
An optional --wf-recorder PATH imports the repository's independent v6 codec
and cross-checks its parser and row checksums.
"""
import argparse
import json
from pathlib import Path
import struct
import sys
import zlib

CHANNELS = 8192
ROW_BYTES = 16426
HEADER_BYTES = 4096
PREFIX = 8 + HEADER_BYTES
TRAILER_BYTES = 64
MAX_U32 = 0xFFFFFFFF
FIELDS = (
    ("spectrum", "uint16", 0),
    ("duration", "uint16", 16384),
    ("timestamp", "uint32", 16386),
    ("latitude", "float32", 16390),
    ("longitude", "float32", 16394),
    ("dose_rate", "float32", 16398),
    ("temperature", "float32", 16402),
    ("rec_session", "uint32", 16406),
    ("row_seq", "uint32", 16410),
    ("row_flags", "uint16", 16414),
    ("sat_ch", "uint16", 16416),
    ("sat_lost", "uint32", 16418),
    ("crc32", "uint32", 16422),
)
TRAILER = struct.Struct("<4sHHIIIIII4sIIIII4sI")
assert TRAILER.size == TRAILER_BYTES


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def verify(path, expected_channels=None, cross_codec=None, allow_incomplete=False):
    blob = Path(path).read_bytes()
    if blob[:4] == b"ASW7":
        return verify_v7(path, expected_channels, allow_incomplete)
    minimum_size = PREFIX if allow_incomplete else PREFIX + TRAILER_BYTES
    require(len(blob) >= minimum_size, "truncated export")
    require(blob[:4] == b"ASWF" and struct.unpack_from("<I", blob, 4)[0] == HEADER_BYTES,
            "incorrect magic or header length")

    padded_header = blob[8:PREFIX]
    decoder = json.JSONDecoder()
    header_text = padded_header.decode("utf-8")
    header, end = decoder.raw_decode(header_text)
    object_bytes = padded_header[:len(header_text[:end].encode("utf-8"))]
    require(padded_header[len(object_bytes):].strip(b" \t\r\n\x00") == b"", "non-padding bytes after header JSON")
    marker = b',"hdr_crc32":'
    header_object = object_bytes
    marker_position = header_object.rfind(marker)
    require(marker_position >= 0, "header CRC field is missing or not last")
    stored_header_crc = header.get("hdr_crc32")
    require(isinstance(stored_header_crc, int), "header CRC is not an integer")
    require(zlib.crc32(blob[:8 + marker_position]) & MAX_U32 == stored_header_crc,
            "header CRC mismatch")

    source_channels = header.get("becqmoni_channels")
    require(isinstance(source_channels, int) and 2 <= source_channels <= CHANNELS,
            "invalid original BecqMoni channel count")
    if expected_channels is not None:
        require(source_channels == expected_channels, "original channel count differs from expectation")
    require(header.get("becqmoni_recording") is True, "missing BecqMoni recording marker")
    require(header.get("format") == "atomspectra-waterfall" and header.get("version") == 6,
            "wrong ASWF format version")
    require(header.get("kind") == "export", "recording must be a strict v6 export")
    require(header.get("channels") == CHANNELS and header.get("dtype") == "uint16" and
            header.get("byte_order") == "little" and header.get("row_stride") == ROW_BYTES and
            header.get("compressed") is False, "wrong ASWF v6 row layout")
    require(header.get("sat_policy") == "clip", "saturation policy must describe clipped counts")
    if "total_at_open" in header:
        require(isinstance(header["total_at_open"], int) and header["total_at_open"] >= 0,
                "invalid total_at_open")
    require(isinstance(header.get("interval_sec"), int) and 1 <= header["interval_sec"] <= 65535,
            "invalid nominal interval")
    require(isinstance(header.get("started_at"), int) and 0 <= header["started_at"] <= MAX_U32,
            "invalid started_at")
    require("baseline" not in header and "baseline_crc32" not in header,
            "export kind must not include a segment baseline")
    descriptors = header.get("row_fields")
    require(isinstance(descriptors, list) and len(descriptors) == len(FIELDS),
            "incorrect row_fields descriptor count")
    for descriptor, (name, dtype, offset) in zip(descriptors, FIELDS):
        require(descriptor.get("name") == name and descriptor.get("dtype") == dtype and
                descriptor.get("offset") == offset, "incorrect row descriptor: " + name)
    require(descriptors[0].get("channels") == CHANNELS and
            descriptors[-1].get("algo") == "crc32" and descriptors[-1].get("covers") == 16422,
            "missing channel or row CRC descriptor")
    if "calibration" in header:
        calibration = header["calibration"]
        require(isinstance(calibration, list) and 2 <= len(calibration) <= 8 and
                all(isinstance(value, (int, float)) and not isinstance(value, bool) for value in calibration) and
                all(abs(value) != float("inf") and value == value for value in calibration),
                "invalid energy calibration")

    if allow_incomplete:
        unsealed_bytes = len(blob) - PREFIX
        records_size = unsealed_bytes - unsealed_bytes % ROW_BYTES
        partial_bytes = unsealed_bytes % ROW_BYTES
    else:
        records_size = len(blob) - PREFIX - TRAILER_BYTES
        partial_bytes = 0
        require(records_size >= 0 and records_size % ROW_BYTES == 0, "incomplete row or trailer")
    rows = records_size // ROW_BYTES
    trailer_offset = PREFIX + records_size
    trailer = blob[trailer_offset:] if not allow_incomplete else b""
    if allow_incomplete:
        require(rows > 0, "incomplete file has no whole rows to recover")
        session = header.get("rec_session")
        saturated_rows = saturated_counts = saved_at = None
    else:
        values = TRAILER.unpack(trailer)
        (magic, version, trailer_len, row_count, first_sequence, last_sequence,
         segment_sequence, session, trailer_header_crc, reserved_a, saturated_rows,
         saturated_counts, rows_lost, segment_flags, saved_at, reserved_b, trailer_crc) = values
        require(magic == b"ASWT" and version == 1 and trailer_len == TRAILER_BYTES,
                "incorrect trailer identity")
        require(zlib.crc32(trailer[:60]) & MAX_U32 == trailer_crc, "trailer CRC mismatch")
        require(reserved_a == bytes(4) and reserved_b == bytes(4), "nonzero reserved trailer fields")
        require(row_count == rows and segment_sequence == 0 and rows_lost == 0 and segment_flags == 0,
                "incorrect export trailer counters")
        require(session != 0 and header.get("rec_session") == session and
                trailer_header_crc == stored_header_crc, "trailer does not match export header")
        require(first_sequence == 0 and last_sequence == (rows - 1 if rows else 0),
                "incorrect first or last row sequence")
        require(0 <= saved_at <= MAX_U32, "invalid trailer save time")
        require(session != 0 and header.get("rec_session") == session,
                "header recording session is missing or zero")

    saturation_count = 0
    saturation_lost = 0
    first_end = None
    first_duration = None
    last_end = None
    for index in range(rows):
        offset = PREFIX + index * ROW_BYTES
        row = blob[offset:offset + ROW_BYTES]
        require(zlib.crc32(row[:16422]) & MAX_U32 == struct.unpack_from("<I", row, 16422)[0],
                "row CRC mismatch at " + str(index))
        increments = struct.unpack_from("<8192H", row)
        duration = struct.unpack_from("<H", row, 16384)[0]
        timestamp = struct.unpack_from("<I", row, 16386)[0]
        row_session = struct.unpack_from("<I", row, 16406)[0]
        sequence = struct.unpack_from("<I", row, 16410)[0]
        flags = struct.unpack_from("<H", row, 16414)[0]
        saturated_channels = struct.unpack_from("<H", row, 16416)[0]
        lost = struct.unpack_from("<I", row, 16418)[0]
        require(duration > 0 and row_session == session and sequence == index,
                "incorrect duration, session, or sequence at row " + str(index))
        require(flags & ((1 << 5) | (1 << 7)) == 0, "segment-only row flag in export at row " + str(index))
        require(flags & ~((1 << 0) | (1 << 6)) == 0, "unsupported row flags at row " + str(index))
        require(saturated_channels == 0 and lost == 0 or bool(flags & 1),
                "saturation detail lacks SAT flag at row " + str(index))
        require(bool(flags & 1) == (saturated_channels > 0), "SAT flag disagrees with sat_ch at row " + str(index))
        require(timestamp == 0 if flags & (1 << 6) else timestamp >= 1700000000,
                "timestamp and CLOCK_UNSYNCED disagree at row " + str(index))
        for field in (16390, 16394, 16398, 16402):
            require(math_is_nan(struct.unpack_from("<f", row, field)[0]),
                    "unavailable sensor data must be NaN at row " + str(index))
        require(not any(increments[source_channels:]), "nonzero padded source channels at row " + str(index))
        saturation_count += saturated_channels > 0
        saturation_lost = min(MAX_U32, saturation_lost + lost)
        if not flags & (1 << 6):
            # Several delayed device snapshots can arrive in one UTC second.
            # Their order is established by row_seq and the duration comes from live time.
            require(last_end is None or timestamp >= last_end, "timestamps moved backwards")
            if first_end is None:
                first_end = timestamp
                first_duration = duration
            last_end = timestamp

    if not allow_incomplete:
        require(saturated_rows == saturation_count and saturated_counts == saturation_lost,
                "trailer saturation summary disagrees with rows")
    expected_start = max(0, first_end - first_duration) if first_end is not None else 0
    if rows == 0:
        expected_start = saved_at
    require(header["started_at"] == expected_start,
            "started_at disagrees with first row end and duration")
    if rows == 0:
        require(saturated_rows == 0 and saturated_counts == 0, "empty file has saturation counts")

    if cross_codec is not None:
        namespace = {"__file__": str(cross_codec), "__name__": "wf_v6_recording_verifier"}
        exec(compile(Path(cross_codec).read_text(encoding="utf-8"), str(cross_codec), "exec"), namespace)
        info = namespace["parse_header"](blob, str(path))
        require(info["P"] == PREFIX and info["hdr"]["kind"] == "export",
                "wf-recorder parse_header disagrees with the independent verifier")
        row_bytes = blob[PREFIX:trailer_offset]
        scanned = namespace["scan_rows"](row_bytes, ROW_BYTES, info["hdr"])
        require(all(scanned["crc"]) and not scanned["seq_errors"],
                "wf-recorder found row CRC or sequence errors")
        if allow_incomplete:
            trailer_info = namespace["parse_trailer"](blob[:PREFIX + records_size], PREFIX, ROW_BYTES)
            require(not namespace["trailer_valid"](trailer_info, info["hdr"], rows - 1),
                    "wf-recorder accepted an incomplete export trailer")
        else:
            trailer_info = namespace["parse_trailer"](blob, PREFIX, ROW_BYTES)
            require(namespace["trailer_valid"](trailer_info, info["hdr"], rows - 1 if rows else None),
                    "wf-recorder rejected the export trailer")

    if allow_incomplete:
        print("PASS {}: recovered {} complete rows, {} partial tail bytes".format(
            path, rows, partial_bytes))
    else:
        print("PASS {}: {} rows, {} original channels, {} saturated rows".format(
            path, rows, source_channels, saturated_rows))
    return rows


def verify_v7(path, expected_channels=None, allow_incomplete=False):
    sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "aswf" / "sdk" / "python"))
    from aswf import AswfReader
    opener = AswfReader.open_live if allow_incomplete else AswfReader.open
    with opener(path) as file:
        metadata = file.metadata
        require(metadata.get("kind") == "export" and metadata.get("source") in ("native", "aswf6"),
                "unexpected recording source")
        if metadata["source"] == "aswf6":
            require(0 < metadata["org.becqmoni.v6_rows"] <= file.row_count, "wrong v6 prefix")
            trailer = (metadata["original"]["recovered_aswt_hex"] if metadata.get("recovered")
                       else metadata["aswt_hex"])
            require(bytes.fromhex(trailer)[:4] == b"ASWT", "missing original ASWT")
        original = metadata.get("original", {})
        require(original.get("becqmoni_recording") is True, "missing BecqMoni recording marker")
        require(isinstance(original.get("interval_sec"), int) and original["interval_sec"] > 0,
                "invalid nominal interval")
        channels = file.channels
        if expected_channels is not None:
            require(channels == expected_channels, "original channel count differs from expectation")
        require(file.row_count > 0 or file.is_complete, "incomplete file has no whole rows to recover")
        require(file.is_complete or allow_incomplete, "recording is incomplete")
        rows = list(file.read_all())
        require(len(rows) == file.row_count, "row count mismatch")
        history = metadata.get("org.becqmoni.history")
        if history:
            require(metadata["source"] == "native" and "aswt_hex" not in metadata and
                    history["source"] == "aswf6", "invalid native history")
            prefix = struct.unpack_from("<I", bytes.fromhex(history["aswt_hex"]), 8)[0]
            tag = next(int(k) for k, v in metadata["fields"].items() if v == "org.becqmoni.aswf6.clock_sensors.v1")
        for index, row in enumerate(rows):
            if metadata["source"] == "native":
                require(6 not in row.fields, "native row has ASWF6 marker")
            if history:
                require((tag in row.fields) == (index < prefix), "wrong history boundary")
                if index < prefix:
                    require(len(row.fields[tag]) == 20 and 4 in row.fields, "source diagnostics missing")
            require(row.index == index and row.grid == 0 and len(row.counts) == channels,
                    "incorrect row identity or shape at row " + str(index))
            require(row.duration_us > 0, "invalid duration at row " + str(index))
            require(row.session != 0 and row.sequence == index,
                    "invalid recording identity at row " + str(index))
        print("PASS {}: {} ASWF v7 rows, {} channels, complete={}, incomplete tail={} bytes".format(
            path, len(rows), channels, file.is_complete, file.incomplete_tail_bytes))
        return len(rows)


def math_is_nan(value):
    return value != value


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--channels", type=int, help="expected original source channel count")
    parser.add_argument("--allow-incomplete", action="store_true",
                        help="verify the complete row prefix of an interrupted recording")
    parser.add_argument("--wf-recorder", type=Path, help="optional repository path to wf_v6.py")
    parser.add_argument("files", nargs="+", type=Path, help="ASWF v6 or v7 files to verify")
    args = parser.parse_args(argv)
    if args.wf_recorder is not None and not args.wf_recorder.is_file():
        parser.error("wf-recorder codec does not exist: " + str(args.wf_recorder))
    try:
        for path in args.files:
            verify(path, args.channels, args.wf_recorder, args.allow_incomplete)
    except (OSError, ValueError, UnicodeError, KeyError, TypeError, IndexError, struct.error) as error:
        print("FAIL: " + str(error), file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
