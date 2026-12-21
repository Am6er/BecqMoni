using System;
using System.IO;
using System.Linq;
using Aswf;

// Reuse the normative row as the source for every writer, including resume.
internal static class V8Interop
{
    static void Main(string[] args)
    {
        Spectrum sample;
        using (var src = AswfReader.Open(args[0])) sample = src.ReadRow(0);
        string path = args[1], mode = args[2];
        if (mode == "cross")
        {
            using (var dst = args[3] == "7" ? AswfWriter.Create(path, 2) : AswfWriter.CreateV8(path, 2))
            {
                try { dst.Write(sample); }
                catch (ArgumentException ex)
                {
                    if (ex.Message.Contains("11-20")) return;
                    throw;
                }
                throw new InvalidDataException("Implicit field mapping.");
            }
        }
        if (mode == "validate")
        {
            using (var src = AswfReader.Open(path)) foreach (var row in src.ReadAll()) { }
            return;
        }
        if (mode == "read")
        {
            using (var src = AswfReader.Open(path))
            {
                if (src.Major != 8 || src.RowCount != ulong.Parse(args[3])) throw new InvalidDataException();
                foreach (var row in src.ReadAll())
                    if (!row.Counts.SequenceEqual(sample.Counts) || row.Fields.Count != sample.Fields.Count ||
                        sample.Fields.Any(p => !p.Value.SequenceEqual(row.Fields[p.Key])))
                        throw new InvalidDataException("V8 field mismatch.");
            }
            return;
        }
        using (var dst = mode == "resume" ? AswfWriter.Resume(path) :
                         mode == "recover" ? AswfWriter.Recover(path) :
                         mode == "31" ? AswfWriter.CreateAppendOnlyV8(path, 2) :
                         mode == "15" ? AswfWriter.CreateLiveV8(path, 2) :
                         AswfWriter.CreateV8(path, 2))
        {
            if (dst.Major != 8) throw new InvalidDataException();
            sample.Sequence = (uint)dst.RowCount;
            sample.Fields[20][0] = 3;
            try
            {
                dst.Write(sample);
                throw new InvalidDataException("Reserved source accepted.");
            }
            catch (ArgumentException) { }
            sample.Fields[20][0] = 1;
            for (int i = 0; i < int.Parse(args[3]); ++i)
            {
                sample.Sequence = (uint)dst.RowCount;
                dst.Write(sample);
            }
            dst.Complete();
        }
    }
}
