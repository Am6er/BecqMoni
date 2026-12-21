using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Aswf;

static class Program
{
    const string Meta = "{\"kind\":\"export\",\"source\":\"native\"}";

    static int passed = 0;
    static int failed = 0;
    static string dir;

    static void Run(string name, Action test)
    {
        try
        {
            test();
            passed++;
            Console.WriteLine("PASS " + name);
        }
        catch (Exception ex)
        {
            failed++;
            Console.WriteLine("FAIL " + name + ": " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    static void Expect<T>(Action a) where T : Exception
    {
        try { a(); }
        catch (Exception ex) when (ex is T) { return; }
        throw new Exception("expected " + typeof(T).Name);
    }

    static string NewPath() => Path.Combine(dir, Guid.NewGuid().ToString("N") + ".aswf");

    static Spectrum Row(uint session, uint seq)
    {
        return new Spectrum
        {
            Counts = new uint[] { 1, 2, 3, 4 },
            DurationUs = 1000,
            EndTicks = 1000 + seq,
            Session = session,
            Sequence = seq,
            Grid = 0
        };
    }

    static byte[] F32(float v) => BitConverter.GetBytes(v);
    static byte[] F64x2(double a, double b)
    {
        var r = new byte[16];
        Buffer.BlockCopy(BitConverter.GetBytes(a), 0, r, 0, 8);
        Buffer.BlockCopy(BitConverter.GetBytes(b), 0, r, 8, 8);
        return r;
    }
    static byte[] I64(long v) => BitConverter.GetBytes(v);

    static byte[] Sensor(string unit, string extra = "")
    {
        string s = "{\"org.example.t.v1\":{\"value\":1,\"unit\":\"" + unit + "\"" + extra + "}}";
        return Encoding.UTF8.GetBytes(s);
    }

    sealed class ShortReads : FileStream
    {
        public ShortReads(string path) : base(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite) {}
        public override int Read(byte[] data, int offset, int count)
        {
            return base.Read(data, offset, Math.Min(7, count));
        }
    }

    class FlakyStream : FileStream
    {
        public bool Armed;
        public bool FailFlush;
        public bool FailClose;
        public bool FailDurableFlush;
        public override void Flush(bool flushToDisk)
        {
            if (flushToDisk && FailDurableFlush)
            {
                FailDurableFlush = false;
                throw new IOException("simulated durable flush error");
            }
            base.Flush(flushToDisk);
        }
        public bool FailTruncate;
        public override void SetLength(long length)
        {
            if (FailTruncate) throw new IOException("simulated rollback failure");
            base.SetLength(length);
        }
        public FlakyStream(string path, long position)
            : base(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)
        {
            Position = position;
        }
        public override void Write(byte[] array, int offset, int count)
        {
            if (Armed)
            {
                base.Write(array, offset, count / 2);
                Flush();
                throw new IOException("simulated disk full");
            }
            base.Write(array, offset, count);
        }
        public override void Flush()
        {
            if (FailFlush)
            {
                FailFlush = false;
                throw new IOException("simulated deferred flush error");
            }
            base.Flush();
        }
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing && FailClose)
            {
                FailClose = false;
                throw new IOException("simulated close error");
            }
        }
    }

    static FlakyStream Swap(AswfWriter w)
    {
        var fi = typeof(AswfWriter).GetField("stream", BindingFlags.NonPublic | BindingFlags.Instance);
        var old = (FileStream)fi.GetValue(w);
        long pos = old.Position;
        string path = old.Name;
        old.Dispose();
        var fs = new FlakyStream(path, pos);
        fi.SetValue(w, fs);
        return fs;
    }
    static void PatchRow(string path, byte[] oldBytes, byte[] newBytes)
    {
        var data = File.ReadAllBytes(path);
        int idx = -1, count = 0;
        for (int i = 0; i <= data.Length - oldBytes.Length; i++)
        {
            bool match = true;
            for (int j = 0; j < oldBytes.Length; j++)
            {
                if (data[i + j] != oldBytes[j]) { match = false; break; }
            }
            if (match) { idx = i; count++; }
        }
        if (count != 1) throw new Exception("expected exactly 1 occurrence, found " + count);
        Buffer.BlockCopy(newBytes, 0, data, idx, newBytes.Length);

        byte[] mbytes = new byte[] { (byte)'R', (byte)'O', (byte)'W', (byte)'7' };
        int start = -1;
        for (int i = 0; i <= data.Length - 4; i++)
        {
            if (data[i] == mbytes[0] && data[i + 1] == mbytes[1] && data[i + 2] == mbytes[2] && data[i + 3] == mbytes[3])
            { start = i; break; }
        }
        if (start < 0) throw new Exception("ROW7 marker not found");
        int size = (int)BitConverter.ToUInt32(data, start + 4);
        Format.U32(data, start + size - 4, Format.Crc(data, start, size - 4));
        File.WriteAllBytes(path, data);
    }

    static int Main()
    {
        dir = Path.Combine(Path.GetTempPath(), "aswf-resilience-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        int Parts(string target) => Directory.GetFiles(dir, Path.GetFileName(target) + ".*.part").Length;

        Run("T1a_duplicate_pair_keeps_rows", () =>
        {
            string p = NewPath();
            AswfWriter w = AswfWriter.Create(p, 4, Meta);
            w.Write(Row(1, 0));
            Expect<ArgumentException>(() => w.Write(Row(1, 0)));
            Check(File.Exists(p) && Directory.GetFiles(dir).Length == 1, "only the target file is allowed");
            w.Write(Row(1, 1));
            w.Complete();
            Check(File.Exists(p), "target must exist after Complete");
            Check(Parts(p) == 0, "no part files after Complete");
            using (AswfReader r = AswfReader.Open(p))
                Check(r.RowCount == 2, "reader RowCount == 2");
            w.Dispose();
        });

        Run("T1m_declared_sensor_keeps_state", () =>
        {
            string p = NewPath();
            string meta = Meta.TrimEnd('}') + ",\"fields\":{\"16384\":\"org.example.t.v1\"}}";
            using (var w = AswfWriter.Create(p, 4, meta))
            {
                Spectrum bad = Row(1, 0);
                bad.Fields[8] = Sensor("C");
                Expect<InvalidDataException>(() => w.Write(bad));
                w.Write(Row(1, 0));
                w.Complete();
            }
            using (var r = AswfReader.Open(p))
                Check(r.RowCount == 1, "retry after sensor conflict");
        });

        Run("T1b_unit_change_keeps_state", () =>
        {
            string p = NewPath();
            AswfWriter w = AswfWriter.Create(p, 4, Meta);
            Spectrum r0 = Row(1, 0);
            r0.Fields[8] = Sensor("C");
            w.Write(r0);
            Expect<InvalidDataException>(() =>
            {
                Spectrum rbad = Row(1, 1);
                rbad.Fields[8] = Sensor("K");
                w.Write(rbad);
            });
            Spectrum r1 = Row(1, 1);
            r1.Fields[8] = Sensor("C");
            w.Write(r1);
            w.Complete();
            using (AswfReader r = AswfReader.Open(p))
                Check(r.RowCount == 2, "reader RowCount == 2");
            w.Dispose();
        });

        Run("T1c_io_error_truncates_to_last_whole_row", () =>
        {
            string p = NewPath();
            AswfWriter w = AswfWriter.Create(p, 4, Meta);
            w.Write(Row(1, 0));
            FlakyStream fs = Swap(w);
            long good = fs.Position;
            fs.Armed = true;
            Expect<IOException>(() => w.Write(Row(1, 1)));
            Check(File.Exists(p), "target must exist after failed write");
            Check(fs.Length == good, "stream length must equal last good position");
            fs.Armed = false;
            w.Write(Row(1, 1));
            w.Complete();
            using (AswfReader r = AswfReader.Open(p))
                Check(r.RowCount == 2, "reader RowCount == 2");
            w.Dispose();
        });

        Run("T1d_complete_io_error_keeps_rows", () =>
        {
            string p = NewPath();
            AswfWriter w = AswfWriter.Create(p, 4, Meta);
            w.Write(Row(1, 0));
            w.Write(Row(1, 1));
            FlakyStream fs = Swap(w);
            long good = fs.Position;
            fs.Armed = true;
            Expect<IOException>(() => w.Complete());
            Check(File.Exists(p), "target must exist after failed Complete");
            Check(fs.Length == good, "stream length must equal last good position");
            fs.Armed = false;
            w.Complete();
            using (AswfReader r = AswfReader.Open(p))
                Check(r.RowCount == 2, "reader RowCount == 2");
            w.Dispose();
        });

        Run("T1e_dispose_keeps_prefix", () =>
        {
            string p = NewPath();
            using (var w = AswfWriter.Create(p, 4, Meta))
            {
                w.Write(Row(1, 0));
                Expect<ArgumentException>(() => w.Write(new uint[2], 1000));
            }
            byte[] prefix = File.ReadAllBytes(p);
            int start = 32 + Encoding.UTF8.GetByteCount(Meta);
            int size = (int)Format.R32(prefix, start + 4);
            Check(prefix.Length == start + size, "preserved one complete row");
            Check(Format.Crc(prefix, start, size - 4) == Format.R32(prefix, prefix.Length - 4),
                  "preserved row CRC");
            Expect<InvalidDataException>(() => AswfReader.Open(p).Dispose());
            Expect<IOException>(() => AswfWriter.Create(p, 4).Dispose());
        });

        Run("T1f_existing_target_rejected", () =>
        {
            string p = NewPath();
            File.WriteAllText(p, "keep");
            Expect<IOException>(() => AswfWriter.Create(p, 4, Meta));
            Check(File.ReadAllText(p) == "keep", "original content preserved");
            Check(Parts(p) == 0, "no part files created");
        });

        Run("T1g_exclusive_create_and_visible_complete_rows", () =>
        {
            string p = NewPath();
            using (var w = AswfWriter.Create(p, 4, Meta))
            using (var view = File.Open(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                long header = view.Length;
                Check(header == 32 + Encoding.UTF8.GetByteCount(Meta), "header visible");
                w.Write(Row(1, 0));
                long end = view.Length;
                Check(end > header && Parts(p) == 0, "row visible without sidecars");
                Expect<IOException>(() => AswfWriter.Create(p, 4).Dispose());
                Expect<ArgumentException>(() => w.Write(Row(1, 0)));
                Check(view.Length == end, "rejected row changed file");
                w.Complete();
                w.Complete();
                Expect<ObjectDisposedException>(() => w.Write(Row(1, 1)));
            }
            using (var r = AswfReader.Open(p))
                Check(r.ReadRow(0).Counts[3] == 4, "intact first row");
        });

        Run("T1h_close_error_reported_and_data_preserved", () =>
        {
            string p = NewPath();
            AswfWriter w = AswfWriter.Create(p, 4, Meta);
            w.Write(Row(1, 0));
            FlakyStream fs = Swap(w);
            fs.FailClose = true;
            Expect<IOException>(() => w.Complete());
            Check(File.Exists(p), "target must exist despite Close error");
            using (AswfReader r = AswfReader.Open(p))
                Check(r.RowCount == 1, "reader RowCount == 1");
            w.Dispose();
        });

        Run("T1i_deferred_flush_error_rejects_that_row", () =>
        {
            string p = NewPath();
            AswfWriter w = AswfWriter.Create(p, 4, Meta);
            w.Write(Row(1, 0));
            FlakyStream fs = Swap(w);
            long good = fs.Position;
            fs.FailFlush = true;
            Expect<IOException>(() => w.Write(Row(1, 1)));
            Check(fs.Length == good, "stream length must equal last good position");
            w.Write(Row(1, 1));
            w.Complete();
            using (AswfReader r = AswfReader.Open(p))
                Check(r.RowCount == 2, "reader RowCount == 2");
            w.Dispose();
        });

        Run("T1j_io_error_then_dispose_keeps_prefix", () =>
        {
            string p = NewPath();
            AswfWriter w = AswfWriter.Create(p, 4, Meta);
            w.Write(Row(1, 0));
            FlakyStream fs = Swap(w);
            long good = fs.Position;
            fs.Armed = true;
            Expect<IOException>(() => w.Write(Row(1, 1)));
            w.Dispose();
            Check(new FileInfo(p).Length == good, "last complete row preserved");
        });

        Run("T1k_rollback_failure_disables_writer", () =>
        {
            string p = NewPath();
            using (var w = AswfWriter.Create(p, 4))
            {
                w.Write(Row(1, 0));
                var fs = Swap(w);
                fs.Armed = fs.FailTruncate = true;
                Expect<IOException>(() => w.Write(Row(1, 1)));
                fs.Armed = fs.FailTruncate = false;
                Expect<InvalidOperationException>(() => w.Write(Row(1, 1)));
                Expect<InvalidOperationException>(() => w.Complete());
            }
            Check(File.Exists(p), "never remove a damaged file");
        });

        Run("T1l_strict_unicode", () =>
        {
            string p = NewPath();
            string hdr = Meta.Substring(0, Meta.Length - 1) + ",\"title\":\"\\ud800\"}";
            Expect<FormatException>(() => AswfWriter.Create(p, 4, hdr).Dispose());
            Check(!File.Exists(p), "invalid header must not claim path");
            using (var w = AswfWriter.Create(p, 4, hdr.Replace("\\ud800", "\\ud800\\udc00")))
                w.Complete();
        });

        Run("T2a_huge_number_in_unknown_fields", () =>
        {
            string hdr = "{\"kind\":\"export\",\"source\":\"native\",\"org.example.big\":1e400,\"original\":{\"x\":-1e400,\"y\":[1e999]}}";
            string p = NewPath();
            var w = AswfWriter.Create(p, 4, hdr);
            w.Write(Row(1, 0));
            w.Complete();
            w.Dispose();

            var r = AswfReader.Open(p);
            Check(r.MetadataJson.Contains("1e400"), "MetadataJson should contain 1e400");
            var meta = r.Metadata;
            var big = meta["org.example.big"];
            Check(big is double, "org.example.big should be double, got " + (big == null ? "null" : big.GetType().Name));
            Check(double.IsPositiveInfinity((double)big), "org.example.big should be +Infinity");
            r.Dispose();
        });

        Run("T2b_huge_number_in_sensor_extra_key", () =>
        {
            string p = NewPath();
            var w = AswfWriter.Create(p, 4, Meta);
            var r = Row(1, 0);
            r.Fields[8] = Sensor("C", ",\"extra\":1e400");
            w.Write(r);
            w.Complete();
            w.Dispose();
        });

        Run("T2c_known_fields_still_reject_huge", () =>
        {
            // Create with calibration:[1e400] -> FormatException
            string hdr = "{\"kind\":\"export\",\"source\":\"native\",\"calibration\":[1e400]}";
            Expect<FormatException>(() => { var w0 = AswfWriter.Create(NewPath(), 4, hdr); w0.Dispose(); });

            // Row with sensor value 1e400 -> InvalidDataException
            string p = NewPath();
            var w = AswfWriter.Create(p, 4, Meta);
            var r = Row(1, 0);
            r.Fields[8] = Encoding.UTF8.GetBytes("{\"org.example.t.v1\":{\"value\":1e400,\"unit\":\"C\"}}");
            Expect<InvalidDataException>(() => w.Write(r));
            w.Dispose();
        });

        Run("T3a_tlv2_tlv3_values", () =>
        {
            string p = NewPath();
            var w = AswfWriter.Create(p, 4, Meta);

            var r_neg = Row(1, 0);
            r_neg.Fields[2] = F32(-1f);
            Expect<InvalidDataException>(() => w.Write(r_neg));

            var r_nan = Row(1, 0);
            r_nan.Fields[3] = F32(float.NaN);
            Expect<InvalidDataException>(() => w.Write(r_nan));

            var r_inf = Row(1, 0);
            r_inf.Fields[2] = F32(float.PositiveInfinity);
            Expect<InvalidDataException>(() => w.Write(r_inf));

            var r_ok = Row(1, 0);
            r_ok.Fields[2] = F32(12.5f);
            r_ok.Fields[3] = F32(-40f);
            w.Write(r_ok);
            w.Complete();
            w.Dispose();
        });

        Run("T3b_gps_range", () =>
        {
            string p = NewPath();
            var w = AswfWriter.Create(p, 4, Meta);

            var r1 = Row(1, 0);
            r1.Fields[1] = F64x2(200, 10);
            Expect<InvalidDataException>(() => w.Write(r1));

            var r2 = Row(1, 0);
            r2.Fields[1] = F64x2(0, 181);
            Expect<InvalidDataException>(() => w.Write(r2));

            var r3 = Row(1, 0);
            r3.Fields[1] = F64x2(double.NaN, 0);
            Expect<InvalidDataException>(() => w.Write(r3));

            var r4 = Row(1, 0);
            r4.Fields[1] = F64x2(45, 180);
            w.Write(r4);
            w.Complete();
            w.Dispose();
        });

        Run("T3c_start_ticks", () =>
        {
            string p = NewPath();
            var w = AswfWriter.Create(p, 4, Meta);

            var r1 = Row(1, 0);
            r1.Fields[5] = I64(long.MinValue);
            Expect<InvalidDataException>(() => w.Write(r1));

            var r2 = Row(1, 0);
            r2.Fields[5] = I64(123);
            w.Write(r2);
            w.Complete();
            w.Dispose();
        });

        Run("T3d_aswf6_field_rules", () =>
        {
            string hdr6 = "{\"kind\":\"export\",\"source\":\"aswf6\"}";
            string p = NewPath();
            var w = AswfWriter.Create(p, 4, hdr6);

            // Row without fields -> InvalidDataException
            Expect<InvalidDataException>(() => w.Write(Row(1, 0)));

            // Valid row with fields 4 and 6
            var r_ok = Row(1, 0);
            r_ok.Fields[4] = new byte[8];
            r_ok.Fields[6] = new byte[20];
            w.Write(r_ok);

            // Invalid: field 2 not allowed in aswf6
            var r_bad = Row(1, 1);
            r_bad.Fields[4] = new byte[8];
            r_bad.Fields[6] = new byte[20];
            r_bad.Fields[2] = F32(1f);
            Expect<InvalidDataException>(() => w.Write(r_bad));

            w.Complete();
            w.Dispose();

            // Native: field 6 not allowed
            string p2 = NewPath();
            var w2 = AswfWriter.Create(p2, 4, Meta);
            var r6 = Row(1, 0);
            r6.Fields[6] = new byte[20];
            Expect<InvalidDataException>(() => w2.Write(r6));
            w2.Dispose();
        });

        Run("T3e_reader_rejects_bad_tlv", () =>
        {
            string p = NewPath();
            var w = AswfWriter.Create(p, 4, Meta);
            var r = Row(1, 0);
            r.Fields[2] = F32(1f);
            w.Write(r);
            w.Complete();
            w.Dispose();

            byte[] oldBytes = System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Concat(new byte[] { 2, 0, 4, 0 }, F32(1f)));
            byte[] newBytes = System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Concat(new byte[] { 2, 0, 4, 0 }, F32(-1f)));
            PatchRow(p, oldBytes, newBytes);

            var rd = AswfReader.Open(p);
            Expect<InvalidDataException>(() => rd.ReadRow(0));
            rd.Dispose();
        });

        Run("T4a_channels_must_be_integer_token", () =>
        {
            string hdr1 = "{\"kind\":\"export\",\"source\":\"native\",\"grids\":{\"1\":{\"channels\":3.0}}}";
            Expect<FormatException>(() => { var w = AswfWriter.Create(NewPath(), 4, hdr1); w.Dispose(); });

            string hdr2 = "{\"kind\":\"export\",\"source\":\"native\",\"grids\":{\"1\":{\"channels\":3e0}}}";
            Expect<FormatException>(() => { var w = AswfWriter.Create(NewPath(), 4, hdr2); w.Dispose(); });
        });

        Run("T4b_integer_channels_still_work_and_public_metadata_stays_double", () =>
        {
            string hdr = "{\"kind\":\"export\",\"source\":\"native\",\"grids\":{\"1\":{\"channels\":3}},\"org.example.n\":5}";
            string p = NewPath();
            var w = AswfWriter.Create(p, 3, hdr);
            var r = Row(1, 0);
            r.Grid = 1;
            r.Counts = new uint[] { 1, 2, 3 };
            w.Write(r);
            w.Complete();
            w.Dispose();

            var rd = AswfReader.Open(p);
            Check(rd.RowCount == 1, "expected 1 row");
            var row = rd.ReadRow(0);
            Check(row.Counts.Length == 3, "expected 3 channels, got " + row.Counts.Length);
            Check(rd.Metadata["org.example.n"] is double, "org.example.n should be double");
            var grids = (IDictionary<string, object>)rd.Metadata["grids"];
            var grid1 = (IDictionary<string, object>)grids["1"];
            Check(grid1["channels"] is double, "channels should be double");
            rd.Dispose();
        });

        string hdr6 = "{\"kind\":\"export\",\"source\":\"aswf6\"}";
        Spectrum Six(uint seq)
        {
            var r = Row(1, seq);
            r.Fields[4] = new byte[8];
            r.Fields[6] = new byte[20];
            return r;
        }

        Run("T5a_aswf6_requires_field4", () =>
        {
            var p = NewPath();
            var w = AswfWriter.Create(p, 4, hdr6);
            var row = Six(0);
            row.Fields.Remove(4);
            Expect<InvalidDataException>(() => w.Write(row));
            w.Write(Six(0));
            w.Complete();
            w.Dispose();
        });
        Run("T5b_aswf6_requires_field6", () =>
        {
            var p = NewPath();
            var w = AswfWriter.Create(p, 4, hdr6);
            var row = Six(0);
            row.Fields.Remove(6);
            Expect<InvalidDataException>(() => w.Write(row));
            w.Write(Six(0));
            w.Complete();
            w.Dispose();
        });
        Run("T5c_aswf6_rejects_gps", () =>
        {
            var p = NewPath();
            var w = AswfWriter.Create(p, 4, hdr6);
            var row = Six(0);
            row.Fields[1] = F64x2(1, 1);
            Expect<InvalidDataException>(() => w.Write(row));
            w.Write(Six(0));
            w.Complete();
            w.Dispose();
        });
        Run("T5d_aswf6_rejects_temperature", () =>
        {
            var p = NewPath();
            var w = AswfWriter.Create(p, 4, hdr6);
            var row = Six(0);
            row.Fields[3] = F32(1f);
            Expect<InvalidDataException>(() => w.Write(row));
            w.Write(Six(0));
            w.Complete();
            w.Dispose();
        });
        Run("T5e_reader_checks_field_set", () =>
        {
            var p = NewPath();
            var w = AswfWriter.Create(p, 4, hdr6);
            var row = Six(0);
            row.Fields[4] = new byte[] { 1, 0, 2, 0, 0, 0, 0, 0 };
            w.Write(row);
            w.Complete();
            w.Dispose();
            PatchRow(p, new byte[] { 4, 0, 8, 0, 1, 0, 2, 0, 0, 0, 0, 0 }, new byte[] { 5, 0, 8, 0, 1, 0, 2, 0, 0, 0, 0, 0 });
            var r = AswfReader.Open(p);
            Expect<InvalidDataException>(() => r.ReadRow(0));
            r.Dispose();
        });
        Run("T5f_temperature_plus_inf_rejected", () =>
        {
            var p = NewPath();
            var w = AswfWriter.Create(p, 4, Meta);
            var row = Row(1, 0);
            row.Fields[3] = F32(float.PositiveInfinity);
            Expect<InvalidDataException>(() => w.Write(row));
            w.Dispose();
        });
        Run("T5g_zero_dose_accepted", () =>
        {
            var p = NewPath();
            var w = AswfWriter.Create(p, 4, Meta);
            var row = Row(1, 0);
            row.Fields[2] = F32(0f);
            w.Write(row);
            w.Complete();
            w.Dispose();
            var r = AswfReader.Open(p);
            r.ReadRow(0);
            r.Dispose();
        });
        Run("T5h_latitude_90_accepted", () =>
        {
            var p = NewPath();
            var w = AswfWriter.Create(p, 4, Meta);
            var row1 = Row(1, 0);
            row1.Fields[1] = F64x2(90, 0);
            w.Write(row1);
            var row2 = Row(1, 1);
            row2.Fields[1] = F64x2(-90, 0);
            w.Write(row2);
            w.Complete();
            w.Dispose();
        });
        Run("T5i_negative_huge_number_is_minus_infinity", () =>
        {
            var hdr = "{\"kind\":\"export\",\"source\":\"native\",\"original\":{\"x\":-1e400}}";
            var p = NewPath();
            var w = AswfWriter.Create(p, 4, hdr);
            w.Write(Row(1, 0));
            w.Complete();
            w.Dispose();
            var r = AswfReader.Open(p);
            var orig = (IDictionary<string, object>)r.Metadata["original"];
            Check(orig["x"] is double d && double.IsNegativeInfinity(d), "x should be negative infinity");
            r.Dispose();
        });
        Run("L1_snapshots_reopen_and_index", () =>
        {
            string p = NewPath();
            using (var w = AswfWriter.CreateLive(p, 4))
            {
                using (var empty = AswfReader.OpenLive(p))
                    Check(empty.RowCount == 0 && !empty.IsComplete, "empty open");
                Expect<IOException>(() => AswfWriter.Recover(p));
                for (uint i = 0; i < 2049; i++) w.Write(Row(5, i));
                using (var first = AswfReader.OpenLive(p))
                using (var second = AswfReader.OpenLive(p))
                {
                    w.Write(Row(5, 2049));
                    w.Complete();
                    Check(!first.IsComplete && first.RowCount == 2049, "fixed snapshot");
                    foreach (uint i in new uint[] {0, 1, 255, 256, 257, 1024, 1791, 2048})
                        Check(second.ReadRow(i).Sequence == i, "random " + i);
                    using (var next = AswfWriter.Resume(p))
                    {
                        Check(next.NextSession == 5 && next.NextSequence == 2050, "identity");
                        Expect<InvalidDataException>(() => next.Write(Row(5, 2)));
                        next.Write(new uint[4], 100);
                        next.Complete();
                    }
                    Check(first.ReadRow(2048).Sequence == 2048, "unchanged old snapshot");
                }
            }
            using (var r = AswfReader.Open(p))
                Check(r.IsComplete && System.Linq.Enumerable.Count(r.ReadAll()) == 2051, "full verification");
            byte[] before = File.ReadAllBytes(p);
            using (var w = AswfWriter.Resume(p)) w.Complete();
            Check(System.Linq.Enumerable.SequenceEqual(before, File.ReadAllBytes(p)), "no-op resume");
        });
        Run("L2_recover_every_cut", () =>
        {
            string p = NewPath();
            long good;
            using (var w = AswfWriter.CreateLive(p, 4))
            {
                for (uint i = 0; i < 256; i++) w.Write(Row(1, i));
                good = new FileInfo(p).Length;
                w.Write(Row(1, 256));
            }
            byte[] bytes = File.ReadAllBytes(p);
            for (int cut = (int)good; cut < bytes.Length; cut++)
            {
                File.WriteAllBytes(p, System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Take(bytes, cut)));
                Expect<InvalidDataException>(() => AswfReader.Open(p));
                using (var r = AswfReader.OpenLive(p))
                    Check(r.RowCount == 256 && r.IncompleteTailBytes == cut - good, "torn tail");
                using (var w = AswfWriter.Recover(p))
                {
                    Expect<InvalidDataException>(() => w.Write(Row(1, 0)));
                    Check(new FileInfo(p).Length == cut, "rejected before trim");
                    w.Write(Row(1, 256));
                    w.Complete();
                }
                using (var r = AswfReader.Open(p)) Check(r.ReadRow(256).Sequence == 256, "retry");
            }
        });
        Run("L3_refuse_corruption_without_truncating", () =>
        {
            string p = NewPath();
            using (var w = AswfWriter.CreateLive(p, 4))
            {
                for (uint i = 0; i < 513; i++) w.Write(Row(1, i));
                w.Complete();
            }
            byte[] bytes = File.ReadAllBytes(p);
            int a = 32 + BitConverter.ToInt32(bytes, 8);
            int lastBlock = (int)BitConverter.ToInt64(bytes, a+48+32);
            foreach (int at in new[] {lastBlock+32+76+45, lastBlock+16, lastBlock+32+10, bytes.Length-1})
            {
                byte[] bad = (byte[])bytes.Clone();
                bad[at] ^= 1;
                File.WriteAllBytes(p, bad);
                Expect<InvalidDataException>(() => AswfWriter.Recover(p));
                Check(System.Linq.Enumerable.SequenceEqual(bad, File.ReadAllBytes(p)), "preserve corruption");
            }
            bytes[a+48+44] ^= 1; // generation 3 fails, fall back to generation 2
            File.WriteAllBytes(p, bytes);
            using (var r = AswfReader.OpenLive(p))
                Check(!r.IsComplete && r.RowCount == 513, "slot fallback");
            bytes[a+44] ^= 1;
            File.WriteAllBytes(p, bytes);
            Expect<InvalidDataException>(() => AswfWriter.Recover(p));
        });
        Run("L4_segment_wrap_and_units", () =>
        {
            string p = NewPath();
            using (var w = AswfWriter.CreateLive(p, 4, Meta.Replace("export", "segment")))
            {
                var a = Row(9, uint.MaxValue);
                a.Fields[8] = Sensor("C");
                w.Write(a);
                w.Complete();
            }
            using (var w = AswfWriter.Resume(p))
            {
                Check(w.NextSequence == 0, "wrap");
                Expect<InvalidDataException>(() => w.Write(Row(9, 1)));
                Expect<InvalidDataException>(() => w.Write(Row(10, 0)));
                var b = Row(9, 0);
                b.Fields[8] = Sensor("K");
                Expect<InvalidDataException>(() => w.Write(b));
                b.Fields[8] = Sensor("C");
                w.Write(b);
                w.Complete();
            }
        });
        Run("L5_inflated_size_is_not_a_torn_row", () =>
        {
            string p = NewPath();
            using (var w = AswfWriter.CreateLive(p, 4))
            {
                w.Write(Row(1, 0));
                w.Write(Row(1, 1));
            }
            byte[] data = File.ReadAllBytes(p);
            int start = 32 + BitConverter.ToInt32(data, 8) + 96 + 32;
            BitConverter.GetBytes(9000).CopyTo(data, start + 4);
            File.WriteAllBytes(p, data);
            Expect<InvalidDataException>(() => AswfWriter.Recover(p));
            Check(System.Linq.Enumerable.SequenceEqual(data, File.ReadAllBytes(p)), "ambiguous tail");
        });
        Run("L6_multisession_old_snapshot_and_baseline", () =>
        {
            string p = NewPath();
            using (var w = AswfWriter.CreateLiveWithDoubleBaseline(p, 4, Meta.Replace("export", "stitched"),
                                                                   new double[] {1.5, 0, 0, 0}))
            {
                w.Write(Row(7, 42));
                w.Complete();
            }
            using (var old = AswfReader.Open(p))
            {
                using (var w = AswfWriter.Resume(p))
                {
                    w.Write(new Spectrum { Session = 8, Sequence = 42, Grid = 255,
                                           Calibration = new double[] {0, 2}, Counts = new uint[] {7} });
                    w.Complete();
                }
                Check(old.RowCount == 1 && old.ReadRow(0).Counts.Length == 4, "old reader");
            }
            using (var r = AswfReader.Open(p))
                Check(r.RowCount == 2 && r.ReadRow(1).Calibration[1] == 2 && r.BaselineF64[0] == 1.5, "baseline");
        });
        Run("L7_torn_checkpoint_either_slot", () =>
        {
            foreach (int count in new[] { 1, 257 })
            {
                string p = NewPath();
                byte[] before;
                using (var w = AswfWriter.CreateLive(p, 4))
                {
                    for (int i = 0; i < count; ++i) w.Write(Row(1, (uint)i));
                    using (var peer = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        using (var input = new BinaryReader(peer))
                            before = input.ReadBytes((int)peer.Length);
                    }
                    w.Complete();
                }
                byte[] after = File.ReadAllBytes(p);
                int oldLength = before.Length;
                Array.Resize(ref before, after.Length);
                Buffer.BlockCopy(after, oldLength, before, oldLength, after.Length - oldLength);
                int active = 32 + BitConverter.ToInt32(after, 8) + (count == 1 ? 48 : 0);
                for (int cut = 0; cut <= 48; ++cut)
                {
                    Buffer.BlockCopy(after, active, before, active, cut);
                    File.WriteAllBytes(p, before);
                    using (var r = AswfReader.OpenLive(p))
                    {
                        Check(r.RowCount == (ulong)count && r.ReadRow((ulong)count-1).Sequence == count-1,
                              "lost complete rows");
                        if (cut == 48) Check(r.IsComplete, "missed closed state");
                    }
                    using (var w = AswfWriter.Recover(p)) w.Complete();
                    using (var r = AswfReader.Open(p)) Check(r.RowCount == (ulong)count, "repair count");
                }
            }
        });
        Run("L8_repeat_reopen_keeps_reader_snapshots", () =>
        {
            string p = NewPath();
            using (var w = AswfWriter.CreateLive(p, 4)) w.Complete();
            for (int i = 0; i < 8; ++i)
            {
                using (var old = AswfReader.OpenLive(p))
                using (var w = AswfWriter.Resume(p))
                {
                    w.Write(Row(1, (uint)i));
                    using (var next = AswfReader.OpenLive(p))
                        Check(!next.IsComplete && next.RowCount == (ulong)i + 1, "growth after close");
                    Check(old.IsComplete && old.RowCount == (ulong)i, "old generation");
                    Expect<IOException>(() => AswfWriter.Resume(p));
                    w.Complete();
                }
            }
        });
        Run("L9_fast_resume_keeps_old_ids_and_units", () =>
        {
            string p = NewPath();
            using (var w = AswfWriter.CreateLive(p, 4))
            {
                var old = Row(17, 128);
                old.Fields[8] = Sensor("C");
                w.Write(old);
                for (uint i = 0; i < 512; i++) w.Write(Row(5, i));
                w.Complete();
            }
            byte[] before = File.ReadAllBytes(p);
            using (var w = AswfWriter.Resume(p))
            {
                Expect<InvalidDataException>(() => w.Write(Row(17, 128)));
                var rejected = Row(5, 512);
                rejected.Fields[8] = Sensor("K");
                Expect<InvalidDataException>(() => w.Write(rejected));
                w.Complete();
            }
            Check(System.Linq.Enumerable.SequenceEqual(before, File.ReadAllBytes(p)), "rejected before OPEN");
            int d = 32 + BitConverter.ToInt32(before, 8) + 96;
            before[d + 32 + 44] ^= 1;
            File.WriteAllBytes(p, before);
            using (var w = AswfWriter.Resume(p))
                Check(w.NextSequence == 512, "unexpected full scan");
            using (var r = AswfReader.Open(p))
                Expect<InvalidDataException>(() => System.Linq.Enumerable.Count(r.ReadAll()));
            using (var w = AswfWriter.Recover(p))
            {
                Check(w.NextSequence == 512, "unexpected historical recovery scan");
                Expect<InvalidDataException>(() => w.Write(Row(17, 128)));
                var rejected = Row(5, 512);
                rejected.Fields[8] = Sensor("K");
                Expect<InvalidDataException>(() => w.Write(rejected));
            }
            Check(System.Linq.Enumerable.SequenceEqual(before, File.ReadAllBytes(p)), "changed damaged bytes");
        });
        Run("L10_interrupted_state_at_every_byte", () =>
        {
            string p = NewPath();
            int end;
            using (var w = AswfWriter.CreateLive(p, 4))
            {
                w.Write(Row(4, 17));
                end = (int)new FileInfo(p).Length;
                w.Complete();
            }
            byte[] file = File.ReadAllBytes(p);
            int a = 32 + BitConverter.ToInt32(file, 8);
            Array.Clear(file, a+48, 48); // no CLOSED publication
            for (int stop = end; stop <= file.Length; ++stop)
            {
                File.WriteAllBytes(p, System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Take(file, stop)));
                using (var r = AswfReader.OpenLive(p))
                    Check(r.RowCount == 1 && !r.IsComplete && r.IncompleteTailBytes == stop - end, "state prefix");
                using (var w = AswfWriter.Recover(p)) w.Complete();
                using (var r = AswfReader.Open(p))
                    Check(System.Linq.Enumerable.Count(r.ReadAll()) == 1, "recovered trailer");
            }
            file[file.Length-1] ^= 1;
            File.WriteAllBytes(p, file);
            Expect<InvalidDataException>(() => AswfWriter.Recover(p));
            Check(System.Linq.Enumerable.SequenceEqual(file, File.ReadAllBytes(p)), "invalid state removed");
        });
        Run("L11_closed_state_corruption", () =>
        {
            string p = NewPath();
            using (var w = AswfWriter.CreateLive(p, 4))
            {
                for (uint i = 0; i < 513; ++i) w.Write(Row(8, i));
                w.Complete();
            }
            byte[] file = File.ReadAllBytes(p);
            int state = file.Length - 76;
            foreach (int i in new[] {0, 4, 8, 12, 20, 28, 36, 44, 48, 52, 56, 60, 64, 68})
            {
                byte[] bad = (byte[])file.Clone();
                bad[state+i] ^= 1;
                Format.U32(bad, bad.Length-4, Format.Crc(bad, state, 72));
                File.WriteAllBytes(p, bad);
                Expect<InvalidDataException>(() => AswfWriter.Resume(p));
                Expect<InvalidDataException>(() => AswfWriter.Recover(p));
                Check(System.Linq.Enumerable.SequenceEqual(bad, File.ReadAllBytes(p)), "state modified");
            }
        });
        Run("L12_checkpoint_difference_and_historical_units", () =>
        {
            string p = NewPath();
            using (var w = AswfWriter.CreateLive(p, 4))
            {
                var old = Row(17, 100);
                old.Fields[8] = Sensor("C");
                w.Write(old);
                for (uint i = 1; i < 769; ++i) w.Write(Row(5, i));
            }
            byte[] data = File.ReadAllBytes(p);
            int slots = 32 + BitConverter.ToInt32(data, 8);
            int end = (int)BitConverter.ToInt64(data, slots+48+24);
            int diff = (int)BitConverter.ToInt64(data, slots+48+32) + 32;
            int length = BitConverter.ToInt32(data, diff+4);
            Check(Encoding.ASCII.GetString(data, diff, 4) == "DIF7", "missing compact state");
            Check(Encoding.ASCII.GetString(data, end+32, 4) == "DIF7", "missing second difference");
            Check(BitConverter.ToInt64(data, diff+60) == BitConverter.ToInt64(data, end+32+60),
                  "difference chain");
            foreach (int i in new[] {8, 12, 60, 68, 72, length-8})
            {
                byte[] bad = (byte[])data.Clone();
                bad[diff+i] ^= 1;
                Format.U32(bad, diff+length-4, Format.Crc(bad, diff, length-4));
                File.WriteAllBytes(p, bad);
                Expect<InvalidDataException>(() => AswfWriter.Recover(p));
                Check(System.Linq.Enumerable.SequenceEqual(bad, File.ReadAllBytes(p)), "bad diff truncated");
            }
            for (int cut = end+32; cut < data.Length; ++cut)
            {
                var prefix = new byte[cut];
                Buffer.BlockCopy(data, 0, prefix, 0, cut);
                File.WriteAllBytes(p, prefix);
                using (var w = AswfWriter.Recover(p))
                    Check(w.RowCount == 768 && w.IncompleteTailBytes == cut-end, "torn compact block");
            }
            data[slots+48+44] ^= 1;
            File.WriteAllBytes(p, data);
            using (var w = AswfWriter.Recover(p))
            {
                Check(w.RowCount == 769 && w.NextSequence == 769, "missing post-checkpoint rows");
                Expect<InvalidDataException>(() => w.Write(Row(17, 100)));
                var wrong = Row(5, 769);
                wrong.Fields[8] = Sensor("K");
                Expect<InvalidDataException>(() => w.Write(wrong));
                Check(new FileInfo(p).Length == data.Length, "premature repair");
                w.Write(Row(5, 769));
            }
            using (var w = AswfWriter.Recover(p))
            {
                Check(w.RowCount == 770, "second crash");
                w.Complete();
            }
            using (var r = AswfReader.Open(p))
                Check(System.Linq.Enumerable.Count(r.ReadAll()) == 770, "restored compact state");
        });
        Run("C1_crc_vectors_and_incremental", () =>
        {
            var bytes = Encoding.ASCII.GetBytes("x123456789y");
            var crc = new Format.Crc32();
            Check(crc.Value == 0 && Format.Crc(bytes, 2, 0) == 0, "empty CRC");
            crc.Add(bytes, 1, 3);
            crc.Add(bytes, 4, 0);
            crc.Add(bytes, 4, 6);
            Check(crc.Value == 0xcbf43926U && Format.Crc(bytes, 1, 9) == crc.Value, "CRC-32/ISO-HDLC");
        });

