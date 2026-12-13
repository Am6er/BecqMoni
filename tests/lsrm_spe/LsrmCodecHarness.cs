using System;
using System.IO;
using System.Text;
using BecquerelMonitor.Utils;

namespace LsrmCodecHarness
{
    class Program
    {
        static int Main(string[] args)
        {
            if (args.Length < 3)
            {
                Console.Error.WriteLine("Usage: LsrmCodecHarness <parse|roundtrip> <in.spe> <out.json> [out.spe]");
                return 2;
            }

            string cmd = args[0];
            string inSpe = args[1];
            string outJson = args[2];
            string outSpe = null;

            if (cmd == "parse")
            {
                if (args.Length != 3)
                {
                    Console.Error.WriteLine("Usage: LsrmCodecHarness parse <in.spe> <out.json>");
                    return 2;
                }
            }
            else if (cmd == "roundtrip")
            {
                if (args.Length != 4)
                {
                    Console.Error.WriteLine("Usage: LsrmCodecHarness roundtrip <in.spe> <out.spe> <out.json>");
                    return 2;
                }
                outSpe = args[2];
                outJson = args[3];
            }
            else
            {
                Console.Error.WriteLine("Unknown command: " + cmd);
                return 2;
            }

            try
            {
                byte[] data = File.ReadAllBytes(inSpe);
                LsrmSpeData spe = LsrmSpeFile.Parse(data);

                if (outSpe != null)
                {
                    byte[] rebuilt = LsrmSpeFile.Build(spe);
                    File.WriteAllBytes(outSpe, rebuilt);
                }

                string json = BuildJson(spe);
                File.WriteAllText(outJson, json, new UTF8Encoding(false));
                return 0;
            }
            catch (Exception ex)
            {
                string errJson = "{\"ok\":false,\"error\":\"" + EscapeJson(ex.GetType().Name + ": " + ex.Message) + "\"}";
                try
                {
                    File.WriteAllText(outJson, errJson, new UTF8Encoding(false));
                }
                catch
                {
                    // ignore write failure
                }
                return 1;
            }
        }

        static string BuildJson(LsrmSpeData d)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("{\"ok\":true");

            // channels
            int channels = d.Counts != null ? d.Counts.Length : 0;
            sb.Append(",\"channels\":").Append(channels.ToString(System.Globalization.CultureInfo.InvariantCulture));

            // total
            long total = 0;
            if (d.Counts != null)
            {
                foreach (uint c in d.Counts) total += c;
            }
            sb.Append(",\"total\":").Append(total.ToString(System.Globalization.CultureInfo.InvariantCulture));

            // counts
            sb.Append(",\"counts\":[");
            if (d.Counts != null)
            {
                for (int i = 0; i < d.Counts.Length; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(d.Counts[i].ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
            }
            sb.Append(']');

            // live
            sb.Append(",\"live\":").Append(FormatDouble(d.LiveTime));

            // real
            sb.Append(",\"real\":").Append(FormatDouble(d.RealTime));

            // start
            sb.Append(",\"start\":");
            if (d.Start.HasValue)
            {
                sb.Append('"').Append(d.Start.Value.ToString("yyyy-MM-ddTHH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture)).Append('"');
            }
            else
            {
                sb.Append("null");
            }

            // energy
            sb.Append(",\"energy\":");
            AppendDoubleArray(sb, d.EnergyCoefficients);

            // fwhm
            sb.Append(",\"fwhm\":");
            AppendDoubleArray(sb, d.FwhmCoefficients);

            // strings
            sb.Append(",\"shifr\":").Append(EscapeJson(d.Shifr));
            sb.Append(",\"nomer\":").Append(EscapeJson(d.Nomer));
            sb.Append(",\"type\":").Append(EscapeJson(d.TypeName));
            sb.Append(",\"config\":").Append(EscapeJson(d.ConfigName));
            sb.Append(",\"operator\":").Append(EscapeJson(d.Operator));
            sb.Append(",\"geometry\":").Append(EscapeJson(d.Geometry));
            sb.Append(",\"detector\":").Append(EscapeJson(d.Detector));
            sb.Append(",\"comment\":").Append(EscapeJson(d.Comment));

            // massG
            sb.Append(",\"massG\":");
            if (d.SampleMassGrams.HasValue)
            {
                double v = d.SampleMassGrams.Value;
                if (double.IsNaN(v) || double.IsInfinity(v)) sb.Append("null");
                else sb.Append(v.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
            }
            else sb.Append("null");

            // volumeMl
            sb.Append(",\"volumeMl\":");
            if (d.SampleVolumeMl.HasValue)
            {
                double v = d.SampleVolumeMl.Value;
                if (double.IsNaN(v) || double.IsInfinity(v)) sb.Append("null");
                else sb.Append(v.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
            }
            else sb.Append("null");

            sb.Append('}');
            return sb.ToString();
        }

        static string FormatDouble(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return "null";
            return v.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        }

        static void AppendDoubleArray(StringBuilder sb, double[] arr)
        {
            if (arr == null)
            {
                sb.Append("null");
                return;
            }
            sb.Append('[');
            for (int i = 0; i < arr.Length; i++)
            {
                if (i > 0) sb.Append(',');
                double v = arr[i];
                if (double.IsNaN(v) || double.IsInfinity(v)) sb.Append("null");
                else sb.Append(v.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
            }
            sb.Append(']');
        }

        static string EscapeJson(string s)
        {
            if (s == null) return "\"\"";
            StringBuilder sb = new StringBuilder();
            sb.Append('"');
            foreach (char c in s)
            {
                if (c == '"' || c == '\\')
                {
                    sb.Append('\\').Append(c);
                }
                else if (c == '\b') sb.Append("\\b");
                else if (c == '\f') sb.Append("\\f");
                else if (c == '\n') sb.Append("\\n");
                else if (c == '\r') sb.Append("\\r");
                else if (c == '\t') sb.Append("\\t");
                else if (c < 0x20)
                {
                    sb.Append("\\u").Append(((int)c).ToString("x4"));
                }
                else if (c > 0x7E)
                {
                    sb.Append("\\u").Append(((int)c).ToString("x4"));
                }
                else
                {
                    sb.Append(c);
                }
            }
            sb.Append('"');
            return sb.ToString();
        }
    }
}
