using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using Aswf;
using static BecquerelMonitor.WaterfallText;

namespace BecquerelMonitor
{
    /// <summary>Strict, non-destructive conversion of supported legacy ASWF files.</summary>
    internal static class AswfConversion
    {
        internal static void Convert(string source, string destination, CancellationToken token)
        {
            if (string.IsNullOrWhiteSpace(source)) throw new ArgumentNullException(nameof(source));
            if (string.IsNullOrWhiteSpace(destination)) throw new ArgumentNullException(nameof(destination));
            string input = Path.GetFullPath(source), output = Path.GetFullPath(destination);
            if (string.Equals(input, output, StringComparison.OrdinalIgnoreCase))
                throw new IOException(Get("ConvertSamePath"));
            if (File.Exists(output) || Directory.Exists(output))
                throw new IOException(Get("ConvertExists"));
            string directory = Path.GetDirectoryName(output);
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
                throw new DirectoryNotFoundException(Get("ConvertDirectory"));

            string temporary = Path.Combine(directory, "." + Path.GetFileName(output) + "." +
                Guid.NewGuid().ToString("N") + ".tmp");
            bool published = false;
            try
            {
                // Prevent a recorder or another process from changing the source until
                // the verified copy has been published.
                using (var guard = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var sourceReader = new AswfReader(input, null, token))
                {
                    long originalLength = guard.Length;
                    DateTime originalWrite = File.GetLastWriteTimeUtc(input);
                    token.ThrowIfCancellationRequested();
                    int channels = sourceReader.ChannelCount;
                    if (sourceReader.Version == 6 &&
                        (sourceReader.Kind == "segment" || sourceReader.Kind == "export") && !sourceReader.TrailerValid)
                        throw new InvalidDataException(Get("ConvertTrailer"));

                    long rowBytes = checked(sourceReader.Count * sourceReader.RowStride);
                    long tail = checked(sourceReader.Length - sourceReader.Offset - rowBytes);
                    long expectedTail = sourceReader.Version == 6 &&
                        (sourceReader.Kind == "segment" || sourceReader.Kind == "export") ? 64 : 0;
                    if (tail != expectedTail)
                        throw new InvalidDataException(Get("ConvertTail"));

                    string originalJson = sourceReader.ReadOriginalHeaderJson();
                    double[] calibration = sourceReader.Calibration;
                    bool unverifiedSegments = sourceReader.Version == 6 && sourceReader.Kind == "stitched" &&
                        sourceReader.HasUnverifiedSegmentsForConversion(token);
                    string metadata = Metadata(sourceReader, originalJson, calibration, unverifiedSegments,
                        out ushort historyTag);
                    uint[] baseline = sourceReader.ReadBaselineForConversion(channels);
                    bool resumable = historyTag != 0;
                    if (resumable) sourceReader.CheckCompletedRecording(null, token);
                    else if (sourceReader.Count > AswfV7Reader.IdentityLimit)
                        throw new InvalidDataException(Get("IdentityLimit"));
                    using (var writer = resumable
                        ? Aswf.AswfWriter.CreateLiveV8(temporary, channels, metadata, baseline)
                        : Aswf.AswfWriter.CreateV8(temporary, channels, metadata, baseline, true))
                    {
                        var bins = new ushort[8192];
                        var counts = new uint[channels];
                        bool haveSegmentRow = false;
                        uint segmentSession = 0, segmentSequence = 0;
                        for (long i = 0; i < sourceReader.Count; i++)
                        {
                            token.ThrowIfCancellationRequested();
                            AswfRow row;
                            byte[] flags, v6Time, gps;
                            if (!sourceReader.ReadForConversion(i, bins, out row, out flags, out v6Time, out gps))
                                throw new InvalidDataException(Format("ConvertRowIntegrity", i + 1));
                            for (int c = 0; c < channels; c++) counts[c] = bins[c];

                            if (sourceReader.Version == 6)
                                ValidateIdentity(sourceReader, i, row, ref haveSegmentRow,
                                    ref segmentSession, ref segmentSequence);

                            long endTicks = row.HasDate ? checked(row.Timestamp * 10000000L) : long.MinValue;
                            var converted = new Spectrum
                            {
                                EndTicks = endTicks,
                                DurationUs = checked((ulong)row.LiveUs),
                                Session = row.Session,
                                Sequence = row.Sequence,
                                Grid = 0,
                                Counts = counts
                            };
                            if (sourceReader.Version == 6)
                            {
                                converted.Fields.Add(4, flags);
                                converted.Fields.Add(resumable ? historyTag : (ushort)6, v6Time);
                            }
                            else
                            {
                                if (gps != null) converted.Fields.Add(1, gps);
                                if (sourceReader.HasDose && !double.IsNaN(row.Dose) &&
                                    !double.IsInfinity(row.Dose) && row.Dose >= 0)
                                    converted.Fields.Add(2, FloatValue((float)row.Dose));
                                if (sourceReader.HasTemperature && !double.IsNaN(row.Temperature) &&
                                    !double.IsInfinity(row.Temperature))
                                    converted.Fields.Add(3, FloatValue((float)row.Temperature));
                            }
                            if (resumable) writer.Write(converted);
                            else writer.WriteConversionRow(converted);
                        }
                        token.ThrowIfCancellationRequested();
                        writer.Complete();
                    }

                    using (var check = Aswf.AswfReader.Open(temporary))
                    {
                        AswfV7Reader.ValidateMetadata(check, check.Metadata, out var history);
                        if (check.RowCount != (ulong)sourceReader.Count)
                            throw new InvalidDataException(Get("ConvertOutputRows"));
                        ulong verified = 0;
                        foreach (Spectrum row in check.ReadAll())
                        {
                            token.ThrowIfCancellationRequested();
                            AswfV7Reader.Decode(row, history);
                            if (row.Index != verified) throw new InvalidDataException(Get("ConvertOutputOrder"));
                            verified++;
                        }
                        if (verified != check.RowCount)
                            throw new InvalidDataException(Get("ConvertOutputIncomplete"));
                    }

                    token.ThrowIfCancellationRequested();
                    var finalSource = new FileInfo(input);
                    if (!finalSource.Exists || guard.Length != originalLength || finalSource.LastWriteTimeUtc != originalWrite)
                        throw new IOException(Get("ConvertChanged"));
                    File.Move(temporary, output);
                    published = true;
                }
            }
            finally
            {
                if (!published && File.Exists(temporary))
                {
                    try { File.Delete(temporary); }
                    catch { /* Preserve the conversion failure; the unique temp is never published. */ }
                }
            }
        }

