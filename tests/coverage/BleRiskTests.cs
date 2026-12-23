using System;
using System.IO;
using System.Linq;
using System.Reflection;
using BecquerelMonitor;

// Decoded-payload replay only. No Bluetooth discovery, pairing, serials or raw recordings in git.
static class BleRiskTests
{
    static void Check(bool ok, string why) { if (!ok) throw new InvalidDataException(why); }

    static byte[] RadiaPacket()
    {
        using (var stream = new MemoryStream())
        using (var w = new BinaryWriter(stream))
        {
            w.Write(new byte[16]);
            w.Write(90001); w.Write(-1.5f); w.Write(3.125f); w.Write(0.00001f);
            w.Write((ushort)0x11); w.Write((byte)255);
            w.Write((ushort)0x22); w.Write((sbyte)-128); w.Write((sbyte)127);
            w.Write((ushort)0x13); w.Write((short)30000);
            w.Write((ushort)0x14); w.Write(new byte[] { 0, 0x80, 0x01 }); // +98304
            w.Write((ushort)0x14); w.Write(new byte[] { 0, 0, 255 }); // -65536
            w.Write((ushort)0x25); w.Write(2000000000); w.Write(int.MaxValue);
            w.Write((ushort)(1016 << 4));
            w.Seek(0, SeekOrigin.Begin); w.Write((int)stream.Length - 4);
            return stream.ToArray();
        }
    }

    static void RefuseRadia(byte[] payload, string why)
    {
        try { new RCSpectrum { buffer = payload, SIZE = payload.Length }.DecodePacket(); }
        catch (InvalidDataException) { return; }
        throw new Exception(why);
    }

    public static void TestRadiaCodeBlocks()
    {
        byte[] raw = RadiaPacket();
        var packet = new RCSpectrum { buffer = raw, SIZE = raw.Length };
        packet.DecodePacket();
        int[] expected = { 255, 127, 254, 30254, 128558, 63022, 2000000000, int.MaxValue };
        Check(packet.SPECTRUM.SequenceEqual(expected.Concat(new int[1016])) && packet.TIME_S == 90001 &&
            packet.A0 == -1.5f && packet.A1 == 3.125f && packet.A2 == 0.00001f, "BLE RadiaCode block values");
        var snapshot = new RadiaCodeInDataReadyArgs(packet.SPECTRUM, (int)packet.TIME_S,
            packet.SPECTRUM.Sum(c => (long)c));
        packet.SPECTRUM[0] = 0;
        Check(snapshot.Hystogram[0] == 255 && snapshot.SUM == expected.Sum(c => (long)c), "RadiaCode snapshot ownership");
        BitConverter.GetBytes(int.MaxValue).CopyTo(raw, 16);
        packet.DecodePacket();
        Check(packet.TIME_S == int.MaxValue, "RadiaCode maximum time");
        BitConverter.GetBytes(0x80000000u).CopyTo(raw, 16);
        RefuseRadia(raw, "RadiaCode time overflow accepted");
        BitConverter.GetBytes(90001).CopyTo(raw, 16);
        var negative = (byte[])raw.Clone();
        negative[34] = 1; // 1 plus the following -128 delta
        RefuseRadia(negative, "RadiaCode negative delta accepted");
        for (int i = 0; i < raw.Length; i++)
            RefuseRadia(raw.Take(i).ToArray(), "RadiaCode truncated payload " + i);
        raw[raw.Length - 3] = 128; // absolute unsigned 0x80ffffff cannot fit an Int32 bin
        RefuseRadia(raw, "RadiaCode unsigned overflow accepted");
    }

    static int[] Obsidian(byte[] raw, int chunk, int seconds)
    {
        var type = typeof(ObsidianIn).GetNestedType("ObsidianSpectrumPacket", BindingFlags.NonPublic);
        object packet = Activator.CreateInstance(type, true);
        for (int offset = 0; offset < raw.Length; offset += chunk)
            type.GetMethod("Append").Invoke(packet, new object[] { raw.Skip(offset).Take(chunk).ToArray() });
        try { type.GetMethod("Decode").Invoke(packet, null); }
        catch (TargetInvocationException e) when (e.InnerException is InvalidDataException)
        {
            Check(!(bool)type.GetField("COMPLETE").GetValue(packet) && type.GetField("SPECTRUM").GetValue(packet) == null,
                "partial Obsidian published");
            return null;
        }
        Check((bool)type.GetField("COMPLETE").GetValue(packet) && (int)type.GetField("TIME_S").GetValue(packet) == seconds,
            "Obsidian time");
        return (int[])type.GetField("SPECTRUM").GetValue(packet);
    }

    public static void TestObsidianPayload()
    {
        byte[] raw = new byte[4102];
        int[] bins = Enumerable.Range(0, 1024).Select(i => i * 2000).ToArray();
        bins[1023] = int.MaxValue;
        Buffer.BlockCopy(bins, 0, raw, 0, 4096);
        BitConverter.GetBytes(90001).CopyTo(raw, 4096);
        raw[4100] = 0xff; raw[4101] = 0xfe;
        foreach (int chunk in new[] { 19, 244, 512 })
        foreach (int length in new[] { 4100, 4102 })
        {
            var decoded = Obsidian(raw.Take(length).ToArray(), chunk, 90001);
            Check(decoded != null && decoded.SequenceEqual(bins), "Obsidian channel values");
            var snapshot = new ObsidianInDataReadyArgs(decoded, 90001, decoded.Sum(c => (long)c));
            decoded[1023] = 0;
            Check(snapshot.Hystogram[1023] == int.MaxValue && snapshot.SUM == bins.Sum(c => (long)c),
                "Obsidian snapshot ownership");
        }
        var bad = (byte[])raw.Clone(); bad[4095] = 128;
        Check(Obsidian(bad, 244, 90001) == null, "Obsidian unsigned overflow accepted");
        Check(Obsidian(raw.Take(4099).ToArray(), 244, 90001) == null, "Obsidian incomplete time accepted");
        BitConverter.GetBytes(int.MaxValue).CopyTo(raw, 4096);
        Check(Obsidian(raw, 244, int.MaxValue) != null, "Obsidian maximum time");
        BitConverter.GetBytes(0x80000000u).CopyTo(raw, 4096);
        Check(Obsidian(raw, 244, 0) == null, "Obsidian time overflow accepted");
    }
}
