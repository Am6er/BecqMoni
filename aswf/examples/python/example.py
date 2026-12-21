"""Run after installing the local wheel, for example: python example.py read demo.aswf"""
import argparse

from aswf import AswfReader, AswfWriter, Grid


def create(path):
    with AswfWriter(path, 5, calibration=[0, 3], metadata={"title": "SDK"},
                    baseline=[17, 0, 0, 0, 0], grids={1: Grid(3, [1, 2.5])}) as writer:
        writer.write([1, 0, 3, 4, 0], duration_us=1_000_000, end_ticks=10_000_000,
                     session=7, temperature=21.5)
        writer.write([0, 0xffffffff, 2], duration_us=1_000_000, end_ticks=20_000_000,
                     session=7, grid=1)
        writer.write([0]*64 + [42], duration_us=1_000_000, end_ticks=30_000_000,
                     session=7, grid=255, calibration=[0.25, 4],
                     telemetry={"org.example.pressure.v1": {"value": 101325, "unit": "Pa"}})


def demo(path):
    """Three live blocks. Reuse the same input after each successful write."""
    counts = [0]*1033
    with AswfWriter.create_live(path, len(counts)) as writer:
        writer.write(counts, duration_us=1_000_000)
        for value in (255, 65535, 0xffffffff):
            counts[:] = [value]*len(counts)
            writer.write(counts, duration_us=1_000_000)
        # All six packed widths, sparse groups of eight and nine hits, partial byte.
        counts[:] = [0]*len(counts)
        for g, value in enumerate((1, 3, 15, 255, 65535, 0xffffffff)):
            counts[g*64:g*64+64] = [value]*64
        for start, hits in ((384, 8), (448, 9)):
            counts[start:start+hits] = [1]*hits
            counts[start] = 0xffffffff
        counts[-9:] = [1]*9
        writer.write(counts, duration_us=1_000_000)
        counts[:] = [0]*len(counts)
        counts[7] = 1
        for _ in range(5, 513):
            writer.write(counts, duration_us=1_000_000)
        with AswfReader.open_live(path) as snapshot:
            if len(snapshot) != 513 or snapshot.is_complete or sum(
                    row.counts[7] for row in snapshot.iter_slice(255, 258)) != 3:
                raise ValueError("unexpected live snapshot")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="action", required=True)
    for name in ("demo", "write", "read", "slice", "row", "copy", "live", "live31", "resume", "recover", "peek", "status"):
        p = commands.add_parser(name)
        p.add_argument("path")
        if name == "resume":
            p.add_argument("channels", type=int, nargs="?", default=2)
        if name == "copy":
            p.add_argument("output")
        if name in ("row", "slice"):
            p.add_argument("start", type=int)
        if name == "slice":
            p.add_argument("stop", type=int)
    args = parser.parse_args()
    if args.action == "demo":
        demo(args.path)
        return
    if args.action == "write":
        create(args.path)
        return
    if args.action in ("live", "live31", "resume", "recover"):
        channels = args.channels if args.action == "resume" else 2
        if not 1 <= channels <= 65536:
            raise ValueError("invalid channels")
        recording = (AswfWriter.create_live(args.path, 2) if args.action == "live"
                     else AswfWriter.create_append_only(args.path, channels) if args.action == "live31"
                     else AswfWriter.resume(args.path) if args.action == "resume"
                     else AswfWriter.recover(args.path))
        with recording as writer:
            counts = [1] + [0]*(channels-1)
            n = {"live": 513, "live31": 256, "resume": 1, "recover": 0}
            for _ in range(n[args.action]):
                writer.write(counts, duration_us=1_000_000)
        return
    if args.action == "status":
        with AswfReader.open_live(args.path) as reader:
            print(f"visible={len(reader)} confirmed={reader.confirmed_row_count} "
                  f"tail={reader.incomplete_tail_bytes} ambiguous={int(reader.has_ambiguous_tail)}")
        return
    if args.action == "peek":
        with AswfReader.open_live(args.path) as reader:
            if len(reader):
                reader.read_row(len(reader)-1)
            print(f"visible={len(reader)} closed={int(reader.is_complete)}")
        return
    with AswfReader(args.path) as reader:
        if args.action == "copy":
            options = dict(major=reader.major, metadata=reader.metadata_json, baseline=reader.baseline,
                           baseline_type=reader.baseline_type)
            if reader.mask == 31:
                target = AswfWriter.create_append_only(args.output, reader.channels, **options)
            elif reader.mask in (3, 7, 15):
                target = AswfWriter.create_live(args.output, reader.channels, **options)
            else:
                target = AswfWriter(args.output, reader.channels, minor=reader.minor,
                                    mask=reader.mask, **options)
            with target as dst:
                for row in reader:
                    dst.write(row)
            return
        if args.action == "read":
            rows = reader.read_all()
        elif args.action == "slice":
            rows = reader.iter_slice(args.start, args.stop)
        else:
            rows = [reader.read_row(args.start)]
        seen = total = 0
        for row in rows:
            print(f"row={row.index} N={len(row.counts)} grid={row.grid} cal={row.calibration} "
                  f"temperature={row.temperature} sensors={row.telemetry}")
            total += sum(row.counts)
            seen += 1
        print(f"rows={seen} total={total}")


if __name__ == "__main__":
    try:
        main()
    except (ValueError, OSError, IndexError) as exc:
        raise SystemExit(f"ASWF: {exc}")
