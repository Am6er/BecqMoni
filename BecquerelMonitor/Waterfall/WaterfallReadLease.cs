using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace BecquerelMonitor
{
    // A level 2 oplock is a notification, not a deny-write share. A write
    // completes the request without waiting for acknowledgement from the UI.
    // Timestamps and scattered row checks alone cannot validate a cached CRC.
    internal sealed class WaterfallReadLease : IDisposable
    {
        const uint RequestLevel2 = 0x90004, Overlapped = 0x40000000;
        const int Pending = 997;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFile(string path, uint access, FileShare share,
            IntPtr attributes, FileMode mode, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle file, uint code, IntPtr input,
            int sizeIn, IntPtr output, int sizeOut, IntPtr returned, IntPtr overlapped);

        [DllImport("kernel32.dll")]
        static extern bool CancelIoEx(SafeFileHandle file, IntPtr overlapped);

        [StructLayout(LayoutKind.Sequential)]
        struct FileId
        {
            public ulong Volume;
            public Guid Id;
        }

        [DllImport("kernel32.dll")]
        static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int info, out FileId id, int size);

        readonly SafeFileHandle file;
        readonly ManualResetEvent broken = new ManualResetEvent(false);
        readonly FileId original;
        readonly IntPtr request;
        bool pending;

        WaterfallReadLease(SafeFileHandle handle, FileId id)
        {
            file = handle;
            original = id;
            request = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(NativeOverlapped)));
            Marshal.StructureToPtr(new NativeOverlapped { EventHandle = broken.SafeWaitHandle.DangerousGetHandle() },
                request, false);
        }

        static bool Identify(SafeFileHandle handle, out FileId id) =>
            GetFileInformationByHandleEx(handle, 18, out id, Marshal.SizeOf(typeof(FileId))) && id.Id != Guid.Empty;

        internal static WaterfallReadLease TryOpen(string path)
        {
            var handle = CreateFile(path, 0x80000000, FileShare.ReadWrite | FileShare.Delete,
                IntPtr.Zero, FileMode.Open, Overlapped, IntPtr.Zero);
            if (handle.IsInvalid || !Identify(handle, out var id))
            {
                handle.Dispose();
                return null;
            }
            var lease = new WaterfallReadLease(handle, id);
            if (!DeviceIoControl(handle, RequestLevel2, IntPtr.Zero, 0, IntPtr.Zero, 0, IntPtr.Zero, lease.request)
                && Marshal.GetLastWin32Error() == Pending)
            {
                lease.pending = true;
                return lease;
            }
            lease.Dispose();
            return null;
        }

        internal bool Broken
        {
            get { lock (broken) return !pending || broken.WaitOne(0); }
        }

        internal bool SameFile(WaterfallReadLease prior) => prior != null &&
            original.Volume == prior.original.Volume && original.Id == prior.original.Id;

        internal bool Protects(SafeFileHandle handle) =>
            !Broken && Identify(handle, out var id) && id.Volume == original.Volume && id.Id == original.Id && !Broken;

        internal bool Current(string path)
        {
            if (Broken) return false;
            // Rename/replacement need not write to the original file.
            using (var now = CreateFile(path, 0, FileShare.ReadWrite | FileShare.Delete,
                IntPtr.Zero, FileMode.Open, 0, IntPtr.Zero))
                return !now.IsInvalid && Protects(now);
        }

        public void Dispose()
        {
            lock (broken)
            {
                if (file.IsClosed) return;
                if (pending)
                {
                    CancelIoEx(file, request);
                    broken.WaitOne();
                    pending = false;
                }
                file.Dispose();
                Marshal.FreeHGlobal(request);
                broken.Dispose();
            }
        }
    }
}