        Run("C2_g64_canonical_groups_and_reuse", () =>
        {
            var encoder = new Format.RowEncoder();
            byte code;
            int size;
            var raw = new uint[515];
            for (int i = 0; i < raw.Length; i++) raw[i] = uint.MaxValue;
            var large = encoder.Encode(raw, 0, out code, out size);
            Check(code == 4 && size == 48 + raw.Length * 4, "dense RAW32");
            var counts = new uint[515];
            uint[] values = { 1, 3, 15, 255, 65535, uint.MaxValue };
            var expected = new List<byte>();
            for (int group = 0; group < values.Length; ++group)
            {
                int width = 1 << group;
                expected.Add((byte)width);
                for (int j = 0; j < 64; ++j) counts[group * 64 + j] = values[group];
                for (int j = 0; j < 8 * width; ++j) expected.Add(255);
            }
            counts[384] = 1; counts[387] = 2; counts[391] = 3; counts[447] = 0x12345678;
            counts[512] = counts[514] = 1;
            expected.AddRange(new byte[] { 132, 0, 67, 135, 255, 0x78, 0x56, 0x34, 0x12, 0, 1, 5 });
            var packed = encoder.Encode(counts, 0, out code, out size);
            Check(ReferenceEquals(large, packed), "row buffer was not reused");
            Check(code == 64 && size == 48 + expected.Count, "G64 size");
            for (int i = 0; i < expected.Count; i++)
                Check(packed[44+i] == expected[i], "G64 byte " + i);
            var tie = encoder.Encode(new uint[] { 1, 0 }, 0, out code, out size);
            Check(code == 1 && size == 50 && tie[44] == 1 && tie[45] == 0, "RAW wins row tie");
            var groupTie = encoder.Encode(new uint[] { 1, 0, 0 }, 0, out code, out size);
            Check(code == 64 && groupTie[44] == 1 && groupTie[45] == 1, "bits win group tie");
            encoder.Encode(new uint[65], 0, out code, out size);
            Check(code == 0 && size == 48, "empty payload");
        });

