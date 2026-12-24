using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text;
using System.Windows.Forms;
using static BecquerelMonitor.WaterfallText;

namespace BecquerelMonitor
{
    internal enum WaterfallReference { Document, BoardSnapshot, FirstPacket, Reset }

    // One instance per MeasurementController. Device snapshots are consumed on
    // the UI thread, as are the ordinary spectrum and its live-time updates.
    internal sealed class WaterfallRecording
    {
        const long UnixEpochTicks = 621355968000000000L;
        // A fresh identity for each interval of exclusive write ownership. Even a
        // resume of the same path by the same controller starts a new interval.
        static readonly Dictionary<string, object> active = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        internal static object WriterSession(string path)
        {
            lock (active) return active.TryGetValue(path, out var session) ? session : null;
        }
        internal static bool IsWriting(string path) => WriterSession(path) != null;

        internal bool Standalone { get; set; }
        internal bool Enabled { get; set; }
        string filePath;
        internal string FilePath
        {
            get => filePath;
            set
            {
                if (Busy || string.Equals(value, filePath, StringComparison.OrdinalIgnoreCase)) return;
                filePath = value;
                LastError = null;
                rows = lost = savedUs = 0;
            }
        }
        internal int IntervalSeconds { get; set; } = 60;
        internal bool Append { get; set; }
        AswfWriter legacyContinuation;
        global::Aswf.AswfWriter continuation;
        bool legacyFormat;
        string expectedSerial;

        internal void BindCompleted(string source, long count, uint crc, int seconds)
        {
            if (Busy) throw new InvalidOperationException();
            filePath = source;
            rows = count;
            savedUs = count == 0 ? 0 : -1;
            headerCrc = crc;
            IntervalSeconds = seconds;
        }

        // A second view can observe another writer's completed intervals.
        // Never silently adopt a replacement or a truncated recording.
        internal void ObserveCompleted(long count, uint crc)
        {
            if (Busy || crc != headerCrc || count <= Rows) return;
            rows = count;
            savedUs = -1;
        }

        internal bool RestoreTime(long count, uint crc, long us)
        {
            if (Busy || count != Rows || crc != headerCrc || us < 0 || savedUs == us) return false;
            savedUs = us;
            return true;
        }

        internal void UseCopy(string destination)
        {
            if (Busy) throw new InvalidOperationException();
            filePath = destination;
        }
        uint headerCrc;
        internal bool Running => queue != null && !queue.IsAddingCompleted;
        internal bool Busy => output != null;
        // A device warning may have ended capture early while the writer
        // still completed a valid file containing all previous intervals.
        internal bool HasSavedRows => !Busy && failure == null && Rows > 0;
        internal long Rows => Interlocked.Read(ref rows);
        internal long LostCounts => Interlocked.Read(ref lost);
        // The spectrogram's own live time: the saved rows, plus the current run
        // while recording. Never the board's accumulation since its last reset.
        internal double RecordedSeconds => Busy ? priorUs / 1e6 + Math.Max(0, lastLive - liveOrigin)
            : savedUs < 0 ? double.NaN : savedUs / 1e6;
        // The time the preset is compared with: a spectrogram's own, a spectrum's elapsed.
        internal double LimitSeconds(ResultDataStatus status) => Standalone ? RecordedSeconds : status.ElapsedTime.TotalSeconds;
        internal string LastError { get; private set; }

        sealed class Sample
        {
            internal int[] Delta;
            internal long Seconds;
            internal long DurationUs;
            internal long End;
            internal double[] Calibration;
        }

        FileStream output;
        string path, serial;
        long lastEnd = long.MinValue;
        int interval;
        int[] previous, latest;
        double[] calibration;
        double measurementOrigin, liveOrigin, lastLive;
        long measuredSeconds, roundedLiveSeconds, writtenUs;
        long rows, lost, savedUs, priorUs;
        bool awaitPacket, fromZero, haveRows;
        bool streamingVcp;
        double vcpMeasured, vcpLiveFloor;
        double[] vcpCalibration;
        BlockingCollection<Sample> queue;
        TaskCompletionSource<bool> completed;
        volatile Exception failure;

