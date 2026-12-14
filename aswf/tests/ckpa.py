"""Probe writer and reader for ASWF 7 mask 31. Not part of the SDK; do not use on the only copy of a recording."""
import json as jsonlib
import os
import re
import struct
import zlib

from aswf._g64 import decode
from aswf._live import _check_lock_support, _lock_file

def crc(b): return zlib.crc32(b) & 0xffffffff

class CkpaError(Exception): pass
class NotCkpa(CkpaError): pass

def _ckp(st,g,R,E,lst,H):
    r=struct.pack("<4sIQQQQI",b"CKP7",st,g,R,E,lst,H);return r+struct.pack("<I",crc(r))
def _blk(b,pv,sk):
    r=struct.pack("<4sQQQ",b"BLK7",b,pv,sk);return r+struct.pack("<I",crc(r))
def _sta(g,R,E,lst,ses,fi,lq,H):
    if R > 1 << 32:
        raise CkpaError("sequence space exhausted")
    intervals = [] if not R else ([(fi,lq)] if fi <= lq else [(0,lq),(fi,0xffffffff)])
    if R == 1 << 32:
        intervals = [(0, 0xffffffff)]
    ni = len(intervals)
    L = 64 + 12 * ni
    r=b"STA7"+struct.pack("<IIQQQQIIII",L,H,g,R,E,lst if R else 0,ses if R else 0,lq if R else 0,ni,0)
    for lo, hi in intervals:
        r += struct.pack("<III", ses, lo, hi)
    return r+struct.pack("<I",crc(r))
def _metadata(raw):
    def unique(pairs):
        result = dict(pairs)
        if len(pairs) != len(result):
            raise ValueError("duplicate JSON key")
        return result
    try:
        obj = jsonlib.loads(raw.decode("utf-8"), object_pairs_hook=unique)
    except (ValueError, RecursionError) as exc:
        raise CkpaError("metadata") from exc
    if not isinstance(obj, dict) or obj.get("kind") != "segment":
        raise CkpaError("segment metadata required")
    if obj.get("source") != "native":
        raise CkpaError("native source required")
    value = obj.get("record_id")
    if not isinstance(value, str) or not re.fullmatch("[0-9a-f]{32}", value):
        raise CkpaError("record_id")
    # This reference supports native segment files with the default grid.
    if set(obj) != {"kind", "source", "record_id"}:
        raise CkpaError("unsupported segment metadata")


def _spectrum(code, payload, channels):
    try:
        decode(code, payload, channels, materialize=False)
    except (ValueError, IndexError, struct.error) as exc:
        raise CkpaError("payload") from exc


def _write_exact(f, data):
    if f.write(data) != len(data):
        raise OSError("short ASWF write")


def _row(idx,t,d,ses,seq,cd,pay):
    S=48+len(pay);r=b"ROW7"+struct.pack("<IQqQIIBBH",S,idx,t,d,ses,seq,cd,0,0)+pay
    return r+struct.pack("<I",crc(r))