        Run("C3_direct_G64_overview", () =>
        {
            // Different patterns in each lane catch a swapped bit order, even
            // when the sum of an entire group would remain unchanged.
            const int n = 1024;
            var counts = new uint[n];
            uint[] masks = { 1, 3, 15, 255, 65535, uint.MaxValue };
            for (int group = 0; group < masks.Length; group++)
                for (int j = 0; j < 64; j++)
                    counts[group * 64 + j] = masks[group] - (uint)j % (masks[group] / 2 + 1);
            for (int j = 0; j < 64; j++) counts[j] = (uint)((j * 17 + j / 3) & 1);
            counts[384] = 1; counts[387] = 2; counts[391] = 3; counts[447] = uint.MaxValue;
            string p = NewPath();
            using (var w = AswfWriter.CreateLive(p, n))
            {
                w.Write(counts, 1000000);
                w.Write(counts, 0);
                w.Write(Enumerable.Repeat(uint.MaxValue, n).ToArray(), 1000000);
                w.Write(new uint[n], 1000000);
                w.Write(counts, 1000000);
                w.Complete();
            }
            using (var reader = AswfReader.OpenLive(p))
            {
                var totals = new AswfReader.G64Sum(new long[n]);
                foreach (var row in reader.ReadSliceCore(0, 5, new uint[n], totals))
                {
                    bool direct = row.Index == 0 || row.Index == 4;
                    Check(totals.Added == direct, "wrong accumulation mode");
                    if (direct) Check(row.Code == 64 && row.Counts.Length == 0, "expanded G64");
                    else Check(row.Counts.SequenceEqual(reader.ReadRow(row.Index).Counts), "fallback counts");
                }
                Check(totals.Counts.SequenceEqual(counts.Select(v => 2L * v)), "direct G64 sums");
                Check(reader.ReadRow(4).Counts.SequenceEqual(counts), "public G64 counts");
                totals.Counts[447] = long.MaxValue;
                Expect<OverflowException>(() => reader.ReadSliceCore(0, 1, new uint[n], totals).First());
            }
        });

