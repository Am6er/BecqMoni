from ._version import magic as sig
"""ASWF 7 live checkpoints and immutable reader snapshots."""
import os
import math
import uuid
import json
from struct import Struct, pack, unpack, unpack_from
from zlib import crc32

from . import _g64
from ._format import (AswfError, Grid, MAX_JSON, PREFIX, ROW, Spectrum, check_units, finite, grids,
                      parse_json, read_fields, require, shape)
from .writer import _encode_fields, _encode_row, _header, _simple_row, _write_all

SLOT = Struct("<4sIQQQQII")       # exactly 48 bytes
BLOCK = Struct("<4sQQQI")         # exactly 32 bytes
BLOCK_ROWS = 256
STATE = Struct("<4sIIQQQQIIII")
STATE_MAX = 4 * 1024 * 1024
DIF = Struct("<4sI")


def _fill(f, target):
    pos = 0
    while pos < len(target):
        count = f.readinto(target[pos:] if pos else target)
        require(count, "truncated live data")
        pos += count


def _read_at(f, at, size):
    if f.tell() != at:
        f.seek(at)
    data = f.read(size)
    if len(data) == size:
        return data
    require(data, "truncated live data")
    tail = bytearray(size-len(data))
    _fill(f, memoryview(tail))
    return data + tail


def _layout(obj):
    f = obj.file
    raw = _read_at(f, 0, 32)
    magic, major, minor, j, n, b, z, mask, z2, bc, h = PREFIX.unpack(raw)
    obj.major = major
    require(magic == b"ASW" + str(major).encode() and major in (7, 8) and
            ((minor >= 4) if mask in (15, 31) else (minor >= 3 if mask == 7 else minor >= 2 if mask == 3 else False)) and
            mask in (3, 7, 15, 31) and not z and not z2,
            "live profile")
    require(2 <= j <= MAX_JSON and b <= 2, "live header lengths")
    body = _read_at(f, 32, j)
    require(crc32(raw[:28] + body) == h, "header CRC")
    metadata = parse_json(body)
    table = grids(n or 65536, metadata, minor, mask, b != 0)
    if mask == 31:
        rid = metadata.get("record_id")
        require(isinstance(rid, str) and len(rid) == 32 and
                all(c in "0123456789abcdef" for c in rid), "record_id")
    base = _read_at(f, 32+j, 4*b*(n or 65536))
    require(crc32(base) == bc, "baseline CRC")
    obj.minor, obj.mask, obj.n = minor, mask, n or 65536
    obj.metadata_json, obj.metadata = body, metadata
    obj.channels, obj.baseline_type = obj.n, b
    obj.baseline = (unpack("<%d%s" % (obj.n, "I" if b == 1 else "d"), base)
                    if b else None)
    if b == 2:
        require(all(math.isfinite(x) and x >= 0 for x in obj.baseline), "baseline value")
    obj.table, obj.grids = table, {i: Grid(*g) for i, g in table.items()}
    obj.start = 32+j+len(base)+96
    return h


def _slot(f, at, h, slot, *, major):
    raw = _read_at(f, at, SLOT.size)
    magic, state, generation, count, end, last, saved_h, check = SLOT.unpack(raw)
    if crc32(raw[:44]) != check:
        return None
    require(magic == sig("CKP", major) and state in (0, 1) and saved_h == h and
            generation % 2 == slot and generation < 1 << 63, "invalid checkpoint")
    return generation, state, count, end, last


def _parse_row(f, obj, offset, index, stop, selected=True, prefix=None):
    # Keep full integrity checks for skipped rows without allocating a public
    # Spectrum object for them.
    require(0 <= offset <= stop-48, "live row boundary")
    head = obj._scratch[:ROW.size]
    if prefix is None:
        if f.tell() != offset:
            f.seek(offset)
        _fill(f, head)
    else:
        head[:] = prefix
        if f.tell() != offset+ROW.size:
            f.seek(offset+ROW.size)
    magic, size, number = unpack_from("<4sIQ", head)
    extra = unpack_from("<H", head, 42)[0]
    require(magic == sig("ROW", obj.major) and number == index and 48+extra <= size <= 327727 and
            offset+size <= stop, "live row boundary")
    obj.index = stop
    if size <= len(obj._scratch):
        raw = obj._scratch[:size]
    else:
        raw = memoryview(bytearray(size))
        raw[:ROW.size] = head
    _fill(f, raw[ROW.size:])
    return obj._decode(index, raw, materialize=selected), offset+size


def _block(f, address, number, lower, upper, *, major):
    require(lower <= address <= upper-32, "live block boundary")
    raw = _read_at(f, address, 32)
    magic, got, prev, skip, check = BLOCK.unpack(raw)
    require(magic == sig("BLK", major) and got == number and crc32(raw[:28]) == check,
            "live block CRC or number")
    if number == 0:
        require(address == lower and prev == skip == 0, "first live block links")
    else:
        require(lower <= skip <= prev < address, "live block links")
    return prev, skip


def _find_block(f, address, number, target, lower, upper, return_previous=False, *, major):
    require(0 <= target <= number, "live block number")
    while number > target:
        prev, skip = _block(f, address, number, lower, upper, major=major)
        skip_number = number & (number-1)
        if skip_number >= target:
            address, number = skip, skip_number
        else:
            address, number = prev, number-1
    prev, _ = _block(f, address, number, lower, upper, major=major)
    return (address, prev) if return_previous else address


def _block_transition(f, address, number, previous, lower, upper, *, major):
    prev, skip = _block(f, address, number, lower, upper, major=major)
    require(prev == previous, "live block previous link")
    if number == 0:
        require(skip == 0, "first live block skip link")
    else:
        expected = _find_block(f, previous, number-1, number & (number-1),
                               lower, address, major=major)
        require(skip == expected, "live block skip link")
    return prev, skip