class CkpaWriter:
    def __init__(self):raise CkpaError("use create() or resume()")
    @classmethod
    def create(cls,path,channels=8192,json=None):
        if json is None:json=b'{"kind":"segment","source":"native","record_id":"'+os.urandom(16).hex().encode()+b'"}'
        if not 1 <= channels <= 65536 or not 2 <= len(json) <= 1048576:
            raise CkpaError("prefix dimensions")
        _metadata(json)
        _check_lock_support()
        w = object.__new__(cls)
        jl = len(json)
        p=struct.pack("<4sHHIHBBIII",b"ASW7",7,4,jl,channels&0xffff,0,0,31,0,0)
        H=crc(p+json);D=32+jl+96
        data=p+struct.pack("<I",H)+json+_ckp(0,0,0,D,0,H)+b"\x00"*48
        f = open(path, "xb+", buffering=0)
        try:
            _lock_file(f)
            _write_exact(f, data)
            os.fsync(f.fileno())
        except BaseException:
            f.close()
            raise
        w.broken = False
        w.resumed = False
        w.modified = False
        w.f=f;w.H=H;w.D=D;w.end=D;w.count=0;w.generation=0;w.channels=channels
        w.last_block=0;w.blocks=[];w.session=0;w.first=0;w.lastseq=0
        w.ops=[("w",0,len(data))];w.closed=False;return w
    def _append(self,data):
        if self.end!=os.fstat(self.f.fileno()).st_size:raise CkpaError("not append")
        off = self.end
        try:
            self.f.seek(off)
            _write_exact(self.f, data)
        except OSError:
            self.broken = True
            raise
        self.end += len(data)
        self.modified = True
        self.ops.append(("w", off, len(data)))
    def _sync(self):
        try:
            os.fsync(self.f.fileno())
        except OSError:
            self.broken = True
            raise
    def append(self,t,d,session,seq,code=0,payload=b""):
        if self.closed or self.broken:
            raise CkpaError("writer unavailable")
        if self.generation >= (1 << 63) - 2:
            raise CkpaError("generation exhausted")
        if self.count >= 1 << 32:
            raise CkpaError("sequence space exhausted")
        _spectrum(code, payload, self.channels)
        if self.count>0:
            if session!=self.session:raise CkpaError("session")
            if seq!=(self.lastseq+1)&0xffffffff:raise CkpaError("seq")
        nb=self.count%256==0;piece=b""
        if nb:
            b=self.count//256;addr=self.end
            pv=self.blocks[b-1] if b else 0;sk=self.blocks[b&(b-1)] if b else 0
            piece+=_blk(b,pv,sk)
            if b:piece+=_sta(b,self.count,addr,pv,self.session,self.first,self.lastseq,self.H)
        piece+=_row(self.count,t,d,session,seq,code,payload)
        self._append(piece)
        if nb:self.blocks.append(addr);self.last_block=addr
        if self.count==0:self.session=session;self.first=seq
        self.lastseq=seq;self.count+=1
        if self.count%256==0:
            self._sync();self.generation+=1
            self._append(_ckp(0,self.generation,self.count,self.end,self.last_block,self.H));self._sync()
    def close(self):
        if self.closed or self.broken:
            raise CkpaError("writer unavailable")
        if self.resumed and not self.modified:
            self.abort()
            return
        if self.generation >= (1 << 63) - 1:
            raise CkpaError("generation exhausted")
        self.generation+=1;E=self.end
        self._append(_sta(self.generation,self.count,E,self.last_block,self.session,self.first,self.lastseq,self.H))
        self._sync();self._append(_ckp(1,self.generation,self.count,E,self.last_block,self.H));self._sync()
        self.f.close();self.closed=True
    def abort(self):self.f.close();self.closed=True
    @classmethod
    def resume(cls,path):
        _check_lock_support()
        f = open(path, "r+b", buffering=0)
        try:
            _lock_file(f)
            r = _read(f.read(), strict=True)
            if not r.count:
                raise CkpaError("create a new file after empty closure")
            w = object.__new__(cls)
            w.f, w.H, w.D = f, r.H, r.D
            w.end, w.count, w.channels = r.size, r.count, r.channels
            w.generation, w.last_block, w.blocks = r.generation, r.last_block, r.blocks
            w.session, w.first, w.lastseq = r.session, r.first, r.lastseq
            w.ops = []
            w.closed = w.broken = w.modified = False
            w.resumed = True
            return w
        except BaseException:
            f.close()
            raise


def _row_at(image, at, index):
    if at + 48 > len(image) or image[at:at + 4] != b"ROW7":
        return False
    length, number = struct.unpack_from("<IQ", image, at + 4)
    end = at + length
    return (number == index and 48 <= length and end <= len(image)
            and crc(image[at:end - 4]) == struct.unpack_from("<I", image, end - 4)[0])
class _Snapshot:
    pass


def open_reader(path, strict=False):
    with open(path, "rb") as file:
        return _read(file.read(), strict)


