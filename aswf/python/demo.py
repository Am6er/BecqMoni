"""Write a synthetic ASWF file or inspect physical rows. Python 3.9+."""
import argparse
import json
import sys
from struct import pack, unpack

from aswf7 import Reader, Row, inline_grid, json_bytes, write

META = {
    "kind": "export", "source": "native", "title": "ASWF 7 demo",
    "calibration": [0, 3],
    "grids": {"1": {"channels": 65, "calibration": [0.25, 45]},
              "2": {"channels": 1024, "calibration": [1, 2.9]}},
    "fields": {"16384": "org.example.humidity.v1"},
}


def example_rows():
    for i in range(16):
        k = i % 8
        grid = (0, 1, 1, 1, 0, 2, 255, 0)[k]
        n = {0:1024, 1:65, 2:1024, 255:1001}[grid]
        counts = [0]*n
        if k in (1, 2, 3):
            start = (0, 128, 1000, 3_000_000_000)[k]
            counts = list(range(start, start+n))
        elif k == 4:
            counts[0], counts[63], counts[64], counts[300], counts[-1] = 1, 2, 3, 70000+i, 1
        elif k == 5:
            counts = [(j+i) % 4 for j in range(n)]
        elif k == 6:
            counts[10], counts[-1] = 42, i+1
        elif k == 7:
            counts = [j % 16 for j in range(n)]

        fields = {3: pack("<f", 20+i*0.25), 16384: pack("<H", 5000+i)}
        if k in (5, 6):
            fields[8] = json_bytes({"org.example.pressure.v1": {"value": 101325, "unit": "Pa"}})
        if grid == 255:
            fields[0x8009] = inline_grid(n, (0.5, 3.125))
        yield Row(17_000_000_000_000_000+(i+1)*12_500_000, 1_250_000, 7, i, grid, counts, fields)


def example_v8_rows():
    for i, row in enumerate(example_rows()):
        row.fields.update({1: pack("<dd", 55.75, 37.625), 2: pack("<f", .125),
                           11: pack("<f", 5), 12: pack("<f", .25), 13: pack("<f", 4),
                           14: pack("<q", 17000000000000000+i*12500000), 15: pack("<f", 3),
                           16: pack("<f", 150+i), 17: pack("<f", 2), 18: pack("<f", 760),
                           19: pack("<f", .5), 20: pack("<B", 1)})
        yield row


def describe(i, r, reader):
    sensors = []
    if 3 in r.fields:
        sensors.append("C=%g" % unpack("<f", r.fields[3])[0])
    if reader.minor and 8 in r.fields:
        for name, measurement in json.loads(r.fields[8]).items():
            sensors.append("%s=%s %s" % (name, measurement["value"], measurement["unit"]))
    if reader.major == 8:
        for tag in range(11, 21):
            if tag in r.fields:
                fmt = "<q" if tag == 14 else "<B" if tag == 20 else "<f"
                sensors.append("TLV%d=%s" % (tag, unpack(fmt, r.fields[tag])[0]))
    names = reader.metadata.get("fields", {})
    for tag, value in r.fields.items():
        if names.get(str(tag)) == "org.example.humidity.v1":
            sensors.append("RH=%.2f%%" % (unpack("<H", value)[0]/100))
    print("i=%d grid=%d N=%d code=%d sum=%d t=%d d_us=%d cal=%s" %
          (i, r.grid, len(r.counts), r.code, sum(r.counts), r.end_ticks,
           r.duration_us, r.calibration), *sensors)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="action", required=True)
    for action in ("write", "write8", "read", "slice", "row"):
        p = commands.add_parser(action)
        p.add_argument("path")
        if action in ("row", "slice"):
            p.add_argument("start", type=int)
        if action == "slice":
            p.add_argument("stop", type=int)
    args = parser.parse_args()
    if args.action == "write8":
        write(args.path, 1024, {**META, "title":"ASWF 8 demo"}, example_v8_rows(), baseline=[17]+[0]*1023, major=8)
        print("Created", args.path)
        return
    if args.action == "write":
        write(args.path, 1024, META, example_rows(), baseline=[17]+[0]*1023)
        print("Created", args.path)
        return
    with Reader(args.path) as reader:
        if args.action == "read":
            first, rows = 0, reader.read_all()
        elif args.action == "slice":
            first, rows = args.start, reader.slice(args.start, args.stop)
        else:
            first, rows = args.start, [reader.row(args.start)]
        total = count = 0
        for i, record in enumerate(rows, first):
            describe(i, record, reader)
            total += sum(record.counts)
            count += 1
        print("rows=%d total=%d" % (count, total))


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, KeyError, TypeError) as error:
        sys.exit("ASWF: " + str(error))