        Run("C3_direct_G64_peaks", () =>
        {
            // Alternating zero lanes and a sparse escape exercise all packed
            // widths. The largest count need not have the largest rate.
            const int n = 1024;
            uint[] masks = { 1, 3, 15, 255, 65535, uint.MaxValue };
            var counts = new uint[n];
            for (int group = 0; group < masks.Length; group++)
                for (int j = 0; j < 64; ++j)
                    // Keep the 32-bit group dense enough to select packed rather than sparse encoding.
                    if (masks[group] == uint.MaxValue || j % 3 != 0)
                        counts[group * 64 + j] = masks[group] - (uint)j % masks[group];
            counts[384] = 1; counts[387] = 2; counts[391] = 3; counts[447] = uint.MaxValue;
            string p = NewPath();
            using (var w = AswfWriter.CreateLive(p, n))
            {
                w.Write(counts, 333333);
                w.Write(counts, 0);
                w.Write(new uint[n], 500000);
                w.Write(Enumerable.Repeat(uint.MaxValue, n).ToArray(), 1000000);
                counts[384] = 2;
                counts[387] = 19;
                w.Write(counts, 1000001);
                w.Complete();
            }
            Expect<ArgumentException>(() => new AswfReader.G64Sum(new long[n], new float[n - 1]));
            using (var reader = AswfReader.OpenLive(p))
            {
                var direct = new AswfReader.G64Sum(new long[n], new float[n]);
                var sums = new long[n];
                var peaks = new float[n];
                foreach (var row in reader.ReadSliceCore(0, 5, new uint[n], direct))
                {
                    var full = reader.ReadRow(row.Index);
                    bool added = row.Index == 0 || row.Index == 4;
                    Check(direct.Added == added, "wrong peak accumulation mode");
                    if (added)
                    {
                        Check(row.Code == 64 && row.Counts.Length == 0, "expanded peak row");
                        for (int i = 0; i < n; ++i)
                        {
                            sums[i] += full.Counts[i];
                            float rate = (float)((long)full.Counts[i] / (full.DurationUs / 1000000.0));
                            peaks[i] = Math.Max(peaks[i], rate);
                        }
                    }
                    else Check(row.Counts.SequenceEqual(full.Counts), "peak fallback counts");
                    Check(direct.Counts.SequenceEqual(sums) && direct.Peaks.SequenceEqual(peaks), "G64 peak mismatch");
                }
                direct.Counts[447] = long.MaxValue;
                Expect<OverflowException>(() => reader.ReadSliceCore(0, 1, new uint[n], direct).First());
            }
        });