def _read(image, strict):
    size = len(image)
    if size < 32 or image[:4] != b"ASW7" or struct.unpack_from("<H", image, 4)[0] != 7:
        raise CkpaError("prefix")
    if struct.unpack_from("<I", image, 16)[0] != 31:
        raise NotCkpa("mask")
    minor, length, channels = struct.unpack_from("<HIH", image, 6)
    if minor < 4 or not 2 <= length <= 1048576 or image[14:16] != bytes(2) or image[20:28] != bytes(8):
        raise CkpaError("unsupported prefix")
    header_crc = struct.unpack_from("<I", image, 28)[0]
    head = 32 + length
    start = head + 96
    if size < start or crc(image[:28] + image[32:head]) != header_crc:
        raise CkpaError("prefix CRC")
    _metadata(image[32:head])
    if image[head:start] != _ckp(0, 0, 0, start, 0, header_crc) + bytes(48):
        raise CkpaError("head slot")

    out = _Snapshot()
    out.H, out.D, out.mask = header_crc, start, 31
    out.size, out.channels = size, channels or 65536
    out.rows, out.blocks, out.warnings = [], [], []
    out.count = out.durable = out.generation = out.last_block = 0
    out.session = out.first = out.lastseq = 0
    out.ckp_at, out.E, out.complete, out.tail_ambiguous = None, start, False, False
    position = start
    need_checkpoint = False
    previous_close_count = None

    def expected_close(at):
        generation = out.generation + 1
        args = (generation, out.count, at, out.last_block)
        return (_sta(*args, out.session, out.first, out.lastseq, out.H)
                + _ckp(1, *args, out.H))

    def ambiguous(reason):
        out.tail_ambiguous = True
        out.warnings.append("ambiguous tail: " + reason)

    def next_block():
        number = out.count // 256
        skip = out.blocks[number & (number - 1)] if number else 0
        return _blk(number, out.last_block, skip)

    while position < size:
        remaining = size - position
        if need_checkpoint:
            expected = _ckp(0, out.generation + 1, out.count, position, out.last_block, out.H)
            if remaining < 48:
                if image[position:] != expected[:remaining]:
                    ambiguous("ckp")
                break
            candidate = image[position:position + 48]
            if candidate == expected:
                out.generation += 1
                out.durable, out.E, out.ckp_at = out.count, position, position
            elif (candidate[:-4] == expected[:-4]
                  and image[position+48:position+80] == next_block()):
                out.warnings.append(f"damaged ckp at {position}")
                # The expected generation is known from validated preceding records.
                out.generation += 1
            else:
                ambiguous("ckp")
                break
            position += 48
            need_checkpoint = False
            continue
        # A lost magic is recoverable only at this boundary, with an intact
        # canonical closing checkpoint. Never reinterpret ordinary row/block magic.
        close_image = expected_close(position)
        close_end = position + len(close_image)
        lost_close_magic = (out.count > 0 and remaining >= len(close_image)
                            and image[position:position+4] not in (b"ROW7", b"BLK7", b"STA7")
                            and image[close_end-48:close_end] == close_image[-48:])
        if lost_close_magic or image[position:position + min(4, remaining)] == b"STA7"[:min(4, remaining)]:
            if previous_close_count == out.count:
                ambiguous("consecutive closing pairs")
                break
            expected = expected_close(position)
            record = image[position:position + len(expected)]
            if record == expected:
                previous_close_count = out.count
                out.generation += 1
                out.durable, out.E = out.count, position
                out.ckp_at = position + len(expected) - 48
                position += len(expected)
                if position == size:
                    out.complete = True
                elif out.count == 0:
                    ambiguous("data after empty closure")
                    break
                continue
            if expected.startswith(record):
                out.warnings.append("torn close")
                break
            after = position + len(expected)
            follows = (image[after:after + 32] == next_block() if out.count % 256 == 0
                       else _row_at(image, after, out.count))
            if out.count and len(record) == len(expected) and follows:
                # Viewing only: the pair is lost, but the next structure is on the chain.
                out.warnings.append(f"damaged closing pair at {position}")
                previous_close_count = out.count
                out.generation += 1
                position = after
                continue
            else:
                ambiguous("closing pair")
            break

        row = position
        new_block = out.count % 256 == 0
        if new_block:
            block = out.count // 256
            expected = next_block()
            if block:
                expected += _sta(block, out.count, position, out.last_block,
                                 out.session, out.first, out.lastseq, out.H)
            if remaining < len(expected):
                if not expected.startswith(image[position:]):
                    ambiguous("block or state")
                break
            if image[position:position + len(expected)] != expected:
                ambiguous("block or state")
                break
            row += len(expected)

        rest = size - row
        magic = image[row:row + min(4, rest)]
        if magic != b"ROW7"[:len(magic)]:
            ambiguous("row magic")
            break
        if rest < 8:
            prefix = image[row+4:size]
            minimum = int.from_bytes(prefix, "little")
            step = 1 << (8*len(prefix))
            if minimum < 48:
                minimum += step
            if minimum > 48 + 4*out.channels:
                ambiguous("partial row size")
            break
        length = struct.unpack_from("<I", image, row+4)[0]
        if not 48 <= length <= 48 + 4*out.channels:
            ambiguous("row size")
            break
        if rest < 16:
            if image[row+8:size] != struct.pack("<Q", out.count)[:rest-8]:
                ambiguous("partial row index")
            break
        index = struct.unpack_from("<Q", image, row+8)[0]
        if index != out.count:
            ambiguous("row index")
            break
        if row + length > size:
            if out.count:
                pair = struct.pack("<II", out.session, (out.lastseq+1) & 0xffffffff)
                if image[row+32:min(size,row+40)] != pair[:max(0, min(8, rest-32))]:
                    ambiguous("partial row session or sequence")
            if rest > 40:
                code = image[row+40]
                if code not in (0,1,2,4,64) or (code != 64 and length != 48 + code*out.channels):
                    ambiguous("partial row spectrum")
            if any(image[row+41:min(size,row+44)]):
                ambiguous("partial row metadata")
            if length-4 < rest and not out.tail_ambiguous:
                try:
                    _spectrum(image[row+40], image[row+44:row+length-4], out.channels)
                    expected_crc = struct.pack("<I", crc(image[row:row+length-4]))
                    if not expected_crc.startswith(image[row+length-4:size]):
                        ambiguous("partial row crc")
                except CkpaError:
                    ambiguous("partial row spectrum")
            # Test the old CRC with S repaired at a possible record boundary.
            for limit in range(row + 48, size + 1):
                suffix = image[limit:limit+4]
                if suffix and not any(tag.startswith(suffix) for tag in (b"ROW7", b"BLK7", b"STA7", b"CKP7")):
                    continue
                repaired = image[row:row+4] + struct.pack("<I", limit-row) + image[row+8:limit-4]
                if crc(repaired) == struct.unpack_from("<I", image, limit-4)[0]:
                    ambiguous("damaged row length before record")
                    break
            nested = image.find(b"ROW7", row+1)
            while nested >= 0 and nested + 48 <= size and not out.tail_ambiguous:
                nested_length = struct.unpack_from("<I", image, nested+4)[0]
                last = nested + nested_length
                if 48 <= nested_length and last <= size:
                    if crc(image[nested:last-4]) == struct.unpack_from("<I", image, last-4)[0]:
                        ambiguous("complete row inside incomplete row")
                        break
                nested = image.find(b"ROW7", nested+1)
            break
        end = row + length
        if crc(image[row:end-4]) != struct.unpack_from("<I", image, end-4)[0]:
            ambiguous("row crc")
            break
        session, seq, code, grid, extensions = struct.unpack_from("<IIBBH", image, row+32)
        try:
            if grid or extensions:
                raise CkpaError("unsupported row metadata")
            _spectrum(code, image[row+44:end-4], out.channels)
        except CkpaError:
            ambiguous("invalid row fields")
            break
        if out.count:
            if session != out.session or seq != (out.lastseq + 1) & 0xffffffff:
                ambiguous("row session or sequence")
                break
        else:
            out.session, out.first = session, seq
        if new_block:
            out.blocks.append(position)
            out.last_block = position
        out.rows.append((index, row, length, session, seq))
        out.count += 1
        out.lastseq = seq
        position = end
        need_checkpoint = out.count % 256 == 0

    out.tail_bytes = size - position
    if out.tail_ambiguous and b"CKP7" in image[position:]:
        out.warnings.append("later CKP7 not on chain")
    if strict and (not out.complete or out.warnings):
        raise CkpaError("not strictly closed")
    return out


def open_any(path, sdk_open):
    try:
        return ("ckpa", open_reader(path))
    except NotCkpa:
        return ("sdk", sdk_open(path))
