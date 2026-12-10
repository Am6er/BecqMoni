using System;

namespace CoreAudioApi
{
    // Token: 0x020001DF RID: 479
    public static class PKEY
    {
        // Token: 0x04000D04 RID: 3332
        public static readonly Guid PKEY_Device_FriendlyName = new Guid(2757502286u, 57116, 20221, 128, 32, 103, 209, 70, 168, 80, 224);

        // Token: 0x04000D05 RID: 3333
        public static readonly Guid PKEY_Device_DeviceDesc = new Guid(2757502286u, 57116, 20221, 128, 32, 103, 209, 70, 168, 80, 224);

        // Token: 0x04000D06 RID: 3334
        public static readonly Guid PKEY_DeviceInterface_FriendlyName = new Guid(40784238u, 47124, 16715, 131, 205, 133, 109, 111, 239, 72, 34);

        // Token: 0x04000D07 RID: 3335
        public static readonly Guid PKEY_AudioEndpoint_FormFactor = new Guid(497408003u, 54418, 20189, 140, 35, 224, 192, byte.MaxValue, 238, 127, 14);

        // Token: 0x04000D08 RID: 3336
        public static readonly Guid PKEY_AudioEndpoint_ControlPanelPageProvider = new Guid(497408003u, 54418, 20189, 140, 35, 224, 192, byte.MaxValue, 238, 127, 14);

        // Token: 0x04000D09 RID: 3337
        public static readonly Guid PKEY_AudioEndpoint_Association = new Guid(497408003u, 54418, 20189, 140, 35, 224, 192, byte.MaxValue, 238, 127, 14);

        // Token: 0x04000D0A RID: 3338
        public static readonly Guid PKEY_AudioEndpoint_PhysicalSpeakers = new Guid(497408003u, 54418, 20189, 140, 35, 224, 192, byte.MaxValue, 238, 127, 14);

        // Token: 0x04000D0B RID: 3339
        public static readonly Guid PKEY_AudioEndpoint_GUID = new Guid(497408003u, 54418, 20189, 140, 35, 224, 192, byte.MaxValue, 238, 127, 14);

        // Token: 0x04000D0C RID: 3340
        public static readonly Guid PKEY_AudioEndpoint_Disable_SysFx = new Guid(497408003u, 54418, 20189, 140, 35, 224, 192, byte.MaxValue, 238, 127, 14);

        // Token: 0x04000D0D RID: 3341
        public static readonly Guid PKEY_AudioEndpoint_FullRangeSpeakers = new Guid(497408003u, 54418, 20189, 140, 35, 224, 192, byte.MaxValue, 238, 127, 14);

        // Token: 0x04000D0E RID: 3342
        public static readonly Guid PKEY_AudioEngine_DeviceFormat = new Guid(4053730893u, 2092, 20007, 188, 115, 104, 130, 161, 187, 142, 76);

        // Full property keys used when a format defines more than one property.
        public static readonly PropertyKey Device_FriendlyNameKey = Key(PKEY_Device_FriendlyName, 14);
        public static readonly PropertyKey Device_DeviceDescKey = Key(PKEY_Device_DeviceDesc, 2);
        public static readonly PropertyKey DeviceInterface_FriendlyNameKey = Key(PKEY_DeviceInterface_FriendlyName, 2);
        public static readonly PropertyKey AudioEndpoint_FormFactorKey = Key(PKEY_AudioEndpoint_FormFactor, 0);
        public static readonly PropertyKey AudioEndpoint_ControlPanelPageProviderKey = Key(PKEY_AudioEndpoint_ControlPanelPageProvider, 1);
        public static readonly PropertyKey AudioEndpoint_AssociationKey = Key(PKEY_AudioEndpoint_Association, 2);
        public static readonly PropertyKey AudioEndpoint_PhysicalSpeakersKey = Key(PKEY_AudioEndpoint_PhysicalSpeakers, 3);
        public static readonly PropertyKey AudioEndpoint_GUIDKey = Key(PKEY_AudioEndpoint_GUID, 4);
        public static readonly PropertyKey AudioEndpoint_Disable_SysFxKey = Key(PKEY_AudioEndpoint_Disable_SysFx, 5);
        public static readonly PropertyKey AudioEndpoint_FullRangeSpeakersKey = Key(PKEY_AudioEndpoint_FullRangeSpeakers, 6);
        public static readonly PropertyKey AudioEngine_DeviceFormatKey = Key(PKEY_AudioEngine_DeviceFormat, 0);

        static PropertyKey Key(Guid format, int propertyId)
        {
            return new PropertyKey { fmtid = format, pid = propertyId };
        }
    }
}