        Run("direct_G64_grouped_peaks", () =>
        {
            const int n = 1024;
            var counts = new uint[n];
            uint[] masks = { 1, 3, 15, 255, 65535, uint.MaxValue };
            for (int g = 0; g < masks.Length; g++)
                for (int j = 0; j < 64; j++)
                    counts[g * 64 + j] = masks[g] - (uint)j % (masks[g] / 2 + 1);
            counts[384] = 1; counts[387] = 2; counts[391] = 3; counts[447] = uint.MaxValue;
            counts[n - 2] = 9; counts[n - 1] = uint.MaxValue;
            string p = NewPath();
            using (var w = AswfWriter.CreateLive(p, n))
            {
                w.Write(counts, 333333);
                counts[384] = 25; counts[387] = 0; counts[391] = 0;
                counts[n - 1] = 0;
                w.Write(counts, 1000001);
                w.Write(counts, 0);
                w.Write(Enumerable.Repeat(uint.MaxValue, n).ToArray(), 1000000);
                w.Complete();
            }
            Expect<ArgumentException>(() => new AswfReader.G64Sum(new long[n], new float[300], false, n));
            Expect<ArgumentException>(() => new AswfReader.G64Sum(new long[n], new float[8], false, n));
            using (var reader = AswfReader.OpenLive(p))
            foreach (int group in new[] { 2, 4, 8, 16, 32, 64 })
            foreach (int limit in new[] { n, n - 1 })
            {
                var direct = new AswfReader.G64Sum(new long[n], new float[n / group], false, limit);
                var sums = new long[n];
                var peaks = new float[n / group];
                foreach (var row in reader.VerifyLive(new LiveIdentities(), new SensorUnits(), 0, new uint[n], direct))
                {
                    var full = reader.ReadRow(row.Index);
                    Check(direct.Added == (row.Index < 2), "grouped fallback");
                    if (!direct.Added)
                    {
                        Check(row.Counts.SequenceEqual(full.Counts), "grouped fallback counts");
                        continue;
                    }
                    for (int i = 0; i < n; i++) sums[i] += full.Counts[i];
                    for (int i = 0; i < n; i += group)
                    {
                        long total = 0;
                        for (int j = i; j < Math.Min(i + group, limit); j++) total += full.Counts[j];
                        float rate = (float)(total / (full.DurationUs / 1000000.0));
                        peaks[i / group] = Math.Max(peaks[i / group], rate);
                    }
                    Check(direct.Counts.SequenceEqual(sums) && direct.Peaks.SequenceEqual(peaks), "grouped peaks");
                }
                direct.Counts[n - 1] = long.MaxValue;
                Expect<OverflowException>(() => reader.ReadSliceCore(0, 1, new uint[n], direct).First());
            }
        });

