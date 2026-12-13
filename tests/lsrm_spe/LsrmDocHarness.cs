using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using BecquerelMonitor;

namespace LsrmDocHarness
{
    class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length < 1)
            {
                Console.Error.WriteLine("Usage: LsrmDocHarness <command> [args...]");
                return 2;
            }

            string cmd = args[0];
            string outJson = null;
            string inPath = null;
            string outSpe = null;
            string mode = null;

            try
            {
                if (cmd == "import")
                {
                    if (args.Length < 4)
                    {
                        Console.Error.WriteLine("Usage: import <mode> <in.spe> <out.json>");
                        return 2;
                    }
                    mode = args[1];
                    inPath = args[2];
                    outJson = args[3];
                }
                else if (cmd == "roundtrip")
                {
                    if (args.Length < 4)
                    {
                        Console.Error.WriteLine("Usage: roundtrip <in.spe> <out.spe> <out.json>");
                        return 2;
                    }
                    inPath = args[1];
                    outSpe = args[2];
                    outJson = args[3];
                }
                else if (cmd == "exportxml")
                {
                    if (args.Length < 4)
                    {
                        Console.Error.WriteLine("Usage: exportxml <in.xml> <out.spe> <out.json>");
                        return 2;
                    }
                    inPath = args[1];
                    outSpe = args[2];
                    outJson = args[3];
                }
                else
                {
                    Console.Error.WriteLine("Unknown command: " + cmd);
                    return 2;
                }

                DocumentManager dm = DocumentManager.GetInstance();
                DocEnergySpectrum doc = null;

                if (cmd == "import")
                {
                    doc = dm.CreateDocument();
                    if (mode == "lsrm")
                    {
                        dm.ImportDocumentLsrmSpe(doc, inPath);
                    }
                    else if (mode == "specutils")
                    {
                        dm.ImportDocumentSpecUtils(doc, inPath, 0);
                    }
                    else
                    {
                        throw new ArgumentException("Unknown import mode: " + mode);
                    }
                }
                else if (cmd == "roundtrip")
                {
                    doc = dm.CreateDocument();
                    dm.ImportDocumentLsrmSpe(doc, inPath);
                    dm.WriteLsrmSpeFile(doc, outSpe);
                }
                else if (cmd == "exportxml")
                {
                    doc = dm.OpenDocument(inPath);
                    if (doc == null)
                    {
                        WriteJson(outJson, "{\"ok\":false,\"error\":\"OpenDocument returned null\"}");
                        return 1;
                    }
                    dm.WriteLsrmSpeFile(doc, outSpe);
                }

                // Dump document state
                ResultData rd = doc.ActiveResultData;
                EnergySpectrum es = rd.EnergySpectrum;
                SampleInfoData info = rd.SampleInfo;

                int channels = es.NumberOfChannels;
                int spectrumLength = es.Spectrum.Length;
                long total = 0;
                for (int i = 0; i < spectrumLength; i++)
                {
                    total += es.Spectrum[i];
                }

                // Build JSON
                StringBuilder sb = new StringBuilder();
                sb.Append("{\"ok\":true,");
                sb.Append("\"channels\":").Append(channels.ToString(CultureInfo.InvariantCulture)).Append(",");
                sb.Append("\"spectrumLength\":").Append(spectrumLength.ToString(CultureInfo.InvariantCulture)).Append(",");
                sb.Append("\"total\":").Append(total.ToString(CultureInfo.InvariantCulture)).Append(",");
                sb.Append("\"counts\":[");
                for (int i = 0; i < spectrumLength; i++)
                {
                    if (i > 0) sb.Append(",");
                    sb.Append(es.Spectrum[i].ToString(CultureInfo.InvariantCulture));
                }
                sb.Append("],");

                // live and real
                sb.Append("\"live\":").Append(FormatDouble(es.LiveTime)).Append(",");
                sb.Append("\"real\":").Append(FormatDouble(es.MeasurementTime)).Append(",");

                // energy calibration
                PolynomialEnergyCalibration cal = es.EnergyCalibration as PolynomialEnergyCalibration;
                if (cal != null)
                {
                    sb.Append("\"energy\":[");
                    int order = cal.PolynomialOrder;
                    for (int i = 0; i <= order; i++)
                    {
                        if (i > 0) sb.Append(",");
                        sb.Append(FormatDouble(cal.Coefficients[i]));
                    }
                    sb.Append("],");

                    // energyAt
                    sb.Append("\"energyAt\":[");
                    int ch1 = 10;
                    int ch2 = channels / 2;
                    int ch3 = channels - 1;
                    sb.Append(FormatDouble(cal.ChannelToEnergy(ch1)));
                    sb.Append(",");
                    sb.Append(FormatDouble(cal.ChannelToEnergy(ch2)));
                    sb.Append(",");
                    sb.Append(FormatDouble(cal.ChannelToEnergy(ch3)));
                    sb.Append("],");
                }
                else
                {
                    sb.Append("\"energy\":null,");
                    sb.Append("\"energyAt\":null,");
                }

                // start time
                // начало измерения — StartTime результата, а не время пробы
                if (rd.StartTime == ResultData.UnknownStartTime)
                {
                    sb.Append("\"start\":null,");
                }
                else
                {
                    sb.Append("\"start\":\"").Append(rd.StartTime.ToString("yyyy-MM-ddTHH:mm:ss.fff", CultureInfo.InvariantCulture)).Append("\",");
                }

                // name and note
                sb.Append("\"name\":").Append(FormatString(info.Name)).Append(",");
                sb.Append("\"note\":").Append(FormatString(info.Note)).Append(",");

                // weight and volume
                sb.Append("\"weightKg\":").Append(FormatDouble(info.Weight)).Append(",");
                sb.Append("\"volumeL\":").Append(FormatDouble(info.Volume)).Append(",");

                // fwhm
                if (rd.FwhmCalibration == null)
                {
                    sb.Append("\"fwhm\":null");
                }
                else
                {
                    sb.Append("\"fwhm\":{\"keV\":[");
                    int chA = channels / 4;
                    int chB = channels / 2;
                    int chC = 3 * channels / 4;

                    double w1 = rd.FwhmCalibration.ChannelToFwhm(chA) * (cal.ChannelToEnergy(chA + 0.5) - cal.ChannelToEnergy(chA - 0.5));
                    double w2 = rd.FwhmCalibration.ChannelToFwhm(chB) * (cal.ChannelToEnergy(chB + 0.5) - cal.ChannelToEnergy(chB - 0.5));
                    double w3 = rd.FwhmCalibration.ChannelToFwhm(chC) * (cal.ChannelToEnergy(chC + 0.5) - cal.ChannelToEnergy(chC - 0.5));

                    sb.Append(FormatDouble(w1));
                    sb.Append(",");
                    sb.Append(FormatDouble(w2));
                    sb.Append(",");
                    sb.Append(FormatDouble(w3));
                    sb.Append("]}");
                }

                sb.Append("}");

                WriteJson(outJson, sb.ToString());
                return 0;
            }
            catch (Exception ex)
            {
                string err = FormatString(ex.GetType().Name + ": " + ex.Message);
                WriteJson(outJson, "{\"ok\":false,\"error\":" + err + "}");
                return 1;
            }
        }

        static string FormatDouble(double d)
        {
            if (double.IsNaN(d) || double.IsInfinity(d))
                return "null";
            return d.ToString("R", CultureInfo.InvariantCulture);
        }

        static string FormatString(string s)
        {
            if (s == null) return "null";
            StringBuilder sb = new StringBuilder();
            sb.Append("\"");
            foreach (char c in s)
            {
                if (c == '"') sb.Append("\\\"");
                else if (c == '\\') sb.Append("\\\\");
                else if (c == '\n') sb.Append("\\n");
                else if (c == '\r') sb.Append("\\r");
                else if (c == '\t') sb.Append("\\t");
                else if (c < 0x20)
                {
                    sb.Append("\\u");
                    sb.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                }
                else if (c > 0x7E)
                {
                    sb.Append("\\u");
                    sb.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                }
                else
                {
                    sb.Append(c);
                }
            }
            sb.Append("\"");
            return sb.ToString();
        }

        static void WriteJson(string path, string json)
        {
            using (StreamWriter sw = new StreamWriter(path, false, new UTF8Encoding(false)))
            {
                sw.Write(json);
            }
        }
    }
}
