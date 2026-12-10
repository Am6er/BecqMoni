using System;
using System.Collections.Generic;
using System.IO;
using System.Xml;
using System.Xml.Schema;
using System.Xml.Serialization;

namespace BecquerelMonitor
{
    // Token: 0x0200002A RID: 42
    public class PulseData : List<Pulse>, IXmlSerializable
    {
        // Token: 0x06000236 RID: 566 RVA: 0x00008ED8 File Offset: 0x000070D8
        public XmlSchema GetSchema()
        {
            return null;
        }

        const int PulseBytes = sizeof(long) + sizeof(double) + sizeof(int);
        const int Base64LineBytes = 96;
        const int PulsesPerWrite = 24; // Five complete base64 lines.

        public void ReadXml(XmlReader reader)
        {
            base.Clear();
            byte[] buffer = new byte[1000 * PulseBytes];
            try
            {
                int filled = 0;
                while (true)
                {
                    int read = reader.ReadElementContentAsBase64(buffer, filled, buffer.Length - filled);
                    if (read == 0)
                    {
                        if (filled % PulseBytes != 0)
                        {
                            throw new XmlException(Properties.Resources.ResourceManager.GetString("PulseRecordTruncated"));
                        }
                        ReadPulses(buffer, filled);
                        return;
                    }

                    filled += read;
                    if (filled == buffer.Length)
                    {
                        ReadPulses(buffer, filled);
                        filled = 0;
                    }
                }
            }
            catch
            {
                base.Clear();
                throw;
            }
        }

        void ReadPulses(byte[] buffer, int count)
        {
            for (int offset = 0; offset < count; offset += PulseBytes)
            {
                base.Add(new Pulse(BitConverter.ToInt64(buffer, offset),
                    BitConverter.ToDouble(buffer, offset + sizeof(long)),
                    BitConverter.ToInt32(buffer, offset + sizeof(long) + sizeof(double))));
            }
        }

        public void WriteXml(XmlWriter writer)
        {
            GlobalConfigInfo globalConfig = GlobalConfigManager.GetInstance().GlobalConfig;
            if (!globalConfig.DoSaveRawPulseData)
            {
                return;
            }

            // WaveIn adds pulses under the same lock through PulseCollection.Add.
            // Keep the list lock out of the XML writer and retain the saved pulse order.
            Pulse[] snapshot;
            lock (this)
            {
                snapshot = base.ToArray();
            }
            if (snapshot.Length == 0)
            {
                return;
            }

            byte[] buffer = new byte[PulsesPerWrite * PulseBytes];
            writer.WriteString("\r\n");
            using (var stream = new MemoryStream(buffer))
            using (var binary = new BinaryWriter(stream))
            {
                for (int index = 0; index < snapshot.Length;)
                {
                    int batch = Math.Min(PulsesPerWrite, snapshot.Length - index);
                    stream.Position = 0;
                    int end = index + batch;
                    for (; index < end; index++)
                    {
                        Pulse pulse = snapshot[index];
                        binary.Write(pulse.Time);
                        binary.Write(pulse.Height);
                        binary.Write(pulse.Width);
                    }

                    int used = batch * PulseBytes;
                    for (int offset = 0; offset < used; offset += Base64LineBytes)
                    {
                        writer.WriteBase64(buffer, offset, Math.Min(Base64LineBytes, used - offset));
                        writer.WriteString("\r\n");
                    }
                }
            }
        }
    }
}