        Run("mask31_verified_peak_batches", () =>
        {
            const int n = 1024, count = 573;
            uint[] masks = { 1, 3, 15, 255, 65535, uint.MaxValue };
            string p = NewPath();
            void Write(AswfWriter w, int first, int stop)
            {
                for (int i = first; i < stop; i++)
                {
                    var r = Row(1, (uint)i);
                    r.DurationUs = i == 530 ? 0UL : i < 512 || i % 3 == 0 ? 333333UL : 1000001UL;
                    var a = r.Counts = new uint[n];
                    for (int g = 0; g < masks.Length; g++)
                        for (int j = 0; j < 64; j++)
                            a[g * 64 + j] = g == 3 && i < 256 ? 255 : (uint)(i + 17 * j) & masks[g];
                    a[319] = 65535; a[383] = uint.MaxValue;
                    a[384] = 1; a[387] = 2; a[391] = 3; a[447] = uint.MaxValue;
                    if (i == 259) r.Fields[2] = F32(12.5f);
                    if (i == 531) r.Counts = Enumerable.Repeat(uint.MaxValue, n).ToArray();
                    w.Write(r);
                }
                w.Complete();
            }
            using (var w = AswfWriter.CreateAppendOnly(p, n, Meta)) Write(w, 0, 259);
            using (var w = AswfWriter.Resume(p)) Write(w, 259, count);
            LiveLayout.ReadSnapshot snapshot;
            using (var reader = AswfReader.OpenLive(p)) snapshot = new LiveLayout.ReadSnapshot(reader.live);
            AswfReader Cursor() => new AswfReader(new ShortReads(p), true, snapshot: snapshot);
            AswfReader.G64Sum Sum() => new AswfReader.G64Sum(new long[n], new float[n], true);
            using (var reader = Cursor())
            {
                var sum = Sum();
                var totals = new long[n];
                var peaks = new float[n];
                int seen = 0;
                foreach (var row in reader.ReadSliceCore(0, count, new uint[n], sum))
                {
                    var full = reader.ReadRow(row.Index);
                    if (row.Index == 255) Check(sum.Counts[192] == 0, "no packed batch");
                    Check(row.Index == (ulong)seen++ && row.Fields.Count == full.Fields.Count, "stale row");
                    Check(sum.Added == (full.Code == 64 && full.DurationUs != 0), "wrong accumulation mode");
                    if (!sum.Added)
                    {
                        Check(row.Counts.SequenceEqual(full.Counts), "bad fallback");
                        continue;
                    }
                    for (int j = 0; j < n; j++)
                    {
                        totals[j] += full.Counts[j];
                        float rate = (float)((long)full.Counts[j] / (full.DurationUs / 1000000.0));
                        peaks[j] = Math.Max(peaks[j], rate);
                    }
                    if (row.Index == 517) sum.Batch.Flush();
                }
                sum.Batch.Flush();
                sum.Batch.Flush();
                Check(seen == count && sum.Counts.SequenceEqual(totals) && sum.Peaks.SequenceEqual(peaks),
                    "batch differs from full decode");
                var overflow = Sum();
                overflow.Counts[192] = long.MaxValue;
                reader.ReadSliceCore(0, 1, new uint[n], overflow).First();
                Expect<OverflowException>(() => overflow.Batch.Flush());
            }
            byte[] good = File.ReadAllBytes(p);
            int block = Enumerable.Range(0, good.Length - 32).First(i =>
                Format.R32(good, i) == 0x374b4c42 && Format.R64(good, i + 4) == 1);
            int rowAt = Enumerable.Range(block, good.Length - block - 16).First(i =>
                Format.R32(good, i) == Format.RowMagic(7) && Format.R64(good, i + 8) == 256);
            foreach (int at in new[] { block + 28, rowAt - 1, rowAt + 44 })
            {
                byte[] bad = (byte[])good.Clone();
                bad[at] ^= 1;
                File.WriteAllBytes(p, bad);
                using (var reader = Cursor())
                    Expect<InvalidDataException>(() => reader.ReadSliceCore(0, count, new uint[n], Sum()).Count());
            }
        });

        Run("C3_packed_G64_peak_bytes", () =>
        {
            // Exercise every possible first and last byte at each packed width.
            // Dense middle lanes force the writer to select 1, 2 and 4 bits.
            const int n = 3 * 64;
            string p = NewPath();
            using (var w = AswfWriter.CreateLive(p, n))
            {
                var counts = new uint[n];
                for (int value = 0; value < 256; value++)
                {
                    for (int group = 0; group < 3; group++)
                    {
                        int bits = 1 << group, lanes = 8 / bits, mask = (1 << bits) - 1;
                        for (int i = 0; i < 64; i++)
                        {
                            int packed = i < lanes ? value : i >= 64 - lanes ? 255 - value : 255;
                            counts[64 * group + i] = (uint)((packed >> (bits * (i % lanes))) & mask);
                        }
                    }
                    w.Write(counts, (ulong)(333333 + value));
                }
                w.Complete();
            }
            using (var reader = AswfReader.OpenLive(p))
            {
                var direct = new AswfReader.G64Sum(new long[n], new float[n]);
                var sums = new long[n];
                int seen = 0;
                foreach (var row in reader.ReadSliceCore(0, 256, new uint[n], direct))
                {
                    Check(direct.Added && row.Code == 64, "packed peak row bypassed");
                    var full = reader.ReadRow(row.Index);
                    for (int i = 0; i < n; i++)
                    {
                        sums[i] += full.Counts[i];
                        float rate = (float)((long)full.Counts[i] / (full.DurationUs / 1000000.0));
                        Check(direct.Counts[i] == sums[i] && direct.Peaks[i] == rate, "packed peak lane");
                    }
                    // Make every subsequent byte observable, even after a larger peak.
                    Array.Clear(direct.Peaks, 0, n);
                    seen++;
                }
                Check(seen == 256, "missing packed peak rows");
                direct.Counts[n - 1] = long.MaxValue;
                Expect<OverflowException>(() => reader.ReadSliceCore(0, 1, new uint[n], direct).First());
            }
        });

        Run("C3_alternating_payloads_and_fields", () =>
        {
            foreach (bool live in new[] { false, true })
            {
                string p = NewPath();
                using (var w = live ? AswfWriter.CreateLive(p, 65) : AswfWriter.Create(p, 65))
                {
                    for (uint i = 0; i < 259; i++)
                    {
                        var r = Row(1, i);
                        r.Counts = new uint[65];
                        if (i % 3 == 0)
                        {
                            for (int j = 0; j < 65; j++) r.Counts[j] = 65535;
                            r.Fields[8] = Sensor("C");
                        }
                        if (i % 3 == 1) r.Counts[64] = 1;
                        w.Write(r);
                    }
                    w.Complete();
                }
                using (var reader = AswfReader.Open(p))
                {
                    int i = 0;
                    foreach (var r in reader.ReadAll())
                    {
                        Check(r.Code == (i % 3 == 0 ? 2 : i % 3 == 1 ? 64 : 0), "row codec");
                        Check(r.Fields.ContainsKey(8) == (i % 3 == 0), "row fields");
                        for (int j = 0; j < 65; j++)
                            Check(r.Counts[j] == (i % 3 == 0 ? 65535 : i % 3 == 1 && j == 64 ? 1 : 0), "counts");
                        i++;
                    }
                    Check(i == 259, "row count");
                }
            }
        });

        Run("C4_crc_unaligned_slices_and_tails", () =>
        {
            var bytes = new byte[1032];
            new Random(17).NextBytes(bytes);
            for (int start = 0; start < 8; ++start)
            {
                uint c = uint.MaxValue;
                for (int i = 0; i < 1024; ++i)
                {
                    c ^= bytes[start+i];
                    for (int bit = 0; bit < 8; ++bit)
                        c = (c >> 1) ^ ((c & 1) == 0 ? 0 : 0xedb88320U);
                    if (i > 33 && i < 1016) continue;
                    int split = i / 2;
                    var crc = new Format.Crc32();
                    crc.Add(bytes, start, split);
                    crc.Add(bytes, start + split, i + 1 - split);
                    Check(crc.Value == ~c && Format.Crc(bytes, start, i + 1) == ~c, "CRC slice");
                }
            }
        });

        Run("C5_sparse_positions_and_partial_packed_groups", () =>
        {
            string p = NewPath();
            var expected = new List<uint[]>();
            using (var w = AswfWriter.CreateLive(p, 1))
            {
                for (int tail = 1; tail <= 64; ++tail)
                {
                    foreach (uint max in new uint[] { 1, 3, 15, 255, 65535, uint.MaxValue })
                    {
                        var a = new uint[256 + tail];
                        for (int j = 0; j < 8; ++j) a[j*9] = (uint)j + 1;
                        for (int j = 0; j < 9; ++j) a[64 + j*7] = 65536U + (uint)j;
                        for (int j = 0; j < tail; ++j) a[256+j] = max - (uint)(j % 2);
                        expected.Add(a);
                        var row = new Spectrum { Grid = 255, Calibration = new double[0],
                            Sequence = w.NextSequence, Session = 1, Counts = a };
                        w.Write(row);
                        Check(row.Code == 64, "expected G64");
                    }
                }
                w.Complete();
            }
            using (var reader = AswfReader.Open(p))
            {
                int i = 0;
                foreach (var r in reader.ReadAll())
                    Check(System.Linq.Enumerable.SequenceEqual(expected[i++], r.Counts), "group mismatch");
                Check(i == expected.Count, "missing row");
            }
        });

