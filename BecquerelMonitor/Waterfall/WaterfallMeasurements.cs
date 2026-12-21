using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace BecquerelMonitor
{
    // One sparse set per screen line or resident summary. Missing fields never
    // contribute a zero. Keep timestamps and category codes as discrete values.
    internal sealed class WaterfallMeasurements : Dictionary<string, WaterfallMeasurements.Sample>
    {
        internal struct Sample
        {
            internal string Unit;
            internal double Value, Weight;
        }

        internal long Bytes { get; private set; } = 128;

        void Put(string key, double value, double weight = 0, string unit = null)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return;
            if (!TryGetValue(key, out var old))
                Bytes += 192 + 2L * (key.Length + (unit?.Length ?? 0));
            else if (weight > 0 && old.Weight > 0)
            {
                double sum = old.Weight + weight;
                value = old.Value * (old.Weight / sum) + value * (weight / sum);
                weight = sum;
            }
            this[key] = new Sample { Value = value, Unit = unit, Weight = weight };
        }

        internal static void Merge(ref WaterfallMeasurements target, WaterfallMeasurements source)
        {
            if (source == null) return;
            if (target == null) target = new WaterfallMeasurements();
            foreach (var item in source)
                target.Put(item.Key, item.Value.Value, item.Value.Weight, item.Value.Unit);
        }

        internal static void AddRow(ref WaterfallMeasurements target, AswfRow row)
        {
            if (row.Fields == null) return;
            var data = target;
            foreach (var item in row.Fields)
            {
                int id = item.Key;
                if (id >= 11 && id <= 20 && row.SourceMajor != 8) continue;
                byte[] b = item.Value;
                switch (id)
                {
                    case 4:
                    case 0x800a:
                        if (data == null) data = new WaterfallMeasurements();
                        data.Put("RowFlags", row.RowFlags);
                        data.Put("SatChannels", id == 4 ? BitConverter.ToUInt16(b, 2) : BitConverter.ToUInt32(b, 2));
                        data.Put("SatLost", BitConverter.ToUInt32(b, b.Length - 4));
                        break;
                    case 5:
                    case 14:
                        long ticks = BitConverter.ToInt64(b, 0);
                        if (ticks == long.MinValue) break;
                        if (data == null) data = new WaterfallMeasurements();
                        data.Put(id == 5 ? "RowStart" : "GpsTime", ticks / (double)TimeSpan.TicksPerSecond);
                        break;
                    case 6:
                        uint seconds = BitConverter.ToUInt32(b, 0);
                        if (seconds == 0 || (row.RowFlags & 0x40) != 0) break;
                        if (data == null) data = new WaterfallMeasurements();
                        data.Put("LegacyTime", seconds);
                        break;
                    case 7:
                        if (data == null) data = new WaterfallMeasurements();
                        data.Put("Elapsed", BitConverter.ToUInt64(b, 0) / 1000000.0);
                        break;
                    case 8:
                        if (!row.HasTelemetry || row.LiveSeconds <= 0) break;
                        if (data == null) data = new WaterfallMeasurements();
                        var sensors = Aswf.Json.Object(Aswf.Json.Parse(Encoding.UTF8.GetString(b)), "telemetry");
                        foreach (var sensor in sensors)
                        {
                            var measurement = Aswf.Json.Object(sensor.Value, "sensor");
                            data.Put("sensor:" + sensor.Key, Convert.ToDouble(measurement["value"],
                                CultureInfo.InvariantCulture), row.LiveSeconds, (string)measurement["unit"]);
                        }
                        break;
                    case 0x8009:
                        if (data == null) data = new WaterfallMeasurements();
                        data.Put("GridChannels", BitConverter.ToUInt32(b, 0));
                        for (int i = 0; i < b[4]; i++)
                            data.Put("coef:" + i.ToString(CultureInfo.InvariantCulture), BitConverter.ToDouble(b, 5 + i * 8));
                        break;
                    case 12:
                    case 16:
                    case 17:
                    case 18:
                        if (row.LiveSeconds <= 0) break;
                        if (data == null) data = new WaterfallMeasurements();
                        data.Put(id == 12 ? "DoseComp" : id == 16 ? "HeightGps" : id == 17 ? "GroundSpeed" : "Pressure",
                            BitConverter.ToSingle(b, 0), row.LiveSeconds);
                        break;
                    case 20:
                        if (data == null) data = new WaterfallMeasurements();
                        data.Put("Provider", b[0]);
                        break;
                }
            }
            target = data;
        }
    }
}
