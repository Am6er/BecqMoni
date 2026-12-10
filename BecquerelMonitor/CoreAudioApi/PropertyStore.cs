using CoreAudioApi.Interfaces;
using System;
using System.Runtime.InteropServices;

namespace CoreAudioApi
{
    // Token: 0x020001C3 RID: 451
    public class PropertyStore
    {
        // Token: 0x17000698 RID: 1688
        // (get) Token: 0x060015F2 RID: 5618 RVA: 0x0006D45C File Offset: 0x0006B65C
        public int Count
        {
            get
            {
                int result;
                Marshal.ThrowExceptionForHR(this._Store.GetCount(out result));
                return result;
            }
        }

        // Token: 0x17000699 RID: 1689
        public PropertyStoreProperty this[int index]
        {
            get
            {
                PropertyKey key = this.Get(index);
                return new PropertyStoreProperty(key, this.ReadValue(key));
            }
        }

        // Token: 0x060015F4 RID: 5620 RVA: 0x0006D4B4 File Offset: 0x0006B6B4
        public bool Contains(Guid guid)
        {
            for (int i = 0; i < this.Count; i++)
            {
                if (this.Get(i).fmtid == guid)
                {
                    return true;
                }
            }
            return false;
        }

        // Token: 0x1700069A RID: 1690
        public PropertyStoreProperty this[Guid guid]
        {
            get
            {
                for (int i = 0; i < this.Count; i++)
                {
                    PropertyKey key = this.Get(i);
                    if (key.fmtid == guid)
                    {
                        return new PropertyStoreProperty(key, this.ReadValue(key));
                    }
                }
                return null;
            }
        }

        public bool Contains(PropertyKey key)
        {
            return this.HasKey(key);
        }

        public PropertyStoreProperty this[PropertyKey key]
        {
            get
            {
                return this.HasKey(key) ? new PropertyStoreProperty(key, this.ReadValue(key)) : null;
            }
        }

        bool HasKey(PropertyKey key)
        {
            int length = this.Count;
            for (int i = 0; i < length; i++)
            {
                PropertyKey item = this.Get(i);
                if (item.fmtid == key.fmtid && item.pid == key.pid)
                    return true;
            }
            return false;
        }

        // Token: 0x060015F6 RID: 5622 RVA: 0x0006D554 File Offset: 0x0006B754
        public PropertyKey Get(int index)
        {
            PropertyKey result;
            Marshal.ThrowExceptionForHR(this._Store.GetAt(index, out result));
            return result;
        }

        // Token: 0x060015F7 RID: 5623 RVA: 0x0006D57C File Offset: 0x0006B77C
        public PropVariant GetValue(int index)
        {
            return this.ReadValue(this.Get(index));
        }

        PropVariant ReadValue(PropertyKey key)
        {
            NativePropVariant value;
            Marshal.ThrowExceptionForHR(this._Store.GetValue(ref key, out value));
            try
            {
                // Copy strings and blobs into managed memory before clearing the native value.
                return new PropVariant(value.Value);
            }
            finally
            {
                value.Clear();
            }
        }

        // Token: 0x060015F8 RID: 5624 RVA: 0x0006D5AC File Offset: 0x0006B7AC
        internal PropertyStore(IPropertyStore store)
        {
            this._Store = store;
        }

        // Token: 0x04000CA0 RID: 3232
        IPropertyStore _Store;
    }
}
