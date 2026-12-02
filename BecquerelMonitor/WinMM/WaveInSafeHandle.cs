using Microsoft.Win32.SafeHandles;
using System;

namespace WinMM
{
    // Token: 0x020001A1 RID: 417
    sealed class WaveInSafeHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        // Token: 0x060014FD RID: 5373 RVA: 0x0006B6E8 File Offset: 0x000698E8
        public WaveInSafeHandle() : base(true)
        {
        }

        // Token: 0x060014FE RID: 5374 RVA: 0x0006B6F4 File Offset: 0x000698F4
        public WaveInSafeHandle(IntPtr tempHandle) : base(true)
        {
            this.handle = tempHandle;
        }

        // Called under WaveIn's start/stop lock after the worker and buffers have drained.
        internal void CloseDevice()
        {
            var result = NativeMethods.waveInClose(this.handle);
            // An invalid native handle is already gone. Other errors leave it owned for retry.
            if (result != NativeMethods.MMSYSERROR.MMSYSERR_INVALHANDLE)
            {
                NativeMethods.Throw(result, NativeMethods.ErrorSource.WaveIn);
            }
            this.SetHandleAsInvalid();
        }

        // Token: 0x060014FF RID: 5375 RVA: 0x0006B704 File Offset: 0x00069904
        protected override bool ReleaseHandle()
        {
            // SafeHandle is already marked closed here, so pass the native handle directly.
            return NativeMethods.waveInClose(this.handle) == NativeMethods.MMSYSERROR.MMSYSERR_NOERROR;
        }
    }
}
