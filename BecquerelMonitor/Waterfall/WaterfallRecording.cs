using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static BecquerelMonitor.WaterfallText;

namespace BecquerelMonitor
{
    internal enum WaterfallReference { Document, BoardSnapshot, FirstPacket, Reset }

    // One instance per MeasurementController. Device snapshots are consumed on
    // the UI thread, as are the ordinary spectrum and its live-time updates.
    internal sealed class WaterfallRecording
    {
        static readonly HashSet<string> active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        internal static bool IsWriting(string path) { lock (active) return active.Contains(path); }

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
                rows = lost = 0;
            }
        }
        internal int IntervalSeconds { get; set; } = 60;
        internal bool Append { get; set; }
        AswfWriter continuation;
        string expectedSerial;

        internal void BindCompleted(string source, long count, uint crc, int seconds)
        {
            if (Busy) throw new InvalidOperationException();
            filePath = source;
            rows = count;
            headerCrc = crc;
            IntervalSeconds = seconds;
        }

        // A second view can observe another writer's completed intervals.
        // Never silently adopt a replacement or a truncated recording.
        internal void ObserveCompleted(long count, uint crc)
        {
            if (!Busy && crc == headerCrc && count > Rows) rows = count;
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
        internal string LastError { get; private set; }

        sealed class Sample
        {
            internal int[] Delta;
            internal int Seconds;
            internal long DurationUs;
            internal long End;
            internal double[] Calibration;
        }

        FileStream output;
        string path, serial;
        long lastEnd;
        int interval;
        int[] previous, latest;
        double[] calibration;
        double origin, lastLive;
        long writtenUs;
        long elapsed, rows, lost;
        bool awaitPacket, fromZero, haveRows;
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
                string configured = input?.InstrumentSerialNumber;
                serial = string.IsNullOrWhiteSpace(configured) ? DocumentManager.SerialOfSpectrum(data) : configured.Trim();
                expectedSerial = null;
                if (Append)
                {
                    if (!HasSavedRows) throw new InvalidDataException(Get("RecordIncomplete"));
                    OpenContinuation(spectrum);
                }
                else
                {
                    if (File.Exists(path)) throw new IOException(Get("RecordExists"));
                    output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 32768);
                    rows = 0;
                }
                filePath = path;
                lost = 0;
                elapsed = writtenUs = 0;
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

        FileStream verified;
        internal FileStream VerifyContinuation(string source, CancellationToken token)
        {
            var stream = new FileStream(source, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, 32768);
            try
            {
                using (var file = new AswfReader(source, null, token))
                {
                    if (file.Count != Rows || file.HdrCrc != headerCrc || file.Length != stream.Length)
                        throw new InvalidDataException(Get("RecordIncomplete"));
                    file.CheckCompletedRecording(null, token);
                }
                return stream;
            }
            catch { stream.Dispose(); throw; }
        }

        // Transfer the already locked, verified stream only during this start.
        internal void StartVerified(FileStream stream, Action start)
        {
            verified = stream;
            try { start(); }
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
                    continuation = new AswfWriter(stream, file);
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
            origin = lastLive = Live(spectrum);
            Array.Copy(spectrum.Spectrum, previous, previous.Length);
            Array.Copy(previous, latest, previous.Length);
        }

        static double Live(EnergySpectrum spectrum)
        {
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
            lock (active) active.Add(path);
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
                origin = lastLive = 0;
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
                LiveTime = spectrum.LiveTime,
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
            if (continuation != null) CheckSerial(spectrum.SerialNumber?.ToString());
            double live = Live(spectrum);
            if (live < lastLive - 0.000001) throw new InvalidDataException(Get("RecordClock"));
            if (live > lastLive) lastEnd = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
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
            // Quantise the accumulated exposure once, never round every interval
            // independently. A delayed packet forms one actual, longer row.
            double total = live - origin;
            if (!final && total + 0.000001 < elapsed + interval) return;
            double seconds = Math.Round(total, MidpointRounding.AwayFromZero) - elapsed;
            if (seconds > ushort.MaxValue) throw new InvalidDataException(Get("RecordTooLong"));
            // Keep the v6 schedule, but carry the actual exposure independently of whole seconds.
            long totalUs = checked((long)Math.Round(total * 1000000, MidpointRounding.AwayFromZero));
            long durationUs = totalUs - writtenUs;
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
                if (seconds <= 0) seconds = 1;
            }
            calibration = coeff;
            if (!queue.TryAdd(new Sample { Delta = delta, Seconds = (int)seconds, DurationUs = durationUs,
                    End = lastEnd, Calibration = coeff }))
                throw new InvalidDataException(Get("RecordQueue"));
            haveRows = true;
            writtenUs = totalUs;
            elapsed += (int)seconds;
            Array.Copy(latest, previous, latest.Length);
        }

        // Only the writer touches the stream. Bound the queue so a stalled
        // disk cannot turn an unattended measurement into unbounded allocation.
        void Drain()
        {
            try
            {
                AswfWriter writer = continuation;
                foreach (var sample in queue.GetConsumingEnumerable())
                {
                    if (writer == null) writer = new AswfWriter(output, sample.Delta.Length, interval, sample.Calibration, serial);
                    writer.Write(sample.Delta, sample.Seconds, sample.End, sample.DurationUs);
                    if (continuation == null) output.Flush(true);
                    Interlocked.Exchange(ref lost, writer.LostCounts);
                    Interlocked.Exchange(ref rows, writer.Rows);
                }
                if (writer == null) writer = new AswfWriter(output, previous.Length, interval, calibration, serial);
                writer.Finish(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                headerCrc = writer.HeaderCrc;
                output.Flush(true);
            }
            catch (Exception ex) { failure = ex; }
            finally
            {
                try { output.Dispose(); }
                catch (Exception ex) { failure = failure ?? ex; }
                lock (active) active.Remove(path);
                completed.TrySetResult(true);
            }
        }

        // Finish already flushed the trailer to disk. Pin the source while
        // checking its identity and, for Save As, copying the entire file.
        internal void SaveCompleted(string source, string destination)
        {
            if (!HasSavedRows) throw new IOException(Get("RecordIncomplete"));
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
                    if (continuation == null) File.Delete(path);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { LastError = ex.Message; }
                finally { output = null; continuation = null; previous = latest = null; }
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
            if (continuation?.RestoredCheckpoint == true) failure = null;
            continuation = null;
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
