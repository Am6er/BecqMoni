using System;
using System.Collections.Generic;
using System.IO;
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

    class FlakyStream : FileStream
    {
        public bool Armed;
        public bool FailFlush;
        public bool FailClose;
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
        Directory.Delete(dir, true);
        Console.WriteLine("passed=" + passed + " failed=" + failed);
        return failed == 0 ? 0 : 1;
    }
}
