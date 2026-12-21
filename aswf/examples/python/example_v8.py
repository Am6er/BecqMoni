"""Write and read an ASWF 8 recording with dose and location telemetry."""
import struct
import sys
from aswf import AswfReader, AswfWriter, Spectrum

path = sys.argv[1]
fields = {1: struct.pack("<dd", 55.75, 37.625), 2: struct.pack("<f", .125),
          11: struct.pack("<f", 5), 12: struct.pack("<f", .25),
          13: struct.pack("<f", 4), 14: struct.pack("<q", 16999999995000000),
          15: struct.pack("<f", 3), 16: struct.pack("<f", 150),
          17: struct.pack("<f", 2), 18: struct.pack("<f", 760),
          19: struct.pack("<f", .5), 20: b"\x01"}
with AswfWriter.create_live(path, 2, major=8) as writer:
    writer.write(Spectrum([1, 2], duration_us=1000000, end_ticks=17000000000000000,
                          fields=fields))
with AswfReader(path) as reader:
    reader.verify()
    print(reader.major, reader.read_row(0).fields)
