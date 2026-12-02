using CoreAudioApi.Interfaces;
using System;
using System.Runtime.InteropServices;

namespace CoreAudioApi
{
    // Token: 0x020001C4 RID: 452
    public class MMDeviceCollection
    {
        // Token: 0x1700069B RID: 1691
        // (get) Token: 0x060015F9 RID: 5625 RVA: 0x0006D5BC File Offset: 0x0006B7BC
        public int Count
        {
            get
            {
                uint result;
                Marshal.ThrowExceptionForHR(this._MMDeviceCollection.GetCount(out result));
                return (int)result;
            }
        }

        // Token: 0x1700069C RID: 1692
        public MMDevice this[int index]
        {
            get
            {
                IMMDevice realDevice;
                Marshal.ThrowExceptionForHR(this._MMDeviceCollection.Item((uint)index, out realDevice));
                if (realDevice == null)
                {
                    throw new InvalidOperationException("Core Audio returned no endpoint for the requested index.");
                }

                return new MMDevice(realDevice);
            }
        }

        internal MMDevice FindById(string endpointId)
        {
            int count = this.Count;
            for (int index = 0; index < count; index++)
            {
                IMMDevice device;
                if (this._MMDeviceCollection.Item((uint)index, out device) < 0 || device == null)
                {
                    continue;
                }

                string id;
                if (device.GetId(out id) >= 0 && string.Equals(id, endpointId, StringComparison.Ordinal))
                {
                    return new MMDevice(device);
                }
            }

            return null;
        }

        // Token: 0x060015FB RID: 5627 RVA: 0x0006D608 File Offset: 0x0006B808
        internal MMDeviceCollection(IMMDeviceCollection parent)
        {
            this._MMDeviceCollection = parent;
        }

        // Token: 0x04000CA1 RID: 3233
        IMMDeviceCollection _MMDeviceCollection;
    }
}