        Run("C6_short_reads_interleaved_slices_and_writer_retry", () =>
        {
            string p = NewPath();
            using (var w = AswfWriter.CreateLive(p, 1024, "{\"kind\":\"export\",\"source\":\"native\",\"calibration\":[0,3]}"))
            {
                var a = new uint[1024];
                for (int i = 0; i < 260; ++i)
                {
                    if (i == 255) Expect<ArgumentException>(() => w.Write(new uint[1], 1000));
                    for (int j = 0; j < a.Length; ++j) a[j] = i % 2 == 0 ? uint.MaxValue : 0;
                    a[0] = (uint)i;
                    w.Write(a, (ulong)i + 1, i);
                }
                w.Complete();
            }
            using (var reader = new AswfReader(new ShortReads(p), false))
            using (var it = reader.ReadSlice(253, 260).GetEnumerator())
            {
                var old = reader.ReadRow(2);
                for (uint i = 253; i < 260; ++i)
                {
                    Check(it.MoveNext(), "short slice");
                    var r = it.Current;
                    Check(reader.ReadRow(1).Counts[0] == 1, "interleaved read");
                    Check(r.Sequence == i && r.EndTicks == i && r.DurationUs == i + 1 &&
                          r.Counts[0] == i && r.Counts[1023] == (i % 2 == 0 ? uint.MaxValue : 0) &&
                          r.Calibration[1] == 3, "overwritten row");
                    r.Calibration[1] = 99;
                }
                Check(!it.MoveNext() && old.Counts[0] == 2 && old.Calibration[1] == 3, "aliased row");
            }
            byte[] data = File.ReadAllBytes(p);
            int first = 32 + (int)Format.R32(data, 8) + 96 + 32;
            data[first + 8] ^= 1;
            File.WriteAllBytes(p, data);
            using (var reader = AswfReader.Open(p))
                Expect<InvalidDataException>(() => reader.ReadRow(1));
        });

        Run("append_only_resume_slices_and_default", () =>
        {
            string p = NewPath();
            using (var w = AswfWriter.CreateLive(p, 4)) { w.Complete(); }
            using (var f = AswfReader.Open(p)) Check(f.Mask == 15, "changed default");
            p = NewPath();
            using (var w = AswfWriter.CreateAppendOnly(p, 4))
            {
                w.Write(Row(7, uint.MaxValue - 4));
                w.Complete();
            }
            foreach (int end in new[] { 255, 256, 257, 512, 520, 769 })
            {
                var prefix = File.ReadAllBytes(p);
                using (var w = AswfWriter.Resume(p))
                {
                    Expect<IOException>(() => AswfWriter.Resume(p).Dispose());
                    Expect<InvalidDataException>(() => w.Write(Row(8, 0)));
                    using (var view = new BinaryReader(File.Open(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)))
                        Check(view.BaseStream.Length == prefix.Length && prefix.SequenceEqual(view.ReadBytes(prefix.Length)),
                              "rejected row changed file");
                    while (w.RowCount < (ulong)end) w.Write(new uint[4], 100);
                    w.Complete();
                }
                Check(prefix.SequenceEqual(File.ReadAllBytes(p).Take(prefix.Length)), "prefix changed");
                using (var f = AswfReader.Open(p))
                {
                    Check(f.Mask == 31 && f.ReadAll().Count() == end && f.ConfirmedRowCount == (ulong)end, "count");
                    Check(f.ReadSlice(1, (ulong)end).Last().Sequence == (uint)(end-6), "wrong sequence");
                }
            }
            var before = File.ReadAllBytes(p);
            using (var w = AswfWriter.Resume(p)) w.Complete();
            Check(before.SequenceEqual(File.ReadAllBytes(p)), "duplicate close");
            using (var f = AswfReader.Open(p))
            {
                string copy = NewPath();
                using (var w = AswfWriter.CreateLike(copy, f)) w.Complete();
                using (var empty = AswfReader.Open(copy))
                    Check(empty.Mask == 31 && !Equals(empty.Metadata["record_id"], f.Metadata["record_id"]), "record id");
                Expect<InvalidDataException>(() => AswfWriter.Resume(copy).Dispose());
            }
        });

        Run("append_only_damage_and_recovery", () =>
        {
            string p = NewPath();
            using (var w = AswfWriter.CreateAppendOnly(p, 4))
            {
                for (int i = 0; i < 256; i++) w.Write(new uint[4], 1);
                using (var f = AswfReader.OpenLive(p))
                    Check(f.ConfirmedRowCount == 256 && !f.IsComplete, "open publication");
                w.Complete();
            }
            byte[] good = File.ReadAllBytes(p);
            int open = good.Length - 48 - 76 - 48;
            int start = 32 + (int)Format.R32(good, 8);
            foreach (int at in new[] { start, start + 48, start + 96, start + 128, open, open + 48, good.Length - 48 })
            {
                var bad = (byte[])good.Clone();
                bad[at + 8] ^= 1;
                if (at == open || at == good.Length - 48)
                    Format.U32(bad, at+44, Format.Crc(bad, at, 44));
                File.WriteAllBytes(p, bad);
                Expect<InvalidDataException>(() => AswfWriter.Resume(p).Dispose());
                Expect<InvalidDataException>(() => AswfWriter.Recover(p).Dispose());
                Check(bad.SequenceEqual(File.ReadAllBytes(p)), "modified damaged file");
            }
            foreach (int cut in new[] { open, open+1, open+47, open+48, open+49, good.Length-48, good.Length-1 })
            {
                File.WriteAllBytes(p, good.Take(cut).ToArray());
                using (var w = AswfWriter.Recover(p)) w.Complete();
                Check(good.SequenceEqual(File.ReadAllBytes(p)), "noncanonical repair");
            }
            File.WriteAllBytes(p, good.Take(open).ToArray());
            using (var w = AswfWriter.Recover(p)) { w.Write(new uint[4], 1); w.Complete(); }
            using (var f = AswfReader.Open(p)) Check(f.ReadAll().Count() == 257, "missing checkpoint on append");
        });

