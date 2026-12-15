using System;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace BecquerelMonitor
{
    internal static class WaterfallWorkers
    {
        // SYSTEM_LOGICAL_PROCESSOR_INFORMATION. The union occupies 16 bytes.
        [StructLayout(LayoutKind.Sequential)]
        struct ProcessorInfo
        {
            internal UIntPtr Mask;
            internal int Relationship;
            internal ulong Reserved1, Reserved2;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetLogicalProcessorInformation([Out] ProcessorInfo[] buffer, ref uint length);

        // Count a physical core once if at least one of its logical processors
        // belongs to this process. Query again on the next scan if affinity changes.
        internal static int AvailableCores()
        {
            int logical = Environment.ProcessorCount;
            if (logical <= 1) return 1;
            try
            {
                uint bytes = 0;
                GetLogicalProcessorInformation(null, ref bytes);
                int size = Marshal.SizeOf(typeof(ProcessorInfo));
                if (bytes != 0 && bytes % size == 0)
                {
                    var info = new ProcessorInfo[bytes / size];
                    if (GetLogicalProcessorInformation(info, ref bytes))
                    {
                        ulong affinity;
                        using (var process = Process.GetCurrentProcess())
                            affinity = unchecked((ulong)process.ProcessorAffinity.ToInt64());
                        int count = 0;
                        foreach (var item in info)
                            if (item.Relationship == 0 && (item.Mask.ToUInt64() & affinity) != 0) count++;
                        if (count != 0) return Math.Min(count, logical);
                    }
                }
            }
            catch (Exception ex) when (ex is EntryPointNotFoundException || ex is DllNotFoundException ||
                ex is System.ComponentModel.Win32Exception || ex is NotSupportedException ||
                ex is System.Security.SecurityException) { }
            return Math.Max(1, logical / 2);
        }

        internal static int Count(int cores, long rows, int lines)
        {
            // A worker opens an independent snapshot. Bound memory and avoid
            // starting threads for small slices or more workers than image lines.
            return (int)Math.Max(1, Math.Min(rows / 4096, Math.Min(lines, Math.Min(cores, 16))));
        }

        internal static bool TryRun(AswfV7Reader source, int count, CancellationToken token,
            Action<AswfV7Reader, int, CancellationToken> scan)
        {
            var readers = new AswfV7Reader[count];
            readers[0] = source;
            try
            {
                // All or nothing before the first output is touched. If a new
                // snapshot is unavailable the caller still owns the original one.
                for (int i = 1; i < count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    readers[i] = source.TryOpenPartition();
                    if (readers[i] == null) return false;
                }
                Run(count, token, (i, ct) => scan(readers[i], i, ct));
                return true;
            }
            finally
            {
                for (int i = 1; i < count; i++) readers[i]?.Dispose();
            }
        }

        static void Run(int count, CancellationToken token, Action<int, CancellationToken> scan)
        {
            token.ThrowIfCancellationRequested();
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                Exception failure = null;
                void Work(int index)
                {
                    try
                    {
                        stop.Token.ThrowIfCancellationRequested();
                        scan(index, stop.Token);
                    }
                    catch (Exception ex)
                    {
                        if (Interlocked.CompareExchange(ref failure, ex, null) == null) stop.Cancel();
                    }
                }

                // Reuse the background render thread. Dedicated readers avoid waiting
                // for the .NET Framework pool to grow during the first large scan.
                var jobs = new Task[count - 1];
                int started = 0;
                try
                {
                    for (; started < jobs.Length && !stop.IsCancellationRequested; started++)
                    {
                        int index = started + 1;
                        jobs[started] = Task.Factory.StartNew(() => Work(index), CancellationToken.None,
                            TaskCreationOptions.LongRunning, TaskScheduler.Default);
                    }
                    Work(0);
                }
                catch
                {
                    stop.Cancel();
                    throw;
                }
                finally
                {
                    // No task may outlive the snapshot or publish into a cancelled frame.
                    for (int i = 0; i < started; i++) jobs[i].GetAwaiter().GetResult();
                }
                token.ThrowIfCancellationRequested();
                if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
            }
        }
    }
}