def _validate_checkpoint(obj, slot, file_size, restore):
    _, state, count, end, last = slot
    require(obj.start <= end <= file_size and count <= (end-obj.start)//48, "checkpoint boundary")
    identity = _IdentityState(obj.metadata) if restore else None
    blocks = (count + 255)//256
    if count == 0:
        require(last == 0 and end == obj.start, "empty checkpoint")
    else:
        require(blocks > 0 and last >= obj.start and last < end, "last block address")
        prev, skip = _block(obj.file, last, blocks-1, obj.start, end, major=obj.major)
        if blocks == 1:
            require(prev == skip == 0, "first live block links")
        else:
            expected = _find_block(obj.file, prev, blocks-2,
                                   (blocks-1) & (blocks-2), obj.start, last, major=obj.major)
            require(skip == expected, "live block skip link")
        # For a closed mask-7 file, _read_state checks the same rows
        # and boundary while verifying membership and units.
        if obj.mask == 7 and state == 1:
            return
        pos = last+32
        first = (blocks-1)*BLOCK_ROWS
        if obj.mask == 15 and blocks > 1:
            initial, snapshot_len, _ = _inline_state(obj, last, blocks-1, prev, obj.start, end)
            if restore:
                identity = initial
            pos += snapshot_len
        for i in range(first, count):
            row, pos = _parse_row(obj.file, obj, pos, i, end, selected=restore)
            if restore:
                identity.add(row.session, row.sequence, row.telemetry, row.fields)
        require(pos == end, "checkpoint end does not match rows")
    return identity


def _encode_state(obj, generation, count, end, last, identity):
    intervals = [(s, a, b) for s, spans in identity.intervals.items() for a, b in spans]
    intervals.sort()
    names = sorted(identity.units, key=lambda x: x.encode("utf-8"))
    require(len(intervals) <= 65536 and len(names) <= 65536, "STA7 entry limit")
    if count:
        require(identity.last_session is not None, "missing STA7 last identity")
    out = bytearray(STATE.pack(sig("STA", obj.major), 0, obj._header_crc, generation, count, end, last,
                               identity.last_session or 0, identity.last_sequence or 0,
                               len(intervals), len(names)))
    for session, lo, hi in intervals:
        out.extend(pack("<III", session, lo, hi))
    for name in names:
        unit = identity.units[name]
        nb, ub = name.encode("utf-8", "strict"), unit.encode("utf-8", "strict")
        out.extend(pack("<II", len(nb), len(ub))); out.extend(nb); out.extend(ub)
    total = len(out)+4
    require(64 <= total <= STATE_MAX, "STA7 size limit")
    out[4:8] = pack("<I", total)
    out.extend(pack("<I", crc32(out)))
    return bytes(out)


def _read_state(obj, at, slot, raw=None, validate_rows=True):
    if raw is None:
        head = _read_at(obj.file, at, 8)
        magic, length = unpack("<4sI", head)
        require(magic == sig("STA", obj.major) and 64 <= length <= STATE_MAX, "missing or invalid STA7")
        raw = head + _read_at(obj.file, at+8, length-8)
    else:
        length = len(raw)
        require(raw[:4] == sig("STA", obj.major) and 64 <= length <= STATE_MAX,
                "invalid reconstructed STA7")
    require(crc32(raw[:-4]) == unpack_from("<I", raw, length-4)[0], "STA7 CRC")
    magic, size, h, gen, count, end, last, last_session, last_seq, ni, nu = STATE.unpack_from(raw)
    require(size == length and h == obj._header_crc and
            (gen, count, end, last) == (slot[0], slot[2], slot[3], slot[4]), "STA7 binding")
    require(ni <= 65536 and nu <= 65536, "STA7 entry count")
    pos, intervals, units = STATE.size, {}, {}
    prior = None
    for _ in range(ni):
        require(pos+12 <= length-4, "truncated STA7 intervals")
        session, lo, hi = unpack_from("<III", raw, pos); pos += 12
        require(lo <= hi and (prior is None or prior < (session, lo, hi)), "STA7 interval order")
        spans = intervals.setdefault(session, [])
        require(not spans or lo > spans[-1][1]+1, "STA7 overlapping intervals")
        spans.append((lo, hi)); prior = (session, lo, hi)
    prior_name = None
    for _ in range(nu):
        require(pos+8 <= length-4, "truncated STA7 units")
        nl, ul = unpack_from("<II", raw, pos); pos += 8
        require(0 < nl <= 65536 and 0 < ul <= 65536 and pos+nl+ul <= length-4, "truncated STA7 UTF-8")
        nb, ub = raw[pos:pos+nl], raw[pos+nl:pos+nl+ul]; pos += nl+ul
        try:
            name, unit = nb.decode("utf-8", "strict"), ub.decode("utf-8", "strict")
        except UnicodeDecodeError as error:
            raise AswfError("invalid STA7 UTF-8") from error
        require(nb == name.encode("utf-8") and ub == unit.encode("utf-8") and
                (prior_name is None or prior_name < nb), "STA7 unit order or UTF-8")
        units[name] = unit; prior_name = nb
    require(pos == length-4 and sum(b-a+1 for spans in intervals.values() for a,b in spans) == count,
            "STA7 state totals")
    if obj.metadata.get("kind") == "segment" and count:
        first_sequence = (last_seq+1-count) & 0xffffffff
        expected = ([(first_sequence, last_seq)] if first_sequence <= last_seq else
                    [(0, last_seq), (first_sequence, 0xffffffff)])
        if count == 1 << 32:
            expected = [(0, 0xffffffff)]
        require(intervals == {last_session: expected}, "STA7 segment identities")
    identity = _IdentityState(obj.metadata)
    identity.intervals, identity.units, identity.sensor_names = intervals, units, set(units)
    identity.unit_bytes = length-64-12*ni
    identity.last_session = last_session if count else None
    identity.last_sequence = last_seq if count else None
    require(count or (last_session == 0 and last_seq == 0 and not units), "STA7 empty last identity")
    if count:
        obj.index = end
        require(last_session in intervals and
                any(lo <= last_seq <= hi for lo, hi in intervals[last_session]),
                "STA7 last identity membership")
    if count and validate_rows:
        first = (count-1)//BLOCK_ROWS*BLOCK_ROWS
        block_no = first//BLOCK_ROWS
        address = _find_block(obj.file, last, block_no, block_no, obj.start, end, major=obj.major)
        pos = address+32
        unit_check = dict(units)
        prior_session = prior_sequence = None
        seen = set()
        for i in range(first, count):
            row, pos = _parse_row(obj.file, obj, pos, i, end)
            key = row.session, row.sequence
            require(key not in seen and row.session in intervals and
                    any(lo <= row.sequence <= hi for lo, hi in intervals[row.session]),
                    "STA7 last block identity membership")
            seen.add(key)
            check_units(unit_check, row.telemetry)
            require(set(row.telemetry).issubset(units), "STA7 last block units")
            if obj.metadata.get("kind") == "segment" and prior_session is not None:
                require(row.session == prior_session and
                        row.sequence == ((prior_sequence+1) & 0xffffffff),
                        "STA7 last block segment continuity")
            if obj.metadata.get("kind") == "segment" and i:
                flags = unpack_from("<H", row.fields.get(4, row.fields.get(0x800a, b"\0\0")))[0]
                require(not flags & 0x00b0, "STA7 segment flags")
            prior_session, prior_sequence = row.session, row.sequence
            if i == count-1:
                require((row.session, row.sequence) == (last_session, last_seq),
                        "STA7 last row identity")
        require(pos == end, "STA7 checkpoint end does not match last block")
    return identity


def _inline_state(obj, block_at, number, previous, lower, upper, *, return_base=False, header=None):
    """Read and validate a block's immutable STA7/DIF7 inline snapshot."""
    if header is None:
        header = _read_at(obj.file, block_at+32, 8)
    magic, length = unpack("<4sI", header)
    require(64 <= length <= STATE_MAX and block_at+32+length <= upper, "inline snapshot length")
    raw = header + _read_at(obj.file, block_at+40, length-8)
    if magic == sig("DIF", obj.major):
        require(number > 1 and length >= 84 and crc32(raw[:-4]) == unpack_from("<I", raw, length-4)[0],
                "DIF7 CRC or length")
        base_at, prefix, suffix = unpack_from("<QII", raw, 60)
        require(prefix + suffix > 20, "DIF7 common regions")
        prior_magic = _read_at(obj.file, previous+32, 4)
        if prior_magic == sig("STA", obj.major):
            expected_base = previous
        else:
            require(prior_magic == sig("DIF", obj.major), "previous block has no inline snapshot")
            expected_base = unpack_from("<Q", _read_at(obj.file, previous+32, 68), 60)[0]
        require(base_at == expected_base, "DIF7 does not use previous block base")
        require(lower <= base_at <= block_at-96, "DIF7 base boundary")
        base_number = unpack_from("<Q", _read_at(obj.file, base_at, 32), 4)[0]
        require(0 < base_number < number and
                _find_block(obj.file, previous, number-1, base_number, lower, block_at, major=obj.major) == base_at,
                "DIF7 base block number")
        base_prev, _ = _block(obj.file, base_at, base_number, lower, block_at, major=obj.major)
        require(base_prev < base_at, "DIF7 base previous link")
        base_head = _read_at(obj.file, base_at+32, 8)
        base_magic, base_len = unpack("<4sI", base_head)
        require(base_magic == sig("STA", obj.major) and 64 <= base_len <= STATE_MAX and base_at+32+base_len <= block_at,
                "DIF7 base must be full STA7")
        base = base_head + _read_at(obj.file, base_at+40, base_len-8)
        require(crc32(base[:-4]) == unpack_from("<I", base, base_len-4)[0], "DIF7 base CRC")
        _read_state(obj, base_at+32, (base_number, 0, base_number*BLOCK_ROWS,
                                      base_at, base_prev), base, validate_rows=False)
        middle_len = length-84
        require(prefix+suffix <= base_len-64 and length-20+prefix+suffix <= STATE_MAX,
                "DIF7 reconstruction bounds")
        full = bytearray(raw[:60] + base[60:60+prefix] + raw[76:76+middle_len] +
                         base[base_len-4-suffix:base_len-4] + raw[-8:-4])
        full[:4] = sig("STA", obj.major)
        full[4:8] = pack("<I", len(full))
        base_body, current_body = base[60:-4], full[60:-4]
        maximal_prefix = 0
        while maximal_prefix < min(len(base_body), len(current_body)) and \
                base_body[maximal_prefix] == current_body[maximal_prefix]:
            maximal_prefix += 1
        maximal_suffix = 0
        while maximal_suffix < min(len(base_body)-maximal_prefix,
                                  len(current_body)-maximal_prefix) and \
                base_body[-1-maximal_suffix] == current_body[-1-maximal_suffix]:
            maximal_suffix += 1
        require((prefix, suffix) == (maximal_prefix, maximal_suffix) and
                len(raw) == len(full)+20-prefix-suffix and prefix+suffix > 20,
                "noncanonical DIF7 common regions")
        require(len(full) <= STATE_MAX and crc32(full[:-4]) == unpack_from("<I", full, len(full)-4)[0],
                "DIF7 reconstructed state CRC")
        require(crc32(raw[:-4]) == unpack_from("<I", raw, len(raw)-4)[0], "DIF7 CRC")
        raw = bytes(full)
    else:
        require(magic == sig("STA", obj.major) and crc32(raw[:-4]) == unpack_from("<I", raw, length-4)[0],
                "inline STA7 CRC")
    identity = _read_state(obj, block_at+32, (number, 0, number*BLOCK_ROWS,
                                               block_at, previous), raw,
                           validate_rows=False)
    if return_base:
        return (base_at, base) if magic == sig("DIF", obj.major) else (block_at, raw)
    return identity, length, raw


def open_snapshot(obj, strict=False, recovery=False, *, writer=False):
    obj._scratch = memoryview(bytearray(4096))
    obj._header_crc = _layout(obj)
    if obj.mask == 31:
        return _open_append_snapshot(obj, strict=strict, writer=writer)
    f = obj.file
    base_at = obj.start-96
    slots = [_slot(f, base_at+i*48, obj._header_crc, i, major=obj.major) for i in range(2)]
    size = os.fstat(f.fileno()).st_size
    require(obj.start <= size < (1 << 62), "live file size")
    # Never hide damage in a CRC-valid publication by falling back to an older one.
    chosen = max((s for s in slots if s), default=None)
    require(chosen, "no valid live checkpoint")
    # Under the writer lock, rebuild identity while validating the same rows.
    # Reader snapshots never need to maintain a second identity table.
    restore = writer and obj.mask == 15
    identity = _validate_checkpoint(obj, chosen, size, restore)
    obj._generation, state, count, end, last = chosen
    require(not strict or state == 1, "live file is not strictly closed")
    obj._live_end, obj._live_last = end, last
    obj._live_count = count
    stale_closed = False
    if obj.mask in (7, 15) and state == 1:
        try:
            obj._state_identity = _read_state(obj, end, chosen, validate_rows=obj.mask == 7)
            length = unpack("<I", _read_at(f, end+4, 4))[0]
            require(size == end + length, "closed STA7 file boundary")
            is_complete = True
        except AswfError:
            # A damaged OPEN slot can leave the prior CLOSED slot published
            # after resume has replaced its trailer with later rows. Recover
            # only when the other slot failed its CRC and the tail starts at
            # the exact next structural boundary; replay below decides
            # whether those rows are safe.
            other = slots[1-(obj._generation % 2)]
            prefix = _read_at(f, end, min(4, size-end)) if end < size else b""
            boundary_magic = (sig("BLK", obj.major) if count % BLOCK_ROWS == 0 else sig("ROW", obj.major))
            require(recovery and other is None and prefix == boundary_magic,
                    "invalid closed STA7 or unsafe stale checkpoint")
            stale_closed = True
            is_complete = False
    else:
        is_complete = state == 1 and end == size
    obj.count, obj.row_count, obj.complete = count, count, is_complete
    obj.is_complete = is_complete
    # Capture only complete, CRC-valid rows after the durable boundary. These
    # rows are visible to live snapshots but do not alter the published slot.
    visible = count
    pos = end
    obj._durable_count = count
    scan_last_block = last
    pending_block_addr = None
    limit = end if is_complete else size
    obj._state_tail_offset = None
    while pos < limit:
        if obj.mask in (7, 15) and pos >= end:
            prefix = _read_at(f, pos, min(4, limit-pos))
            if prefix == sig("STA", obj.major)[:len(prefix)]:
                obj._state_tail_offset = pos
                break
        if visible % BLOCK_ROWS == 0:
            bnum = visible//BLOCK_ROWS
            expected = _new_block(f, bnum, scan_last_block, obj.start, pos, major=obj.major)
            partial = _read_at(f, pos, min(32, limit-pos))
            require(partial == expected[:len(partial)], "invalid live block header")
            if len(partial) < 32:
                break
            prev_block = scan_last_block
            scan_last_block = pos
            pending_block_addr = pos
            if obj.mask == 15 and bnum:
                # A partially published snapshot remains invisible until its
                # entire bounded length is present and valid.
                remain = limit-(pos+32)
                if remain < 8:
                    break
                header = _read_at(f, pos+32, 8)
                smagic, slen = unpack("<4sI", header)
                require(smagic in (sig("STA", obj.major), sig("DIF", obj.major)) and 64 <= slen <= STATE_MAX,
                        "invalid inline snapshot header")
                if remain < slen:
                    break
                _, _, actual = _inline_state(obj, pos, bnum, prev_block, obj.start, limit,
                                             header=header)
                if restore:
                    expected = _encode_state(obj, bnum, visible, pos, prev_block, identity)
                    require(expected == actual, "tail snapshot does not match recovered rows")
                pos += 32+slen
            else:
                pos += 32
        head = _read_at(f, pos, min(ROW.size, limit-pos))
        require(head[:4] == sig("ROW", obj.major)[:len(head)], "invalid partial row magic")
        if len(head) < 8:
            if len(head) == 7:
                require(48 <= int.from_bytes(head[4:], "little") <= 327727, "impossible partial row length")
            break
        length = unpack_from("<I", head, 4)[0]
        require(48 <= length <= 327727, "invalid partial row size")
        require(head[8:16] == pack("<Q", visible)[:len(head)-8], "invalid partial row index")
        if len(head) == ROW.size:
            extra = unpack_from("<H", head, 42)[0]
            require(48+extra <= length <= 48+extra+4*65536, "invalid partial row fields size")
        if pos+length > limit:
            if recovery and limit-pos >= 48:
                _check_repair(_read_at(f, pos, limit-pos), major=obj.major)
            break
        row, pos = _parse_row(f, obj, pos, visible, limit, selected=restore, prefix=head)
        if restore:
            identity.add(row.session, row.sequence, row.telemetry, row.fields)
        visible += 1
        pending_block_addr = None
    if stale_closed:
        require(visible > count and obj._state_tail_offset is None,
                "unconfirmed successor to closed checkpoint")
    obj.confirmed_row_count = count
    obj.has_ambiguous_tail = False
    obj.count = obj.row_count = visible
    # A block without its first row is part of the torn tail. Keep every
    # complete row scanned since the last checkpoint, even after slot loss.
    obj._snapshot_end = pos if pending_block_addr is None else pending_block_addr
    obj.incomplete_tail_bytes = 0 if is_complete else size-obj._snapshot_end
    obj._last_visible_block = scan_last_block if pending_block_addr is None else prev_block
    obj._live_reader = True
    if restore:
        _check_recovered_state(obj, identity)
    return identity


def _partial_append_row(obj, pos, size, count, ids):
    require(size-pos <= 327727, "partial row too large")
    tail = _read_at(obj.file, pos, size-pos)
    require(sig("ROW", obj.major).startswith(tail[:4]), "partial row magic")
    if len(tail) < 7:
        return
    length = int.from_bytes(tail[4:8], "little")
    require(48 <= length <= 327727, "partial row length")
    def possible_x(x):
        return x == 0 or (obj.major == 8 and 4 <= x <= 65535)
    if len(tail) <= 40:
        require(any(possible_x(length-48-c*obj.channels) for c in (0, 1, 2, 4)),
                "unverified partial row size")
    require(pack("<Q", count).startswith(tail[8:16]), "partial row index")
    if count and obj.metadata.get("kind") == "segment":
        pair = pack("<II", ids.last_session, (ids.last_sequence+1) & 0xffffffff)
        require(pair.startswith(tail[32:40]), "partial segment identity")
    if len(tail) >= 40:
        session, seq = unpack_from("<II", tail, 32)
        require(not any(a <= seq <= b for a, b in ids.intervals.get(session, ())),
                "duplicate partial identity")
    if len(tail) >= length-4:
        raw = tail[:length-4] + pack("<I", crc32(tail[:length-4]))
        require(raw.startswith(tail), "partial row CRC")
        row = obj._decode(count, raw)
        ids.copy().add(row.session, row.sequence, row.telemetry, row.fields)
    elif len(tail) > 40:
        code = tail[40]
        x = length - 48 - code*obj.channels
        require(code in (0, 1, 2, 4) and possible_x(x) and len(tail) <= 44 + code*obj.channels and
                pack("<BH", 0, x).startswith(tail[41:44]), "unverified partial payload")
    _check_repair(tail, major=obj.major)


def _open_append_snapshot(obj, *, strict=False, writer=False):
    """Advance the snapshot only past a whole publication or a whole row."""
    f = obj.file
    size = os.fstat(f.fileno()).st_size
    require(obj.start <= size < (1 << 62), "live file size")

    def accept(at, expected):
        part = _read_at(f, at, min(size-at, len(expected)))
        require(expected.startswith(part), "unexpected recording bytes at %d" % at)
        return len(part) == len(expected)

    def publication(state, gen, rows, end, block):
        raw = SLOT.pack(sig("CKP", obj.major), state, gen, rows, end, block, obj._header_crc, 0)
        return raw[:44]+pack("<I", crc32(raw[:44]))

    accept(obj.start-96, publication(0, 0, 0, obj.start, 0) + bytes(48))
    ids = _IdentityState(obj.metadata)
    pos, count, last_block, generation, confirmed = obj.start, 0, 0, 0, 0
    closed = needs_checkpoint = ambiguous = False
    # Block addresses are linked on disk. Only internal closes have variable
    # length and no forward link, so retain their verified end positions.
    obj._closures = {}
    try:
        while pos < size:
            require(not (closed and count == 0), "bytes after empty close")
            if needs_checkpoint or (not closed and _read_at(f, pos, 1) == b"S"):
                at = pos
                if not needs_checkpoint:
                    state = _encode_state(obj, generation+1, count, pos, last_block, ids)
                    if not accept(at, state):
                        break
                    at += len(state)
                slot = publication(int(not needs_checkpoint), generation+1, count, pos, last_block)
                if not accept(at, slot):
                    break
                closed = not needs_checkpoint
                if closed:
                    obj._closures[pos] = at+48
                pos = at+48
                generation += 1
                confirmed = count
                needs_checkpoint = False
                continue
            at, block = pos, last_block
            if count % BLOCK_ROWS == 0:
                number = count//BLOCK_ROWS
                if not accept(at, _new_block(f, number, last_block, obj.start, pos, major=obj.major)):
                    break
                block = at
                at += 32
                if number:
                    if at == size:
                        break
                    if _read_at(f, at, 1) == b"S":
                        image = _encode_state(obj, number, count, block, last_block, ids)
                    else:
                        image, _, _ = _encode_inline(obj, number, block, last_block, ids)
                    if not accept(at, image):
                        break
                    at += len(image)
            if size-at < 8 or unpack("<I", _read_at(f, at+4, 4))[0] > size-at:
                _partial_append_row(obj, at, size, count, ids)
                break
            row, end = _parse_row(f, obj, at, count, size)
            ids.add(row.session, row.sequence, row.telemetry, row.fields)
            _check_state_size(ids)
            pos, last_block, count = end, block, count+1
            closed = False
            needs_checkpoint = count % BLOCK_ROWS == 0
    except AswfError:
        if strict or writer:
            raise
        ambiguous = True
    obj._generation = generation
    obj._durable_count = obj.confirmed_row_count = confirmed
    obj._snapshot_end = pos
    obj._last_visible_block = last_block
    obj.count = obj.row_count = count
    obj.is_complete = obj.complete = closed and pos == size
    obj.incomplete_tail_bytes = size-pos
    obj._live_reader = True
    obj._state_tail_offset = None
    obj.has_ambiguous_tail = ambiguous
    obj._needs_checkpoint = needs_checkpoint
    obj._previous_close = closed
    if strict:
        require(obj.is_complete, "append-only recording is not strictly closed")
    return ids


def _check_state_size(identity):
    size = 64 + 12*sum(map(len, identity.intervals.values())) + identity.unit_bytes
    require(size <= STATE_MAX, "STA7 size limit")


def _check_repair(tail, *, major):
    # A damaged length can hide a full row followed by a partial next record.
    view = memoryview(tail)
    for end in range(48, len(tail)+1):
        if end != len(tail):
            if tail[end] not in b"RBSC":
                continue
            prefix = tail[end:end+4]
            if not any(magic.startswith(prefix) for magic in (sig("ROW", major), sig("BLK", major), sig("STA", major), sig("CKP", major))):
                continue
        checksum = crc32(view[8:end-4], crc32(tail[:4] + pack("<I", end)))
        require(checksum != unpack_from("<I", tail, end-4)[0],
                "ambiguous final row length")
    at = tail.find(sig("ROW", major), 1)
    while 0 < at <= len(tail)-48:
        size = unpack_from("<I", tail, at+4)[0]
        if 48 <= size <= len(tail)-at:
            end = at + size - 4
            require(crc32(tail[at:end]) != unpack_from("<I", tail, end)[0],
                    "ambiguous nested ROW7 in recovery tail")
        at = tail.find(sig("ROW", major), at+1)


def _all_rows(obj, derived):
    if obj.mask == 31:
        for row in _iter_append_rows(obj, 0, obj.count):
            derived.add(row.session, row.sequence, row.telemetry, row.fields)
            yield row
        return
    f = obj.file
    pos, index = obj.start, 0
    previous_block = 0
    while index < obj.count:
        if index % BLOCK_ROWS == 0:
            _block_transition(f, pos, index//BLOCK_ROWS, previous_block,
                              obj.start, obj._snapshot_end, major=obj.major)
            prior_block = previous_block
            previous_block = pos
            if obj.mask == 15 and index:
                _, length, actual = _inline_state(obj, pos, index//BLOCK_ROWS,
                                                   prior_block, obj.start,
                                                   obj._snapshot_end)
                expected = _encode_state(obj, index//BLOCK_ROWS, index, pos,
                                         prior_block, derived)
                require(expected == actual, "inline snapshot does not match preceding rows")
                pos += 32+length
            else:
                pos += 32
        row, pos = _parse_row(f, obj, pos, index, obj._snapshot_end)
        derived.add(row.session, row.sequence, row.telemetry, row.fields)
        index += 1
        if index == obj._durable_count:
            require(pos == obj._live_end and previous_block == obj._live_last,
                    "inconsistent checkpoint")
        yield row
    require(pos == obj._snapshot_end and previous_block == obj._last_visible_block,
            "inconsistent snapshot")


def _iter_append_rows(obj, start, stop):
    if start >= stop:
        return
    f = obj.file
    number = start//BLOCK_ROWS
    pos = _find_block(f, obj._last_visible_block, (obj.count-1)//BLOCK_ROWS,
                      number, obj.start, obj._snapshot_end, major=obj.major)
    index = number*BLOCK_ROWS
    while index < stop:
        if index % BLOCK_ROWS == 0:
            pos += 32
            if index:
                length = unpack("<I", _read_at(f, pos+4, 4))[0]
                require(64 <= length <= STATE_MAX, "append block state limit")
                pos += length
        row, pos = _parse_row(f, obj, pos, index, obj._snapshot_end,
                              selected=index >= start)
        if index >= start and row is not None:
            yield row
        index += 1
        if index % BLOCK_ROWS == 0:
            pos += 48
        pos = obj._closures.get(pos, pos)



def _rows_from(obj, start, stop):
    """Seek by the checkpoint block chain, then scan at most 256 rows."""
    if obj.mask == 31:
        yield from _iter_append_rows(obj, start, stop)
        return
    f = obj.file
    block_no = start//BLOCK_ROWS
    pos, initial_previous = _find_block(
        f, obj._last_visible_block, (obj.count-1)//BLOCK_ROWS,
        block_no, obj.start, obj._snapshot_end, return_previous=True, major=obj.major)
    index = block_no*BLOCK_ROWS
    while index < stop:
        if index % BLOCK_ROWS == 0:
            if index == block_no*BLOCK_ROWS:
                prev = initial_previous
            else:
                prev, _ = _block(f, pos, index//BLOCK_ROWS, obj.start, obj._snapshot_end, major=obj.major)
            if obj.mask == 15 and index:
                _, length, _ = _inline_state(obj, pos, index//BLOCK_ROWS, prev,
                                              obj.start, obj._snapshot_end)
                pos += 32+length
            else:
                pos += 32
        row, pos = _parse_row(f, obj, pos, index, obj._snapshot_end,
                              selected=index >= start)
        if row is not None:
            yield row
        index += 1


def _check_recovered_state(obj, identity):
    """Check the closed summary or prove an unfinished block is a canonical prefix."""
    count = obj.count
    if obj.is_complete:
        saved = obj._state_identity
        require(identity.intervals == saved.intervals and identity.units == saved.units and
                identity.last_session == saved.last_session and
                identity.last_sequence == saved.last_sequence,
                "STA7 does not match recovered rows")
    elif obj.mask == 15 and obj.incomplete_tail_bytes:
        size = os.fstat(obj.file.fileno()).st_size
        at = obj._snapshot_end
        prefix = _read_at(obj.file, at, min(32, size-at))
        if len(prefix) == 32 and prefix[:4] == sig("BLK", obj.major):
            number = unpack_from("<Q", prefix, 4)[0]
            require(number == count//BLOCK_ROWS and count % BLOCK_ROWS == 0,
                    "torn block does not follow checkpoint boundary")
            previous = unpack_from("<Q", prefix, 12)[0]
            available = max(0, size-(at+32))
            # Block zero starts directly with ROW7. Its prefix was checked in open_snapshot.
            if number and available:
                expected, _, _ = _encode_inline(obj, number, at, previous, identity)
                observed = _read_at(obj.file, at+32, min(available, len(expected)))
                require(observed == expected[:len(observed)],
                        "torn inline snapshot differs from recovered state")


class _IdentityState:
    """Bounded shared identity/unit state used by append, recovery and verify."""

    def __init__(self, metadata):
        self.metadata = metadata
        self.intervals, self.units, self.sensor_names = {}, {}, set()
        self.unit_bytes = 0
        self.last_session = self.last_sequence = None

    def copy(self):
        clone = _IdentityState(self.metadata)
        clone.intervals = {s: list(ranges) for s, ranges in self.intervals.items()}
        clone.units = dict(self.units)
        clone.sensor_names = set(self.sensor_names)
        clone.unit_bytes = self.unit_bytes
        clone.last_session, clone.last_sequence = self.last_session, self.last_sequence
        return clone

    def add(self, session, sequence, sensors, fields):
        units = dict(self.units)
        check_units(units, sensors)
        names = self.sensor_names | set(sensors)
        require(len(names) <= 65536, "live sensor name limit")
        spans = self.intervals.get(session, [])
        require(not any(a <= sequence <= b for a, b in spans), "duplicate live identity")
        merged = []
        for a, b in sorted(spans + [(sequence, sequence)]):
            if merged and a <= merged[-1][1]+1:
                merged[-1] = (merged[-1][0], max(b, merged[-1][1]))
            else:
                merged.append((a, b))
        total = sum(len(r) for s, r in self.intervals.items() if s != session)+len(merged)
        require(total <= 65536, "live identity interval limit")
        if self.metadata.get("kind") == "segment":
            require(self.last_session is None or
                    (session == self.last_session and
                     sequence == ((self.last_sequence+1) & 0xffffffff)),
                    "segment session or sequence is not continuous")
            flags = unpack_from("<H", fields.get(4, fields.get(0x800a, b"\0\0")))[0]
            require(self.last_session is None or not flags & 0x00b0,
                    "segment flags 0x00b0 are only allowed on the first row")
        for name in names - self.sensor_names:
            self.unit_bytes += 8 + len(name.encode("utf-8")) + len(units[name].encode("utf-8"))
        self.units, self.sensor_names = units, names
        self.intervals[session] = merged
        self.last_session, self.last_sequence = session, sequence


def _check_lock_support():
    if os.name == "nt":
        return
    import sys
    import fcntl
    require(sys.platform.startswith("linux") and hasattr(fcntl, "F_OFD_SETLK")
            and Struct("@l").size == 8, "live writing requires Windows or 64-bit Linux OFD locks")


def _lock_file(f):
    if os.name == "nt":
        import ctypes
        import msvcrt
        from ctypes import wintypes
        class OVERLAPPED(ctypes.Structure):
            _fields_ = [("Internal", ctypes.c_void_p), ("InternalHigh", ctypes.c_void_p),
                        ("Offset", wintypes.DWORD), ("OffsetHigh", wintypes.DWORD),
                        ("hEvent", wintypes.HANDLE)]
        ov = OVERLAPPED()
        ov.OffsetHigh = 1 << 30   # byte offset 1 << 62
        kernel = ctypes.WinDLL("kernel32", use_last_error=True)
        ok = kernel.LockFileEx(wintypes.HANDLE(msvcrt.get_osfhandle(f.fileno())),
                               0x00000002 | 0x00000001, 0, 1, 0, ctypes.byref(ov))
        if not ok:
            raise AswfError("another live writer holds the file")
        return ov
    else:
        import fcntl
        try:
            # Linux OFD locks survive a reader closing another descriptor
            # and conflict with Java FileChannel locks, even in one process.
            region = pack("@hhqqi4x", fcntl.F_WRLCK, os.SEEK_SET, 1 << 62, 1, 0)
            fcntl.fcntl(f.fileno(), fcntl.F_OFD_SETLK, region)
        except OSError as exc:
            raise AswfError("another live writer holds the file") from exc
        return None


def _new_block(f, number, previous, start, end, *, major):
    skip = (_find_block(f, previous, number-1, number & (number-1), start, end, major=major)
            if number else 0)
    block = BLOCK.pack(sig("BLK", major), number, previous, skip, 0)
    return block[:28] + pack("<I", crc32(block[:28]))


def _replace_record_id(metadata, record_id):
    """Set one root JSON member while preserving all other number tokens."""
    if not isinstance(metadata, bytes):
        return {"kind": "segment", "source": "native", **(metadata or {}),
                "record_id": record_id}
    parsed = parse_json(metadata)
    text = metadata.decode("utf-8")
    encoded = json.dumps(record_id)
    if "record_id" not in parsed:
        end = text.rindex("}")
        member = ("," if parsed else "") + '"record_id":' + encoded
        return (text[:end] + member + text[end:]).encode("utf-8")

    # The validated root can contain nested objects with the same member name.
    # raw_decode locates complete JSON values without serializing them again.
    decoder = json.JSONDecoder(parse_int=str, parse_float=str)
    i = text.index("{")+1
    for _ in parsed:
        key, i = decoder.raw_decode(text, text.index('"', i))
        start = text.index(":", i)+1
        while text[start].isspace():
            start += 1
        _, i = decoder.raw_decode(text, start)
        if key == "record_id":
            return (text[:start] + encoded + text[i:]).encode("utf-8")
    raise AswfError("missing root record_id")


def _encode_inline(obj, number, block_at, previous, identity):
    full = _encode_state(obj, number, number*BLOCK_ROWS, block_at, previous, identity)
    if number == 1:
        return full, block_at, full
    prevprev, _ = _block(obj.file, previous, number-1, obj.start, block_at, major=obj.major)
    base_at, base = _inline_state(obj, previous, number-1, prevprev,
                                  obj.start, block_at, return_base=True)
    require(base_at < block_at and base[:4] == sig("STA", obj.major), "missing full snapshot base")
    body, base_body = full[60:-4], base[60:-4]
    prefix = 0
    while prefix < min(len(body), len(base_body)) and body[prefix] == base_body[prefix]:
        prefix += 1
    suffix = 0
    while suffix < min(len(body)-prefix, len(base_body)-prefix) and \
            body[-1-suffix] == base_body[-1-suffix]:
        suffix += 1
    if prefix+suffix <= 20:
        return full, block_at, full
    middle = body[prefix:len(body)-suffix]
    raw = bytearray(sig("DIF", obj.major)+bytes(4)+full[8:60]+pack("<QII", base_at, prefix, suffix)+middle+full[-4:])
    raw[4:8] = pack("<I", len(raw)+4)
    raw.extend(pack("<I", crc32(raw)))
    require(len(raw) == len(full)+20-prefix-suffix and len(raw) <= STATE_MAX,
            "DIF7 size")
    return bytes(raw), base_at, base


class AswfLiveWriter:
    """Append-only writer with two durable checkpoint slots."""

    @classmethod
    def create(cls, path, channels, *, major=7, calibration=(), grids=None, metadata=None,
               baseline=None, baseline_type=1):
        return cls._create(path, channels, calibration, grids, metadata, baseline, baseline_type, 15, major)

    @classmethod
    def create_append_only(cls, path, channels, *, major=7, calibration=(), grids=None, metadata=None,
                           baseline=None, baseline_type=1):
        """Create mask 31, using fresh record identity and immutable CKP slots."""
        meta = _replace_record_id(metadata, uuid.uuid4().hex)
        return cls._create(path, channels, calibration, grids, meta, baseline, baseline_type, 31, major)

    @classmethod
    def _create(cls, path, channels, calibration, grids, metadata, baseline, baseline_type, mask, major=7):
        require(major in (7, 8), "major")
        self = cls.__new__(cls)
        self.major = major
        self.path = os.fspath(path)
        self._encoder = _g64.Encoder()
        self._simple_row = Spectrum(())
        raw, self.metadata, self.table = _header(channels, calibration, grids, metadata, 4, mask,
                                                  baseline is not None)
        b = 0 if baseline is None else baseline_type
        if baseline is None:
            base = b""
        else:
            require(b in (1, 2) and len(baseline) == channels, "baseline dimensions")
            if b == 2:
                require(all(finite(x) and x >= 0 for x in baseline), "baseline value")
            else:
                require(all(type(x) is int and 0 <= x < 2**32 for x in baseline), "baseline u32")
            base = pack("<%d%s" % (channels, "I" if b == 1 else "d"), *baseline)
        prefix = PREFIX.pack(sig("ASW", major), self.major, 4, len(raw), channels & 65535, b, 0, mask, 0,
                             crc32(base), 0)
        self.h = crc32(prefix[:28] + raw)
        self._header_crc = self.h
        _check_lock_support()
        self._out = open(self.path, "xb+")
        self.file = self._out
        try:
            self._lock = _lock_file(self._out)
            _write_all(self._out, prefix[:28] + pack("<I", self.h) + raw + base)
            self.start = self._out.tell()+96
            slot = SLOT.pack(sig("CKP", major), 0, 0, 0, self.start, 0, self.h, 0)
            _write_all(self._out, slot[:44] + pack("<I", crc32(slot[:44])))
            _write_all(self._out, bytes(48))
            self._out.flush()
            os.fsync(self._out.fileno())
        except BaseException:
            self._out.close()
            raise
        self.count, self.generation, self._active_slot = 0, 0, 0
        self._good = self.start
        self._last_block = 0
        self._truncate_to = None
        self._refresh_before_append = False
        self._completed = False
        self._identity = _IdentityState(self.metadata)
        self._broken = False
        self._modified = False
        self._resumed_closed = False
        self.closed = False
        self.channels, self.minor, self.mask = channels, 4, mask
        self._needs_checkpoint = False
        return self

    @classmethod
    def resume(cls, path):
        return _restore_writer(cls, path, recover=False)

    @classmethod
    def recover(cls, path):
        return _restore_writer(cls, path, recover=True)

    def __enter__(self):
        return self

    def __exit__(self, typ, value, tb):
        try:
            if typ is None:
                self.complete()
        finally:
            if not self.closed:
                self.abort()

    @property
    def is_complete(self):
        return self._completed

    @property
    def incomplete_tail_bytes(self):
        if self._resumed_closed and self.mask != 31:
            return 0
        if self._truncate_to is None:
            return 0
        return os.fstat(self._out.fileno()).st_size - self._truncate_to

    @property
    def next_index(self):
        return self.count

    @property
    def last_session(self):
        return self._identity.last_session

    @property
    def last_sequence(self):
        return self._identity.last_sequence

    @property
    def next_sequence(self):
        return (None if self._identity.last_sequence is None else
                ((self._identity.last_sequence+1) & 0xffffffff))

    def write(self, spectrum, **kwargs):
        require(not self.closed and not self._broken, "live writer unavailable")
        if isinstance(spectrum, Spectrum):
            require(not kwargs, "pass a Spectrum or counts with keywords")
            self._write_spectrum(spectrum)
            return
        if self.last_session is not None:
            kwargs.setdefault("session", self.last_session)
        spectrum = _simple_row(self._simple_row, spectrum, kwargs)
        try:
            self._write_spectrum(spectrum)
        finally:
            spectrum.counts = None

    def _write_spectrum(self, spectrum):
        seq = spectrum.sequence
        if seq is None:
            seq = self.next_sequence if spectrum.session == self.last_session else 0
        require(type(seq) is int and 0 <= seq < 2**32, "sequence")
        require(type(spectrum.session) is int and 0 <= spectrum.session < 2**32, "session")
        require(type(spectrum.grid) is int and 0 <= spectrum.grid <= 255, "grid")
        require(type(spectrum.end_ticks) is int and -(1 << 63) <= spectrum.end_ticks < (1 << 63),
                "end ticks")
        require(type(spectrum.duration_us) is int and 0 <= spectrum.duration_us < (1 << 64),
                "duration")
        extra = _encode_fields(spectrum, 3, self.major)
        n, coeff, fields, sensors = read_fields(extra, self.metadata, self.minor, self.mask,
                                                 spectrum.grid, self.table, self.major)
        identity = self._identity.copy()
        identity.add(spectrum.session, seq, sensors, fields)
        require(len(spectrum.counts) == n, "row size disagrees with grid")
        if spectrum.calibration:
            require(shape(n, spectrum.calibration)[1] == coeff,
                    "calibration disagrees with grid")
        pos = self._good + (48 if self._needs_checkpoint else 0)
        block = b""
        inline = b""
        if self.count % BLOCK_ROWS == 0:
            number = self.count//BLOCK_ROWS
            block = _new_block(self._out, number, self._last_block, self.start, pos, major=self.major)
            if self.mask in (15, 31) and number:
                inline, _, _ = _encode_inline(
                    self, number, pos, self._last_block, self._identity)
        require(self.major != 8 or 12 not in fields or spectrum.duration_us > 0, "dose duration")
        body = _encode_row(self._encoder, self.count, spectrum, seq, extra, block + inline, major=self.major)
        require(pos + len(body) < 1 << 62, "live recording size")
        if self.mask in (7, 15, 31):
            _check_state_size(identity)
        try:
            if self.mask == 31:
                self._repair_append_tail()
            if self._truncate_to is not None:
                if self._resumed_closed and self.mask in (7, 15):
                    self._checkpoint(0)
                    self._resumed_closed = False
                self._out.truncate(self._truncate_to)
                self._truncate_to = None
            if self._refresh_before_append:
                self._checkpoint(0)
                self._refresh_before_append = False
            if self._out.tell() != pos:
                self._out.seek(pos)
            _write_all(self._out, body)
            self._out.flush()
            if self.mask == 31:
                os.fsync(self._out.fileno())
            self._good = pos+len(body)
            if block:
                self._last_block = pos
            self._identity = identity
            self.count += 1
            self._modified = True
            if self.count % 256 == 0:
                if self.mask == 31:
                    self._append_checkpoint(0, advance=True)
                else:
                    self._checkpoint(0)
        except BaseException:
            self._broken = True
            raise

    def _checkpoint(self, state):
        try:
            self._out.flush()
            os.fsync(self._out.fileno())
            require(self.generation < (1 << 63)-1, "checkpoint generation overflow")
            self.generation += 1
            slot = 1-self._active_slot
            raw = SLOT.pack(sig("CKP", self.major), state, self.generation, self.count, self._good,
                            self._last_block, self.h, 0)
            raw = raw[:44]+pack("<I", crc32(raw[:44]))
            self._out.seek(self.start-96+slot*48)
            _write_all(self._out, raw)
            self._out.flush()
            os.fsync(self._out.fileno())
        except BaseException:
            # A partially written slot is allowed; do not overwrite or roll it
            # back. The caller must close and explicitly recover.
            self._broken = True
            raise
        self._active_slot = slot

    def _repair_append_tail(self):
        if self._truncate_to is not None:
            self._out.truncate(self._truncate_to)
            self._truncate_to = None
            self._out.flush()
            os.fsync(self._out.fileno())
        if self._needs_checkpoint:
            self._append_checkpoint(0, advance=True)
            self._needs_checkpoint = False

    def _append_checkpoint(self, state, *, advance=False):
        try:
            self._out.flush(); os.fsync(self._out.fileno())
            require(self.generation < (1 << 63)-1, "checkpoint generation overflow")
            generation = self.generation + 1
            raw = SLOT.pack(sig("CKP", self.major), state, generation, self.count, self._good,
                            self._last_block, self.h, 0)
            raw = raw[:44]+pack("<I", crc32(raw[:44]))
            self._out.seek(0, os.SEEK_END); _write_all(self._out, raw)
            self._out.flush(); os.fsync(self._out.fileno())
            self.generation = generation
            if advance:
                self._good += 48
        except BaseException:
            self._broken = True
            raise

    def complete(self):
        if self.closed:
            return
        require(not self._broken, "live writer unavailable")
        try:
            if self.mask == 31:
                self._repair_append_tail()
            if self.mask in (7, 15, 31) and self._resumed_closed and not self._modified:
                self._out.close()
                self.closed = self._completed = True
                return
            if self.mask == 31:
                generation = self.generation + 1
                state = _encode_state(self, generation, self.count, self._good,
                                      self._last_block, self._identity)
                self._out.seek(0, os.SEEK_END); _write_all(self._out, state)
                self._out.flush(); os.fsync(self._out.fileno())
                self._append_checkpoint(1)
            elif self.mask in (7, 15):
                next_generation = self.generation + 1
                self._header_crc = self.h
                if self._truncate_to is not None:
                    self._out.truncate(self._truncate_to)
                    self._truncate_to = None
                state = _encode_state(self, next_generation, self.count, self._good,
                                      self._last_block, self._identity)
                self._out.seek(self._good)
                _write_all(self._out, state)
                self._out.flush(); os.fsync(self._out.fileno())
                self._checkpoint(1)
            elif not self._resumed_closed or self._modified:
                if self._truncate_to is not None:
                    self._out.truncate(self._truncate_to)
                    self._truncate_to = None
                self._checkpoint(1)
            self._out.close()
            self.closed = self._completed = True
        except BaseException:
            self._broken = True
            raise

    def abort(self):
        if not self.closed:
            self._out.close()
            self.closed = True


def _restore_writer(cls, path, recover):
    _check_lock_support()
    f = open(path, "r+b", buffering=0)
    try:
        lock = _lock_file(f)
        from .reader import AswfReader
        reader = AswfReader.__new__(AswfReader)
        reader.file = f
        restored = open_snapshot(reader, strict=not recover, recovery=recover, writer=True)
        if reader.mask == 31:
            require(not reader.has_ambiguous_tail,
                    "ambiguous append-only tail; original left unchanged")
            require(not reader._previous_close or reader.count > 0,
                    "cannot continue an empty closed append-only recording")
        require(reader._generation < (1 << 63)-1, "checkpoint generation overflow")
        self = cls.__new__(cls)
        self.path, self._out, self.file, self._lock = os.fspath(path), f, f, lock
        self._encoder = _g64.Encoder()
        self._simple_row = Spectrum(())
        self.h, self.start, self.channels = reader._header_crc, reader.start, reader.channels
        self.major = reader.major
        self.minor, self.mask = reader.minor, reader.mask
        self.metadata, self.table = reader.metadata, reader.table
        self.count = reader.count
        self._good = reader._snapshot_end
        self.generation = reader._generation
        self._active_slot = self.generation % 2
        self._last_block = reader._last_visible_block
        if reader.mask == 7 and reader.is_complete and not recover:
            self._identity = reader._state_identity
        elif reader.mask in (15, 31):
            self._identity = restored
        else:
            self._identity = _IdentityState(self.metadata)
            for _ in _all_rows(reader, self._identity):
                pass
            if reader.mask == 7 and reader.is_complete:
                saved = reader._state_identity
                require(self._identity.intervals == saved.intervals and
                        self._identity.units == saved.units and
                        self._identity.last_session == saved.last_session and
                        self._identity.last_sequence == saved.last_sequence,
                        "STA7 does not match full recovery scan")
        if recover and reader.mask in (7, 15) and reader._state_tail_offset is not None:
            tail_at = reader._state_tail_offset
            tail_size = os.fstat(f.fileno()).st_size-tail_at
            candidates = []
            if reader._snapshot_end == tail_at:
                candidates.append(_encode_state(reader, reader._generation+1, reader.count,
                                                tail_at, reader._last_visible_block,
                                                self._identity))
            if reader.count == reader._durable_count and reader._generation > 0:
                candidates.append(_encode_state(reader, reader._generation-1,
                                                reader._durable_count, tail_at,
                                                reader._live_last, self._identity))
            match = False
            for expected in candidates:
                if tail_size <= len(expected):
                    tail = _read_at(f, tail_at, tail_size)
                    if expected[:tail_size] == tail:
                        match = True
                        break
            require(match, "STA7 recovery tail does not match an interrupted publication")
        self._truncate_to = self._good if reader.incomplete_tail_bytes else None
        if reader._state_tail_offset is not None:
            self._truncate_to = reader._state_tail_offset
        if reader.mask in (7, 15) and reader.is_complete:
            self._truncate_to = self._good
        self._header_crc = self.h
        self._broken = self.closed = self._modified = self._completed = False
        self._needs_checkpoint = reader.mask == 31 and reader._needs_checkpoint
        self._resumed_closed = reader._previous_close if reader.mask == 31 else reader.is_complete
        self._refresh_before_append = reader.mask == 15 and recover and reader.count != reader._durable_count
        if reader.mask in (7, 15, 31):
            _check_state_size(self._identity)
        return self
    except BaseException:
        f.close()
        raise

