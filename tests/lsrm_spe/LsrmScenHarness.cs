using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Drawing;
using System.Text;
using System.Windows.Forms;
using BecquerelMonitor;
using BecquerelMonitor.Utils;

namespace LsrmScenHarness
{
    class Program
    {
        // Standalone, no external fixtures. Run LsrmScenHarness.exe regression
        // next to a private application build with its own config directory.
        static void Regression()
        {
            void Check(bool ok, string name)
            {
                if (!ok) throw new InvalidOperationException(name);
                Console.WriteLine("OK " + name);
            }

            var dm = DocumentManager.GetInstance();
            var doc = dm.CreateDocument();
            var dir = Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                "lsrm-" + Guid.NewGuid().ToString("N"))).FullName;
            string spe = Path.Combine(dir, "test.spe");
            string other = Path.Combine(dir, "other.txt");
            string output = Path.Combine(dir, "saved.spe");
            int reports = 0;
            AppUi.Probe = (kind, message, caption) => { reports++; return false; };
            try
            {
                var data = new LsrmSpeData {
                    Counts = new uint[1024], Comment = "A SPECTR=xx", Shifr = "SPECTR=sample",
                    LiveTime = 90, RealTime = 100, SampleMassGrams = 650, SampleVolumeMl = 500,
                    EnergyCoefficients = new double[] { 1, 1 }, FwhmCoefficients = new double[] { 2 }
                };
                data.Counts[0] = 42;
                data.Counts[1023] = int.MaxValue;
                File.WriteAllBytes(spe, LsrmSpeFile.Build(data));
                Check(dm.ImportDocumentLsrmSpe(doc, spe), "import");
                ResultData rd = doc.ActiveResultData;
                var curve = rd.FwhmCalibration as LsrmSqrtPolyFwhmCalibration;
                Check(curve != null && curve.LastValidChannel == 1023 && curve.ChannelToFwhm(500) == 2,
                    "constant width");
                dm.WriteLsrmSpeFile(doc, output);
                byte[] saved = File.ReadAllBytes(output);
                var round = LsrmSpeFile.Parse(saved);
                Check(round.Counts.Length == 1024 && round.Counts[0] == 42 && round.Counts[1023] == int.MaxValue
                    && round.Shifr == data.Shifr && round.Comment == data.Comment
                    && rd.EnergySpectrum.TotalPulseCount == int.MaxValue + 42L, "marker in text and count boundary");
                var gap = LsrmSpeFile.Parse(Encoding.ASCII.GetBytes("ENERGY=2,0,,0.001\nFWHM=2,1, ,2\nSPECTR=abcd"));
                Check(gap.EnergyCoefficients == null && gap.FwhmCoefficients == null, "coefficient gaps");
                double[] high = { 1, 1, 0, 0, 0, 0, 0, 1e-10 };
                var highCurve = LsrmSqrtPolyFwhmCalibration.Create(high, data.EnergyCoefficients, 1024);
                Check(Math.Abs(highCurve.ChannelToFwhm(999) - (1 + Math.Sqrt(1000) + Math.Pow(1000, 3.5) * 1e-10))
                    < 1e-8, "width includes highest coefficient");
                var cal = rd.EnergySpectrum.EnergyCalibration;
                rd.EnergySpectrum.EnergyCalibration = new PolynomialEnergyCalibration { PolynomialOrder = 7, Coefficients = high };
                bool rejected = false;
                try { dm.WriteLsrmSpeFile(doc, output); } catch (InvalidDataException) { rejected = true; }
                rd.EnergySpectrum.EnergyCalibration = cal;
                Check(rejected && Convert.ToBase64String(saved) == Convert.ToBase64String(File.ReadAllBytes(output)),
                    "unsupported export preserves file");

                string title = doc.Text;
                void Unchanged(string name)
                {
                    Check(reports > 0 && doc.ActiveResultData == rd && doc.Text == title && rd.LsrmMarks != null
                        && rd.SampleInfo.Weight == 0.65 && rd.SampleInfo.Volume == 0.5 && rd.FwhmCalibration == curve
                        && rd.EnergySpectrum.Spectrum[0] == 42 && rd.EnergySpectrum.Spectrum[1023] == int.MaxValue, name);
                    reports = 0;
                }
                reports = 0;
                data.Counts[0] = 2147483648u;
                File.WriteAllBytes(other, LsrmSpeFile.Build(data));
                Check(!dm.ImportDocumentLsrmSpe(doc, other), "reject count overflow");
                Unchanged("count rollback");
                data.Counts[0] = 55;
                data.EnergyCoefficients[1] = -1;
                File.WriteAllBytes(other, LsrmSpeFile.Build(data));
                Check(!dm.ImportDocumentLsrmSpe(doc, other), "reject descending energy");
                Unchanged("energy rollback");
                data.EnergyCoefficients[1] = 1;
                data.RealTime = 1e20;
                File.WriteAllBytes(other, LsrmSpeFile.Build(data));
                Check(!dm.ImportDocumentLsrmSpe(doc, other), "reject impossible time");
                Unchanged("time rollback");
                File.WriteAllText(other, "invalid header\n");
                dm.ImportCsvToDocument(doc, 0, other);
                Unchanged("CSV early refusal");
                File.WriteAllText(other, "FORMAT: 3\nnote\n0\n0\n0\n0\nother\ndevice\n100\n1024\n1\n0\n1\n11\n22\n");
                dm.ImportDocumentAtomSpectra(doc, other);
                Unchanged("AtomSpectra truncated channel data");
                var validAtom = new StringBuilder();
                for (int i = 2; i < 1024; i++) validAtom.AppendLine("5");
                File.AppendAllText(other, validAtom.ToString());
                dm.ImportDocumentAtomSpectra(doc, other);
                Check(doc.ActiveResultData.LsrmMarks == null && doc.ActiveResultData.EnergySpectrum.Spectrum[0] == 11
                    && doc.ActiveResultData.EnergySpectrum.Spectrum[1023] == 5, "AtomSpectra full channel data");

                Check(dm.ImportDocumentLsrmSpe(doc, spe), "reload for multi-spectrum replacement");
                var donor = dm.CreateDocument();
                Check(dm.ImportDocumentLsrmSpe(donor, spe), "N42 donor");
                donor.ResultDataFile.ResultDataList.Add(donor.ActiveResultData.Clone());
                dm.WriteN42File(donor, other);
                bool empty = GlobalConfigManager.GetInstance().GlobalConfig.ImportSpectrumWithEmptyConfig;
                try
                {
                    GlobalConfigManager.GetInstance().GlobalConfig.ImportSpectrumWithEmptyConfig = false;
                    dm.ImportDocumentN42(doc, other);
                    Check(doc.ResultDataFile.ResultDataList.Count == 2 && doc.ResultDataFile.ResultDataList.TrueForAll(
                        r => r.LsrmMarks == null && !(r.FwhmCalibration is LsrmSqrtPolyFwhmCalibration)
                            && r.EnergySpectrum.Spectrum[0] == 42), "N42 replaces both curves");
                }
                finally { GlobalConfigManager.GetInstance().GlobalConfig.ImportSpectrumWithEmptyConfig = empty; }
                Check(dm.ImportDocumentLsrmSpe(doc, spe), "reload for CSV");
                File.WriteAllText(other, "Channel,Counts (TotalTime=100.0s)\n0,7\n1,8\n");
                dm.ImportCsvToDocument(doc, 0, other);
                rd = doc.ActiveResultData;
                Check(rd.LsrmMarks == null && !(rd.FwhmCalibration is LsrmSqrtPolyFwhmCalibration)
                    && rd.SampleInfo.Weight == 1 && rd.SampleInfo.Volume == 1
                    && rd.EnergySpectrum.Spectrum[0] == 7 && rd.EnergySpectrum.Spectrum[1] == 8, "CSV replacement");
            }
            finally
            {
                AppUi.Probe = null;
                File.Delete(spe);
                File.Delete(other);
                File.Delete(output);
                Directory.Delete(dir);
            }
        }

        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length == 1 && args[0] == "regression")
            {
                try { Regression(); return 0; }
                catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            }
            if (args.Length != 5)
            {
                Console.Error.WriteLine("Usage: LsrmScenHarness <scenario> <argA> <argB> <out.spe> <out.json>");
                return 2;
            }

            string scenario = args[0];
            string argA = args[1];
            string argB = args[2];
            string outSpe = args[3];
            string outJson = args[4];

            try
            {
                DocumentManager dm = DocumentManager.GetInstance();
                DocEnergySpectrum doc = null;
                string refusal = null;

                switch (scenario)
                {
                    case "energy":
                        doc = dm.CreateDocument();
                        dm.ImportDocumentLsrmSpe(doc, argA);
                        {
                            ResultData rd = doc.ActiveResultData;
                            EnergySpectrum es = rd.EnergySpectrum;
                            PolynomialEnergyCalibration cal = es.EnergyCalibration as PolynomialEnergyCalibration;
                            if (cal == null) throw new InvalidOperationException("Energy calibration is not polynomial");
                            PolynomialEnergyCalibration n = new PolynomialEnergyCalibration();
                            n.PolynomialOrder = cal.PolynomialOrder;
                            n.Coefficients = (double[])cal.Coefficients.Clone();
                            n.Coefficients[1] *= 1.10;
                            n.CheckCalibration(es.NumberOfChannels);
                            es.EnergyCalibration = n;
                        }
                        break;

                    case "fwhmfit":
                        doc = dm.CreateDocument();
                        dm.ImportDocumentLsrmSpe(doc, argA);
                        {
                            ResultData rd = doc.ActiveResultData;
                            if (rd.FwhmCalibration == null) throw new InvalidOperationException("No FWHM calibration");
                            FwhmCalibration clone = rd.FwhmCalibration.Clone();
                            double[] coeffs = clone.Coefficients;
                            for (int i = 0; i < coeffs.Length; i++) coeffs[i] *= 1.69;
                            rd.FwhmCalibration = clone;
                        }
                        break;

                    case "fwhmsame":
                        doc = dm.CreateDocument();
                        dm.ImportDocumentLsrmSpe(doc, argA);
                        {
                            ResultData rd = doc.ActiveResultData;
                            if (rd.FwhmCalibration == null) throw new InvalidOperationException("No FWHM calibration");
                            rd.FwhmCalibration = rd.FwhmCalibration.Clone();
                        }
                        break;

                    case "second":
                        doc = dm.CreateDocument();
                        dm.ImportDocumentLsrmSpe(doc, argA);
                        dm.ImportDocumentLsrmSpe(doc, argB);
                        break;

                    case "clear":
                        doc = dm.CreateDocument();
                        dm.ImportDocumentLsrmSpe(doc, argA);
                        doc.ActiveResultData.EnergySpectrum.Initialize();
                        break;

                    case "replace":
                        {
                            DocEnergySpectrum d2 = dm.OpenDocument(argB);
                            if (d2 == null) throw new InvalidOperationException("Failed to open XML document");
                            dm.WriteN42File(d2, outSpe + ".n42");
                            doc = dm.CreateDocument();
                            dm.ImportDocumentLsrmSpe(doc, argA);
                            dm.ImportDocumentSpecUtils(doc, outSpe + ".n42", 0);
                        }
                        break;

                    case "xml":
                        doc = dm.CreateDocument();
                        dm.ImportDocumentLsrmSpe(doc, argA);
                        doc.Filename = outSpe + ".xml";
                        dm.SaveDocument(doc);
                        doc = dm.OpenDocument(outSpe + ".xml");
                        if (doc == null) throw new InvalidOperationException("Failed to reopen XML document");
                        break;

                    case "foreign":
                        doc = dm.OpenDocument(argA);
                        if (doc == null) throw new InvalidOperationException("Failed to open foreign document");
                        break;

                    case "newn42":
                        {
                            DocEnergySpectrum d2 = dm.OpenDocument(argB);
                            if (d2 == null) throw new InvalidOperationException("Failed to open XML document");
                            dm.WriteN42File(d2, outSpe + ".n42");
                            doc = dm.CreateDocument();
                            dm.ImportDocumentSpecUtils(doc, outSpe + ".n42", 0);
                        }
                        break;

                    case "clone":
                        doc = dm.CreateDocument();
                        dm.ImportDocumentLsrmSpe(doc, argA);
                        {
                            int i = doc.ActiveResultDataIndex;
                            doc.ResultDataFile.ResultDataList[i] = doc.ActiveResultData.Clone();
                        }
                        break;

                    case "preset":
                        doc = dm.CreateDocument();
                        {
                            FwhmCalibration f = doc.ActiveResultData.FwhmCalibration;
                            if (f != null)
                            {
                                FwhmCalibration clone = f.Clone();
                                double[] coeffs = clone.Coefficients;
                                for (int i = 0; i < coeffs.Length; i++) coeffs[i] *= 1.44;
                                doc.ActiveResultData.FwhmCalibration = clone;
                            }
                        }
                        dm.ImportDocumentLsrmSpe(doc, argA);
                        break;

                    case "entered":
                        doc = dm.CreateDocument();
                        dm.ImportDocumentLsrmSpe(doc, argA);
                        {
                            SampleInfoData info = doc.ActiveResultData.SampleInfo;
                            info.Weight = 1.0;
                            info.Volume = 1.0;
                            SetIfExists(info, "WeightEntered", true);
                            SetIfExists(info, "VolumeEntered", true);
                        }
                        break;

                    case "userset":
                        doc = dm.CreateDocument();
                        dm.ImportDocumentLsrmSpe(doc, argA);
                        {
                            SampleInfoData info = doc.ActiveResultData.SampleInfo;
                            info.Weight = 0.7;
                            info.Volume = 2.0;
                        }
                        break;

                    case "peaks":
                        PeaksScenario(dm, argA, outJson);
                        return 0;

                    case "csvfail":
                        doc = dm.CreateDocument();
                        dm.ImportDocumentLsrmSpe(doc, argA);
                        try { dm.ImportCsvToDocument(doc, 0, argB); } catch (Exception) { }
                        break;

                    case "csvok":
                        doc = dm.CreateDocument();
                        dm.ImportDocumentLsrmSpe(doc, argA);
                        dm.ImportCsvToDocument(doc, 0, argB);
                        break;

                    case "panel":
                        PanelScenario(dm, argA, argB, outJson);
                        return 0;

                    case "attach":
                        AttachScenario(dm, argA, argB, outJson);
                        return 0;

                    case "uibox":
                        UiBoxScenario(outJson);
                        return 0;

                    case "sanity":
                        SanityScenario(dm, argA, outJson);
                        return 0;

                    case "modelcheck":
                        ModelCheckScenario(dm, argA, outJson);
                        return 0;

                    case "fwhmother":
                        doc = dm.CreateDocument();
                        dm.ImportDocumentLsrmSpe(doc, argA);
                        {
                            ResultData rd = doc.ActiveResultData;
                            double mid = rd.FwhmCalibration.ChannelToFwhm(rd.EnergySpectrum.NumberOfChannels / 2);
                            rd.FwhmCalibration = new SqrtFwhmCalibration { Coefficients = new double[] { mid * mid, 0.0, 0.0 }, PeakType = FwhmCalibration.GaussianPeakType };
                        }
                        break;

                    default:
                        Console.Error.WriteLine("Unknown scenario: " + scenario);
                        return 2;
                }

                refusal = WriteSpe(dm, doc, outSpe);
                string json = BuildJson(doc, refusal);
                File.WriteAllText(outJson, json, new UTF8Encoding(false));
                return 0;
            }
            catch (Exception ex)
            {
                string errJson = "{\"ok\":false,\"error\":\"" + EscapeJson(ex.GetType().Name + ": " + ex.Message) + "\"}";
                try { File.WriteAllText(outJson, errJson, new UTF8Encoding(false)); } catch { }
                return 1;
            }
        }

        static void PeaksScenario(DocumentManager dm, string lsrmPath, string outJson)
        {
            DocEnergySpectrum doc = dm.CreateDocument();
            dm.ImportDocumentLsrmSpe(doc, lsrmPath);
            ResultData rd = doc.ActiveResultData;

            LsrmSqrtPolyFwhmCalibration model = rd.FwhmCalibration as LsrmSqrtPolyFwhmCalibration;
            if (model == null)
            {
                throw new InvalidOperationException("No LSRM FWHM model");
            }

            List<double> modelEnergies = new List<double>();
            List<double> defaultEnergies = new List<double>();
            int Count(FwhmCalibration f)
            {
                ResultData snap = new ResultData
                {
                    EnergySpectrum = rd.EnergySpectrum.Clone(),
                    BackgroundEnergySpectrum = null,
                    PeakDetectionMethodConfig = rd.PeakDetectionMethodConfig is FWHMPeakDetectionMethodConfig c ? (FWHMPeakDetectionMethodConfig)c.Clone() : new FWHMPeakDetectionMethodConfig(),
                    FwhmCalibration = f.Clone()
                };
                List<Peak> peaks = new PeakDetector().DetectPeak(snap, BackgroundMode.Invisible, SmoothingMethod.None, null, new List<NuclideDefinition>());
                if (f == model) foreach (Peak pk in peaks) modelEnergies.Add(pk.Energy);
                else if (f is SimpleSqrtFwhmCalibration) foreach (Peak pk in peaks) defaultEnergies.Add(pk.Energy);
                return peaks.Count;
            }

            int withModel = Count(model);

            int channels = rd.EnergySpectrum.NumberOfChannels;
            List<CalibrationPeak> pts = new List<CalibrationPeak>();
            for (int k = 1; k <= 8; k++)
            {
                int ch = (int)Math.Round((channels - 1) * k / 8.0);
                double e = rd.EnergySpectrum.EnergyCalibration.ChannelToEnergy(ch);
                double fwhm = model.ChannelToFwhm(ch);
                if (fwhm > 0 && (pts.Count == 0 || pts[pts.Count - 1].Channel != ch))
                {
                    pts.Add(new CalibrationPeak { Channel = ch, Energy = e, FWHM = fwhm });
                }
            }

            SqrtFwhmCalibration fit = new SqrtFwhmCalibration
            {
                CalibrationPeaks = pts,
                PeakType = FwhmCalibration.GaussianPeakType
            };

            bool fitOk = pts.Count >= 3 && fit.PerformCalibration(channels);
            int withFit = fitOk ? Count(fit) : -1;

            int withDefault = -1;
            FWHMPeakDetectionMethodConfig cfgDef = rd.PeakDetectionMethodConfig as FWHMPeakDetectionMethodConfig;
            FwhmCalibration defCurve = cfgDef != null ? FwhmCalibration.DefaultCalibration(cfgDef, rd.EnergySpectrum.EnergyCalibration) : null;
            if (defCurve != null) withDefault = Count(defCurve);

            double dev = -1;
            if (fitOk)
            {
                dev = 0;
                foreach (var pt in pts)
                {
                    dev = Math.Max(dev, Math.Abs(fit.ChannelToFwhm(pt.Channel) - pt.FWHM) / pt.FWHM);
                }
            }

            double widthMid = model.ChannelToFwhm(channels / 2);
            bool mono = model.IsMonotonic();

            string json = string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                "{{\"ok\":true,\"peaksModel\":{0},\"peaksFit\":{1},\"fitOk\":{2},\"fitDev\":{3},\"monotonic\":{4},\"widthMid\":{5},\"energiesModel\":\"{6}\",\"peaksDefault\":{7},\"energiesDefault\":\"{8}\"}}",
                withModel,
                withFit,
                fitOk ? "true" : "false",
                dev.ToString(System.Globalization.CultureInfo.InvariantCulture),
                mono ? "true" : "false",
                widthMid.ToString(System.Globalization.CultureInfo.InvariantCulture),
                string.Join(" ", modelEnergies.ConvertAll(x => x.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
                withDefault,
                string.Join(" ", defaultEnergies.ConvertAll(x => x.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)).ToArray())
            );

            File.WriteAllText(outJson, json, new UTF8Encoding(false));
        }
        static void ModelCheckScenario(DocumentManager dm, string lsrmPath, string outJson)
        {
            DocEnergySpectrum doc = dm.CreateDocument();
            dm.ImportDocumentLsrmSpe(doc, lsrmPath);
            ResultData rd = doc.ActiveResultData;

            LsrmSqrtPolyFwhmCalibration m = rd.FwhmCalibration as LsrmSqrtPolyFwhmCalibration;
            if (m == null)
                throw new InvalidOperationException("No LSRM FWHM model");

            PolynomialEnergyCalibration cal = (PolynomialEnergyCalibration)rd.EnergySpectrum.EnergyCalibration;
            int n = rd.EnergySpectrum.NumberOfChannels;

            double devW = 0;
            for (int ch = n / 16; ch < n; ch += n / 16)
            {
                double e = cal.ChannelToEnergy(ch);
                if (e <= 0) continue;

                double z = Math.Sqrt(e);
                double w = 0;
                for (int i = m.Coefficients.Length - 1; i >= 0; i--)
                    w = w * z + m.Coefficients[i];

                if (w <= 0) continue;

                double got = m.ChannelToFwhm(ch) * (cal.ChannelToEnergy(ch + 0.5) - cal.ChannelToEnergy(ch - 0.5));
                devW = Math.Max(devW, Math.Abs(got - w) / w);
            }

            double devR = 0;
            int n2 = n / 2;
            double mul = (double)n / n2;
            FwhmCalibration r = m.RecalcWithNewChannelNum(n, n2);
            for (int j = n2 / 16; j < n2; j += n2 / 16)
            {
                double want = m.ChannelToFwhm(mul * j + (mul - 1.0) / 2.0) / mul;
                if (want <= 0) continue;
                devR = Math.Max(devR, Math.Abs(r.ChannelToFwhm(j) - want) / want);
            }

            FwhmCalibration c = m.Clone();
            // число каналов после пересчёта должно обновиться (иначе область годности считается по старой шкале)
            if (((LsrmSqrtPolyFwhmCalibration)r).Channels != n2) devR = Math.Max(devR, 1.0);
            bool cloneSame = c is LsrmSqrtPolyFwhmCalibration cm && m.SameAs(cm) && Math.Abs(c.ChannelToFwhm(n / 2) - m.ChannelToFwhm(n / 2)) <= 1e-12;

            // копия независима: правка её массивов не должна задевать оригинал
            double e0 = m.EnergyCoefficients[0], c0 = m.Coefficients[0];
            LsrmSqrtPolyFwhmCalibration cc = (LsrmSqrtPolyFwhmCalibration)c;
            cc.EnergyCoefficients[0] += 1.0;
            cc.Coefficients[0] += 1.0;
            cloneSame = cloneSame && m.EnergyCoefficients[0] == e0 && m.Coefficients[0] == c0;

            bool monotonic = m.IsMonotonic();
            string json = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "{{\"ok\":true,\"devWidth\":{0:R},\"devRescale\":{1:R},\"cloneSame\":{2},\"monotonic\":{3}}}",
                devW, devR, cloneSame ? "true" : "false", monotonic ? "true" : "false");

            File.WriteAllText(outJson, json, new UTF8Encoding(false));
        }
        static void SanityScenario(DocumentManager dm, string lsrmPath, string outJson)
        {
            DocEnergySpectrum doc = dm.CreateDocument();
            dm.ImportDocumentLsrmSpe(doc, lsrmPath);
            ResultData rd = doc.ActiveResultData;
            PolynomialEnergyCalibration cal = (PolynomialEnergyCalibration)rd.EnergySpectrum.EnergyCalibration;
            int n = rd.EnergySpectrum.NumberOfChannels;

            double mid = rd.FwhmCalibration.ChannelToFwhm(n / 2);
            rd.FwhmCalibration = new SqrtFwhmCalibration
            {
                Coefficients = new double[] { mid * mid, 0.0, 0.0 },
                PeakType = FwhmCalibration.GaussianPeakType
            };

            MethodInfo refit = typeof(DocumentManager).GetMethod("LsrmFwhmFromCalibration", BindingFlags.NonPublic | BindingFlags.Static);
            double[] good = (double[])refit.Invoke(null, new object[] { rd.FwhmCalibration, cal, n });
            if (good == null) throw new InvalidOperationException("Refit failed");

            // отрицательная между опорными энергиями, но совпадает с годной ровно в четырёх точках допуска:
            // good + A * Π(z - z_i), z = sqrt(E); так срабатывает именно проверка положительности, а не допуск
            double[] zs = { Math.Sqrt(100.0), Math.Sqrt(661.7), Math.Sqrt(1460.0), Math.Sqrt(2614.0) };
            double[] prod = { 1.0 };
            foreach (double zr in zs)
            {
                double[] next = new double[prod.Length + 1];
                for (int k = 0; k < prod.Length; k++) { next[k + 1] += prod[k]; next[k] -= prod[k] * zr; }
                prod = next;
            }
            double bestAbs = 0.0, bestVal = 0.0;
            for (double e = 30.0; e <= 3000.0; e += 10.0)
            {
                double z = Math.Sqrt(e), v = 0.0;
                for (int k = prod.Length - 1; k >= 0; k--) v = v * z + prod[k];
                if (Math.Abs(v) > bestAbs) { bestAbs = Math.Abs(v); bestVal = v; }
            }
            double amp = -10.0 * mid / bestVal;
            double[] negative = new double[Math.Max(good.Length, prod.Length)];
            for (int k = 0; k < negative.Length; k++)
                negative[k] = (k < good.Length ? good[k] : 0.0) + amp * (k < prod.Length ? prod[k] : 0.0);
            double[] wide = (double[])good.Clone();
            for (int i = 0; i < wide.Length; i++) wide[i] *= 2.0;

            MethodInfo saneMethod = typeof(DocumentManager).GetMethod("LsrmFwhmSane", BindingFlags.NonPublic | BindingFlags.Static);

            bool Sane(double[] c, out string why)
            {
                object[] args = { c, rd, cal, n, null };
                bool result = (bool)saneMethod.Invoke(null, args);
                why = args[4] as string;
                return result;
            }

            bool goodSane = Sane(good, out string goodWhy);
            bool negSane = Sane(negative, out string negWhy);
            bool wideSane = Sane(wide, out string wideWhy);

            string Esc(string s)
            {
                if (s == null) return "";
                return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", " ").Replace("\n", " ");
            }

            string json = string.Format(
                "{{\"ok\":true,\"goodSane\":{0},\"negativeSane\":{1},\"wideSane\":{2},\"negativeWhy\":\"{3}\",\"wideWhy\":\"{4}\"}}",
                goodSane ? "true" : "false",
                negSane ? "true" : "false",
                wideSane ? "true" : "false",
                Esc(negWhy),
                Esc(wideWhy)
            );

            File.WriteAllText(outJson, json, new UTF8Encoding(false));
        }
        static void PanelScenario(DocumentManager dm, string lsrmPath, string pngPath, string outJson)
        {
            DocEnergySpectrum doc = dm.CreateDocument();
            dm.ImportDocumentLsrmSpe(doc, lsrmPath);

            MainForm mf = new MainForm();
            typeof(MainForm).GetField("activeDocument", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(mf, doc);

            DCFwhmCalibrationView v = new DCFwhmCalibrationView(mf);
            v.UpdateFwhmCalibration();

            T Field<T>(string name)
            {
                var f = typeof(DCFwhmCalibrationView).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
                return (T)f.GetValue(v);
            }

            Panel panel = Field<Panel>("calibrationProcessingPanel");
            Label label = Field<Label>("curveFormulaLabel");
            ComboBox combo = Field<ComboBox>("selectCurveComboBox");
            Control table = Field<Control>("CollectedPeaksTable");

            bool OwnVisible(Control c)
            {
                var m = typeof(Control).GetMethod("GetState", BindingFlags.NonPublic | BindingFlags.Instance, null, new Type[] { typeof(int) }, null);
                return (bool)m.Invoke(c, new object[] { 2 });
            }

            string drawError = "";
            try
            {
                string dir = Path.GetDirectoryName(pngPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                v.ClientSize = new Size(380, 560);
                IntPtr h = v.Handle;
                // дочерние окна у не показанной формы не создаются сами: создаём рекурсивно, чтобы DrawToBitmap их нарисовал
                void ForceHandles(Control c) { IntPtr hc = c.Handle; foreach (Control ch in c.Controls) ForceHandles(ch); }
                v.PerformLayout();
                ForceHandles(v);

                using (Bitmap bmp = new Bitmap(v.Width, v.Height))
                {
                    v.DrawToBitmap(bmp, new Rectangle(0, 0, v.Width, v.Height));
                    bmp.Save(pngPath, System.Drawing.Imaging.ImageFormat.Png);
                }
            }
            catch (Exception ex)
            {
                drawError = ex.Message;
            }

            string noPeaksText = "";
            var noItemsProp = table.GetType().GetProperty("NoItemsText");
            if (noItemsProp != null)
            {
                object val = noItemsProp.GetValue(table);
                if (val != null) noPeaksText = val.ToString();
            }

            string Esc(string s)
            {
                if (s == null) return "";
                return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", " ").Replace("\n", " ");
            }

            bool hasModel = doc.ActiveResultData.FwhmCalibration is LsrmSqrtPolyFwhmCalibration;
            string json = string.Format(CultureInfo.InvariantCulture,
                "{{\"ok\":true,\"hasModel\":{0},\"panelVisible\":{1},\"formulaVisible\":{2},\"formula\":\"{3}\",\"comboVisible\":{4},\"comboIndex\":{5},\"comboText\":\"{6}\",\"noPeaksText\":\"{7}\",\"png\":\"{8}\",\"drawError\":\"{9}\"}}",
                hasModel ? "true" : "false",
                OwnVisible(panel) ? "true" : "false",
                OwnVisible(label) ? "true" : "false",
                Esc(label.Text),
                OwnVisible(combo) ? "true" : "false",
                combo.SelectedIndex,
                Esc(combo.Text),
                Esc(noPeaksText),
                Esc(pngPath),
                Esc(drawError));

            File.WriteAllText(outJson, json, new UTF8Encoding(false));
            v.Dispose();
            mf.Dispose();
        }
        // Какая кривая ширины оказалась в документе после импорта файла: mode "specutils" — пункт «Импорт через SpecUtils», иначе — «LSRM .spe».
        static void AttachScenario(DocumentManager dm, string path, string mode, string outJson)
        {
            DocEnergySpectrum doc = dm.CreateDocument();
            string error = "";
            try
            {
                if (mode == "specutils") dm.ImportDocumentSpecUtils(doc, path, 0);
                else dm.ImportDocumentLsrmSpe(doc, path);
            }
            catch (Exception ex) { error = ex.GetType().Name + ": " + ex.Message; }
            FwhmCalibration f = doc.ActiveResultData.FwhmCalibration;
            string note = Convert.ToString(doc.ActiveResultData.SampleInfo.Note) ?? "";
            string json = string.Format(CultureInfo.InvariantCulture, "{{\"ok\":true,\"type\":\"{0}\",\"error\":\"{1}\",\"note\":\"{2}\"}}",
                f == null ? "none" : f.GetType().Name, EscapeJson(error), EscapeJson(note));
            File.WriteAllText(outJson, json, new UTF8Encoding(false));
        }

        // Поле массы/объёма окна, созданное без показа: хранит ли оно значение меньше шага (3 знака) без округления.
        static void UiBoxScenario(string outJson)
        {
            InvariantNumericUpDown kg = new InvariantNumericUpDown { DecimalPlaces = 3, Minimum = 0m, Maximum = 100m, Increment = 0.1m };
            kg.Value = (decimal)0.0005;
            InvariantNumericUpDown g = new InvariantNumericUpDown { DecimalPlaces = 3, Minimum = 0m, Maximum = 100000m, Increment = 100m };
            g.Value = (decimal)0.0005 * 1000m;
            string json = string.Format(CultureInfo.InvariantCulture, "{{\"ok\":true,\"kgValue\":{0},\"gValue\":{1},\"kgBack\":{2}}}", kg.Value, g.Value, ((double)kg.Value).ToString("R", CultureInfo.InvariantCulture));
            File.WriteAllText(outJson, json, new UTF8Encoding(false));
        }

        static string WriteSpe(DocumentManager dm, DocEnergySpectrum doc, string path)
        {
            dm.WriteLsrmSpeFile(doc, path);
            PropertyInfo pi = typeof(DocumentManager).GetProperty("LastLsrmExportNote", BindingFlags.Public | BindingFlags.Instance);
            if (pi == null) return null;
            object val = pi.GetValue(dm, null);
            return val as string;
        }

        static void SetIfExists(object target, string property, object value)
        {
            if (target == null) return;
            PropertyInfo pi = target.GetType().GetProperty(property, BindingFlags.Public | BindingFlags.Instance);
            if (pi != null && pi.CanWrite)
            {
                pi.SetValue(target, value, null);
            }
        }

        static string BuildJson(DocEnergySpectrum doc, string refusal)
        {
            ResultData rd = doc.ActiveResultData;
            EnergySpectrum es = rd.EnergySpectrum;
            PolynomialEnergyCalibration cal = es.EnergyCalibration as PolynomialEnergyCalibration;

            StringBuilder sb = new StringBuilder();
            sb.Append("{\"ok\":true,");
            sb.Append("\"channels\":" + es.NumberOfChannels.ToString(CultureInfo.InvariantCulture) + ",");

            double weight = rd.SampleInfo != null ? rd.SampleInfo.Weight : 0.0;
            double volume = rd.SampleInfo != null ? rd.SampleInfo.Volume : 0.0;
            sb.Append("\"weightKg\":" + weight.ToString("R", CultureInfo.InvariantCulture) + ",");
            sb.Append("\"volumeL\":" + volume.ToString("R", CultureInfo.InvariantCulture) + ",");

            string note = rd.SampleInfo != null ? rd.SampleInfo.Note : null;
            sb.Append("\"note\":" + (note == null ? "null" : "\"" + EscapeJson(note) + "\"") + ",");

            bool hasFwhm = rd.FwhmCalibration != null;
            sb.Append("\"hasFwhm\":" + (hasFwhm ? "true" : "false") + ",");

            if (cal != null)
            {
                sb.Append("\"energy\":[");
                for (int i = 0; i <= cal.PolynomialOrder; i++)
                {
                    if (i > 0) sb.Append(",");
                    sb.Append(cal.Coefficients[i].ToString("R", CultureInfo.InvariantCulture));
                }
                sb.Append("],");
            }
            else
            {
                sb.Append("\"energy\":null,");
            }

            sb.Append("\"docFwhmKeV\":" + BuildFwhmArray(rd, cal) + ",");

            bool hasMarks = false;
            PropertyInfo marksProp = rd.GetType().GetProperty("LsrmMarks", BindingFlags.Public | BindingFlags.Instance);
            if (marksProp != null && marksProp.GetValue(rd, null) != null)
            {
                hasMarks = true;
            }
            sb.Append("\"hasMarks\":" + (hasMarks ? "true" : "false") + ",");

            sb.Append("\"refusal\":" + (refusal == null ? "null" : "\"" + EscapeJson(refusal) + "\"") + "}");

            return sb.ToString();
        }

        static string BuildFwhmArray(ResultData rd, PolynomialEnergyCalibration cal)
        {
            if (rd.FwhmCalibration == null || cal == null)
            {
                return "null";
            }

            double[] targets = { 100.0, 661.7, 1460.0, 2614.0 };
            int n = rd.EnergySpectrum.NumberOfChannels;
            StringBuilder sb = new StringBuilder();
            sb.Append("[");

            for (int t = 0; t < targets.Length; t++)
            {
                if (t > 0) sb.Append(",");

                double target = targets[t];
                int ch = -1;
                for (int i = 0; i < n; i++)
                {
                    double e = cal.ChannelToEnergy(i);
                    if (e >= target)
                    {
                        ch = i;
                        break;
                    }
                }

                if (ch == -1 || ch == 0)
                {
                    sb.Append("null");
                }
                else
                {
                    double fwhmCh = rd.FwhmCalibration.ChannelToFwhm(ch);
                    double eLow = cal.ChannelToEnergy(ch - 0.5);
                    double eHigh = cal.ChannelToEnergy(ch + 0.5);
                    double val = fwhmCh * (eHigh - eLow);

                    if (double.IsNaN(val) || double.IsInfinity(val))
                    {
                        sb.Append("null");
                    }
                    else
                    {
                        sb.Append(val.ToString("R", CultureInfo.InvariantCulture));
                    }
                }
            }

            sb.Append("]");
            return sb.ToString();
        }

        static string EscapeJson(string s)
        {
            if (s == null) return null;
            StringBuilder sb = new StringBuilder();
            foreach (char c in s)
            {
                if (c == '"') sb.Append("\\\"");
                else if (c == '\\') sb.Append("\\\\");
                else if (c == '\b') sb.Append("\\b");
                else if (c == '\f') sb.Append("\\f");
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
            return sb.ToString();
        }
    }
}