        static byte[] FloatValue(float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value))
                throw new InvalidDataException(Get("ConvertSensor"));
            int bits = BitConverter.ToInt32(BitConverter.GetBytes(value), 0);
            return new[] { (byte)bits, (byte)(bits >> 8), (byte)(bits >> 16), (byte)(bits >> 24) };
        }

        static void ValidateIdentity(AswfReader reader, long index, AswfRow row,
            ref bool haveSegmentRow, ref uint segmentSession, ref uint segmentSequence)
        {
            if (reader.HasExpectedSession && row.Session != reader.ExpectedSession)
                throw new InvalidDataException(Get("ConvertSession"));
            if (reader.Kind == "segment")
            {
                if (reader.Count > 64)
                    throw new InvalidDataException(Get("ConvertSegmentSize"));
                if (reader.HasExpectedFirstSequence && row.Sequence != unchecked(reader.ExpectedFirstSequence + (uint)index))
                    throw new InvalidDataException(Get("ConvertSegmentSequence"));
                if (haveSegmentRow && (row.Session != segmentSession ||
                    row.Sequence != unchecked(segmentSequence + 1)))
                    throw new InvalidDataException(Get("ConvertSegmentSequence"));
                if (index > 0 && (row.RowFlags & 0x00b0) != 0)
                    throw new InvalidDataException(Get("ConvertSegmentFlags"));
                haveSegmentRow = true;
                segmentSession = row.Session;
                segmentSequence = row.Sequence;
            }
        }

        static string Metadata(AswfReader reader, string original, double[] calibration,
                               bool unverifiedSegments, out ushort historyTag)
        {
            historyTag = 0;
            var json = new StringBuilder(512 + original.Length);
            json.Append("{\"kind\":\"").Append(reader.Version == 6 ? Escape(reader.Kind) : "export")
                .Append("\",\"source\":\"")
                .Append(reader.Version == 6 ? "aswf6" : "native")
                .Append("\",\"original\":").Append(original);
            if (calibration != null)
            {
                json.Append(",\"calibration\":[");
                for (int i = 0; i < calibration.Length; i++)
                {
                    if (i != 0) json.Append(',');
                    if (double.IsNaN(calibration[i]) || double.IsInfinity(calibration[i]))
                        throw new InvalidDataException(Get("ConvertCalibration"));
                    json.Append(calibration[i].ToString("R", CultureInfo.InvariantCulture));
                }
                json.Append(']');
            }
            if (reader.Serial != null) json.Append(",\"serial\":\"").Append(Escape(reader.Serial)).Append('"');
            if (unverifiedSegments) json.Append(",\"org.becqmoni.unverified_segments\":true");
            if (reader.Version == 6 && (reader.Kind == "segment" || reader.Kind == "export"))
            {
                byte[] trailer = reader.ReadValidatedTrailerForConversion();
                if (trailer == null || trailer.Length != 64)
                    throw new InvalidDataException(Get("ConvertASWT"));
                string hex = BitConverter.ToString(trailer).Replace("-", "").ToLowerInvariant();
                if (reader.RecordingTrailer != null)
                    return NativeHistoryMetadata(json.Append('}').ToString(), hex, out historyTag);
                json.Append(",\"aswt_hex\":\"").Append(hex).Append('"');
            }
            return json.Append('}').ToString();
        }

        internal const string HistoryField = "org.becqmoni.aswf6.clock_sensors.v1";

        // Build the final header before opening the writer. No intermediate archive
        // or external journal is needed, and original JSON numbers stay verbatim.
        internal static string NativeHistoryMetadata(string header, string trailer, out ushort historyTag)
        {
            var members = Aswf.Json.RawMembers(header);
            var declarations = members.TryGetValue("fields", out string fields)
                ? Aswf.Json.RawMembers(fields.Substring(fields.IndexOf(':') + 1))
                : new Dictionary<string, string>();
            int tag = 16384;
            while (tag <= 32767 && declarations.ContainsKey(tag.ToString(CultureInfo.InvariantCulture))) tag++;
            if (tag > 32767 || members.ContainsKey("org.becqmoni.history"))
                throw new InvalidDataException(Get("V7Metadata"));
            string id = tag.ToString(CultureInfo.InvariantCulture);
            declarations.Add(id, "\"" + id + "\":\"" + HistoryField + "\"");
            members["fields"] = "\"fields\":{" + string.Join(",", declarations.Values) + "}";
            members["source"] = "\"source\":\"native\"";
            members.Remove("org.becqmoni.v6_rows");
            members.Remove("aswt_hex");
            members.Add("org.becqmoni.history", "\"org.becqmoni.history\":{\"source\":\"aswf6\",\"aswt_hex\":\"" +
                trailer + "\"}");
            historyTag = (ushort)tag;
            return "{" + string.Join(",", members.Values) + "}";
        }

        internal static string MoveRecoveredTrailer(string json, IDictionary<string, object> metadata)
        {
            var fields = Aswf.Json.RawMembers(json);
            string original = fields["original"];
            // The key may be escaped in the input, but its value is a JSON object.
            var details = Aswf.Json.RawMembers(original.Substring(original.IndexOf(':') + 1));
            if (details.ContainsKey("recovered_aswt_hex")) throw new InvalidDataException(Get("ConvertASWT"));
            details.Add("recovered_aswt_hex", "\"recovered_aswt_hex\":\"" + (string)metadata["aswt_hex"] + "\"");
            fields.Remove("aswt_hex");
            fields["original"] = "\"original\":{" + string.Join(",", details.Values) + "}";
            return "{" + string.Join(",", fields.Values) + "}";
        }

        static string Escape(string value)
        {
            var result = new StringBuilder(value.Length + 8);
            foreach (char c in value)
            {
                switch (c)
                {
                    case '"': result.Append("\\\""); break;
                    case '\\': result.Append("\\\\"); break;
                    case '\b': result.Append("\\b"); break;
                    case '\f': result.Append("\\f"); break;
                    case '\n': result.Append("\\n"); break;
                    case '\r': result.Append("\\r"); break;
                    case '\t': result.Append("\\t"); break;
                    default:
                        if (c < 0x20) result.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else result.Append(c);
                        break;
                }
            }
            return result.ToString();
        }
    }

    internal sealed partial class AswfReader
    {
        internal bool HasExpectedSession => hasSession;
        internal uint ExpectedSession => session;
        internal bool HasExpectedFirstSequence => hasFirstSequence;
        internal uint ExpectedFirstSequence => firstSequence;

        internal byte[] ReadValidatedTrailerForConversion()
        {
            if (Version != 6 || !TrailerValid) return null;
            // Do not turn a failed recording integrity check into a successful archive import.
            if (recorded && !HasBaseline && Count > 0 && RecordingTrailer == null)
                throw Invalid(Get("ConvertRecording"));
            var trailer = new byte[64];
            ReadAt(fileLength - trailer.Length, trailer, 0, trailer.Length);
            return trailer;
        }

        internal bool HasUnverifiedSegmentsForConversion(CancellationToken token)
        {
            if (Version != 6 || Kind != "stitched") return false;
            string journal = System.IO.Path.ChangeExtension(Path, null) + ".segments.jsonl";
            if (!File.Exists(journal)) return true;
            return !string.IsNullOrEmpty(ValidateSegmentsJournal(0, Count - 1, token));
        }

        internal string ReadOriginalHeaderJson()
        {
            byte[] prefix = new byte[8];
            ReadAt(0, prefix, 0, prefix.Length);
            uint length = U32(prefix, 4);
            if (length == 0 || length > MaxHeaderBytes || length > int.MaxValue)
                throw Invalid(AswfMessages.Get("BadLength"));
            byte[] header = new byte[(int)length];
            ReadAt(8, header, 0, header.Length);
            return StrictUtf8.GetString(header, 0, FindJsonObjectLength(header));
        }

        internal uint[] ReadBaselineForConversion(int channels)
        {
            if (invalidBaseline) throw Invalid(AswfMessages.Get("BaselineCRC"));
            if (baselineBuffer == null) return null;
            if (channels < 1 || channels > Channels || baselineBuffer.Length != Channels * 4)
                throw Invalid(AswfMessages.Get("BaselineFormat"));
            for (int i = channels; i < Channels; i++)
                if (U32(baselineBuffer, i * 4) != 0)
                    throw new InvalidDataException(Get("ConvertBaselineChannels"));
            var result = new uint[channels];
            for (int i = 0; i < result.Length; i++) result[i] = U32(baselineBuffer, i * 4);
            return result;
        }

        internal bool ReadForConversion(long index, ushort[] bins, out AswfRow row,
                                        out byte[] flags, out byte[] v6Time, out byte[] gps)
        {
            lock (streamLock)
            {
                bool valid = Read(index, bins, out row);
                flags = v6Time = gps = null;
                if (valid && Version < 6 && RowStride >= 16402)
                {
                    double latitude = F32(rowBuffer, 16390), longitude = F32(rowBuffer, 16394);
                    if (Math.Abs(latitude) <= 90 && Math.Abs(longitude) <= 180)
                    {
                        gps = new byte[16];
                        Buffer.BlockCopy(BitConverter.GetBytes(latitude), 0, gps, 0, 8);
                        Buffer.BlockCopy(BitConverter.GetBytes(longitude), 0, gps, 8, 8);
                    }
                    else if (!double.IsNaN(latitude) || !double.IsNaN(longitude))
                        throw Invalid(Get("ConvertGps"));
                }
                if (valid && Version == 6)
                {
                    flags = new byte[8];
                    v6Time = new byte[20];
                    Buffer.BlockCopy(rowBuffer, 16414, flags, 0, flags.Length);
                    Buffer.BlockCopy(rowBuffer, 16386, v6Time, 0, v6Time.Length);
                }
                return valid;
            }
        }
    }
}
