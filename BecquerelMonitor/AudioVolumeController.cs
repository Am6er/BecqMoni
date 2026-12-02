using BecquerelMonitor.Properties;
using CoreAudioApi;
using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace BecquerelMonitor
{
    // Token: 0x02000132 RID: 306
    public class AudioVolumeController
    {
        [DllImport("winmm.dll", ExactSpelling = true)]
        private static extern uint waveInMessage(UIntPtr deviceId, uint message, ref UIntPtr bufferSize, UIntPtr reserved);

        [DllImport("winmm.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint waveInMessage(UIntPtr deviceId, uint message, StringBuilder buffer, UIntPtr bufferSize);

        // Token: 0x06000FE2 RID: 4066 RVA: 0x00057900 File Offset: 0x00055B00
        public void SetVolume(int deviceid, float value)
        {
            this.GetEndpointVolume(deviceid).MasterVolumeLevelScalar = value;
        }

        // Token: 0x06000FE3 RID: 4067 RVA: 0x00057928 File Offset: 0x00055B28
        public float GetVolume(int deviceid)
        {
            return this.GetEndpointVolume(deviceid).MasterVolumeLevelScalar;
        }

        private AudioEndpointVolume GetEndpointVolume(int deviceId)
        {
            MMDevice device = this.FindDevice(deviceId);
            if (device == null)
            {
                throw new InvalidOperationException(Resources.ERRAudioDeviceNotFound);
            }

            return device.AudioEndpointVolume;
        }

        // Token: 0x06000FE4 RID: 4068 RVA: 0x0005794C File Offset: 0x00055B4C
        public MMDevice FindDevice(int deviceId)
        {
            UIntPtr waveDevice = new UIntPtr(unchecked((uint)deviceId));
            UIntPtr bufferSize = UIntPtr.Zero;
            if (waveInMessage(waveDevice, DRV_QUERYFUNCTIONINSTANCEIDSIZE, ref bufferSize, UIntPtr.Zero) != 0)
            {
                return null;
            }

            // WinMM reports the UTF-16 buffer size in bytes, including the terminator.
            ulong bytes = bufferSize.ToUInt64();
            if (bytes <= sizeof(char) || bytes > int.MaxValue || bytes % sizeof(char) != 0)
            {
                return null;
            }

            StringBuilder endpointId = new StringBuilder((int)(bytes / sizeof(char)));
            if (waveInMessage(waveDevice, DRV_QUERYFUNCTIONINSTANCEID, endpointId, bufferSize) != 0 || endpointId.Length == 0)
            {
                return null;
            }

            MMDeviceEnumerator enumerator = new MMDeviceEnumerator();
            MMDeviceCollection devices = enumerator.EnumerateAudioEndPoints(EDataFlow.eCapture, EDeviceState.DEVICE_STATEMASK_ALL);
            return devices.FindById(endpointId.ToString());
        }

        // Token: 0x06000FE5 RID: 4069 RVA: 0x00057A00 File Offset: 0x00055C00
        public string GetCompleteDeviceName(MMDevice device)
        {
            Guid guid = new Guid("b3f8fa53-0004-438e-9003-51a46e139bfc");
            PropertyStore properties = device.Properties;
            // `A244`. Значение свойства прибора — `object` из PROPVARIANT: у одних
            // ключей там строка, у других число. `object.ToString()` для числа идёт
            // по культуре потока, поэтому печать проходит единственной дверью с
            // инвариантом. `Convert.ToString(null, ...)` отдаёт пустую строку там,
            // где прежний код бросал бы NullReferenceException, — и это лучше:
            // отсутствующее свойство не должно ронять сбор имени устройства.
            return device.FriendlyName + "("
                + Convert.ToString(properties[guid].Value, CultureInfo.InvariantCulture) + ")";
        }

        // Token: 0x04000938 RID: 2360
        const uint DRV_RESERVED = 2048u;

        // Token: 0x04000939 RID: 2361
        const uint DRV_QUERYFUNCTIONINSTANCEID = 2065u;

        // Token: 0x0400093A RID: 2362
        const uint DRV_QUERYFUNCTIONINSTANCEIDSIZE = 2066u;
    }
}
