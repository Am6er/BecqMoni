using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace BecquerelMonitor
{
    internal sealed class BoardWaterfallRejected : Exception
    {
        internal BoardWaterfallRejected(string reason) : base(reason)
        {
        }
    }

    internal sealed class BoardWaterfallFile
    {
        private readonly string id;
        private Dictionary<ulong, ulong> rows = new Dictionary<ulong, ulong>();
        private bool needReload;
        private long diskLength;
        private DateTime diskTime;

        internal string Path { get; }
        internal int Channels { get; private set; }
        internal long Rows { get; private set; }
        internal double[] Calibration { get; }
        // the scale of the board when the user refused to keep it as the calibration: still checked on every segment
        internal double[] Scale { get; private set; }
        internal void KeepScale(double[] scale) { if (Channels == 0 && scale != null) Scale = scale; }
        internal string Serial { get; }
        internal string Mac { get; }
        internal long Since { get; }
        // grows when the rows on the disk were found to differ from the known ones: what was taken from the board must be compared again
        internal int Generation { get; private set; }

        private BoardWaterfallFile(string path, int channels, double[] calibration, string serial, string mac, long since, string id, double[] scale = null)
        {
            Scale = scale ?? new double[0];
            Path = path;
            Channels = channels;
            Rows = 0;
            Calibration = calibration;
            Serial = serial;
            Mac = mac;
            Since = since;
            this.id = id;
        }

        internal static BoardWaterfallFile New(string path, double[] calibration, string serial, string mac = null, long since = 0)
        {
            if (File.Exists(path))
                throw new IOException("Path already exists: " + path);
            if (calibration == null) calibration = new double[0];
            return new BoardWaterfallFile(path, 0, calibration, serial, mac, since, Guid.NewGuid().ToString("N"));
        }

        internal static BoardWaterfallFile Open(string path, CancellationToken token)
        {
            BoardWaterfallFile file;
            using (var reader = global::Aswf.AswfReader.OpenLive(path))
            {
                file = Describe(reader, path);
                file.Load(reader, token);
            }
            file.Remember();
            return file;
        }

        internal void Check(CancellationToken token)
        {
            if (Channels == 0) return; // nothing has been written yet

            var info = new FileInfo(Path);
            if (!info.Exists)
                throw new FileNotFoundException("File not found: " + Path, Path);

            if (!needReload && info.Length == diskLength && info.LastWriteTimeUtc == diskTime)
                return;

            try
            {
                var before = rows;
                using (var reader = global::Aswf.AswfReader.OpenLive(Path))
                {
                    var now = Describe(reader, Path);
                    if (now.id != id || reader.Channels != Channels)
                        throw new IOException("The file has been replaced: " + Path);
                    Load(reader, token);
                }
                Remember();
                foreach (ulong key in before.Keys)
                {
                    if (rows.ContainsKey(key)) continue;
                    Generation++;   // rows were lost, the segments have to be read again
                    break;
                }
            }
            catch (BoardWaterfallRejected e) { throw Damaged(e); }
            catch (InvalidDataException e) { throw Damaged(e); }
            catch (FormatException e) { throw Damaged(e); }
            catch (InvalidCastException e) { throw Damaged(e); }   // a value of another JSON type in the metadata
            catch (OverflowException e) { throw Damaged(e); }
        }

        internal int Append(string segmentFile, CancellationToken token, out long read)
        {
            Check(token);

            read = 0;

            int segChannels;
            var segRows = ReadSegment(segmentFile, out segChannels);
            read = segRows.Count;

            int expectedChannels;
            if (Channels == 0)
            {
                expectedChannels = segChannels;
            }
            else if (segChannels != Channels)
            {
                throw new BoardWaterfallRejected("Channels");
            }
            else
            {
                expectedChannels = Channels;
            }

            var newRows = new List<global::Aswf.Spectrum>();
            var seenThisCall = new Dictionary<ulong, ulong>();

            foreach (var row in segRows)
            {
                token.ThrowIfCancellationRequested();
                ulong key = MakeId(row.Session, row.Sequence);
                ulong hash = Hash(row);

                if (rows.ContainsKey(key))
                {
                    if (rows[key] == hash)
                        continue;
                    throw new BoardWaterfallRejected("Conflict");
                }
                if (seenThisCall.ContainsKey(key))
                {
                    if (seenThisCall[key] == hash)
                        continue;
                    throw new BoardWaterfallRejected("Conflict");
                }
                seenThisCall[key] = hash;
                newRows.Add(row);
            }

            if (newRows.Count == 0)
                return 0;

            token.ThrowIfCancellationRequested();

            // not File.Exists: a vanished file must not be silently started again without its old rows
            bool isFirstWrite = Channels == 0;
            bool existed = false;
            global::Aswf.AswfWriter writer = null;

            try
            {
                if (isFirstWrite)
                {
                    existed = File.Exists(Path);
                    writer = global::Aswf.AswfWriter.CreateLive(Path, expectedChannels, Metadata());
                }
                else
                {
                    bool isComplete;
                    using (var check = global::Aswf.AswfReader.OpenLive(Path))
                    {
                        // a file replaced by another of the same size and time passes Check: the identity is read again before the first write
                        string now;
                        try { now = Describe(check, Path).id; }
                        catch (Exception e) when (e is BoardWaterfallRejected || e is FormatException || e is InvalidCastException || e is OverflowException) { now = null; }
                        if (now != id || check.Channels != Channels)
                            throw new IOException("The file has been replaced: " + Path);
                        isComplete = check.IsComplete;
                    }
                    writer = isComplete
                        ? global::Aswf.AswfWriter.Resume(Path)
                        : global::Aswf.AswfWriter.Recover(Path);
                }

                foreach (var row in newRows)
                {
                    // for example another unit of a sensor: the segment is refused, the file on the PC is sound
                    try { writer.Write(row); }
                    catch (InvalidDataException e) { throw new BoardWaterfallRejected(e.Message); }
                    catch (FormatException e) { throw new BoardWaterfallRejected(e.Message); }
                }
                writer.Complete();
            }
            catch (Exception e)
            {
                if (writer != null)
                    writer.Dispose();
                if (isFirstWrite)
                {
                    // a file that was there before is somebody else's
                    if (!existed)
                    {
                        try { File.Delete(Path); }
                        catch { /* best effort */ }
                    }
                }
                else
                {
                    needReload = true;
                }
                if (e is InvalidDataException || e is FormatException) throw Damaged(e);
                throw;
            }

            foreach (var row in newRows)
                rows[MakeId(row.Session, row.Sequence)] = Hash(row);
            Rows += newRows.Count;
            Channels = expectedChannels;
            Remember();

            return newRows.Count;
        }

        // InvalidDataException means a bad segment to the caller, so a damaged file on the PC is reported as a disk error.
        private static IOException Damaged(Exception e)
        {
            return new IOException(e.Message, e);
        }

        private void Load(global::Aswf.AswfReader reader, CancellationToken token)
        {
            var newRows = new Dictionary<ulong, ulong>();
            foreach (var row in reader.ReadAll())
            {
                token.ThrowIfCancellationRequested();
                newRows[MakeId(row.Session, row.Sequence)] = Hash(row);
            }
            rows = newRows;
            Rows = newRows.Count;
            Channels = reader.Channels;
        }

        private static BoardWaterfallFile Describe(global::Aswf.AswfReader reader, string path)
        {
            var metadata = reader.Metadata;
            if (GetMetaString(metadata, "kind") != "stitched")
                throw new BoardWaterfallRejected("NotBoardFile");
            if (GetMetaString(metadata, "source") != "native")
                throw new BoardWaterfallRejected("NotBoardFile");
            object board;
            metadata.TryGetValue("org.becqmoni.board", out board);
            var boardDict = board as IDictionary<string, object>;
            if (boardDict == null)
                throw new BoardWaterfallRejected("NotBoardFile");
            if (reader.Mask != 15)
                throw new BoardWaterfallRejected("NotBoardFile");

            string id = GetMetaString(boardDict, "id");
            if (id == null || id.Length == 0)
                throw new BoardWaterfallRejected("NotBoardFile");

            string mac = GetMetaString(boardDict, "mac");

            long since = 0;
            object sinceVal;
            if (boardDict.TryGetValue("since", out sinceVal) && sinceVal != null)
                since = Convert.ToInt64(sinceVal, CultureInfo.InvariantCulture);

            int channels = reader.Channels;
            double[] calibration = global::Aswf.Json.Calibration(metadata);
            if (calibration == null) calibration = new double[0];
            string serial = GetMetaString(metadata, "serial");

            double[] scale = new double[0];
            string scaleText = GetMetaString(boardDict, "scale");
            if (!string.IsNullOrEmpty(scaleText))
                scale = scaleText.Split(';').Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray();

            return new BoardWaterfallFile(path, channels, calibration, serial, mac, since, id, scale);
        }

        private void Remember()
        {
            var info = new FileInfo(Path);
            diskLength = info.Length;
            diskTime = info.LastWriteTimeUtc;
            needReload = false;
        }

        private List<global::Aswf.Spectrum> ReadSegment(string file, out int channels)
        {
            using (var reader = global::Aswf.AswfReader.OpenLive(file))
            {
                channels = reader.Channels;

                if (reader.Mask != 31)
                    throw new BoardWaterfallRejected("NotSegment");
                var metadata = reader.Metadata;
                if (GetMetaString(metadata, "kind") != "segment")
                    throw new BoardWaterfallRejected("NotSegment");
                if (GetMetaString(metadata, "source") != "native")
                    throw new BoardWaterfallRejected("NotSegment");
                CheckOrigin(metadata);

                ulong take = reader.HasAmbiguousTail ? reader.ConfirmedRowCount : reader.RowCount;

                var result = new List<global::Aswf.Spectrum>();
                ulong i = 0;
                foreach (var row in reader.ReadAll())
                {
                    if (i >= take)
                        break;
                    i++;

                    if (row.Grid != 0)
                        throw new BoardWaterfallRejected("NotSegment");

                    var spectrum = new global::Aswf.Spectrum
                    {
                        Session = row.Session,
                        Sequence = row.Sequence,
                        DurationUs = row.DurationUs,
                        EndTicks = row.EndTicks,
                        Grid = 0,
                        Calibration = null,
                        Counts = (uint[])row.Counts.Clone()
                    };
                    foreach (var kvp in row.Fields)
                        spectrum.Fields[kvp.Key] = (byte[])kvp.Value.Clone();

                    result.Add(spectrum);
                }
                return result;
            }
        }

        // rows of another scale or of another spectrometer must not get the header of this file
        private string firstSerial;   // of a file that was made without a serial number

        private void CheckOrigin(IDictionary<string, object> metadata)
        {
            string serial = GetMetaString(metadata, "serial");
            if (string.IsNullOrEmpty(Serial) && !string.IsNullOrEmpty(serial))
            {
                if (firstSerial == null) firstSerial = serial;
                else if (serial != firstSerial) throw new BoardWaterfallRejected("Serial");
            }
            if (!string.IsNullOrEmpty(serial) && !string.IsNullOrEmpty(Serial) && serial != Serial)
                throw new BoardWaterfallRejected("Serial");
            double[] own = Calibration.Length > 0 ? Calibration : Scale, its = global::Aswf.Json.Calibration(metadata);
            if (own == null || own.Length == 0 || its == null || its.Length == 0) return;
            for (int i = 0; i < Math.Max(own.Length, its.Length); i++)
            {
                double a = i < own.Length ? own[i] : 0, b = i < its.Length ? its[i] : 0;
                if (Math.Abs(a - b) > 1e-6 * Math.Max(Math.Abs(a), Math.Abs(b)))
                    throw new BoardWaterfallRejected("Calibration");
            }
        }

        private static ulong Hash(global::Aswf.Spectrum row)
        {
            unchecked
            {
                ulong h = 14695981039346656037UL;
                h = (h ^ (ulong)row.DurationUs) * 1099511628211UL;
                h = (h ^ (ulong)row.EndTicks) * 1099511628211UL;
                // the sensor fields are sorted by number: the same rows give the same hash
                foreach (var field in row.Fields)
                {
                    h = (h ^ field.Key) * 1099511628211UL;
                    if (field.Value == null) continue;
                    // as the SDK compares repeats: the two bytes of row_flags in field 4 and in tag 0x800A are not part of the row
                    for (int j = field.Key == 4 || field.Key == 0x800a ? 2 : 0; j < field.Value.Length; j++)
                        h = (h ^ field.Value[j]) * 1099511628211UL;
                }
                if (row.Counts != null)
                {
                    for (int i = 0; i < row.Counts.Length; i++)
                        h = (h ^ row.Counts[i]) * 1099511628211UL;
                }
                return h;
            }
        }

        private string Metadata()
        {
            var sb = new StringBuilder();
            sb.Append("{\"kind\":\"stitched\",\"source\":\"native\"");

            if (Calibration.Length > 0)
            {
                sb.Append(",\"calibration\":[");
                for (int i = 0; i < Calibration.Length; i++)
                {
                    if (i > 0) sb.Append(',');
                    // not "R": it may lose the last digit on x64
                    sb.Append(Calibration[i].ToString("G17", CultureInfo.InvariantCulture));
                }
                sb.Append(']');
            }

            if (Serial != null && Serial.Trim().Length > 0)
            {
                sb.Append(",\"serial\":\"");
                sb.Append(EscapeJsonString(Serial));
                sb.Append('"');
            }

            sb.Append(",\"org.becqmoni.board\":{\"format\":1,\"id\":\"");
            sb.Append(id);
            sb.Append("\",\"since\":");
            sb.Append(Since.ToString(CultureInfo.InvariantCulture));
            if (Scale.Length > 0)
                sb.Append(",\"scale\":\"").Append(string.Join(";", Scale.Select(x => x.ToString("G17", CultureInfo.InvariantCulture)))).Append('"');
            if (Mac != null && Mac.Length > 0)
            {
                sb.Append(",\"mac\":\"");
                sb.Append(EscapeJsonString(Mac));
                sb.Append('"');
            }
            sb.Append("}}");
            return sb.ToString();
        }

        private static string EscapeJsonString(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s)
            {
                if (c == '"' || c == '\\')
                    sb.Append('\\').Append(c);
                else if (c < 0x20)
                    sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                else
                    sb.Append(c);
            }
            return sb.ToString();
        }

        internal static bool SameCalibration(double[] a, double[] b)
        {
            if (a == null) a = new double[0];
            if (b == null) b = new double[0];
            return a.SequenceEqual(b);
        }

        private static ulong MakeId(uint session, uint sequence)
        {
            return ((ulong)session << 32) | sequence;
        }

        private static string GetMetaString(IDictionary<string, object> metadata, string key)
        {
            object val;
            if (metadata != null && metadata.TryGetValue(key, out val) && val is string)
                return (string)val;
            return null;
        }
    }
}