        // Reserve the name before touching the device. Only an explicit
        // continuation may open an existing file, under a single-writer lock.
        internal bool Prepare(ResultData data)
        {
            if (Busy) return false;
            if (!Enabled) return true;
            var spectrum = data.EnergySpectrum;
            string priorError = LastError;
            LastError = null;
            try
            {
                if (IntervalSeconds < 1 || IntervalSeconds > ushort.MaxValue)
                    throw new InvalidDataException(Get("RecordInterval"));
                int n = spectrum?.Spectrum?.Length ?? 0;
                if (n < 2 || n > 8192) throw new InvalidDataException(Get("RecordChannels"));
                if (string.IsNullOrWhiteSpace(FilePath) || !string.Equals(Path.GetExtension(FilePath), ".aswf", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(Get("RecordPath"));
                path = Path.GetFullPath(FilePath);
                interval = IntervalSeconds;
                previous = new int[n];
                latest = new int[n];
                Baseline(spectrum);
                // The device controllers prefer the manager's current copy to
                // the one retained by a document opened before a config edit.
                var device = data.DeviceConfig;
                var input = device?.InputDeviceConfig;
                if (device?.Guid != null && DeviceConfigManager.GetInstance().DeviceConfigMap.TryGetValue(device.Guid, out var saved)
                    && saved?.InputDeviceConfig != null && saved.InputDeviceConfig.GetType() == input?.GetType())
                    input = saved.InputDeviceConfig;
                streamingVcp = input is AtomSpectraDeviceConfig vcp && vcp.BaudRate > 115200;
                vcpMeasured = 0;
                vcpCalibration = null;
                string configured = input?.InstrumentSerialNumber;
                serial = string.IsNullOrWhiteSpace(configured) ? DocumentManager.SerialOfSpectrum(data) : configured.Trim();
                expectedSerial = null;
                inlineCalibration = false;
                if (Append)
                {
                    if (!HasSavedRows) throw new InvalidDataException(Get("RecordIncomplete"));
                    OpenContinuation(spectrum);
                }
                else
                {
                    if (File.Exists(path)) throw new IOException(Get("RecordExists"));
                    output = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 32768);
                    rows = 0;
                    legacyFormat = false;
                }
                filePath = path;
                lost = 0;
                measuredSeconds = roundedLiveSeconds = writtenUs = 0;
                priorUs = Append ? savedUs : (savedUs = 0);
                haveRows = Append;
                failure = null;
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is ArgumentException || ex is UnauthorizedAccessException ||
                                       ex is NotSupportedException || ex is System.Security.SecurityException || ex is InvalidDataException)
            {
                LastError = Append ? priorError : ex.Message;
                AppUi.Report(Format("RecordStartError", ex.Message), Get("Title"), MessageBoxIcon.Error);
                return false;
            }
        }

        // Keep the same handle and writer lock from background validation through
        // the first accepted sample. A mask-31 scan can span the whole archive.
        class VerifiedRecording : FileStream
        {
            internal long RecordedUs;
            internal VerifiedRecording(string path) : base(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, 32768) { }
        }

        sealed class VerifiedV7 : VerifiedRecording
        {
            internal global::Aswf.AswfWriter Writer;
            internal IDictionary<string, object> Metadata;
            internal bool DeviceSegment;
            internal int Channels;
            internal VerifiedV7(string path) : base(path) { }
        }

        bool inlineCalibration;
        FileStream verified;
        internal FileStream VerifyContinuation(string source, CancellationToken token) =>
            VerifyForResume(source, token, null);

        internal FileStream VerifyForResume(string source, CancellationToken token, Func<long> verifiedTime)
        {
            if (AswfV7Reader.IsSdkFile(source))
            {
                var handle = new VerifiedV7(source);
                try
                {
                    handle.Writer = new global::Aswf.AswfWriter(handle, false, file =>
                    {
                        token.ThrowIfCancellationRequested();
                        var metadata = file.Metadata;
                        AswfV7Reader.ValidateMetadata(file, metadata);
                        if (!Equals(metadata["source"], "native")) throw new InvalidDataException(Get("NativeHistoryRequired"));
                        if (!file.IsComplete || file.RowCount != (ulong)Rows || file.HeaderChecksum != headerCrc ||
                            file.IncompleteTailBytes != 0 || !IsRecording(file, metadata))
                            throw new InvalidDataException(Get("RecordIncomplete"));
                        // A cancelled map, unavailable lease or file replacement
                        // requires an exact clock under the writer lock on resume.
                        long us = verifiedTime?.Invoke() ?? -1;
                        if (us < 0)
                        {
                            us = 0;
                            foreach (var row in file.ReadSliceCore(0, file.RowCount, new uint[file.Channels]))
                            {
                                token.ThrowIfCancellationRequested();
                                if (row.DurationUs > (ulong)(long.MaxValue - us))
                                    throw new InvalidDataException(Get("RecordClock"));
                                us += (long)row.DurationUs;
                            }
                        }
                        handle.RecordedUs = us;
                        handle.Metadata = metadata;
                        handle.DeviceSegment = IsDeviceSegment(file, metadata);
                        handle.Channels = file.Channels;
                    }, token.ThrowIfCancellationRequested);
                    token.ThrowIfCancellationRequested();
                    return handle;
                }
                catch { handle.Dispose(); throw; }
            }
            var stream = new VerifiedRecording(source);
            try
            {
                using (var file = new AswfReader(source, null, token))
                {
                    if (file.Count != Rows || file.HdrCrc != headerCrc || file.Length != stream.Length)
                        throw new InvalidDataException(Get("RecordIncomplete"));
                    stream.RecordedUs = file.CheckCompletedRecording(null, token);
                    if (stream.RecordedUs < 0) throw new InvalidDataException(Get("RecordClock"));
                }
                return stream;
            }
            catch { stream.Dispose(); throw; }
        }

        // Transfer the already locked, verified stream only during this start.
        internal void StartVerified(FileStream stream, Action start)
        {
            verified = stream;
            try
            {
                savedUs = ((VerifiedRecording)stream).RecordedUs;
                start();
            }
            finally
            {
                verified = null;
                if (!ReferenceEquals(stream, output)) stream.Dispose();
            }
        }

        void OpenContinuation(EnergySpectrum spectrum)
        {
            if (verified != null && !string.Equals(verified.Name, path, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(Get("Replaced"));
            var stream = verified ?? VerifyContinuation(path, CancellationToken.None);
            try
            {
                savedUs = ((VerifiedRecording)stream).RecordedUs;
                if (stream is VerifiedV7 v7)
                {
                    if (v7.Channels != previous.Length || v7.Writer.RowCount != (ulong)Rows)
                        throw new InvalidDataException(Get("RecordIncomplete"));
                    var metadata = v7.Metadata;
                    interval = RecordingInterval(metadata, v7.DeviceSegment ? IntervalSeconds : 0);
                    if (interval == 0) throw new InvalidDataException(Get("RecordInterval"));
                    double[] stored = global::Aswf.Json.Calibration(metadata) ?? Array.Empty<double>();
                    double[] current = Coefficients(spectrum) ?? Array.Empty<double>();
                    inlineCalibration = v7.DeviceSegment && stored.Length == 0 && current.Length != 0;
                    if (!inlineCalibration && !stored.SequenceEqual(current))
                        throw new InvalidDataException(Get("ResumeScale"));
                    expectedSerial = metadata.TryGetValue("serial", out var value) ? value as string : null;
                    CheckSerial(serial);
                    CheckSerial(spectrum.SerialNumber?.ToString());
                    calibration = current.Length == 0 ? null : current;
                    continuation = v7.Writer;
                    legacyFormat = false;
                    output = stream;
                    writtenUs = 0;
                    return;
                }
                using (var file = new AswfReader(path))
                {
                    if (file.RecordingTrailer == null || file.Count != Rows || file.HdrCrc != headerCrc ||
                        file.IntervalSeconds != interval || stream.Length != file.Length)
                        throw new InvalidDataException(Get("RecordIncomplete"));
                    if (file.ChannelCount != previous.Length)
                        throw new InvalidDataException(Format("ResumeChannels", file.ChannelCount, previous.Length));
                    if (!(file.Calibration ?? Array.Empty<double>()).SequenceEqual(Coefficients(spectrum) ?? Array.Empty<double>()))
                        throw new InvalidDataException(Get("ResumeScale"));
                    expectedSerial = file.Serial;
                    CheckSerial(serial);
                    CheckSerial(spectrum.SerialNumber?.ToString());
                    calibration = file.Calibration;
                    legacyContinuation = new AswfWriter(stream, file);
                    legacyFormat = true;
                }
                output = stream;
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }

        void CheckSerial(string current)
        {
            if (!string.IsNullOrWhiteSpace(expectedSerial) && !string.IsNullOrWhiteSpace(current) &&
                !string.Equals(current.Trim(), expectedSerial.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(Get("ResumeSerial"));
        }

        void Baseline(EnergySpectrum spectrum)
        {
            if (spectrum?.Spectrum?.Length != previous.Length || spectrum.Spectrum.Any(v => v < 0))
                throw new InvalidDataException(Get("RecordChannels"));
            measurementOrigin = spectrum.MeasurementTime;
            vcpLiveFloor = liveOrigin = lastLive = Live(spectrum);
            Array.Copy(spectrum.Spectrum, previous, previous.Length);
            Array.Copy(previous, latest, previous.Length);
        }

        static double Live(EnergySpectrum spectrum)
        {
            if (spectrum.HasUnreliableLiveTime && spectrum.Exposure?.Status != LiveTimeStatus.Pending)
                throw new InvalidDataException(Properties.Resources.LiveTimeUnreliable);
            double value = spectrum.LiveTime;
            if (value < 0 || double.IsNaN(value) || double.IsInfinity(value))
                throw new InvalidDataException(Get("RecordClock"));
            return value;
        }

        internal void Begin(EnergySpectrum spectrum, WaterfallReference reference)
        {
            if (!Busy) return;
            fromZero = reference == WaterfallReference.Reset;
            awaitPacket = fromZero || reference == WaterfallReference.FirstPacket;
            if (serial == null) serial = spectrum?.SerialNumber?.ToString();
            if (continuation == null) calibration = Coefficients(spectrum);
            queue = new BlockingCollection<Sample>(8);
            lock (active) active.Add(path, new object());
            completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            // Keep the process alive for the final flush even if the last window
            // closes while a slow disk is still draining the bounded queue.
            new Thread(Drain) { Name = "ASWF recorder" }.Start();
            if (reference == WaterfallReference.BoardSnapshot) TakeBaseline(spectrum);
        }

        // A joined board may already contain hours of counts. The first
        // authoritative packet establishes the reference, not a row.
        internal void FirstPacket(EnergySpectrum spectrum)
        {
            if (!Running || !awaitPacket) return;
            if (fromZero)
            {
                // -rst has been acknowledged. Ignore the loaded document until
                // this packet, then count the first fresh interval in full.
                Array.Clear(previous, 0, previous.Length);
                Array.Clear(latest, 0, latest.Length);
                vcpLiveFloor = measurementOrigin = liveOrigin = lastLive = 0;
                awaitPacket = false;
                Tick(spectrum);
            }
            else TakeBaseline(spectrum);
        }

        void TakeBaseline(EnergySpectrum spectrum)
        {
            try { Baseline(spectrum); awaitPacket = false; }
            catch (InvalidDataException ex) { End(ex.Message); }
        }

        static double[] Coefficients(EnergySpectrum spectrum)
        {
            var poly = spectrum?.EnergyCalibration as PolynomialEnergyCalibration;
            if (poly?.Coefficients == null || poly.PolynomialOrder < 1 || poly.PolynomialOrder > 4 ||
                poly.Coefficients.Length < poly.PolynomialOrder + 1) return null;
            var coeff = poly.Coefficients.Take(poly.PolynomialOrder + 1).ToArray();
            return coeff.Any(x => double.IsNaN(x) || double.IsInfinity(x)) ? null : coeff;
        }

        internal EnergySpectrum SnapshotBeforeClear(EnergySpectrum spectrum)
        {
            if (!Running) return null;
            return new EnergySpectrum
            {
                Spectrum = (int[])spectrum.Spectrum.Clone(),
                MeasurementTime = spectrum.MeasurementTime,
                LiveTime = spectrum.LiveTime,
                Exposure = spectrum.Exposure?.Clone(),
                EnergyCalibration = spectrum.EnergyCalibration?.Clone()
            };
        }

        internal void Tick(EnergySpectrum spectrum)
        {
            if (!Running) return;
            if (failure != null) { End(failure.Message); return; }
            try { Capture(spectrum, false); }
            catch (InvalidDataException ex) { End(ex.Message); }
        }

        void Capture(EnergySpectrum spectrum, bool final)
        {
            if (awaitPacket) return;
            if (spectrum?.Spectrum?.Length != previous.Length)
                throw new InvalidDataException(Get("RecordChannels"));
            if (continuation != null || legacyContinuation != null) CheckSerial(spectrum.SerialNumber?.ToString());
            double measured = spectrum.MeasurementTime - measurementOrigin;
            if (streamingVcp)
            {
                // -sho after -sto can add counts without advancing the whole-second clock.
                // Keep the most recent second mutable until the clock advances or Stop
                // supplies its final counts. Never edit a row already handed to the writer.
                if (measured < vcpMeasured) throw new InvalidDataException(Get("RecordClock"));
                if (measured > vcpMeasured)
                {
                    if (vcpMeasured >= measuredSeconds + interval)
                        WriteInterval(vcpMeasured, lastLive, vcpCalibration, false);
                    vcpLiveFloor = lastLive;
                    vcpMeasured = measured;
                }
            }
            double live = Live(spectrum);
            // Within one VCP second more pulses may reduce calculated live time.
            // It must still be monotone across distinct device seconds.
            if (live < (streamingVcp ? vcpLiveFloor : lastLive) - 0.000001)
                throw new InvalidDataException(Get("RecordClock"));
            if (live > lastLive) lastEnd = DateTime.UtcNow.Ticks - UnixEpochTicks;
            lastLive = live;
            // A reset can be hidden by subsequent counts before the next
            // output boundary. Compare every snapshot with its predecessor.
            for (int i = 0; i < latest.Length; i++)
            {
                int value = spectrum.Spectrum[i];
                if (value < latest[i]) throw new InvalidDataException(Get("RecordDecreased"));
                latest[i] = value;
            }
            var coeff = Coefficients(spectrum);
            if (haveRows && !(calibration ?? Array.Empty<double>()).SequenceEqual(coeff ?? Array.Empty<double>()))
                throw new InvalidDataException(Get("RecordScaleChanged"));
            // Schedule by elapsed measurement time. Even a small dead time makes a
            // one-second snapshot fall short of one live second. A delayed snapshot
            // closes just one row and advances the schedule past the missed ticks.
            if (streamingVcp && !final)
            {
                vcpCalibration = coeff;
                return;
            }
            if (!final && measured + 0.000001 < measuredSeconds + interval) return;
            WriteInterval(measured, live, coeff, final);
        }

        void WriteInterval(double measured, double live, double[] coeff, bool final)
        {
            // Difference cumulative microseconds so fractional rounding never accumulates.
            double total = live - liveOrigin;
            long totalUs = checked((long)Math.Round(total * 1000000, MidpointRounding.AwayFromZero));
            long durationUs = totalUs - writtenUs;
            if (!final && durationUs <= 0) return;
            // The legacy integer field must be positive even for a short live exposure.
            long rounded = checked((long)Math.Round(total, MidpointRounding.AwayFromZero));
            long seconds = Math.Max(1, rounded - roundedLiveSeconds);
            if (legacyFormat && seconds > ushort.MaxValue) throw new InvalidDataException(Get("RecordTooLong"));
            var delta = new int[latest.Length];
            bool counts = false;
            for (int i = 0; i < latest.Length; i++)
            {
                delta[i] = latest[i] - previous[i];
                counts |= delta[i] != 0;
            }
            if (final)
            {
                if (durationUs <= 0 && !counts) return;
                if (durationUs <= 0) throw new InvalidDataException(Get("RecordClock"));
            }
            calibration = coeff;
            if (!queue.TryAdd(new Sample { Delta = delta, Seconds = seconds, DurationUs = durationUs,
                    End = lastEnd,
                    Calibration = coeff }))
                throw new InvalidDataException(Get("RecordQueue"));
            haveRows = true;
            writtenUs = totalUs;
            roundedLiveSeconds = rounded;
            measuredSeconds = (long)Math.Floor(measured + 0.000001);
            Array.Copy(latest, previous, latest.Length);
        }

        // Only the writer touches the stream. Bound the queue so a stalled
        // disk cannot turn an unattended measurement into unbounded allocation.
        void Drain()
        {
            try
            {
                AswfWriter legacyWriter = legacyContinuation;
                global::Aswf.AswfWriter v7Writer = continuation;
                foreach (var sample in queue.GetConsumingEnumerable())
                {
                    if (legacyFormat)
                    {
                        if (legacyWriter == null) legacyWriter = new AswfWriter(output, sample.Delta.Length, interval, sample.Calibration, serial);
                        legacyWriter.Write(sample.Delta, checked((int)sample.Seconds),
                            sample.End == long.MinValue ? 0 : sample.End / TimeSpan.TicksPerSecond, sample.DurationUs);
                        if (legacyContinuation == null) output.Flush(true);
                        Interlocked.Exchange(ref lost, legacyWriter.LostCounts);
                        Interlocked.Exchange(ref rows, legacyWriter.Rows);
                    }
                    else
                    {
                        if (v7Writer == null)
                            v7Writer = global::Aswf.AswfWriter.CreateLive(output, sample.Delta.Length,
                                Metadata(sample.Calibration, serial, interval), major: 8);
                        var counts = Array.ConvertAll(sample.Delta, value => checked((uint)value));
                        if (inlineCalibration)
                            v7Writer.Write(new global::Aswf.Spectrum {
                                Grid = 255, Calibration = sample.Calibration, Counts = counts,
                                DurationUs = checked((ulong)sample.DurationUs), EndTicks = sample.End,
                                Session = v7Writer.NextSession, Sequence = v7Writer.NextSequence
                            });
                        else v7Writer.Write(counts, checked((ulong)sample.DurationUs), sample.End);
                        Interlocked.Exchange(ref rows, checked((long)v7Writer.RowCount));
                    }
                    Interlocked.Exchange(ref savedUs, checked(savedUs + sample.DurationUs));
                }
                if (legacyFormat)
                {
                    if (legacyWriter == null) legacyWriter = new AswfWriter(output, previous.Length, interval, calibration, serial);
                    legacyWriter.Finish(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                    headerCrc = legacyWriter.HeaderCrc;
                    output.Flush(true);
                }
                else
                {
                    if (v7Writer == null)
                        v7Writer = global::Aswf.AswfWriter.CreateLive(output, previous.Length,
                            Metadata(calibration, serial, interval), major: 8);
                    v7Writer.Complete();
                    headerCrc = SdkHeader(path);
                    Interlocked.Exchange(ref rows, checked((long)v7Writer.RowCount));
                }
            }
            catch (Exception ex) { failure = ex; }
            finally
            {
                lock (active) active.Remove(path);
                try { output.Dispose(); }
                catch (Exception ex) { failure = failure ?? ex; }
                completed.TrySetResult(true);
            }
        }

        static string Metadata(double[] coefficients, string serialNumber, int intervalSeconds)
        {
            var json = new StringBuilder("{\"kind\":\"export\",\"source\":\"native\"");
            if (coefficients != null && coefficients.Length != 0)
            {
                json.Append(",\"calibration\":[");
                for (int i = 0; i < coefficients.Length; i++)
                {
                    if (i != 0) json.Append(',');
                    json.Append(coefficients[i].ToString("R", CultureInfo.InvariantCulture));
                }
                json.Append(']');
            }
            if (!string.IsNullOrWhiteSpace(serialNumber))
                json.Append(",\"serial\":\"").Append(EscapeJson(serialNumber)).Append('"');
            json.Append(",\"original\":{\"becqmoni_recording\":true,\"interval_sec\":")
                .Append(intervalSeconds.ToString(CultureInfo.InvariantCulture)).Append("}}");
            return json.ToString();
        }

        static string EscapeJson(string value)
        {
            var escaped = new StringBuilder(value.Length);
            foreach (char c in value)
            {
                if (c == '"' || c == '\\') escaped.Append('\\').Append(c);
                else if (c < 0x20) escaped.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                else escaped.Append(c);
            }
            return escaped.ToString();
        }

        // A native continuation is a new document. The archive is opened read-only
        // and its original v6 sensor bytes are preserved under a private field.
        internal uint CreateNativeHistory(string source, string destination, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string target = Path.GetFullPath(destination);
            if (!string.Equals(Path.GetExtension(target), ".aswf", StringComparison.OrdinalIgnoreCase))
                throw new IOException(Get("RecordPath"));
            if (File.Exists(target)) throw new IOException(Get("RecordExists"));
            string temp = Path.Combine(Path.GetDirectoryName(target), Path.GetRandomFileName());
            bool created = false;
            try
            {
                using (var guard = File.Open(source, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var file = global::Aswf.AswfReader.OpenLive(source))
                {
                    var meta = file.Metadata;
                    AswfV7Reader.ValidateMetadata(file, meta);
                    if (Busy || file.Minor > 4 || !file.IsComplete || file.IncompleteTailBytes != 0 ||
                        file.HeaderChecksum != headerCrc || file.RowCount != (ulong)Rows ||
                        !Equals(meta["source"], "aswf6") || !IsRecordingMetadata(meta, file.RowCount) ||
                        file.Baseline != null || file.BaselineF64 != null || file.Channels > 8192)
                        throw new InvalidDataException(Get("RecordIncomplete"));

                    var original = (IDictionary<string, object>)meta["original"];
                    string trailer = (string)(meta.TryGetValue("aswt_hex", out object hex)
                        ? hex : original["recovered_aswt_hex"]);
                    string json = AswfConversion.NativeHistoryMetadata(file.MetadataJson, trailer, out ushort tag);
                    using (var reserved = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read))
                    {
                        created = true;
                        using (var writer = global::Aswf.AswfWriter.CreateLive(reserved, file.Channels, json, major: file.Major))
                        {
                            foreach (var row in file.ReadAll())
                            {
                                token.ThrowIfCancellationRequested();
                                AswfV7Reader.Decode(row);
                                if (row.Grid != 0) throw new InvalidDataException(Get("ResumeScale"));
                                var raw = row.Fields[6];
                                row.Fields.Remove(6);
                                row.Fields.Add(tag, raw);
                                writer.Write(row);
                            }
                            writer.Complete();
                        }
                    }
                    uint checksum;
                    using (var check = global::Aswf.AswfReader.OpenLive(temp))
                    {
                        AswfV7Reader.ValidateMetadata(check, check.Metadata, out var history);
                        if (!check.IsComplete || check.RowCount != file.RowCount)
                            throw new InvalidDataException(Get("ConvertOutputIncomplete"));
                        foreach (var row in check.ReadAll())
                        {
                            token.ThrowIfCancellationRequested();
                            AswfV7Reader.Decode(row, history);
                        }
                        checksum = check.HeaderChecksum;
                    }
                    token.ThrowIfCancellationRequested();
                    File.Move(temp, target);
                    created = false;
                    return checksum;
                }
            }
            finally { if (created) File.Delete(temp); }
        }

        internal static bool IsDeviceSegment(global::Aswf.AswfReader file, IDictionary<string, object> metadata)
            => file.Mask == 31 && Equals(metadata["kind"], "segment") && Equals(metadata["source"], "native");

        internal static bool IsRecording(global::Aswf.AswfReader file, IDictionary<string, object> metadata)
            => IsDeviceSegment(file, metadata) || IsRecordingMetadata(metadata, file.RowCount);

        internal static int RecordingInterval(IDictionary<string, object> metadata, int fallback)
        {
            if (!metadata.TryGetValue("original", out var original) ||
                !(original is IDictionary<string, object> details) || !details.TryGetValue("interval_sec", out var seconds))
                return fallback;
            return seconds is double n && n >= 1 && n <= ushort.MaxValue && n == Math.Truncate(n) ? (int)n : 0;
        }

        internal static bool IsRecordingMetadata(IDictionary<string, object> metadata, ulong count)
        {
            if (metadata == null || !metadata.TryGetValue("kind", out var kind) || !Equals(kind, "export") ||
                !metadata.TryGetValue("source", out var source) ||
                !metadata.TryGetValue("original", out var original) ||
                !(original is IDictionary<string, object> details) ||
                !details.TryGetValue("becqmoni_recording", out var recording) || !true.Equals(recording))
                return false;
            if (Equals(source, "native")) return true;
            if (!Equals(source, "aswf6") ||
                !metadata.TryGetValue("org.becqmoni.v6_rows", out var prefix) || !(prefix is double rows) ||
                !(rows > 0 && rows == count && rows < uint.MaxValue && rows == Math.Truncate(rows)))
                return false;

            // Mixed files from early builds have no trustworthy v6 payload after the prefix.
            object trailer;
            if (metadata.ContainsKey("recovered"))
            {
                if (metadata.ContainsKey("aswt_hex") || !details.TryGetValue("recovered_aswt_hex", out trailer))
                    return false;
            }
            else if (details.ContainsKey("recovered_aswt_hex") || !metadata.TryGetValue("aswt_hex", out trailer)) return false;
            if (!(trailer is string hex) || hex.Length != 128) return false;
            var bytes = new byte[64];
            for (int i = 0; i < bytes.Length; i++)
                if (!byte.TryParse(hex.Substring(2 * i, 2), NumberStyles.AllowHexSpecifier,
                    CultureInfo.InvariantCulture, out bytes[i])) return false;
            return global::Aswf.Format.R32(bytes, 0) == 0x54575341 &&
                global::Aswf.Format.R32(bytes, 8) == (uint)rows &&
                global::Aswf.Format.R32(bytes, 60) == global::Aswf.Format.Crc(bytes, 0, 60);
        }

        static uint SdkHeader(string source)
        {
            using (var file = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var b = new byte[32];
                int read = 0;
                while (read < b.Length)
                {
                    int n = file.Read(b, read, b.Length - read);
                    if (n == 0) throw new EndOfStreamException();
                    read += n;
                }
                if (b[0] != 'A' || b[1] != 'S' || b[2] != 'W' || (b[3] != '7' && b[3] != '8') ||
                    b[4] != b[3] - '0' || b[5] != 0)
                    throw new InvalidDataException(Get("RecordIncomplete"));
                return (uint)(b[28] | b[29] << 8 | b[30] << 16 | b[31] << 24);
            }
        }

        // Finish already flushed the trailer to disk. Pin the source while
        // checking its identity and, for Save As, copying the entire file.
        internal void SaveCompleted(string source, string destination)
        {
            if (!HasSavedRows) throw new IOException(Get("RecordIncomplete"));
            if (AswfV7Reader.IsSdkFile(source))
            {
                using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var file = global::Aswf.AswfReader.OpenLive(source))
                {
                    if (file.RowCount != (ulong)Rows || file.HeaderChecksum != headerCrc ||
                        input.Length <= 0 || !file.IsComplete || file.IncompleteTailBytes != 0)
                        throw new InvalidDataException(Get("RecordIncomplete"));
                    if (!IsRecording(file, file.Metadata)) throw new InvalidDataException(Get("RecordIncomplete"));
                    AswfV7Reader.ValidateMetadata(file, file.Metadata, out var history);
                    foreach (var row in file.ReadAll()) AswfV7Reader.Decode(row, history);
                    if (destination != null)
                        SaveCopy(destination, copy => { input.Position = 0; input.CopyTo(copy); }, CancellationToken.None);
                }
                return;
            }
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                using (var file = new AswfReader(source))
                {
                    if (file.Count != Rows || file.HdrCrc != headerCrc || input.Length != file.Length)
                        throw new InvalidDataException(Get("RecordIncomplete"));
                    if (destination == null) file.CheckCompletedRecording(null, CancellationToken.None);
                    else SaveCopy(destination, copy => file.CheckCompletedRecording(copy, CancellationToken.None), CancellationToken.None);
                }
            }
        }

        internal static void Recover(string source, string destination, long size, long modified, long header,
            CancellationToken token)
        {
            if (AswfV7Reader.IsSdkFile(source))
            {
                RecoverV7Copy(source, destination, size, modified, checked((uint)header), token);
                return;
            }
            // Exclude writers and renames for the entire check and copy. A file
            // that changed while the question was open needs a fresh decision.
            using (var guard = File.Open(source, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var file = new AswfReader(source))
            {
                if (guard.Length != size || File.GetLastWriteTimeUtc(source).Ticks != modified ||
                    file.HdrCrc != header || IsWriting(source))
                    throw new IOException(Get("Replaced"));
                SaveCopy(destination, copy =>
                {
                    file.CopyForRecovery(copy, token);
                    copy.Flush();
                    using (var check = new AswfReader(copy.Name))
                        if (check.RecordingTrailer == null || check.Count != file.Count || check.HdrCrc != header)
                            throw new InvalidDataException(Get("RecordIncomplete"));
                }, token);
            }
        }

        static void RecoverV7Copy(string source, string destination, long size, long modified, uint header,
            CancellationToken token)
        {
            if (!string.Equals(Path.GetExtension(destination), ".aswf", StringComparison.OrdinalIgnoreCase))
                throw new IOException(Get("RecordPath"));
            if (File.Exists(destination)) throw new IOException(Get("RecordExists"));
            string temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destination)), Path.GetRandomFileName());
            bool created = false;
            try
            {
                token.ThrowIfCancellationRequested();
                using (var input = File.Open(source, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var file = new global::Aswf.AswfReader(input, true, true))
                {
                    if (input.Length != size || File.GetLastWriteTimeUtc(source).Ticks != modified ||
                        file.HeaderChecksum != header || IsWriting(source) || file.IsComplete ||
                        !IsRecording(file, file.Metadata))
                        throw new IOException(Get("Replaced"));

                    // A separate recovered export needs a new header. Validate the entire
                    // prefix against the SDK checkpoints without ever repairing the source.
                    if (file.Minor > 4) throw new InvalidDataException(Get("V7Metadata"));
                    AswfV7Reader.ValidateMetadata(file, file.Metadata, out var history);
                    file.live.CheckRepair();
                    var ids = new global::Aswf.LiveIdentities();
                    var units = new global::Aswf.SensorUnits();
                    string json = file.MetadataJson;
                    if (IsDeviceSegment(file, file.Metadata))
                    {
                        var fields = global::Aswf.Json.RawMembers(json);
                        fields["kind"] = "\"kind\":\"export\"";
                        fields.Remove("record_id");
                        json = "{" + string.Join(",", fields.Values) + "}";
                    }
                    string reason = "Unfinished recording. Discarded tail bytes: " +
                        file.IncompleteTailBytes.ToString(CultureInfo.InvariantCulture);
                    if (file.Metadata.TryGetValue("recovery_reason", out var previousReason))
                    {
                        var fields = global::Aswf.Json.RawMembers(json);
                        fields["recovery_reason"] = "\"recovery_reason\":\"" +
                            EscapeJson((string)previousReason + " " + reason) + "\"";
                        json = "{" + string.Join(",", fields.Values) + "}";
                    }
                    else
                    {
                        if ((string)file.Metadata["source"] == "aswf6")
                            json = AswfConversion.MoveRecoveredTrailer(json, file.Metadata);
                        json = json.Insert(json.LastIndexOf('}'),
                            ",\"recovered\":true,\"recovery_reason\":\"" + reason + "\"");
                    }
                    using (var writer = file.BaselineF64 != null
                        ? global::Aswf.AswfWriter.CreateLiveWithDoubleBaseline(temp, file.Channels, json, file.BaselineF64, file.Major)
                        : file.Major == 8
                            ? global::Aswf.AswfWriter.CreateLiveV8(temp, file.Channels, json, file.Baseline)
                            : global::Aswf.AswfWriter.CreateLive(temp, file.Channels, json, file.Baseline))
                    {
                        created = true;
                        foreach (var row in file.VerifyLive(ids, units))
                        {
                            token.ThrowIfCancellationRequested();
                            AswfV7Reader.Decode(row, history);
                            writer.Write(row);
                        }
                        file.live.CheckInterruptedState(ids, units);
                        token.ThrowIfCancellationRequested();
                        writer.Complete();
                    }
                    using (var check = global::Aswf.AswfReader.Open(temp))
                    {
                        if (check.RowCount != file.RowCount) throw new InvalidDataException(Get("RecordIncomplete"));
                        foreach (var row in check.ReadAll()) token.ThrowIfCancellationRequested();
                    }
                }
                token.ThrowIfCancellationRequested();
                File.Move(temp, destination);
                created = false;
            }
            finally
            {
                if (created) File.Delete(temp);
            }
        }

        static void SaveCopy(string destination, Action<FileStream> write, CancellationToken token)
        {
            if (!string.Equals(Path.GetExtension(destination), ".aswf", StringComparison.OrdinalIgnoreCase))
                throw new IOException(Get("RecordPath"));
            if (File.Exists(destination)) throw new IOException(Get("RecordExists"));
            string temp = Path.Combine(Path.GetDirectoryName(destination), Path.GetRandomFileName());
            bool created = false;
            try
            {
                using (var copy = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 65536))
                {
                    created = true;
                    write(copy);
                    copy.Flush(true);
                }
                token.ThrowIfCancellationRequested();
                // Same directory, no overwrite even if the name was taken during the copy.
                File.Move(temp, destination);
                created = false;
            }
            finally
            {
                if (created) File.Delete(temp);
            }
        }

        internal void Stop(EnergySpectrum spectrum, string reason = null)
        {
            if (!Busy || queue?.IsAddingCompleted == true) return;
            if (!Running)
            {
                // Refused or cancelled device start. Only the empty reservation
                // created by this invocation is removed.
                try
                {
                    output.Dispose();
                    continuation?.Dispose();
                    if (continuation == null && legacyContinuation == null) File.Delete(path);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { LastError = ex.Message; }
                finally { output = null; continuation = null; legacyContinuation = null; previous = latest = null; }
                return;
            }
            try { if (failure == null) Capture(spectrum, true); }
            catch (InvalidDataException ex) { reason = ex.Message; }
            End(reason);
        }

        async void End(string reason)
        {
            Enabled = false;
            LastError = reason;
            queue.CompleteAdding();
            // The common case is a single local flush. Do not block device
            // polling or the UI if a network share or disk stops responding.
            bool deferred = !completed.Task.Wait(75);
            if (deferred) await completed.Task;
            queue.Dispose();
            queue = null;
            completed = null;
            previous = latest = null;
            LastError = failure?.Message ?? reason;
            if (legacyContinuation?.RestoredCheckpoint == true) failure = null;
            continuation = null;
            legacyContinuation = null;
            output = null;
            if (deferred && Application.MessageLoop && !MainForm.ApplicationClosing)
            {
                var form = Application.OpenForms.OfType<MainForm>().FirstOrDefault();
                if (form?.MeasurementDocument?.ActiveResultData?.MeasurementController?.Waterfall == this)
                {
                    form.UpdateSaveCommands();
                    form.ControlPanel?.ShowDocumentStatus();
                }
            }
            string message = LastError != null ? Format("RecordStopped", path, LastError)
                : LostCounts > 0 ? Format("RecordSaturated", path, LostCounts)
                : Rows == 0 ? Format("RecordNoRows", path) : null;
            if (message == null) return;
            // Stop can run inside a device callback. Do not start a nested
            // message loop before the controller has released its lease.
            if (MainForm.originalContext != null && !MainForm.ApplicationClosing)
                MainForm.originalContext.Post(_ => AppUi.Report(message, Get("Title"), MessageBoxIcon.Warning), null);
            else AppUi.Report(message, Get("Title"), MessageBoxIcon.Warning);
        }
    }
}