        Run("append_only_parallel_validation", () =>
        {
            string p = NewPath();
            const int count = 1301;
            void Write(AswfWriter w, int first, int end)
            {
                for (int i = first; i < end; i++)
                {
                    var r = Row(1, (uint)i);
                    r.Counts = new uint[128];
                    r.Counts[1] = 123;
                    if (i == 300 || i == 1025) r.Fields[8] = Sensor("C");
                    if (i == 800)
                    {
                        r.Grid = 255;
                        r.Calibration = new double[] { 0, 1 };
                    }
                    w.Write(r);
                }
                w.Complete();
            }
            using (var w = AswfWriter.CreateAppendOnly(p, 128, Meta)) Write(w, 0, 513);
            using (var w = AswfWriter.Resume(p)) Write(w, 513, count);
            byte[] good = File.ReadAllBytes(p);
            int Offset(int index) => Enumerable.Range(0, good.Length - 16).First(at =>
                Format.R32(good, at) == Format.RowMagic(7) && Format.R64(good, at + 8) == (ulong)index);
            int Compare(byte[] data, int rows, bool ambiguous, int workers = 3)
            {
                File.WriteAllBytes(p, data);
                int steps = 0;
                using (var expected = AswfReader.OpenLive(p))
                using (var actual = new AswfReader(new ShortReads(p), true, checkCancellation: () => steps++,
                    validationWorkers: workers))
                {
                    Check(expected.RowCount == (ulong)rows && expected.HasAmbiguousTail == ambiguous &&
                        expected.IsComplete == actual.IsComplete && expected.RowCount == actual.RowCount &&
                        expected.ConfirmedRowCount == actual.ConfirmedRowCount &&
                        expected.TailOffset == actual.TailOffset && expected.IncompleteTailBytes == actual.IncompleteTailBytes &&
                        expected.HasAmbiguousTail == actual.HasAmbiguousTail &&
                        expected.live.AlternateGrid == actual.live.AlternateGrid, "different verified prefix " + rows);
                    if (rows > 0) Check(actual.ReadRow((ulong)rows - 1).Counts[1] == 123, "last verified row");
                    if (data.Length == good.Length && rows == count)
                        Check(actual.IsComplete && actual.ReadAll().Count() == count, "missing close or rows");
                }
                Check(File.ReadAllBytes(p).SequenceEqual(data), "validation modified input");
                return steps;
            }
            Compare(good, count, false, 2);
            Compare(good, count, false, 8);
            int start = Offset(37);
            int size = (int)Format.R32(good, start + 4);
            Check(good[start + 40] == 64, "expected G64");
            var bad = (byte[])good.Clone();
            bad[start + 44] = 3;
            Format.U32(bad, start + size - 4, Format.Crc(bad, start, size - 4));
            Check(Compare(bad, 37, true) > 256, "deferred G64 validation was not exercised");
            // An earlier bad G64 row must win over a later chain failure.
            bad[Offset(301) + 36] ^= 1;
            Compare(bad, 37, true);
            // Reject a wrong skip link even with a valid block CRC. A cut
            // inside an otherwise correct header must remain recoverable.
            int block = Enumerable.Range(0, good.Length - 32).First(i =>
                Format.R32(good, i) == 0x374b4c42 && Format.R64(good, i + 4) == 4);
            bad = (byte[])good.Clone();
            bad[block + 20] ^= 1;
            Format.U32(bad, block + 28, Format.Crc(bad, block, 28));
            Compare(bad, 1024, true);
            foreach (int tail in new[] { 1, 16, 31, 32, 33, 40 })
                Compare(good.Take(block + tail).ToArray(), 1024, false);
            foreach (int i in new[] { 0, 255, 256, 511, 512, 513, 800, 1025, count - 1 })
            {
                bad = (byte[])good.Clone();
                int at = Offset(i);
                bad[at + (int)Format.R32(bad, at + 4) - 1] ^= 1;
                Compare(bad, i, true);
            }
            int next = Offset(700);
            bad = (byte[])good.Clone();
            Format.U32(bad, next + 36, 699);
            Format.U32(bad, next + size - 4, Format.Crc(bad, next, size - 4));
            Compare(bad, 700, true);
            Compare(good.Take(next + 6).ToArray(), 700, false);
            Compare(good.Take(next + 45).ToArray(), 700, true);
            Compare(good.Take(good.Length - 1).ToArray(), count, false);
            File.WriteAllBytes(p, good);
            int checks = 0;
            Expect<OperationCanceledException>(() => new AswfReader(new ShortReads(p), true,
                checkCancellation: () => { if (++checks == 600) throw new OperationCanceledException(); },
                validationWorkers: 4).Dispose());
            using (File.Open(p, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        });

        Run("append_only_verified_prefix", () =>
        {
            string p = NewPath();
            void Write(AswfWriter writer, int start, int end)
            {
                for (int i = start; i < end; i++)
                {
                    var r = Row(1, (uint)i);
                    r.Counts = new uint[128];
                    r.Counts[42] = (uint)i;
                    if (i == 9 || i == 577) r.Fields[8] = Sensor("C");
                    writer.Write(r);
                }
                writer.Complete();
            }
            using (var w = AswfWriter.CreateAppendOnly(p, 128, Meta)) Write(w, 0, 511);
            using (var w = AswfWriter.Resume(p)) Write(w, 511, 512);
            LiveLayout.ReadSnapshot prefix;
            using (var r = AswfReader.OpenLive(p)) prefix = new LiveLayout.ReadSnapshot(r.live);
            long priorSize = new FileInfo(p).Length;
            using (var w = AswfWriter.Resume(p)) Write(w, 512, 800);
            using (var w = AswfWriter.Resume(p)) Write(w, 800, 801);
            byte[] good = File.ReadAllBytes(p);
            int steps = 0;
            AswfReader Extend() => new AswfReader(new ShortReads(p), true,
                checkCancellation: () => steps++, validationWorkers: 4, verifiedPrefix: prefix);
            Expect<OperationCanceledException>(() => new AswfReader(new ShortReads(p), true,
                checkCancellation: () => { throw new OperationCanceledException(); }, verifiedPrefix: prefix).Dispose());
            void Compare()
            {
                steps = 0;
                using (var full = AswfReader.OpenLive(p))
                using (var delta = Extend())
                {
                    Check(steps > 0 && steps < 320, "rechecked old rows");
                    Check(full.RowCount == delta.RowCount && full.ConfirmedRowCount == delta.ConfirmedRowCount &&
                        full.IsComplete == delta.IsComplete && full.HasAmbiguousTail == delta.HasAmbiguousTail &&
                        full.TailOffset == delta.TailOffset && full.IncompleteTailBytes == delta.IncompleteTailBytes,
                        "append boundary");
                    Check(full.ReadAll().Select(r => r.Counts[42]).SequenceEqual(
                        delta.ReadAll().Select(r => r.Counts[42])), "prefix/closure mismatch");
                }
            }
            Compare();
            int bad = Enumerable.Range((int)priorSize, good.Length - (int)priorSize - 16).First(at =>
                Format.R32(good, at) == Format.RowMagic(7) && Format.R64(good, at + 8) == 578);
            using (var f = File.OpenWrite(p)) f.SetLength(bad + 12);
            Compare();
            byte[] corrupt = (byte[])good.Clone();
            corrupt[bad + 44] ^= 1;
            File.WriteAllBytes(p, corrupt);
            Compare();
            File.WriteAllBytes(p, good);
            Compare();
        });

        Run("append_only_snapshot_validation_and_buffers", () =>
        {
            string p = NewPath();
            using (var writer = AswfWriter.CreateAppendOnly(p, 128))
            {
                var bins = new uint[128];
                bins[1] = 123;
                writer.Write(bins, 1000000);
                bins[1] = 0;
                writer.Write(bins, 500000);
                writer.Complete();
            }
            FileStream Input() => File.Open(p, FileMode.Open, FileAccess.Read, FileShare.Read);
            int steps = 0;
            LiveLayout.ReadSnapshot snapshot;
            using (var reader = new AswfReader(Input(), true, false, () => steps++))
                snapshot = new LiveLayout.ReadSnapshot(reader.live);
            Check(steps >= 2, "missing mask 31 verification");
            using (var cursor = new AswfReader(Input(), true, false, () => { throw new Exception("rescanned"); }, snapshot))
            {
                var rows = cursor.ReadAll().ToArray();
                Check(cursor.ConfirmedRowCount == 2 && cursor.IsComplete && rows[0].Counts[1] == 123 &&
                    rows[1].Counts[1] == 0 && rows[1].DurationUs == 500000 &&
                    !ReferenceEquals(rows[0].Counts, rows[1].Counts), "shared public buffer");
            }
            Expect<OperationCanceledException>(() => new AswfReader(Input(), true, false,
                () => { throw new OperationCanceledException(); }).Dispose());
            byte[] bad = File.ReadAllBytes(p);
            int start = Encoding.ASCII.GetString(bad).IndexOf("ROW7", StringComparison.Ordinal);
            Check(start > 0 && bad[start + 40] == 64 && bad[start + 44] == 129, "expected sparse G64");
            int size = (int)Format.R32(bad, start + 4);
            // Keep the row length and CRC valid. The validation-only decoder
            // must reject both a noncanonical escape and repeated positions.
            void RejectSparse(byte[] payload)
            {
                var copy = (byte[])bad.Clone();
                Array.Copy(payload, 0, copy, start + 44, payload.Length);
                Format.U32(copy, start + size - 4, Format.Crc(copy, start, size - 4));
                string invalid = NewPath();
                File.WriteAllBytes(invalid, copy);
                Expect<InvalidDataException>(() => AswfReader.Open(invalid).Dispose());
                using (var prefix = AswfReader.OpenLive(invalid))
                    Check(prefix.RowCount == 0 && prefix.HasAmbiguousTail, "accepted invalid sparse symbol");
            }
            RejectSparse(new byte[] { 129, 193, 3, 0, 0, 0 });
            RejectSparse(new byte[] { 133, 1, 1, 2, 3, 4 });
            bad[start + 44] = 3; // Invalid descriptor, with a matching row CRC.
            Format.U32(bad, start + size - 4, Format.Crc(bad, start, size - 4));
            string damaged = NewPath();
            File.WriteAllBytes(damaged, bad);
            Expect<InvalidDataException>(() => AswfReader.Open(damaged).Dispose());
            using (var partial = AswfReader.OpenLive(damaged))
                Check(!partial.IsComplete && partial.HasAmbiguousTail && partial.RowCount == 0, "accepted invalid G64");
            using (var f = File.OpenWrite(p)) f.SetLength(f.Length - 1);
            Expect<InvalidDataException>(() => new AswfReader(Input(), true, snapshot: snapshot).Dispose());
            using (var reader = AswfReader.OpenLive(p))
                Expect<InvalidDataException>(() => new LiveLayout.ReadSnapshot(reader.live));
        });

        Run("append_only_sync_failure", () =>
        {
            string p = NewPath();
            using (var w = AswfWriter.CreateAppendOnly(p, 4)) { w.Write(new uint[4], 1); w.Complete(); }
            byte[] before = File.ReadAllBytes(p);
            using (var disk = new FlakyStream(p, 0))
            using (var w = new AswfWriter(disk, false))
            {
                disk.FailTruncate = disk.FailDurableFlush = true;
                Expect<IOException>(() => w.Write(new uint[4], 1));
                Expect<InvalidOperationException>(() => w.Write(new uint[4], 1));
                Expect<InvalidOperationException>(() => w.Complete());
            }
            Check(before.SequenceEqual(File.ReadAllBytes(p).Take(before.Length)), "sync failure changed prefix");
            using (var f = AswfReader.OpenLive(p))
                Check(!f.IsComplete && f.ConfirmedRowCount == 1 && f.RowCount == 2, "published after failed sync");
        });

        Run("append_only_partial_row", () =>
        {
            string p = NewPath();
            using (var w = AswfWriter.CreateAppendOnly(p, 4)) { w.Write(new uint[4], 1); w.Complete(); }
            byte[] before = File.ReadAllBytes(p);
            byte[] row = new byte[44];
            Format.U32(row, 0, Format.RowMagic(7));
            Format.U32(row, 4, 52);
            Format.U64(row, 8, 1);
            Format.U32(row, 32, 1);
            Format.U32(row, 36, 1);
            row[40] = 1;
            row[41] = 1;
            byte[] bad = before.Concat(row).ToArray();
            File.WriteAllBytes(p, bad);
            using (var f = AswfReader.OpenLive(p))
                Check(f.HasAmbiguousTail && f.RowCount == 1 && f.TailOffset == before.Length &&
                      f.IncompleteTailBytes == 44 && !f.IsComplete, "invalid grid");
            Expect<InvalidDataException>(() => AswfWriter.Recover(p).Dispose());
            Check(bad.SequenceEqual(File.ReadAllBytes(p)), "unsafe repair");
            row[41] = 0;
            row[40] = 64;
            Format.U32(row, 4, 58);
            bad = before.Concat(row).ToArray();
            File.WriteAllBytes(p, bad);
            Expect<InvalidDataException>(() => AswfWriter.Recover(p).Dispose());
            Check(bad.SequenceEqual(File.ReadAllBytes(p)), "unsafe G64 repair");
            row[40] = 1;
            Format.U32(row, 4, 52);
            File.WriteAllBytes(p, before.Concat(row).ToArray());
            using (var w = AswfWriter.Recover(p)) w.Complete();
            Check(before.SequenceEqual(File.ReadAllBytes(p)), "lost previous close");
        });

        Directory.Delete(dir, true);
        Console.WriteLine("passed=" + passed + " failed=" + failed);
        return failed == 0 ? 0 : 1;
    }
}
