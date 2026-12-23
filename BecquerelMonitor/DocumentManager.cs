using BecquerelMonitor.N42;
using BecquerelMonitor.Properties;
using BecquerelMonitor.Utils;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Remoting.Channels;
using System.Text;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Serialization;

namespace BecquerelMonitor
{
    // Token: 0x0200002E RID: 46
    public partial class DocumentManager
    {
        // Token: 0x1700011D RID: 285
        // (get) Token: 0x06000264 RID: 612 RVA: 0x00009488 File Offset: 0x00007688
        public string Extension
        {
            get
            {
                return ".xml";
            }
        }

        // Token: 0x1700011E RID: 286
        // (get) Token: 0x06000265 RID: 613 RVA: 0x00009490 File Offset: 0x00007690
        // (set) Token: 0x06000266 RID: 614 RVA: 0x00009498 File Offset: 0x00007698
        public double DefaultEnergyScale
        {
            get
            {
                return this.defaultEnergyScale;
            }
            set
            {
                this.defaultEnergyScale = value;
            }
        }

        // Token: 0x1700011F RID: 287
        // (get) Token: 0x06000267 RID: 615 RVA: 0x000094A4 File Offset: 0x000076A4
        // (set) Token: 0x06000268 RID: 616 RVA: 0x000094AC File Offset: 0x000076AC
        public List<DocEnergySpectrum> DocumentList
        {
            get
            {
                return this.documentList;
            }
            set
            {
                this.documentList = value;
            }
        }

        // Token: 0x06000269 RID: 617 RVA: 0x000094B8 File Offset: 0x000076B8
        public static DocumentManager GetInstance()
        {
            return DocumentManager.instance;
        }

        // Token: 0x0600026B RID: 619 RVA: 0x000094DC File Offset: 0x000076DC
        public DocEnergySpectrum CreateDocument()
        {
            string filename = string.Concat(new object[]
            {
                Resources.NewFilePrefix,
                " (",
                this.serial.ToString(CultureInfo.InvariantCulture),
                ").xml"
            });
            DocEnergySpectrum docEnergySpectrum = this.CreateDocument(filename);
            if (docEnergySpectrum != null)
                docEnergySpectrum.IsNamed = false;
            return docEnergySpectrum;
        }

        // Token: 0x0600026C RID: 620 RVA: 0x00009534 File Offset: 0x00007734
        public DocEnergySpectrum CreateDocument(string filename)
        {
            this.serial++;
            DocEnergySpectrum docEnergySpectrum = new DocEnergySpectrum(filename);
            if (!this.CheckDocument(docEnergySpectrum.ResultDataFile))
            {
                string text = RepairQuestion(docEnergySpectrum.ResultDataFile, filename);
                // Вопрос идёт через ЕДИНСТВЕННУЮ дверь: без окон отвечать за
                // человека нельзя — «Да» правит калибровку так, как сказано в
                // окне (`AMBER269`), «Нет» возвращает null. См. AppUi.AskYesNo.
                if (!AppUi.AskYesNo(text, Resources.ResetCalibrationQuestion))
                {
                    docEnergySpectrum.Dispose();
                    return null;
                }
                this.CheckDocument(docEnergySpectrum.ResultDataFile, doCorrections: true);
                docEnergySpectrum.Dirty = true;
            }
            docEnergySpectrum.ActiveResultDataIndex = 0;
            docEnergySpectrum.IsNamed = true;
            this.documentList.Add(docEnergySpectrum);
            ResultData activeResultData = docEnergySpectrum.ActiveResultData;
            activeResultData.BackgroundSpectrumFile = Path.GetFileName(activeResultData.DeviceConfig.BackgroundSpectrumPathname);
            activeResultData.BackgroundSpectrumPathname = activeResultData.DeviceConfig.BackgroundSpectrumPathname;
            this.LoadBackgroundSpectrum(activeResultData);
            docEnergySpectrum.UpdateEnergySpectrum();
            // `A240`: та же дверь, что у открытия и у обоих импортов. Новый
            //   документ без кривой разрешения — то самое состояние, из-за
            //   которого `A212` ловила NullReferenceException далеко отсюда;
            //   имя файла здесь то, под которым документ виден на экране.
            this.ReportMissingFwhmCalibration(docEnergySpectrum, filename);
            return docEnergySpectrum;
        }

        /// <summary>
        /// Подробность беды одной строкой. Внутреннее исключение говорит о
        /// причине больше внешнего (у <c>XmlSerializer</c> внешнее — всегда
        /// «Ошибка в XML-документе»), но бывает оно не всегда.
        ///
        /// Заведено при разводе окон и отказов (<c>S100</c>): одно и то же
        /// ветвление стояло в этом файле полутора десятками копий, и правка
        /// каждой врозь — верный способ развести их молча.
        /// </summary>
        static string Detail(Exception ex)
        {
            if (ex.InnerException != null && ex.InnerException.Message != null)
            {
                return ex.Message + " " + ex.InnerException.Message;
            }
            return ex.Message;
        }

        /// <summary>
        /// То же, но без внутреннего исключения к сообщению добавляется след
        /// вызовов. Так было в трёх местах разбора; сохранено дословно, чтобы
        /// текст в окне не поехал.
        /// </summary>
        static string DetailWithStack(Exception ex)
        {
            if (ex.InnerException != null && ex.InnerException.Message != null)
            {
                return ex.Message + " " + ex.InnerException.Message;
            }
            return ex.Message + " " + ex.StackTrace;
        }

        bool CheckDocument(ResultDataFile resultDataFile, bool doCorrections = false)
        {
            try
            {
                foreach (ResultData data in resultDataFile.ResultDataList)
                {
                    //Check Spectrum
                    if (data.EnergySpectrum.Spectrum == null) return false;
                    if (data.EnergySpectrum.Spectrum.Length != data.EnergySpectrum.NumberOfChannels)
                    {
                        data.EnergySpectrum.NumberOfChannels = data.EnergySpectrum.Spectrum.Length;
                    }

                    if (!CheckSpectrumCalibration(data.EnergySpectrum, doCorrections))
                        return false;

                    //Same checks for Background
                    // (`AMBER269`) Фон без гистограммы снимается, и проверка спектра идёт
                    //   ДАЛЬШЕ: здесь стоял `continue`, и у такого спектра не строилась
                    //   кривая FWHM ниже — после «Да» он оставался без модели разрешения.
                    if (data.BackgroundEnergySpectrum != null && data.BackgroundEnergySpectrum.Spectrum == null)
                    {
                        if (doCorrections)
                        {
                            data.BackgroundEnergySpectrum = null;
                        }
                        else
                        {
                            return false;
                        }
                    }
                    if (data.BackgroundEnergySpectrum != null)
                    {
                        if (data.BackgroundEnergySpectrum.Spectrum.Length != data.BackgroundEnergySpectrum.NumberOfChannels)
                        {
                            data.BackgroundEnergySpectrum.NumberOfChannels = data.BackgroundEnergySpectrum.Spectrum.Length;
                        }

                        if (!CheckSpectrumCalibration(data.BackgroundEnergySpectrum, doCorrections))
                            return false;

                        // (`AMBER256`) Обе калибровки проверены — фон с другим
                        // числом каналов перекладывается в шкалу спектра. Дверь
                        // открытия и всех импортов; см. AlignBackgroundChannels.
                        AlignBackgroundChannels(data);
                    }
                    // ⛔ (`AMBER269`, 02.11.2026, полоса a269fix6) ВСТРОЕННАЯ ЗАГЛУШКА
                    //   15/3756/103 В ФАЙЛЕ — НЕ СВОЯ КРИВАЯ СПЕКТРА (ForgetFileStandInFwhm):
                    //   она снимается, и ниже идёт то же правило, что у спектра без кривой.
                    //   Пометка — для голоса двери (ReportFileStandInFwhm).
                    if (ForgetFileStandInFwhm(data))
                    {
                        this.fileStandIns.Remove(data);
                        this.fileStandIns.Add(data, FileStandInMark);
                    }
                    // Add fwhm calibration if it doesn't exist
                    if (data.FwhmCalibration == null && data.DeviceConfigWiped)
                    {
                        // ⛔ `A260` (решение Amber 06.09.2026): у спектра, которому
                        //   сброс настройки снял прибор, умолчание НЕ СТРОИТСЯ.
                        //   Настройки поиска пиков рядом — свежие встроенные
                        //   (15/3756/103), и построенная по ним кривая была бы
                        //   моделью разрешения выдуманного прибора: ровно то, что
                        //   закрыто ~~`A257`~~. Причина остаётся неназванной
                        //   нарочно — WhyNoFwhmCalibration отдаст готовое
                        //   `ERRFwhmCalibrationUnset` («кривая не задана»), а
                        //   называть три числа настроек, которые ничьи, значило бы
                        //   отправить человека искать причину не там.
                        RememberFwhmRefusal(data, null);
                    }
                    else if (data.FwhmCalibration == null)
                    {
                        FWHMPeakDetectionMethodConfig cfg = (FWHMPeakDetectionMethodConfig)data.PeakDetectionMethodConfig;
                        // `A240`, восьмое место (полоса G11, 06.09.2026): причина
                        //   отказа (`A235`) здесь СПРАШИВАЕТСЯ, но НЕ ЗВУЧИТ.
                        //   Точка служебная: сюда ведут CreateDocument, OpenDocument,
                        //   LoadDocument, ImportDocumentAtomSpectra, ImportDocumentN42,
                        //   LoadBackgroundSpectrum и ImportCsvEnergyToDocument, и голос
                        //   у каждой двери свой — ReportMissingFwhmCalibration, один
                        //   на событие. Причина кладётся в поле рядом со спектром
                        //   (fwhmRefusals) и читается оттуда WhyNoFwhmCalibration:
                        //   дверь говорит то, что увидела ЭТА попытка построить
                        //   кривую, а не переспрашивает. Второго голоса здесь быть
                        //   не должно: замер `N42RoundTripProbe --mode=onevoice`.
                        string refusal;
                        // (`AMBER269`, дефект 2) Правило — одно с назначением прибора
                        //   в панели измерения (DCControlPanel.ApplyDeviceConfigChange):
                        //   см. StandInFwhm. С 02.11.2026 — сохранённая кривая прибора
                        //   (решение Amber «Кривую прибора»), то есть то же, что «Применить».
                        data.FwhmCalibration = this.StandInFwhm(data, cfg, out refusal);
                        RememberFwhmRefusal(data, refusal);
                    }
                }
            }
            catch (OverflowException ex)
            {
                // A reset of calibration cannot repair an unrepresentable count.
                throw new InvalidDataException(Resources.ERRChannelLimit, ex);
            }
            catch (Exception)
            {
                return false;
            }
            return true;
        }

        static bool CheckSpectrumCalibration(EnergySpectrum spectrum, bool doCorrections)
        {
            var calibration = spectrum.EnergyCalibration as PolynomialEnergyCalibration;
            if (calibration != null && calibration.CheckCalibration(channels: spectrum.NumberOfChannels))
                return true;
            if (!doCorrections)
                return false;

            spectrum.EnergyCalibration = RepairedCalibration(calibration, spectrum.NumberOfChannels);
            return true;
        }

        /// <summary>
        /// (`AMBER269`, дефект 3, 01.11.2026) ЧЕМ ЗАМЕНИТЬ НЕГОДНУЮ КАЛИБРОВКУ ПО
        /// ЭНЕРГИИ — один ответ на два вопроса: что делает
        /// <see cref="CheckDocument"/> с <c>doCorrections</c> и что об этом говорит
        /// окно (<see cref="RepairQuestion"/>). Прежде окно спрашивало «Сбросить
        /// калибровку спектра в y = x?», а «Да» иногда понижало степень: полином
        /// второй степени с a₂ = 0 становился прямой, а не y = x.
        ///
        /// Правило прежнее, слово в слово: точные нули в хвосте набора
        /// коэффициентов снимаются (степень — до старшего ненулевого), и если такая
        /// шкала годна — она и ставится; иначе y = x. С 01.11.2026 нулевой старший
        /// коэффициент сам по себе шкалу не портит
        /// (<see cref="PolynomialEnergyCalibration.CheckCalibration"/>), так что
        /// снятие нулей помогает лишь набору, длина которого не сходится со
        /// степенью; шкала при этом та, что в формуле окна.
        /// </summary>
        internal static PolynomialEnergyCalibration RepairedCalibration(PolynomialEnergyCalibration pol, int channels)
        {
            if (pol == null || pol.Coefficients == null)
            {
                return new PolynomialEnergyCalibration();
            }
            double[] c = pol.Coefficients;
            int zerosCount = 0;
            for (int i = c.Length - 1; i >= 0 && c[i] == 0.0; i--)
            {
                zerosCount++;
            }
            if (zerosCount == 0 || zerosCount > c.Length - 2)
            {
                return new PolynomialEnergyCalibration();
            }
            // Downgrade takes the TARGET polynomial order, not the number of
            // trailing zero coefficients (passing zerosCount silently discarded
            // valid middle terms, e.g. order-4 with one zero -> linear).
            PolynomialEnergyCalibration downgraded = (PolynomialEnergyCalibration)pol.Downgrade(c.Length - 1 - zerosCount);
            return downgraded.CheckCalibration(channels: channels) ? downgraded : new PolynomialEnergyCalibration();
        }

        /// <summary>
        /// (`AMBER269`, дефект 3) Текст вопроса перед правкой файла, который не
        /// прошёл <see cref="CheckDocument"/>: шапка прежняя («файл не может быть
        /// открыт»), а ниже — ровно то, что сделает ответ «Да»: по каждому спектру и
        /// фону — прежняя формула калибровки и та, что встанет
        /// (<see cref="RepairedCalibration"/>), или «фон будет снят». Если правке
        /// нечего исправить (повреждён сам спектр), окно так и говорит: «Да»
        /// откроет файл как есть — именно это и происходит у вызывающих.
        /// </summary>
        internal static string RepairQuestion(ResultDataFile file, string shownName)
        {
            string head = string.Format(Resources.ERRFileOpenFailure, shownName, Resources.ERRSpectrumCheck);
            List<string> plan = DescribeRepairs(file);
            if (plan.Count == 0)
            {
                return head + "\n" + Resources.CalcRepairNothing;
            }
            return head + "\n" + string.Format(Resources.CalcRepairQuestion, string.Join("\n", plan));
        }

        /// <summary>
        /// (`AMBER269`) Строки плана правки — по тем же условиям и в том же порядке,
        /// что у <see cref="CheckDocument"/> с <c>doCorrections</c>. Ничего не меняет.
        /// </summary>
        internal static List<string> DescribeRepairs(ResultDataFile file)
        {
            List<string> lines = new List<string>();
            if (file == null || file.ResultDataList == null)
            {
                return lines;
            }
            int count = file.ResultDataList.Count;
            for (int k = 0; k < count; k++)
            {
                ResultData data = file.ResultDataList[k];
                if (data == null || data.EnergySpectrum == null || data.EnergySpectrum.Spectrum == null)
                {
                    continue;
                }
                string who = SpectrumLabel(data, k);
                DescribeCalibrationRepair(lines, who, data.EnergySpectrum);
                EnergySpectrum background = data.BackgroundEnergySpectrum;
                if (background != null)
                {
                    if (background.Spectrum == null)
                    {
                        lines.Add(string.Format(Resources.CalcRepairBackgroundRemoved, who));
                    }
                    else
                    {
                        DescribeCalibrationRepair(lines, string.Format(Resources.CalcRepairBackgroundOf, who), background);
                    }
                }
            }
            return lines;
        }

        static void DescribeCalibrationRepair(List<string> lines, string who, EnergySpectrum spectrum)
        {
            int channels = spectrum.Spectrum.Length;
            if (spectrum.EnergyCalibration == null)
            {
                lines.Add(string.Format(Resources.CalcRepairCalibrationLine, who, Resources.CalcRepairNoCalibration,
                                        FormulaOf(new PolynomialEnergyCalibration())));
                return;
            }
            PolynomialEnergyCalibration pol = spectrum.EnergyCalibration as PolynomialEnergyCalibration;
            if (pol == null)
            {
                string unsupported = Resources.ResourceManager.GetString("CalcRepairUnsupportedCalibration", CultureInfo.CurrentUICulture);
                lines.Add(string.Format(Resources.CalcRepairCalibrationLine, who, unsupported,
                                        FormulaOf(new PolynomialEnergyCalibration())));
                return;
            }
            if (pol.Coefficients == null)
            {
                // Копию такой не снять (конструктор копии читает набор) — правка
                // ставит y = x (RepairedCalibration), так и сказано.
                lines.Add(string.Format(Resources.CalcRepairCalibrationLine, who, Resources.CalcRepairNoCalibration,
                                        FormulaOf(new PolynomialEnergyCalibration())));
                return;
            }
            // Проверка — на КОПИИ: `CheckCalibration` ставит калибровке число
            // каналов, а описание ничего менять не должно.
            PolynomialEnergyCalibration probe = (PolynomialEnergyCalibration)pol.Clone();
            bool usable;
            try
            {
                usable = probe.Coefficients != null && probe.CheckCalibration(channels: channels);
            }
            catch (Exception)
            {
                usable = false;
            }
            if (usable)
            {
                return;
            }
            lines.Add(string.Format(Resources.CalcRepairCalibrationLine, who, FormulaOf(pol),
                                    FormulaOf(RepairedCalibration(probe, channels))));
        }

        /// <summary>Формула шкалы для окна; y = x — с пояснением, что это номер канала.</summary>
        static string FormulaOf(PolynomialEnergyCalibration pol)
        {
            if (pol == null || pol.Coefficients == null)
            {
                return Resources.CalcRepairNoCalibration;
            }
            if (IsIdentityCalibration(pol))
            {
                return Resources.CalcRepairIdentityNote;
            }
            string text = pol.ToString();
            return text.StartsWith("y = +", StringComparison.Ordinal) ? "y = " + text.Substring(5) : text;
        }

        /// <summary>
        /// (`AMBER269`) Шкала y = x: номер канала объявлен энергией. Так выглядит
        /// калибровка «никакая» — <c>new PolynomialEnergyCalibration()</c> (`A95`,
        /// `A137`); своей калибровкой спектра она не считается.
        /// </summary>
        internal static bool IsIdentityCalibration(EnergyCalibration calibration)
        {
            PolynomialEnergyCalibration pol = calibration as PolynomialEnergyCalibration;
            if (pol == null || pol.Coefficients == null || pol.Coefficients.Length < 2)
            {
                return false;
            }
            double[] c = pol.Coefficients;
            if (c[0] != 0.0 || c[1] != 1.0)
            {
                return false;
            }
            for (int i = 2; i < c.Length; i++)
            {
                if (c[i] != 0.0)
                {
                    return false;
                }
            }
            return true;
        }

        static string SpectrumLabel(ResultData data, int index)
        {
            string name = data.SampleInfo != null && data.SampleInfo.Name != null ? data.SampleInfo.Name.ToString() : null;
            string number = "#" + (index + 1).ToString(CultureInfo.InvariantCulture);
            return string.IsNullOrWhiteSpace(name) ? number : number + " (" + name.Trim() + ")";
        }

        /// <summary>
        /// (`AMBER269`, дефект 2) Кривые FWHM, которые спектру ПОДСТАВЛЕНЫ, а не
        /// его собственные: умолчание по трём числам настроек прибора, построенное
        /// потому, что своей кривой у спектра не было (файл без неё — экспорт
        /// RadiaCode, старый файл). Ключ — спектр, значение — тот самый объект
        /// кривой: своей кривая становится, как только на её место ставят
        /// другую (калибровка FWHM, «Применить» в панели), — сравнение по ссылке,
        /// как у <c>ResultData.FileEfficiency</c>.
        /// </summary>
        readonly ConditionalWeakTable<ResultData, FwhmCalibration> fwhmStandIns = new ConditionalWeakTable<ResultData, FwhmCalibration>();

        /// <summary>
        /// (`AMBER269`, дефект 2, 01.11.2026) ПРАВИЛО КРИВОЙ FWHM СПЕКТРА, У КОТОРОГО
        /// СВОЕЙ НЕТ, — ОДНО ДЛЯ ОТКРЫТИЯ ФАЙЛА И ДЛЯ НАЗНАЧЕНИЯ ПРИБОРА В ПАНЕЛИ.
        /// С 02.11.2026 — сохранённая кривая прибора (последний абзац); история ниже —
        /// как правило было устроено до того: умолчание по трём числам настроек поиска
        /// пиков прибора (FWHM у нуля, канал, FWHM на нём) и шкале энергии спектра —
        /// <see cref="FwhmCalibration.DefaultCalibration(FWHMPeakDetectionMethodConfig, EnergyCalibration, out string)"/>.
        ///
        /// Прежде пути расходились: открытие строило это умолчание, а выбор прибора
        /// в панели брал СОХРАНЁННУЮ кривую прибора. У приборов, заведённых
        /// заготовкой RadiaCode, сохранённая кривая была встроенной
        /// 15/3756/103 конструктора настроек, а не кривой трёх чисел заготовки
        /// (у заготовки RadiaCode-103/110 — 4/266/26), поэтому один и тот же спектр получал разную
        /// модель разрешения в зависимости от пути. С 01.11.2026 (решение Amber
        /// «Строить по трём числам») заготовка строит кривую по своим числам, а
        /// заглушка в прочитанной конфигурации заменяется кривой по трём числам
        /// прибора (<see cref="DeviceConfigInfo.ResolveBuiltInFwhm"/>) — тем же
        /// <c>DefaultCalibration</c>, что здесь. Правило открытия выбрано
        /// потому, что по нему посчитаны замеры `AMBER269` и по нему же строят
        /// кривую пробы (`ProbeDeviceConfig.Attach`), а числа корпуса от него не
        /// зависят: у всех 136 спектров корпуса кривая своя.
        ///
        /// Построенная кривая помечается подставленной (<see cref="HasStandInFwhm"/>):
        /// смена прибора в панели ставит её заново от нового прибора, а
        /// своя кривая спектра остаётся.
        ///
        /// ⛔ (`AMBER269`, 02.11.2026) ФОРМА ПИКА — ПРИБОРА, а не гауссова: кривая
        /// строится <see cref="FwhmCalibration.StandInCalibration"/> — три числа и
        /// форма пика кривой настроек <paramref name="cfg"/> (у открытого файла это
        /// копия настроек прибора, `PrepareDeviceConfig`). Прежде открытие давало
        /// гауссов пик, а «Применить» — форму пика прибора. Опоры и коэффициенты
        /// кривой прежние до бита.
        ///
        /// ⛔ (`AMBER269`, 02.11.2026, позже того же дня) КРИВАЯ — СОХРАНЁННАЯ КРИВАЯ
        /// ПРИБОРА, а не три его числа. Решение Amber 02.11.2026 вопросником, дословно:
        /// «Кривую прибора (Рекомендую)». У прибора, чья кривая подогнана по пикам,
        /// открытие строило кривую по трём числам, а «Применить» ставило подогнанную —
        /// теперь открытие = «Применить»: <see cref="FwhmCalibration.StandInFromDevice"/>
        /// (копия кривой прибора; на чужой сетке каналов — перенесённая; если по ней
        /// нельзя — прежние три числа). Сетка прибора — <c>DeviceConfig.NumberOfChannels</c>
        /// спектра (прибор ему уже назначен, <see cref="AttachDeviceConfig"/>).
        /// </summary>
        internal FwhmCalibration StandInFwhm(ResultData data, FWHMPeakDetectionMethodConfig cfg, out string refusal)
        {
            FwhmCalibration curve = FwhmCalibration.StandInFromDevice(cfg,
                                                                      data.DeviceConfig != null ? data.DeviceConfig.NumberOfChannels : 0,
                                                                      data.EnergySpectrum.EnergyCalibration,
                                                                      data.EnergySpectrum.NumberOfChannels,
                                                                      out refusal);
            this.fwhmStandIns.Remove(data);
            if (curve != null)
            {
                this.fwhmStandIns.Add(data, curve);
            }
            return curve;
        }

        /// <summary>
        /// (`AMBER269`) Кривая FWHM спектра подставлена (<see cref="StandInFwhm"/>), а не своя.
        /// С 02.11.2026 (полоса a269fix6) подставленной считается и встроенная заглушка
        /// 15/3756/103, как бы она ни попала к спектру (<see cref="ForgetFileStandInFwhm"/>):
        /// своей кривой она не бывает, и смена прибора в панели ставит вместо неё кривую прибора.
        /// </summary>
        public bool HasStandInFwhm(ResultData data)
        {
            FwhmCalibration standIn;
            return data != null && data.FwhmCalibration != null
                   && ((this.fwhmStandIns.TryGetValue(data, out standIn)
                        && object.ReferenceEquals(standIn, data.FwhmCalibration))
                       || FWHMPeakDetectionMethodConfig.IsBuiltInStandIn(data.FwhmCalibration));
        }

        /// <summary>
        /// ⛔ (`AMBER269`, 02.11.2026, полоса a269fix6) ВСТРОЕННАЯ ЗАГЛУШКА FWHM В ФАЙЛЕ
        /// СПЕКТРА — НЕ СВОЯ КРИВАЯ, А ЕЁ ОТСУТСТВИЕ. Заглушка — кривая
        /// <c>new FWHMPeakDetectionMethodConfig()</c> по начальным значениям полей
        /// (15 каналов у нуля, 103 на канале 3756), узнаёт её
        /// <see cref="FWHMPeakDetectionMethodConfig.IsBuiltInStandIn"/> по виду, опорам и
        /// коэффициентам. Какая программа кладёт её в файл, не установлено; так выглядит кривая
        /// настроек поиска пиков, у которых своей кривой нет. Найдено полосой `rc110mar` на съёмке
        /// RC-110 тория в Маринелли — 79 кэВ на 662 кэВ против 53 по вершинам данных, пики модели в
        /// 1.5–1.8 раза шире данных. Замер 02.11.2026: из 136 спектров корпуса заглушки нет ни у
        /// одного, из восьми файлов RC-110 — у одного. Приложение принимало её
        /// своей кривой спектра (<see cref="CheckDocument"/> строил кривую, только если её нет), а
        /// у конфигураций приборов ту же заглушку уже заменял
        /// <see cref="DeviceConfigInfo.ResolveBuiltInFwhm"/>.
        ///
        /// Решение Amber 02.11.2026 вопросником, дословно: «Кривую прибора (Рекомендую)».
        /// Заглушка снимается, и дальше идёт ТО ЖЕ правило, что у спектра без своей кривой:
        /// сохранённая кривая прибора (<see cref="StandInFwhm"/> →
        /// <see cref="FwhmCalibration.StandInFromDevice"/>; на чужой сетке — перенесённая; по ней
        /// нельзя — три числа прибора; не строятся и они — «нет модели разрешения» с причиной).
        ///
        /// ФАЙЛ НЕ ПЕРЕПИСЫВАЕТСЯ — как у конфигурации прибора: открытие файл только читает
        /// (`T266`), а документ не помечается изменённым — та же кривая получилась бы у спектра без
        /// своей кривой, и это не правка человека. В файл кривая прибора уйдёт, только если
        /// человек сам сохранит документ; голос двери (<see cref="ReportFileStandInFwhm"/>) это
        /// говорит.
        ///
        /// Зовут: <see cref="CheckDocument"/> (открытие, добавление спектра из файла, загрузка
        /// фона), <c>EfficiencyCurveIo.LoadResultData</c>, <c>ProbeDeviceConfig.Attach</c>,
        /// <c>tools\pie</c> — до своего «кривой нет — подставить». Возвращает <c>true</c>, если
        /// заглушка была и снята.
        /// </summary>
        public static bool ForgetFileStandInFwhm(ResultData data)
        {
            if (data == null || data.FwhmCalibration == null
                || !FWHMPeakDetectionMethodConfig.IsBuiltInStandIn(data.FwhmCalibration))
            {
                return false;
            }
            data.FwhmCalibration = null;
            return true;
        }

        /// <summary>
        /// (`AMBER269`, полоса a269fix6) Спектры, у которых <see cref="CheckDocument"/> снял
        /// заглушку FWHM из файла (<see cref="ForgetFileStandInFwhm"/>). Читатель —
        /// <see cref="ReportFileStandInFwhm"/>; слабая таблица, как <see cref="fwhmStandIns"/>.
        /// </summary>
        readonly ConditionalWeakTable<ResultData, object> fileStandIns = new ConditionalWeakTable<ResultData, object>();

        static readonly object FileStandInMark = new object();

        /// <summary>
        /// (`AMBER269`, полоса a269fix6) Спектры файла, которым дверь открытия прибор НЕ нашла
        /// (<see cref="PrepareDeviceConfig"/>: <see cref="DeviceMatch.None"/>). Читатель —
        /// <see cref="ReportFileStandInFwhm"/>. Неоднозначный прибор (<see cref="DeviceMatch.Ambiguous"/>)
        /// сюда не пишется: о нём уже говорит своё окно (<c>MSGDeviceMatchAmbiguous</c>, «выберите
        /// прибор»), и второе окно об одном спектре было бы лишним.
        /// </summary>
        readonly ConditionalWeakTable<ResultData, object> devicesNotFound = new ConditionalWeakTable<ResultData, object>();

        /// <summary>
        /// ⛔ (`AMBER269`, 02.11.2026, полоса a269fix6) ШИРИНА ПИКОВ, ВЗЯТАЯ НЕ ИЗ ФАЙЛА И НЕ
        /// СВОЯ, — ГОЛОС ОДИН РАЗ НА ФАЙЛ, работа продолжается. Соглашение то же, что у прочих
        /// значений, взятых не из файла: шкала SpecUtils (`A216`, <c>MSGScaleNotFromFileSpecUtils</c>),
        /// время начала набора (П263, <c>ERRMissingStartDateTime</c>). Две части, одно окно:
        /// <list type="number">
        /// <item><c>MSGFwhmFileStandInReplaced</c> — заглушка 15/3756/103 из файла снята, и встала
        /// ДРУГАЯ кривая (прибора);</item>
        /// <item><c>MSGFwhmDeviceNotFoundBuiltIn</c> — прибор не найден, и кривую дверь построила по
        /// встроенным числам 15/3756/103 (у файла без кривой или с той же заглушкой). Решение Amber
        /// 02.11.2026 вопросником, дословно: «Строить по числам, но сказать»: кривая остаётся,
        /// голос говорит, что в спектре калибровка по умолчанию и нужна калибровка по FWHM (текст
        /// Amber того же дня, дословно).
        /// Спектр с заглушкой и без прибора считается здесь, а не в п. 1 — одно окно, не два.</item>
        /// </list>
        /// Спектр, оставшийся без кривой вовсе, называет <see cref="ReportMissingFwhmCalibration"/> —
        /// второго голоса об одном событии нет. Спектр со своей (не заглушка) кривой молчит, найден
        /// прибор или нет: ширина его.
        ///
        /// ⛔ ВОССТАНОВЛЕНИЕ СЕАНСА — БЕЗ ОКНА (решение Amber 02.11.2026 вопросником, дословно:
        /// «Окном, но не при восстановлении сеанса (Рекомендую)»). Окно — когда файл открывают
        /// руками; при восстановлении (<paramref name="restoringSession"/>, раскладка открывает
        /// вкладки прошлого сеанса — <see cref="OpenDocument(string, bool)"/>) замена идёт молча.
        /// Запись в журнал программы (<c>becqmoni.log</c>, через <see cref="System.Diagnostics.Trace"/>)
        /// идёт в обоих случаях — у восстановления она единственный след.
        /// </summary>
        void ReportFileStandInFwhm(ResultDataFile file, string path, bool restoringSession)
        {
            if (file == null || file.ResultDataList == null)
            {
                return;
            }
            int total = 0;
            int replaced = 0;
            int builtIn = 0;
            foreach (ResultData data in file.ResultDataList)
            {
                if (data == null || data.EnergySpectrum == null)
                {
                    continue;
                }
                total++;
                object mark;
                FwhmCalibration standIn;
                if (data.FwhmCalibration == null)
                {
                    continue;
                }
                if (FWHMPeakDetectionMethodConfig.IsBuiltInStandIn(data.FwhmCalibration))
                {
                    // кривую по встроенным числам построила дверь (а не принесла копия)
                    if (this.devicesNotFound.TryGetValue(data, out mark)
                        && this.fwhmStandIns.TryGetValue(data, out standIn)
                        && object.ReferenceEquals(standIn, data.FwhmCalibration))
                    {
                        builtIn++;
                    }
                }
                else if (this.fileStandIns.TryGetValue(data, out mark))
                {
                    replaced++;
                }
            }
            if (replaced == 0 && builtIn == 0)
            {
                return;
            }
            // Тексты — короткие, решение Amber 02.11.2026 вопросником, дословно: «Ваш текст — А,
            // короткий — Б (Рекомендую)»: А — её текст (прибор не найден, ширина по встроенным
            // числам), Б — короткий (заглушка заменена кривой прибора). Счёт «{0} из {1}:» — только у
            // файла из нескольких спектров. Обе части — двумя строками одного окна, А первой.
            List<string> parts = new List<string>();
            if (builtIn > 0)
            {
                parts.Add(CountPrefix(builtIn, total) + Resources.MSGFwhmDeviceNotFoundBuiltIn);
            }
            if (replaced > 0)
            {
                parts.Add(CountPrefix(replaced, total) + Resources.MSGFwhmFileStandInReplaced);
            }
            // Оправа «путь: текст» переводу не подлежит — переведены части.
            string text = AppUi.Where(path) + ":\n" + string.Join("\n", parts.ToArray());
            System.Diagnostics.Trace.WriteLine("FWHM" + (restoringSession ? " (восстановление сеанса, без окна)" : "")
                                               + ": " + text.Replace("\r", " ").Replace("\n", " "));
            if (!restoringSession)
            {
                AppUi.Report(text, "", MessageBoxIcon.None);
            }
        }

        /// <summary>(`AMBER269`) Приставка «{0} из {1}: » — только у файла из нескольких спектров.</summary>
        static string CountPrefix(int count, int total)
        {
            return total > 1
                ? string.Format(CultureInfo.InvariantCulture, Resources.MSGFwhmSpectraCount, count, total) + " "
                : string.Empty;
        }

        /*
        // Token: 0x0600026D RID: 621 RVA: 0x000095B0 File Offset: 0x000077B0
        public DocEnergySpectrum OpenDocument()
        {
            OpenFileDialog openFileDialog = new OpenFileDialog();
            openFileDialog.Title = Resources.OpenFileDialogTitle;
            openFileDialog.Filter = Resources.SpectrumFileFilter;
            openFileDialog.FilterIndex = 1;
            openFileDialog.RestoreDirectory = true;
            if (openFileDialog.ShowDialog() != DialogResult.OK)
            {
                return null;
            }
            string fileName = openFileDialog.FileName;
            return this.OpenDocument(fileName);
        }
        */

        // Token: 0x0600026E RID: 622 RVA: 0x0000960C File Offset: 0x0000780C
        public DocEnergySpectrum OpenDocument(string filename)
        {
            return this.OpenDocument(filename, false);
        }

        /// <summary>
        /// Открыть файл спектра. <paramref name="restoringSession"/> — файл открывает не человек,
        /// а восстановление прошлого сеанса (раскладка окна, <c>MainForm.GetContentFromPersistString</c>).
        /// ⛔ (`AMBER269`, 02.11.2026, полоса a269fix6) Признак заведён решением Amber 02.11.2026
        /// вопросником, дословно: «Окном, но не при восстановлении сеанса (Рекомендую)»: голос о
        /// подменённой ширине пиков (<see cref="ReportFileStandInFwhm"/>) при восстановлении окна не
        /// поднимает и пишется только в журнал программы. Прежде открытие руками и восстановление
        /// сеанса шли одним вызовом, и отличить их было нечем. Прочие голоса двери — прежние.
        /// </summary>
        public DocEnergySpectrum OpenDocument(string filename, bool restoringSession)
        {
            foreach (DocEnergySpectrum docEnergySpectrum in this.documentList)
            {
                if (docEnergySpectrum.IsNamed && docEnergySpectrum.Filename == filename)
                {
                    // ОТКАЗ без окон: названный файл НЕ открыт, наружу уходит
                    // null. В окнах это безобидно — документ уже на экране, и
                    // человек его видит; у пробы же на руках остаётся null,
                    // который она либо уронит далёким NullReference, либо
                    // примет за «спектра нет».
                    if (!AppUi.HasWindows)
                    {
                        throw new InvalidOperationException(
                            "BecqMoni: " + Resources.ERRAlreadyOpen + " " + AppUi.Where(filename)
                            + " — документ уже открыт, второй раз он не открывается, "
                            + "и вызывающий получил бы null вместо спектра.");
                    }
                    AppUi.Report(Resources.ERRAlreadyOpen, Resources.ErrorDialogTitle, MessageBoxIcon.Exclamation);
                    return null;
                }
            }
            DocEnergySpectrum docEnergySpectrum2 = new DocEnergySpectrum(filename);
            Cursor previousCursor = Cursor.Current;
            Cursor.Current = Cursors.WaitCursor;
            int unknownStarts = 0;
            string deviceAmbiguity = null;
            try
            {
                // ⛔ `T266`: файл спектра — ТОЛЬКО НА ЧТЕНИЕ. Прежний голый
                //    `new FileStream(имя, FileMode.Open)` просил ЗАПИСЬ: спектр с
                //    атрибутом «только чтение» (архив, диск с защитой, папка
                //    облака) не открывался вовсе, а файл, который держит другая
                //    программа или второй экземпляр BecqMoni, — тоже. Измерено
                //    `FileShareProbeP210`: на старой сборке отказ в 5 сценах из
                //    5, у всех четырёх мест чтения этого файла одинаково.
                //    Довод про `FileShare.ReadWrite` — в
                //    `GlobalConfigManager.LoadConfigFile`.
                //    (П268) Поток открывает ReadResultDataFile — тем же режимом.
                docEnergySpectrum2.ResultDataFile = ReadResultDataFile(docEnergySpectrum2.Filename);

                // (`AMBER201`, мелочь 2.11, 05.10.2026) ФОРМАТ 0.97b. Корень у него тот
                // же («ResultDataFile»), а шкала энергий лежит двумя числами
                // (`EnergyOffset`, `EnergyCoefficient`) прямо в спектре — нынешний
                // разбор их не видит, у спектра нет калибровки, и CheckDocument
                // предлагал «сбросить» её в y = x. Преобразователь
                // `ResultDataFile(ResultDataFile_097b)` был, но не звался никем.
                ResultDataFile legacy = this.TryReadFormat097b(docEnergySpectrum2.Filename, docEnergySpectrum2.ResultDataFile);
                if (legacy != null)
                {
                    docEnergySpectrum2.ResultDataFile = legacy;
                }
                else
                {
                    // (П263) Времён, которых в файле нет, — не «сейчас».
                    unknownStarts = FillAbsentTimes(docEnergySpectrum2.ResultDataFile);
                }

                // ⛔ НАСТРОЙКИ ПРИБОРА — ДО ПРОВЕРКИ (`A240`, восьмое место, G11,
                //    06.09.2026). PeakDetectionMethodConfig в файл не пишется
                //    ([XmlIgnore]), и после разбора у каждого спектра стоят
                //    ВСТРОЕННЫЕ умолчания (15/3756/103). CheckDocument строил
                //    кривую разрешения по ним, и лишь потом PrepareDeviceConfig
                //    подставлял настройки прибора: документ без сохранённой кривой
                //    открывался с моделью разрешения выдуманного прибора, молча
                //    (то же, что `A239` у дверей импорта). Измерено
                //    `N42RoundTripProbe --mode=onevoice`: при конфигурации, у
                //    которой умолчание не строится, открытие давало «кривая
                //    есть [0:15 3756:103]» и 0 голосов; после — «без кривой»
                //    и 1 голос.
                deviceAmbiguity = this.PrepareDeviceConfig(docEnergySpectrum2.ResultDataFile);
                if (!this.CheckDocument(docEnergySpectrum2.ResultDataFile))
                {
                    string text = RepairQuestion(docEnergySpectrum2.ResultDataFile, filename);
                    // Дверь та же (AppUi.AskYesNo): без окон отвечать некому.
                    if (!AppUi.AskYesNo(text, Resources.ResetCalibrationQuestion)) return null;
                    if (!this.CheckDocument(docEnergySpectrum2.ResultDataFile, doCorrections: true))
                        throw new InvalidDataException(Resources.ERRSpectrumCheck);
                    docEnergySpectrum2.Dirty = true;
                }
            }
            catch (Exception ex)
            {
                // ОТКАЗ без окон: файл спектра НЕ разобрался, наружу уходит
                // null. Дальше по такому «спектру» считать нечего, а молчаливый
                // null неотличим от «спектра в файле не было».
                string text = string.Format(Resources.ERRFileOpenFailure, filename, Detail(ex));
                if (!AppUi.HasWindows)
                {
                    throw new InvalidOperationException(
                        "BecqMoni: " + text + " (" + AppUi.Where(filename) + ")", ex);
                }
                AppUi.Report(text, Resources.ErrorDialogTitle, MessageBoxIcon.Error); // П319 Н6: отказ — с заголовком

                return null;
            }
            finally
            {
                Cursor.Current = previousCursor;
            }
            // An empty result list passes CheckDocument but cannot create a tab.
            if (docEnergySpectrum2.ResultDataFile.ResultDataList.Count == 0)
            {
                docEnergySpectrum2.Dispose();
                // ОТКАЗ без окон: файл разобрался, но спектров в нём нет —
                // считать нечего, и наружу опять уходит null.
                string empty = string.Format(Resources.ERRFileOpenFailure, filename, "");
                if (!AppUi.HasWindows)
                {
                    throw new InvalidOperationException(
                        "BecqMoni: " + empty + " (" + AppUi.Where(filename)
                        + "): в файле нет ни одного спектра (<ResultDataList/> пуст).");
                }
                AppUi.Report(empty, Resources.ErrorDialogTitle, MessageBoxIcon.Error); // П319 Н6: отказ — с заголовком
                return null;
            }
            docEnergySpectrum2.IsNamed = true;
            this.documentList.Add(docEnergySpectrum2);
            this.PrepareEfficiency(docEnergySpectrum2.ResultDataFile);
            foreach (ResultData resultData2 in docEnergySpectrum2.ResultDataFile.ResultDataList)
            {
                ResultDataStatus resultDataStatus = new ResultDataStatus();
                resultDataStatus.TotalTime = TimeSpan.FromSeconds(resultData2.EnergySpectrum.MeasurementTime);
                resultDataStatus.ElapsedTime = TimeSpan.FromSeconds(resultData2.EnergySpectrum.MeasurementTime);
                if (resultData2.PresetTime == 0)
                {
                    if (resultData2.EnergySpectrum.MeasurementTime > (double)resultData2.DeviceConfig.DefaultMeasurementTime)
                    {
                        resultData2.PresetTime = (int)resultData2.EnergySpectrum.MeasurementTime;
                    }
                    else
                    {
                        resultData2.PresetTime = resultData2.DeviceConfig.DefaultMeasurementTime;
                    }
                    resultDataStatus.PresetTime = resultData2.PresetTime;
                }
                else
                {
                    resultDataStatus.PresetTime = resultData2.PresetTime;
                }
                if (resultData2.EnergySpectrum.TotalPulseCount == 0)
                {
                    resultData2.EnergySpectrum.TotalPulseCount = resultData2.EnergySpectrum.Spectrum.Sum(x => (long)x);
                    resultData2.EnergySpectrum.ValidPulseCount = resultData2.EnergySpectrum.TotalPulseCount;
                }
                resultDataStatus.TimeInSamples = resultData2.EnergySpectrum.NumberOfSamples;
                resultData2.ResultDataStatus = resultDataStatus;
                resultData2.MeasurementController = new MeasurementController(docEnergySpectrum2, resultData2);
            }
            docEnergySpectrum2.ResultDataFile.ResultDataList[0].Selected = true;
            docEnergySpectrum2.UpdateEnergySpectrum();
            // ⛔ `A240` (06.09.2026): ТА ЖЕ ДВЕРЬ, ЧТО У ОБОИХ ИМПОРТОВ — ОДНА НА
            //    ВСЕ. `A234` научила говорить импорт N42 и импорт через SpecUtils, а
            //    ОТКРЫТИЕ СОХРАНЁННОГО документа осталось немым: через
            //    CheckDocument проходят и OpenDocument, и CreateDocument, а он
            //    звал FwhmCalibration.DefaultCalibration СТАРОЙ подписью —
            //    получал null, ПРИЧИНУ выбрасывал и всё равно возвращал true,
            //    то есть объявлял документ проверенным без кривой разрешения
            //    (с 06.09.2026, G11, причина хранится рядом со спектром и
            //    читается здесь через WhyNoFwhmCalibration).
            //    Тот же спектр при той же конфигурации прибора импортом ГОВОРИЛ, а
            //    открытием МОЛЧАЛ; исход зависел от пункта меню, а это ровно то,
            //    что сводили `A160`, `A175` и `A234`.
            //    ⚠ Голос ОДИН РАЗ НА ФАЙЛ и с числами (сколько спектров из
            //    скольких): метод общий, и расходиться дверям больше нечем.
            //    ⚠ Замер молчания: 129 корпусных документов
            //    (tools\CORPUS\corpus\spectra) открываются этой дверью с НУЛЁМ
            //    голосов — у всех кривая строится по конфигурации прибора.
            this.ReportMissingFwhmCalibration(docEnergySpectrum2, filename);
            // (`AMBER269`, полоса a269fix6) Заглушка FWHM из файла не принята — один голос на файл.
            this.ReportFileStandInFwhm(docEnergySpectrum2.ResultDataFile, filename, restoringSession);
            ReportUnknownStarts(unknownStarts);
            ReportDeviceAmbiguity(deviceAmbiguity);
            return docEnergySpectrum2;
        }

        /// <summary>
        /// ⛔ (П263, 14.10.2026) ВРЕМЕНА, КОТОРЫХ В ФАЙЛЕ НЕТ, — НЕ «СЕЙЧАС».
        /// Поля <see cref="ResultData.StartTime"/>, <see cref="ResultData.EndTime"/> и
        /// <see cref="SampleInfoData.Time"/> по умолчанию — момент создания объекта, и
        /// файл без этих элементов (их пишут чужие программы и конвертеры: замер
        /// `SpectrumFilesProbeP263` — 149 из 683 файлов Amber без конца набора, 45 без
        /// начала и времени пробы, 89 корпусных без конца) открывался с моментом
        /// ОТКРЫТИЯ вместо времени набора. Цена — в поправке на распад
        /// (<c>MeasurementResultManager.DecayToSamplingFactor</c>): поверочный файл
        /// ЛСРМ 2024 года с началом и без конца давал «набор длиной два года» и
        /// Бк Co-60 на +13 %; файл с началом, но без времени пробы — отрицательную
        /// задержку. Правила — соглашения дверей импорта, своего не заводится:
        /// <list type="bullet">
        /// <item>конца нет — начало плюс ПОЛНОЕ время набора (`A177`);</item>
        /// <item>времени пробы нет — время начала (так ставят все двери импорта:
        /// у файла с одной датой проба и начало — одно мгновение);</item>
        /// <item>начала нет, а время пробы есть — время пробы (задержка ноль, то
        /// есть «без поправки», а не выдуманная); но не позже, чем «конец − полное
        /// время», когда конец в файле есть (П269, <see cref="StartNotAfterEnd"/>);</item>
        /// <item>нет ни начала, ни времени пробы, а конец и полное время набора есть —
        /// начало = конец − полное время, проба = начало (П279,
        /// <see cref="StartFromEnd"/>); голоса нет;</item>
        /// <item>нет ни начала, ни времени пробы, ни (конца и полного времени) — оба
        /// <see cref="ResultData.UnknownStartTime"/> и голос один раз на файл
        /// (`A207`, решение Amber 06.09.2026).</item>
        /// </list>
        /// Признаки присутствия — члены <c>…Specified</c> (см.
        /// <see cref="ResultData.StartTimeSpecified"/>); формат записи не меняется.
        /// Возвращает число спектров, у которых начало набора неизвестно.
        /// </summary>
        internal static int FillAbsentTimes(ResultDataFile file)
        {
            int unknown = 0;
            if (file == null || file.ResultDataList == null)
            {
                return 0;
            }
            foreach (ResultData data in file.ResultDataList)
            {
                if (data == null)
                {
                    continue;
                }
                if (data.SampleInfo == null)
                {
                    data.SampleInfo = new SampleInfoData();
                }
                bool sampleKnown = data.SampleInfo.TimeInFile;
                if (!data.StartTimeInFile)
                {
                    if (sampleKnown)
                    {
                        data.StartTime = data.SampleInfo.Time;
                        if (data.EndTimeInFile)
                        {
                            data.StartTime = StartNotAfterEnd(data.StartTime, data.EndTime,
                                data.EnergySpectrum != null ? data.EnergySpectrum.MeasurementTime : 0.0);
                        }
                    }
                    else
                    {
                        DateTime? fromEnd = data.EndTimeInFile
                            ? StartFromEnd(data.EndTime, data.EnergySpectrum != null ? data.EnergySpectrum.MeasurementTime : 0.0)
                            : null;
                        if (fromEnd.HasValue)
                        {
                            // (П279) Начала и пробы нет, конец и полное время есть.
                            data.StartTime = fromEnd.Value;
                            data.SampleInfo.Time = fromEnd.Value;
                        }
                        else
                        {
                            data.StartTime = ResultData.UnknownStartTime;
                            data.SampleInfo.Time = ResultData.UnknownStartTime;
                            unknown++;
                        }
                    }
                }
                else if (!sampleKnown)
                {
                    data.SampleInfo.Time = data.StartTime;
                }
                if (!data.EndTimeInFile)
                {
                    double seconds = data.EnergySpectrum != null ? data.EnergySpectrum.MeasurementTime : 0.0;
                    try
                    {
                        data.EndTime = data.StartTime.AddSeconds(seconds > 0.0 && !double.IsInfinity(seconds) ? seconds : 0.0);
                    }
                    catch (ArgumentOutOfRangeException)
                    {
                        // Время набора за пределами календаря — конец не выдумывается.
                        data.EndTime = data.StartTime;
                    }
                }
            }
            return unknown;
        }

        /// <summary>
        /// (П269, 14.10.2026) Начало набора, взятое из времени пробы (начала в файле нет,
        /// конец есть), не может лежать позже, чем «конец − полное время набора»: набор
        /// длиной <paramref name="seconds"/> закончился в <paramref name="end"/>, значит
        /// начался не позже <c>end − seconds</c>. Прежде проба позже конца (данные чужого
        /// конвертера) давала начало ПОЗЖЕ конца, и поправка на распад
        /// (<c>MeasurementResultManager.DecayToSamplingFactor</c>) молча становилась 1:
        /// длительность набора выходила отрицательной. Правило П263 не меняется, пока
        /// проба с данными согласна (проба ≤ конец − время — начало = проба, задержка
        /// ноль); иначе начало = конец − полное время (оно в файле), а без времени
        /// набора (ноль, бесконечность, не число) — сам конец. Голоса нет: время пробы
        /// в файле есть, начало не «неизвестно» (`A207` — как у П263).
        /// </summary>
        static DateTime StartNotAfterEnd(DateTime start, DateTime end, double seconds)
        {
            bool timed = seconds > 0.0 && !double.IsInfinity(seconds) && !double.IsNaN(seconds);
            DateTime latest = end;
            if (timed)
            {
                try
                {
                    latest = end.AddSeconds(-seconds);
                }
                catch (ArgumentOutOfRangeException)
                {
                    // Время набора длиннее календаря до конца — раньше конца не сдвигать.
                    latest = end;
                }
            }
            return start > latest ? latest : start;
        }

        /// <summary>
        /// ⛔ (П279, 14.10.2026) НАЧАЛА И ВРЕМЕНИ ПРОБЫ В ФАЙЛЕ НЕТ, А КОНЕЦ ЕСТЬ — НАЧАЛО
        /// ВЫВОДИТСЯ ИЗ КОНЦА: <c>конец − полное время набора</c>. Решение Amber
        /// 14.10.2026 вопросником, дословно: «Конец − полное время (Рекомендую)» —
        /// «Начало выводится из конца и реального времени — множитель распада верный,
        /// продолжение набора тоже. Голос A207 и метка 1970 для таких файлов пропадают.»
        /// Прежде правило `A207` ставило начало = проба = 1970-01-01 при конце из файла:
        /// «набор» 54 года, поправка на распад
        /// (<c>MeasurementResultManager.DecayToSamplingFactor</c>) Co-60 ×7.12, Cs-137
        /// ×1.75 (замер П269, F6), а продолжение набора такого файла шло от 1970.
        /// Время пробы при этом — начало (правило П263 «времени пробы нет — время
        /// начала»). Возвращает null, когда полного времени нет (ноль, отрицательное,
        /// бесконечность, не число) или «конец − время» выходит за календарь, — тогда в
        /// силе прежнее правило `A207` (эпоха и голос).
        /// </summary>
        static DateTime? StartFromEnd(DateTime end, double seconds)
        {
            if (!(seconds > 0.0) || double.IsInfinity(seconds) || double.IsNaN(seconds))
            {
                return null;
            }
            try
            {
                return end.AddSeconds(-seconds);
            }
            catch (ArgumentOutOfRangeException)
            {
                return null;
            }
        }

        /// <summary>
        /// ⛔ (П268, 14.10.2026) ЧТЕНИЕ ФАЙЛА СПЕКТРА (<see cref="ResultDataFile"/>):
        /// ПУСТОЙ ЭЛЕМЕНТ ВРЕМЕНИ — ЭТО «ВРЕМЕНИ НЕТ», А НЕ ОТКАЗ ВСЕГО ФАЙЛА.
        /// Чужие конвертеры пишут пустое поле пустым элементом: у Amber
        /// `SpectraVibe\CZT TeCd\Смесь Am-Ce-Cs-Co-Y.xml` несёт <c>&lt;Time /&gt;</c> в
        /// карточке пробы, и <c>XmlSerializer</c> отказывал целиком («Строка "" не
        /// является допустимым значением AllXsd», замер П263) — ни спектра, ни
        /// калибровки человек не видел. Элементы — те три, что разбирает
        /// <see cref="FillAbsentTimes"/>: <c>ResultData/StartTime</c>,
        /// <c>ResultData/EndTime</c>, <c>SampleInfo/Time</c>.
        ///
        /// Как. Первый разбор — прежний, дословно: тот же поток (`T266`: только на
        /// чтение, <c>FileShare.ReadWrite</c>) и <c>Deserialize(Stream)</c>. Только если
        /// он ОТКАЗАЛ, файл читается второй раз в документ, пустые элементы времени
        /// из него убираются, и разбор повторяется по документу; признаки
        /// <c>…Specified</c> у убранных не встают, и время доводит
        /// <see cref="FillAbsentTimes"/> как у файла без элемента (при неизвестном
        /// начале — эпоха и голос `A207`). Пустых элементов времени нет — отказ
        /// прежний, тем же исключением.
        ///
        /// ⚠ Почему не правка разбора <c>DateTime</c> в классах (строковое свойство
        /// вместо <c>DateTime</c>): она меняет набор членов сериализатора, то есть
        /// ЗАПИСЬ каждого файла. Здесь же ни класс, ни запись не тронуты, а файл,
        /// который открывался, открывается тем же путём до байта.
        /// </summary>
        internal static ResultDataFile ReadResultDataFile(string path)
        {
            XmlSerializer xmlSerializer = new XmlSerializer(typeof(ResultDataFile));
            try
            {
                using (FileStream fileStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    return (ResultDataFile)xmlSerializer.Deserialize(fileStream);
                }
            }
            catch (InvalidOperationException)
            {
                XmlDocument cleaned = WithoutEmptyTimeElements(path);
                if (cleaned == null)
                {
                    throw;
                }
                using (XmlNodeReader reader = new XmlNodeReader(cleaned))
                {
                    return (ResultDataFile)xmlSerializer.Deserialize(reader);
                }
            }
        }

        /// <summary>
        /// (П268) Файл спектра документом без пустых элементов времени — или null, если
        /// таких элементов нет либо файл не читается как XML (тогда в силе прежний
        /// отказ). Читатель настроен как у <c>XmlSerializer.Deserialize(Stream)</c>:
        /// значимые пробелы, нормализация, без внешних ссылок.
        /// </summary>
        static XmlDocument WithoutEmptyTimeElements(string path)
        {
            XmlDocument doc = new XmlDocument();
            doc.XmlResolver = null;
            try
            {
                using (FileStream fileStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (XmlTextReader reader = new XmlTextReader(fileStream))
                {
                    reader.WhitespaceHandling = WhitespaceHandling.Significant;
                    reader.Normalization = true;
                    reader.XmlResolver = null;
                    doc.Load(reader);
                }
            }
            catch (XmlException)
            {
                return null;
            }
            catch (IOException)
            {
                return null;
            }
            List<XmlElement> empty = new List<XmlElement>();
            foreach (XmlNode node in doc.GetElementsByTagName("*"))
            {
                XmlElement element = node as XmlElement;
                XmlNode parent = element != null ? element.ParentNode : null;
                if (parent == null || parent.NodeType != XmlNodeType.Element)
                {
                    continue;
                }
                string name = element.LocalName;
                bool timeElement = ((name == "StartTime" || name == "EndTime") && parent.LocalName == "ResultData")
                                   || (name == "Time" && parent.LocalName == "SampleInfo");
                if (!timeElement || !string.IsNullOrWhiteSpace(element.InnerText))
                {
                    continue;
                }
                bool hasChildElement = false;
                foreach (XmlNode child in element.ChildNodes)
                {
                    if (child.NodeType == XmlNodeType.Element)
                    {
                        hasChildElement = true;
                        break;
                    }
                }
                if (!hasChildElement)
                {
                    empty.Add(element);
                }
            }
            if (empty.Count == 0)
            {
                return null;
            }
            foreach (XmlElement element in empty)
            {
                element.ParentNode.RemoveChild(element);
            }
            return doc;
        }

        /// <summary>(П263) Голос `A207` о неизвестном начале — один раз на файл.</summary>
        static void ReportUnknownStarts(int unknownStarts)
        {
            if (unknownStarts > 0)
            {
                AppUi.Report(string.Format(CultureInfo.InvariantCulture, Resources.ERRMissingStartDateTime, unknownStarts),
                             "", MessageBoxIcon.None);
            }
        }

        // Token: 0x0600026F RID: 623 RVA: 0x000099F4 File Offset: 0x00007BF4
        public ResultDataFile LoadDocument(DocEnergySpectrum doc, string pathname)
        {
            Cursor previousCursor = Cursor.Current;
            Cursor.Current = Cursors.WaitCursor;
            ResultDataFile resultDataFile;
            int unknownStarts = 0;
            string deviceAmbiguity = null;
            try
            {
                // `T266`: только на чтение — довод в OpenDocument выше (поток
                // открывает ReadResultDataFile, П268).
                resultDataFile = ReadResultDataFile(pathname);
                // (П263) Времён, которых в файле нет, — не «сейчас» (см. FillAbsentTimes).
                unknownStarts = FillAbsentTimes(resultDataFile);

                // Настройки прибора — ДО проверки, по той же причине, что в
                // OpenDocument (`A240`, восьмое место, G11).
                deviceAmbiguity = this.PrepareDeviceConfig(resultDataFile);
                if (!this.CheckDocument(resultDataFile))
                {
                    string text = RepairQuestion(resultDataFile, pathname);
                    // Дверь та же (AppUi.AskYesNo): без окон отвечать некому.
                    if (!AppUi.AskYesNo(text, Resources.ResetCalibrationQuestion)) return null;
                    if (!this.CheckDocument(resultDataFile, doCorrections: true))
                        throw new InvalidDataException(Resources.ERRSpectrumCheck);
                    doc.Dirty = true;
                }
            }
            catch (Exception ex)
            {
                // ОТКАЗ без окон: спектр в открытый документ НЕ добавлен.
                string text = string.Format(Resources.ERRFileOpenFailure, pathname, Detail(ex));
                if (!AppUi.HasWindows)
                {
                    throw new InvalidOperationException(
                        "BecqMoni: " + text + " (" + AppUi.Where(pathname) + ")", ex);
                }
                AppUi.Report(text, Resources.ErrorDialogTitle, MessageBoxIcon.Error); // П319 Н6: отказ — с заголовком
                return null;
            }
            finally
            {
                Cursor.Current = previousCursor;
            }
            this.PrepareEfficiency(resultDataFile);
            foreach (ResultData resultData2 in resultDataFile.ResultDataList)
            {
                ResultDataStatus resultDataStatus = new ResultDataStatus();
                resultDataStatus.TotalTime = TimeSpan.FromSeconds(resultData2.EnergySpectrum.MeasurementTime);
                resultDataStatus.ElapsedTime = TimeSpan.FromSeconds(resultData2.EnergySpectrum.MeasurementTime);
                if (resultData2.PresetTime == 0)
                {
                    if (resultData2.EnergySpectrum.MeasurementTime > (double)resultData2.DeviceConfig.DefaultMeasurementTime)
                    {
                        resultData2.PresetTime = (int)resultData2.EnergySpectrum.MeasurementTime;
                    }
                    else
                    {
                        resultData2.PresetTime = resultData2.DeviceConfig.DefaultMeasurementTime;
                    }
                    resultDataStatus.PresetTime = resultData2.PresetTime;
                }
                else
                {
                    resultDataStatus.PresetTime = resultData2.PresetTime;
                }
                if (resultData2.EnergySpectrum.TotalPulseCount == 0)
                {
                    resultData2.EnergySpectrum.TotalPulseCount = resultData2.EnergySpectrum.Spectrum.Sum(x => (long)x);
                    resultData2.EnergySpectrum.ValidPulseCount = resultData2.EnergySpectrum.TotalPulseCount;
                }
                resultDataStatus.TimeInSamples = resultData2.EnergySpectrum.NumberOfSamples;
                resultData2.ResultDataStatus = resultDataStatus;
                resultData2.MeasurementController = new MeasurementController(doc, resultData2);
            }
            // Select the first spectrum of the LOADED file (the old code set the flag on
            // the receiving document instead) and guard against an empty list.
            if (resultDataFile.ResultDataList.Count > 0)
            {
                resultDataFile.ResultDataList[0].Selected = true;
            }
            // (`AMBER269`, полоса a269fix6) Та же дверь файла, что у открытия: заглушка FWHM не принята.
            this.ReportFileStandInFwhm(resultDataFile, pathname, false);
            ReportUnknownStarts(unknownStarts);
            ReportDeviceAmbiguity(deviceAmbiguity);
            return resultDataFile;
        }

        /// <summary>
        /// (`AMBER201`, мелочь 2.11) Файл формата 0.97b — или null, если файл не он.
        /// </summary>
        /// <remarks>
        /// Признак — по СОДЕРЖИМОМУ, а не по пустому <c>FormatVersion</c>: три двери
        /// «сохранить в файл» (`MainForm`) пишут нынешний формат без номера версии,
        /// и судить по номеру значило бы перечитать их старым разбором. Здесь
        /// старым разбором перечитывается только файл, у спектра которого нет
        /// калибровки, и берётся он, только если в нём действительно лежит шкала
        /// старого вида (ненулевой <c>EnergyCoefficient</c>).
        /// </remarks>
        ResultDataFile TryReadFormat097b(string filename, ResultDataFile current)
        {
            if (current == null || current.FormatVersion == "120920" || current.ResultDataList == null
                || !current.ResultDataList.Any(d => d != null && d.EnergySpectrum != null
                                                    && d.EnergySpectrum.EnergyCalibration == null))
            {
                return null;
            }

            ResultDataFile_097b old;
            using (FileStream fileStream = new FileStream(filename, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                XmlSerializer xmlSerializer = new XmlSerializer(typeof(ResultDataFile_097b));
                old = (ResultDataFile_097b)xmlSerializer.Deserialize(fileStream);
            }

            if (old == null || old.ResultDataList == null || old.ResultDataList.Count == 0
                || !old.ResultDataList.Any(d => d != null && d.EnergySpectrum != null
                                                && d.EnergySpectrum.EnergyCoefficient != 0.0))
            {
                return null;
            }

            ResultDataFile converted = new ResultDataFile(old);
            converted.InitFormatVersion();
            return converted;
        }

        /// <summary>
        /// СПЕКТР БЕЗ МОДЕЛИ РАЗРЕШЕНИЯ НАЗЫВАЕТСЯ ВСЛУХ (`A234`, 05.09.2026).
        ///
        /// ⛔ Одна дверь на обе двери импорта, и это условие строки, а не
        /// украшение: `A160` и `A175` уже дважды сводили `ImportDocumentN42` и
        /// `ImportDocumentSpecUtils`, разошедшиеся на ОДНОМ файле, и человек
        /// получал слово или молчание в зависимости от пункта меню. Общий метод
        /// значит, что разойтись им больше нечем: и повод, и текст, и голос
        /// у них один.
        ///
        /// ⛔ Умолчание здесь НЕ ПОДСТАВЛЯЕТСЯ. `DefaultCalibration` зовётся
        /// только затем, чтобы СПРОСИТЬ ПРИЧИНУ (`A235`), и её результат
        /// выбрасывается: подставленная кривая разрешения задаёт ширину окна
        /// поиска пиков и форму образа в полноспектральном разборе, то есть
        /// даёт числа, неотличимые от измеренных. Отказ — слово, а не подмена.
        ///
        /// ⚠ Голос звучит ОДИН РАЗ НА ФАЙЛ, а не по числу спектров — соглашение
        /// то же, что у `A160`/`A175` строкой выше.
        ///
        /// ⚠ Измерено 05.09.2026 (`N42RoundTripProbe --mode=noconfig`, замер ДО
        /// и ПОСЛЕ двери): на 12 корпусных .n42 состояние оставляет только
        /// дверь SpecUtils (12 из 12 в двух плечах), а дверь N42 — ни разу,
        /// потому что разбор спецификации 2012 года заводит свои `ResultData` с
        /// умолчанием настроек поиска пиков. На файле спецификации 2006 года,
        /// который пишет прочитанное прямо в документ, состояние дают ОБЕ.
        /// </summary>
        void ReportMissingFwhmCalibration(DocEnergySpectrum doc, string path)
        {
            if (doc == null || doc.ResultDataFile == null || doc.ResultDataFile.ResultDataList == null)
            {
                return;
            }

            int total = 0;
            int without = 0;
            string why = null;
            foreach (ResultData data in doc.ResultDataFile.ResultDataList)
            {
                if (data == null || data.EnergySpectrum == null)
                {
                    continue;
                }
                total++;
                if (data.FwhmCalibration != null)
                {
                    continue;
                }
                without++;
                if (why == null)
                {
                    why = WhyNoFwhmCalibration(data);
                }
            }

            if (without == 0)
            {
                return;
            }

            // ⛔ КУЛЬТУРА ИНВАРИАНТНАЯ, А НЕ ПОТОКА (`A242`, правило Amber
            //    05.09.2026). Здесь числа целые, и разделителю дробной части
            //    взяться неоткуда — но соглашение у двух половин одного
            //    сообщения обязано быть ОДНО: причина (`why`) складывается
            //    `FwhmCalibration.DefaultCalibration` инвариантной культурой, и
            //    оправа, печатающая свои числа культурой потока, развела бы их
            //    в одной строке.
            AppUi.Report(string.Format(CultureInfo.InvariantCulture,
                                       Resources.ERRNoFwhmCalibrationImport,
                                       path, without, total, why),
                         "", MessageBoxIcon.None);
        }

        /// <summary>
        /// Причина отказа умолчания кривой разрешения — по спектру, у которого
        /// CheckDocument её строил и не построил (`A240`, восьмое место, G11).
        /// Слабая таблица: спектр, ушедший из документа, уносит запись с собой.
        /// Построилась — запись снимается, чтобы дверь не назвала причину,
        /// которой уже нет.
        /// </summary>
        readonly ConditionalWeakTable<ResultData, string> fwhmRefusals = new ConditionalWeakTable<ResultData, string>();

        void RememberFwhmRefusal(ResultData data, string refusal)
        {
            fwhmRefusals.Remove(data);
            if (data.FwhmCalibration == null && !string.IsNullOrEmpty(refusal))
            {
                fwhmRefusals.Add(data, refusal);
            }
        }

        /// <summary>
        /// ПОЧЕМУ у спектра нет модели разрешения — словами и с числами.
        /// Причин ровно две, и они разные для человека: умолчание НЕ СТРОИТСЯ
        /// по настройкам прибора (тогда называются три числа, которых нет ни на
        /// одной форме) — или строится, но его никто не построил.
        /// </summary>
        string WhyNoFwhmCalibration(ResultData data)
        {
            // `A240` (G11): причина, которую УЖЕ назвал CheckDocument при своей
            //   попытке, — первой; переспрашивать DefaultCalibration только там,
            //   где CheckDocument спектр не проходил (дверь SpecUtils).
            string remembered;
            if (fwhmRefusals.TryGetValue(data, out remembered) && !string.IsNullOrEmpty(remembered))
            {
                return remembered;
            }
            try
            {
                FWHMPeakDetectionMethodConfig cfg = data.PeakDetectionMethodConfig as FWHMPeakDetectionMethodConfig;
                if (cfg != null && data.EnergySpectrum.EnergyCalibration != null)
                {
                    string refusal;
                    // ⛔ Результат НЕ ПРИСВАИВАЕТСЯ — спрашивается только причина.
                    FwhmCalibration.DefaultCalibration(cfg, data.EnergySpectrum.EnergyCalibration, out refusal);
                    if (!string.IsNullOrEmpty(refusal))
                    {
                        return refusal;
                    }
                }
            }
            catch (Exception)
            {
                // Причина — не место падать: у отказа и без неё есть текст.
            }
            return Resources.ERRFwhmCalibrationUnset;
        }

        /// <summary>
        /// ⛔ `AMBER175` (05.10.2026): ДАТА ИЗ ФАЙЛА ГОДИТСЯ, ТОЛЬКО ЕСЛИ ЕЁ
        /// МОЖНО ПОКАЗАТЬ. Вкладка пробы кладёт время начала и время пробы в
        /// <c>DateTimePicker</c>, а он бросает <c>ArgumentOutOfRangeException</c>
        /// на всём, что вне [<c>DateTimePicker.MinimumDateTime</c> = 1753-01-01;
        /// <c>MaximumDateTime</c> = 9998-12-31]. Разбор N42 (<c>RoundtripKind</c>)
        /// законно читает <c>0001-01-01T00:00:00</c>, и такой файл ронял вкладку
        /// при каждой смене спектра. Дата вне пределов — это «времени нет», то
        /// есть <see cref="ResultData.UnknownStartTime"/> и голос `A207`, а не
        /// выдуманное значение у границы.
        /// </summary>
        internal static bool IsStartTimeDisplayable(DateTime time)
        {
            return time >= DateTimePicker.MinimumDateTime && time <= DateTimePicker.MaximumDateTime;
        }

        /// <summary>
        /// ⛔ `AMBER201` Р1 (05.10.2026): ВСЕ ДВЕРИ ИМПОРТА ОТДАЮТ МГНОВЕНИЕ В
        /// МЕСТНОМ ВРЕМЕНИ ЭТОГО ПК. Решение Amber 05.10.2026, вопросником,
        /// дословно: «Местное этого ПК (Рекомендую)». Прежде у трёх дверей было
        /// три соглашения: N42 отдавала <c>Kind</c> файла (запись «…Z» — UTC, и
        /// вкладка пробы показывала 10:00 вместо местных 13:00), SpecUtils —
        /// <c>Unspecified</c>, Atom Spectra — <c>Local</c>; экспорт Atom Spectra
        /// печатал шапку через <c>ToLocalTime()</c>, которое <c>Unspecified</c>
        /// считает UTC, и сдвигал её на пояс.
        /// * <c>Utc</c> — переводится в местное (мгновение то же, стена своя);
        /// * <c>Local</c> — как есть;
        /// * <c>Unspecified</c> (время в файле БЕЗ пояса) — считается местным и
        ///   НЕ сдвигается: меняется только вид.
        /// </summary>
        internal static DateTime ToLocalInstant(DateTime time)
        {
            switch (time.Kind)
            {
                case DateTimeKind.Utc:
                    return time.ToLocalTime();
                case DateTimeKind.Local:
                    return time;
                default:
                    return DateTime.SpecifyKind(time, DateTimeKind.Local);
            }
        }

        /// <summary>
        /// ⛔ `AMBER201` Р1 (05.10.2026): ПОЯС, КОТОРЫЙ ТЕРЯЕТ SpecUtils.
        /// Измерено пробой полосы fix201tz: SpecUtils отдаёт время начала
        /// СТЕНОЙ ФАЙЛА, отбрасывая пояс — «2024-01-15T10:00:00Z» приходит как
        /// 10:00, «15:30:00+05:30» как 15:30, — и по одному числу эпохи пояс уже
        /// не восстановить. Поэтому у XML-файла (N42 и родственные) записи
        /// времени с ЯВНЫМ поясом читаются здесь, и стена SpecUtils сводится к
        /// ним по совпадению (±1 с) — см. <see cref="SpecUtilsStartToLocal"/>.
        /// Запись без пояса сюда не попадает: она местная и так. Файл не XML
        /// или битый — список пуст, и время идёт прежним путём.
        /// </summary>
        private static List<DateTimeOffset> ReadZonedStartTimes(string path)
        {
            List<DateTimeOffset> zoned = new List<DateTimeOffset>();
            try
            {
                using (StreamReader probe = new StreamReader(path, true))
                {
                    int c;
                    while ((c = probe.Peek()) >= 0 && char.IsWhiteSpace((char)c)) probe.Read();
                    if (c != '<') return zoned;
                }
                XmlReaderSettings settings = new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Ignore,
                    XmlResolver = null,
                    IgnoreComments = true
                };
                using (XmlReader r = XmlReader.Create(path, settings))
                {
                    while (!r.EOF)
                    {
                        if (r.NodeType == XmlNodeType.Element
                            && (r.LocalName == "StartDateTime" || r.LocalName == "StartTime"))
                        {
                            string s = r.ReadElementContentAsString().Trim();
                            if (System.Text.RegularExpressions.Regex.IsMatch(s, @"T.*(Z|[+-]\d{2}:\d{2})$"))
                            {
                                try { zoned.Add(XmlConvert.ToDateTimeOffset(s)); }
                                catch (FormatException) { }
                            }
                        }
                        else
                        {
                            r.Read();
                        }
                    }
                }
            }
            catch (Exception)
            {
                // Не XML или битый XML: поясов нет, время — прежним путём.
            }
            return zoned;
        }

        /// <summary>
        /// Стена SpecUtils (<paramref name="wall"/>, без пояса) → местное
        /// мгновение. Есть в файле ровно один пояс у записи с той же стеной —
        /// переводится по нему; иначе стена считается местной (`AMBER201` Р1).
        /// </summary>
        private static DateTime SpecUtilsStartToLocal(DateTime wall, List<DateTimeOffset> zoned)
        {
            TimeSpan? offset = null;
            bool ambiguous = false;
            foreach (DateTimeOffset z in zoned)
            {
                if (Math.Abs((z.DateTime - wall).TotalSeconds) >= 1.0) continue;
                if (offset == null) offset = z.Offset;
                else if (offset.Value != z.Offset) ambiguous = true;
            }
            if (offset != null && !ambiguous)
            {
                return new DateTimeOffset(DateTime.SpecifyKind(wall, DateTimeKind.Unspecified), offset.Value).LocalDateTime;
            }
            return ToLocalInstant(DateTime.SpecifyKind(wall, DateTimeKind.Unspecified));
        }

        /// <summary>
        /// СПЕКТР, ЗАВЕДЁННЫЙ ДВЕРЬЮ ИМПОРТА, НАСЛЕДУЕТ НАСТРОЙКИ ПРИБОРА
        /// ДОКУМЕНТА, А НЕ ВСТРОЕННЫЕ УМОЛЧАНИЯ (`A239`, полоса G8, 06.09.2026).
        ///
        /// ⛔ Измерено 06.09.2026 (`N42RoundTripProbe --mode=origin`, 12
        /// корпусных .n42, документ пунктом меню): разбор N42-2012 заводил
        /// голый <c>new ResultData()</c>, и после двери у 12 из 12 спектров
        /// стояли конфигурация прибора «» (свежий <c>DeviceConfigInfo</c>,
        /// ссылка пустая), свежая конфигурация ROI и настройки поиска пиков
        /// встроенных умолчаний (15/3756/103) вместо настроек прибора документа
        /// (у RC-103 — 6/266/26). Кривую разрешения по ЭТИМ трём числам затем
        /// достраивал <c>CheckDocument</c>: в плече, где умолчание по прибору
        /// документа не строится вовсе, после двери кривая была у 12 из 12 —
        /// опорные точки [0:15 3756:103], то есть модель разрешения
        /// выдуманного прибора, без единого слова. Дверь SpecUtils первый
        /// спектр кладёт в <c>ActiveResultData</c> документа (настройки
        /// прибора целы), а со второго заводила тот же голый
        /// <c>new ResultData()</c> — 1 спектр из 34 на сочинённых входах.
        ///
        /// ⛔ Соглашение ОДНО на обе двери: настройки берутся у документа
        /// (<c>DeviceConfig</c>, ссылка на него, ROI, настройки поиска пиков
        /// копией, кривая разрешения копией либо null, контроллер измерения).
        /// Кривая при этом НЕ ВЫДУМЫВАЕТСЯ: нет её у документа — нет и у
        /// спектра, и об этом говорит <c>ReportMissingFwhmCalibration</c>
        /// (`A234`), а не молчание.
        ///
        /// ⚠ Под галкой «импортировать с пустой конфигурацией» шаблон уже пуст
        /// (<c>ResetSpectrumConfig</c> ставит свежий <c>DeviceConfigInfo</c> и
        /// ROI = null) — наследуется ровно это, то есть галка не обходится.
        /// </summary>
        /// <summary>
        /// ⛔ `AMBER173` (05.10.2026). У спектра — контроллер, чей спектр он
        /// сам. Чужой (или пустой) заменяется братом <paramref name="template"/>
        /// (<see cref="MeasurementController.CreateSibling"/>): документ и
        /// подписка — от него, прибор и аренда — свои.
        /// </summary>
        internal static void EnsureOwnMeasurementController(ResultData resultData, MeasurementController template)
        {
            if (resultData == null)
            {
                return;
            }
            MeasurementController own = resultData.MeasurementController;
            if (own != null && ReferenceEquals(own.ResultData, resultData))
            {
                return;
            }
            MeasurementController source = own ?? template;
            if (source == null)
            {
                return;
            }
            resultData.MeasurementController = source.CreateSibling(resultData);
        }

        internal static ResultData NewResultDataLike(ResultData template)
        {
            ResultData data = new ResultData();
            if (template == null)
            {
                return data;
            }
            // ⛔ `AMBER173` (05.10.2026): СВОЙ контроллер, а не контроллер шаблона —
            //   иначе «Пуск» на этом спектре писал в шаблон (у N42-2012 —
            //   в выброшенный). Подписка и документ — от шаблона.
            data.MeasurementController = template.MeasurementController != null
                ? template.MeasurementController.CreateSibling(data)
                : null;
            data.DeviceConfig = template.DeviceConfig;
            data.DeviceConfigReference = template.DeviceConfigReference;
            if (template.PeakDetectionMethodConfig != null)
            {
                data.PeakDetectionMethodConfig = template.PeakDetectionMethodConfig.Clone();
            }
            data.FwhmCalibration = template.FwhmCalibration != null ? template.FwhmCalibration.Clone() : null;
            // `A260`: пометка «прибор снят сбросом» наследуется вместе с
            //   остальным. Без этой строки разбор N42-2012, который заводит свои
            //   спектры ЭТИМ методом, отдавал бы им свежие настройки поиска пиков
            //   без пометки — и `CheckDocument` строил бы по ним кривую
            //   выдуманного прибора, то есть снятие кривой обходилось бы
            //   на самом частом из путей импорта.
            data.DeviceConfigWiped = template.DeviceConfigWiped;
            // (`AMBER271`) своя κ шаблона — и соседу: тот же прибор и та же шкала
            if (template.HasOwnTractCurvature)
            {
                data.TractCurvature = template.TractCurvature;
            }
            return data;
        }

        /// <summary>
        /// `A254`: ЧЕМ НЕГОДНЫ ГРАНИЦЫ ЭНЕРГИЙ КАНАЛОВ, прочитанные SpecUtils, —
        /// словами, или null, если годны. Годные — конечные числа, строго
        /// возрастающие по номеру канала: то же условие, что у соседней двери
        /// (`N42\Util.cs`, <c>FitEnergyBoundaryValues</c>), чтобы у одного
        /// файла в одном приложении было одно понятие годной шкалы.
        /// </summary>
        static string ChannelEdgesTrouble(float[] energies)
        {
            for (int i = 0; i < energies.Length; i++)
            {
                // Наполнитель голоса `ERRChannelEdgesInvalidSpecUtils` — тоже ключами
                // (полоса G10, 06.09.2026): русский литерал внутри английской фразы
                // измерен `N42DoorsProbeF54 --culture=en-US` на `case34`.
                if (float.IsNaN(energies[i]) || float.IsInfinity(energies[i]))
                {
                    return string.Format(CultureInfo.InvariantCulture, Resources.ERRChannelEdgeNotFinite,
                                         i, energies[i].ToString("R", CultureInfo.InvariantCulture));
                }
                if (i > 0 && energies[i] <= energies[i - 1])
                {
                    return string.Format(CultureInfo.InvariantCulture, Resources.ERRChannelEdgesNotIncreasing,
                                         i - 1, energies[i - 1].ToString("R", CultureInfo.InvariantCulture),
                                         i, energies[i].ToString("R", CultureInfo.InvariantCulture));
                }
            }
            return null;
        }

        public void ImportDocumentSpecUtils(DocEnergySpectrum doc, string filepath, int presettime)
        {
            ImportReplacing(doc, () => ImportDocumentSpecUtilsCore(doc, filepath, presettime));
        }

        bool ImportDocumentSpecUtilsCore(DocEnergySpectrum doc, string filepath, int presettime)
        {
            IntPtr file_h = IntPtr.Zero;
            string tempCopy = null;

            try
            {
                Cursor.Current = Cursors.WaitCursor;
                string file_ext = Path.GetExtension(filepath);
                if (file_ext != "") file_ext = file_ext.TrimStart('.').ToLowerInvariant();
                // ⛔ `AMBER75` (П138, 22.09.2026): ПУТЬ ГОТОВИТСЯ ДЛЯ НАТИВНОЙ
                //    ДВЕРИ, А НЕ ОТДАЁТСЯ ЕЙ КАК ЕСТЬ. SpecUtilsNet!Open берёт
                //    короткое имя 8.3 и переводит его в узкую строку КОДОВОЙ
                //    СТРАНИЦЕЙ МАШИНЫ (здесь 1251), а сама SpecUtils понимает
                //    узкое имя как UTF-8 — то есть всякий путь с кириллицей на
                //    томе, где порождение имён 8.3 выключено (съёмный диск,
                //    сетевая папка, D:\ этой машины), отдаёт NULL, и человек
                //    читает «Unknown file format» о здоровом файле, который
                //    соседняя дверь N42 открывает. Разбор механизма и цена
                //    обхода — SpecUtilsPath. Расширение берётся у ИСХОДНОГО
                //    пути нарочно: имя копии до SpecUtils доходит, но разбор
                //    ведётся по этому ключу, и подменять его нечем.
                string openPath = SpecUtilsPath.Prepare(filepath, out tempCopy);
                file_h = SpecUtilsNative.Open(openPath, file_ext);
                if (file_h == IntPtr.Zero) throw new FileLoadException("Unable to load file using SpecUtils. Unknown file format.");

                string fileName = Path.GetFileNameWithoutExtension(filepath);
                doc.Filename = fileName + ".xml";
                doc.Text = fileName;

                // ⛔ `AMBER86` (П146, 24.09.2026): ПОЛКАНАЛА — ТОЛЬКО У N42.
                //    SpecUtils отдаёт полином файла КАК ЕСТЬ для любого формата
                //    (`set_polynomial(n, coefs)` в CHN, CNF, SPE, радиакодовском
                //    XML; столбец Energy CSV — `set_lower_channel_energy`), а
                //    «номер канала = нижний край» — её ВНУТРЕННЕЕ соглашение, не
                //    свойство файла. Решение Amber (`AMBER73`) и замеры П137/П138
                //    касались N42: там края — сам стандарт (`EnergyBoundaryValues`)
                //    и её решение о `CoefficientValues`. П137/П138 перекладывали
                //    на центры ВСЕ форматы, и свой XML приложения этой дверью
                //    вставал на h/2 правее, чем родным «Открыть» (RC-103: +1.29 кэВ
                //    на 662, до +1.59 на канале 1023; `ImportConventionProbeP146`),
                //    свой ECSV — так же, LSRM SPE — на +1.51 кэВ. Формат, чьё
                //    соглашение «край» подтверждено документом изготовителя,
                //    добавляется сюда же — и только с таким документом.
                //    ⛔ `AMBER87` (П151, 24.09.2026): N42, ЗАПИСАННЫЙ AtomSpectra, —
                //    центрами, как его `.txt` и родная дверь N42 (решение Amber
                //    «N42 AtomSpectra без сдвига»); признак — N42.Util.IsWrittenByAtomSpectra.
                //    ⛔ `AMBER113` (П170, 28.09.2026): CSV, ЗАПИСАННЫЙ САМОЙ SpecUtils (или
                //    InterSpec, он пишет её же `Measurement::write_csv`), — КРАЯМИ: столбец
                //    Energy там — `channel_energies()`, нижние края каналов, и чтение его
                //    центром ставило шкалу на h/2 ниже (RC-103: −1.32 кэВ на 661.66,
                //    `CalibPeaksProbeP170 --csv`). Признак — её шапка «Energy, Data»
                //    (`IsSpecUtilsCsv`); свой ECSV («Channel,Energy,Counts», центры) и
                //    прочие CSV идут как есть (`AMBER86`).
                bool fileUsesChannelEdges = (IsN42File(filepath) && !N42.Util.IsWrittenByAtomSpectra(filepath))
                                            || IsSpecUtilsCsv(filepath);
                Func<double[], double[]> toAppChannels = c =>
                    fileUsesChannelEdges ? N42.Util.EdgePolynomialToChannelCentres(c) : c;
                // `AMBER201` Р1: записи времени с поясом — читаются один раз на
                //   файл и лишь когда время в нём есть (см. ReadZonedStartTimes).
                List<DateTimeOffset> zonedStarts = null;

                int measurements_count = SpecUtilsNative.GetMeasurementsCount(file_h);
                if (measurements_count == 0) throw new Exception("No measurements found in spectrum file");

                bool importWithEmtyConfig = GlobalConfigManager.GetInstance().GlobalConfig.ImportSpectrumWithEmptyConfig;
                // ⛔ ОТСУТСТВИЕ МОДЕЛИ РАЗРЕШЕНИЯ — ЗАКОННОЕ СОСТОЯНИЕ, А НЕ СБОЙ
                //    (`A212`). Тут стоял голый `.Clone()`, и он бросал
                //    NullReferenceException; внешний catch этого метода
                //    заворачивал бросок в «ошибку открытия файла» со следом
                //    вызовов в тексте, то есть человек получал непереводимое
                //    сообщение о файле, с которым всё в порядке, и документ,
                //    разобранный наполовину.
                //
                //    Измерено 05.09.2026 (`N42RoundTripProbe --mode=noconfig`,
                //    12 корпусных .n42): падало 12 из 12 в ДВУХ состояниях —
                //    список конфигураций приборов пуст (документ построен минуя
                //    `CheckDocument`) и умолчание ПШПВ не строится вовсе. Второе
                //    достаёт человека за экраном: `DefaultCalibration` кладёт
                //    прямую через (0, FWHM_AT_0) и (Ch_Fwhm, Width_Fwhm) и
                //    отдаёт null, если она не растёт. `CheckDocument` достроить
                //    ПШПВ в этом случае НЕ МОЖЕТ, и через штатный
                //    `CreateDocument` пункта меню «Import spectrum file»
                //    приходил ровно null.
                //    ⚠ Честно о достижимости: этих трёх чисел НЕТ ни на одной
                //    форме — они приходят из `config\device\*.xml` и из
                //    заготовок приборов, и во всех поставочных конфигурациях
                //    дерева прямая растёт. То есть состояние достижимо
                //    конфигурацией правленой руками, чужой или переехавшей со
                //    старого извода (у неё нет и элемента `FwhmCalibration`,
                //    иначе умолчание не считалось бы вовсе), а не двумя
                //    щелчками. Редкость положения ничего не меняет: сторож тут
                //    стоит трёх строк, а его отсутствие стоит человеку
                //    непереводимого окна.
                //
                //    ⚠ Сторож ровно тот, что в `ResultData.Clone` (`ResultData.cs`,
                //    «FwhmCalibration can legitimately be null»): есть кривая —
                //    копия, нет — null дальше. Подставлять умолчание прибора
                //    НЕЛЬЗЯ: измерено, что в этом самом состоянии кривая
                //    настроек поиска пиков тоже null (подставлять нечего), а
                //    когда она есть — её уже взял бы `CreateResultData`.
                //
                //    ⚠ ПОПРАВКА 05.09.2026 (`A234`). Здесь стояло «отказывать
                //    словами тоже нельзя: соседняя дверь `ImportDocumentN42`
                //    импортирует все 12 из 12 с пустой ПШПВ и молча». Замер ДО и
                //    ПОСЛЕ двери это ОПРОВЕРГ: те 12 нулей были состоянием
                //    ЗАГОТОВКИ документа, а после двери N42 кривая есть у всех
                //    12 (разбор спецификации 2012 года заводит свои
                //    `ResultData`). Разошлись двери не в том, говорить ли, а в
                //    том, доходят ли до состояния вовсе. Отказ словами теперь
                //    стоит у ОБЕИХ дверей одним общим методом
                //    (`ReportMissingFwhmCalibration`), и на файле спецификации
                //    2006 года, где до состояния доходят обе, они говорят
                //    ОДНО И ТО ЖЕ — сведение `A160`/`A175` этим соблюдено, а
                //    не нарушено.
                // (`AMBER201`, подозрение полосы 2, 05.10.2026) ДРУГОЕ ЧИСЛО КАНАЛОВ —
                // СБРОС ПОД ФАЙЛ, как у дверей CSV, SPE, Atom Spectra и теперь N42
                // (`A260`, `ResetSpectrumConfig`). Прежде эта дверь клала в каждый
                // спектр файла копию кривой разрешения ПРИБОРА — в каналах прибора,
                // а не файла: при 8192 → 1024 ширины окна поиска пиков завышались
                // в восемь раз, молча. Сверяется первое измерение файла: шкала
                // документа одна, остальные спектры наследуют его настройку.
                // ⛔ (`AMBER269`, 02.11.2026, полоса a269fix5) «ИМПОРТ С ПУСТОЙ
                //    КОНФИГУРАЦИЕЙ» — СБРОС ПОД ФАЙЛ, как у двери N42 (П319) и Atom
                //    Spectra: прибор снимается вместе с его кривой FWHM и настройками
                //    поиска пиков (`A260`), спектр помечается `DeviceConfigWiped`, и
                //    `CheckDocument` кривую не выдумывает. Прежде в этом режиме сверка
                //    каналов выключалась целиком, а прибор обнулялся только ниже, в
                //    цикле (`new DeviceConfigInfo()`), — и в каждый спектр файла
                //    копировалась кривая документа, то есть ПРИБОРА, в его каналах, при
                //    любом числе каналов файла: файл на 64 канала получал кривую прибора
                //    на 1024 канала, а окно о пропавшей модели разрешения молчало.
                //    Ноль каналов — «не сбрасывать», разбор ниже откажет своими словами.
                IntPtr firstFile = file_h;
                int firstChannels = ChannelsOrZero(() => SpecUtilsNative.GetChannelCount(firstFile, 0));
                if ((importWithEmtyConfig && firstChannels > 0) || this.ResetForChannelMismatch(doc, firstChannels))
                {
                    this.ResetSpectrumConfig(doc.ActiveResultData, firstChannels);
                }
                FwhmCalibration fwhmCalibration = doc.ActiveResultData.FwhmCalibration != null
                                                  ? doc.ActiveResultData.FwhmCalibration.Clone()
                                                  : null;
                MeasurementController measurementController = doc.ActiveResultData.MeasurementController;
                doc.ActiveResultData.BackgroundEnergySpectrum = null;
                doc.ActiveResultData.BackgroundSpectrumPathname = null;
                doc.ActiveResultData.BackgroundSpectrumFile = null;


                const int maxSpectrumEntries = 16;
                int list_count = 0;
                int skippedAtEntryLimit = 0;
                // ⛔ `A175`: ЧТО ВЫБРОШЕНО ИЗ ФАЙЛА И СКОЛЬКО ОСТАЛОСЬ.
                //    До 05.09.2026 этот импорт пропускал калибровочные измерения
                //    МОЛЧА, а разбор N42 после `A160` — говорил вслух. Одно и то
                //    же положение в одном приложении судилось двумя дверьми
                //    по-разному, и человек за экраном получал слово или молчание
                //    в зависимости от того, каким пунктом меню он открыл ОДИН И
                //    ТОТ ЖЕ файл. Сведено к тому, что говорит: разбор,
                //    отбрасывающий часть файла без единого слова, есть отказ без
                //    читателя (`A22`, `A95`, `A137`).
                //    ⚠ Ключ ресурса взят ТОТ ЖЕ, что у `A160`: беда одна, и текст
                //    у неё обязан быть один (`A136`, `A151`).
                List<string> skippedSources = new List<string>();
                int imported = 0;
                // `A207`: у скольких измерений времени начала не оказалось вовсе.
                //   Голос по этому счётчику звучит ОДИН РАЗ на файл, ниже.
                int noStart = 0;
                // `A216`: у скольких измерений энергетическая шкала взята НЕ ИЗ
                //   ФАЙЛА. Три разных положения, и человеку они разные:
                //   substitutedScale — SpecUtils сама сказала, что шкалы не было,
                //   и подставила своё умолчание; invalidScale — запись шкалы в
                //   файле негодна; identityScale — ни коэффициентов, ни границ
                //   прочесть не удалось, и в документе осталась y = x, то есть
                //   номер канала объявлен энергией (`A141`). Голоса по этим
                //   счётчикам звучат ОДИН РАЗ на файл, ниже. (Четвёртого,
                //   approximatedScale — «полином выше четвёртой степени ПРИБЛИЖЁН
                //   четвёртым», — с `AMBER269` 02.11.2026 нет: такой полином
                //   берётся целиком.)
                int substitutedScale = 0;
                int invalidScale = 0;
                int identityScale = 0;
                // `A254`: у скольких измерений границы энергий каналов в файле
                //   НЕГОДНЫ (не возрастают, не число) — и первая причина словами.
                int badEdgesScale = 0;
                string badEdgesSample = null;
                // `AMBER169`(а): у каких ResultData передний спектр УЖЕ лёг из
                //   этого файла — их времена и статус фон не трогает.
                HashSet<ResultData> foregroundFilled = new HashSet<ResultData>();
                for (int m = 0; m < measurements_count; m++)
                {
                    if (list_count >= maxSpectrumEntries - 1)
                    {
                        skippedAtEntryLimit = measurements_count - m;
                        break;
                    }

                    int sourcetype = SpecUtilsNative.GetSourceType(file_h, m);
                    int numberOfChannels = SpecUtilsNative.GetChannelCount(file_h, m);

                    ResultData resultData = doc.ResultDataFile.ResultDataList[list_count];
                    resultData.SampleInfo.Name = fileName + "(" + list_count.ToString(CultureInfo.InvariantCulture) + ")";
                    if (importWithEmtyConfig)
                    {
                        resultData.DeviceConfig = new DeviceConfigInfo();
                    }
                    EnergySpectrum energySpectrum = resultData.EnergySpectrum;
                    bool isBackground = false;

                    switch (sourcetype)
                    {
                        // Foreground
                        // Unknown == Foreground :)
                        case 3:
                        case 4:
                            {
                                // EnergySpectrum allready done, create new ResultData
                                if (resultData.EnergySpectrum.TotalPulseCount != 0)
                                {
                                    // `A239`: второй и дальнейшие спектры файла наследуют
                                    //   настройки прибора документа, как и первый.
                                    doc.ResultDataFile.ResultDataList.Add(NewResultDataLike(doc.ResultDataFile.ResultDataList[0]));
                                    list_count++;
                                    resultData = doc.ResultDataFile.ResultDataList[list_count];
                                    if (importWithEmtyConfig)
                                    {
                                        resultData.DeviceConfig = new DeviceConfigInfo();
                                    }
                                    resultData.SampleInfo.Name = fileName + "(" + list_count.ToString(CultureInfo.InvariantCulture) + ")";
                                }
                                
                                resultData.EnergySpectrum = new EnergySpectrum(1, numberOfChannels);
                                // `A212`: та же кривая может законно отсутствовать — см. сторож выше.
                                resultData.FwhmCalibration = fwhmCalibration != null ? fwhmCalibration.Clone() : null;
                                // ⛔ `AMBER173`: здесь каждому спектру файла ставился
                                //   контроллер ПЕРВОГО — «Пуск» на втором писал в первый.
                                //   Свой контроллер даёт `NewResultDataLike`.
                                EnsureOwnMeasurementController(resultData, measurementController);

                                energySpectrum = resultData.EnergySpectrum;
                                foregroundFilled.Add(resultData);
                                break;
                            }
                        // Background
                        case 2:
                            {
                                // BackgroundEnergySpectrum allready done, create new ResultData
                                if (resultData.BackgroundEnergySpectrum != null)
                                {
                                    // `A239`: см. ветвь переднего спектра выше.
                                    doc.ResultDataFile.ResultDataList.Add(NewResultDataLike(doc.ResultDataFile.ResultDataList[0]));
                                    list_count++;
                                    resultData = doc.ResultDataFile.ResultDataList[list_count];
                                    if (importWithEmtyConfig)
                                    {
                                        resultData.DeviceConfig = new DeviceConfigInfo();
                                    }
                                }

                                resultData.BackgroundEnergySpectrum = new EnergySpectrum(1, numberOfChannels);
                                resultData.BackgroundSpectrumFile = "BackgroundEnergySpectrum" + " (" + list_count.ToString(CultureInfo.InvariantCulture) + ")";
                                // `A212`: та же кривая может законно отсутствовать — см. сторож выше.
                                resultData.FwhmCalibration = fwhmCalibration != null ? fwhmCalibration.Clone() : null;
                                // `AMBER173`: см. ветвь переднего спектра выше.
                                EnsureOwnMeasurementController(resultData, measurementController);

                                energySpectrum = resultData.BackgroundEnergySpectrum;
                                isBackground = true;
                                break;
                            }
                        // Skip IntrinsicActivity
                        // Skip Calibration
                        case 0:
                        case 1:
                            {
                                // `A175`: пропуск называется вслух — имена те же,
                                //   что пишет и читает разбор N42
                                //   (MeasurementClassCode), чтобы человек не гадал,
                                //   про какие измерения ему сказали.
                                string skippedName = sourcetype == 0
                                                     ? "IntrinsicActivity" : "Calibration";
                                if (!skippedSources.Contains(skippedName))
                                {
                                    skippedSources.Add(skippedName);
                                }
                                continue;
                            }
                    }

                    double livetime = SpecUtilsNative.GetLiveTime(file_h, m);
                    double realtime = SpecUtilsNative.GetRealTime(file_h, m);
                    long ms = SpecUtilsNative.GetStartTime(file_h, m);
                    // ⛔ `AMBER169`(б) (05.10.2026): УСТАВКА ПАНЕЛИ ВМЕСТО
                    //    ВРЕМЕНИ — ТОЛЬКО КОГДА ВРЕМЕНИ В ФАЙЛЕ НЕТ ВОВСЕ.
                    //    Подстановку `presettime` ввела Amber (534fc8fa «Fix csv
                    //    file import using SpecUtils»): CSV без времени иначе
                    //    приходил с нулём в знаменателе скорости счёта, — и для
                    //    него она остаётся как была (оба нуля → уставка в оба
                    //    поля). Но подставлялась она и там, где ИЗВЕСТНО другое
                    //    время: живое 0 при полном 86400 с и уставке 3600 давало
                    //    имп/с и Бк ×24, молча. Теперь:
                    //    * живое 0, полное известно — живое остаётся нулём, и
                    //      знаменатель берёт полное (LiveTime.Effective: «живое,
                    //      если задано, иначе полное») — как у двери N42;
                    //    * полное 0, живое известно — полное не меньше живого, и
                    //      ближайшее известное к нему — само живое, а не уставка
                    //      (иначе EndTime и «Time:» экспорта врут на ту же разницу).
                    if (livetime == 0 && realtime == 0)
                    {
                        livetime = presettime;
                        realtime = presettime;
                    }
                    else if (realtime == 0)
                    {
                        realtime = livetime;
                    }
                    // ⛔ `A207`: ВРЕМЕНИ НАЧАЛА НЕТ — ЗНАЧЕНИЕ ТО ЖЕ, ЧТО У ДВЕРИ
                    //    N42, И СКАЗАНО ОБ ЭТОМ ТОЖЕ. Здесь стояло
                    //    `ms = (ms == 0) ? 3600 : ms`, то есть 1970-01-01
                    //    00:00:03.600 — «не ноль» ради соседних строк выше и
                    //    ничего больше; дверь N42 в том же положении ставила
                    //    «сейчас». Один и тот же файл, открытый двумя пунктами
                    //    меню, давал человеку ДВЕ РАЗНЫЕ выдуманные даты, и обе
                    //    молча. Соглашение теперь одно на обе двери
                    //    (ResultData.UnknownStartTime), и голос звучит один раз
                    //    на файл — ниже, рядом с голосом `A175`.
                    //    ⚠ Ноль здесь и есть признак «времени нет»: SpecUtils
                    //    отдаёт метку эпохи, когда в файле её не было.
                    //    ⚠ `AMBER175`: дата вне пределов окна (и вне пределов
                    //    DateTime вовсе) — то же «времени нет».
                    DateTime startTime = ResultData.UnknownStartTime;
                    bool startKnown = false;
                    if (ms != 0)
                    {
                        try
                        {
                            // ⛔ `AMBER201` Р1: число SpecUtils — СТЕНА файла без
                            //    пояса (замер fix201tz), а не мгновение UTC; пояс,
                            //    если он был в XML, возвращается по записи файла.
                            if (zonedStarts == null) zonedStarts = ReadZonedStartTimes(filepath);
                            DateTime fileStart = SpecUtilsStartToLocal(
                                DateTimeOffset.FromUnixTimeMilliseconds(ms).DateTime, zonedStarts);
                            if (IsStartTimeDisplayable(fileStart))
                            {
                                startTime = fileStart;
                                startKnown = true;
                            }
                        }
                        catch (ArgumentOutOfRangeException) { }
                    }
                    if (!startKnown) noStart++;

                    IntPtr p = SpecUtilsNative.GetSpectrum(file_h, m, out int spec_size);
                    float[] data = new float[spec_size];
                    Marshal.Copy(p, data, 0, spec_size);
                    int totalPulseCount = (int)SpecUtilsNative.GetTotalCounts(file_h, m);
                    int validPulseCount = 0;
                    for (int i = 0; i < spec_size; i++)
                    {
                        energySpectrum.Spectrum[i] = (int)data[i];
                        validPulseCount += energySpectrum.Spectrum[i];
                    }

                    energySpectrum.TotalPulseCount = totalPulseCount;
                    energySpectrum.ValidPulseCount = validPulseCount;
                    energySpectrum.LiveTime = livetime;
                    energySpectrum.MeasurementTime = realtime;
                    // ⛔ `AMBER169`(а) (05.10.2026): ВРЕМЕНА ФОНА — В ФОН, А НЕ В
                    //    ПЕРЕДНИЙ СПЕКТР. В ветви фона resultData — это ResultData
                    //    ПЕРЕДНЕГО спектра (фон цепляется к нему), и хвост ниже
                    //    писал в его статус, StartTime, SampleInfo.Time и EndTime
                    //    времена ФОНА: файл «передний 600 с + фон 3600 с» давал
                    //    документ с набором 3600 с и датой фона. Живое и полное
                    //    время фона уже лежат в самом фоне (energySpectrum выше —
                    //    это BackgroundEnergySpectrum); статус и даты ResultData
                    //    фон пишет, только если переднего спектра в этой ResultData
                    //    из файла НЕТ (файл из одного фона или фон раньше
                    //    переднего — тогда передний перепишет их своими). Дверь
                    //    N42 того же файла так и делает: даты берёт у переднего.
                    if (!isBackground || !foregroundFilled.Contains(resultData))
                    {
                        ResultDataStatus resultDataStatus = resultData.ResultDataStatus;
                        resultDataStatus.TotalTime = TimeSpan.FromSeconds(energySpectrum.MeasurementTime);
                        resultDataStatus.ElapsedTime = TimeSpan.FromSeconds(energySpectrum.MeasurementTime);
                        resultDataStatus.PresetTime = (int)energySpectrum.MeasurementTime;
                        // ⛔ ВРЕМЯ НАЧАЛА КЛАДЁТСЯ В ОБА ПОЛЯ (05.09.2026). Тот же
                        //    разряд, что `A175`, только про другое поле: у двух
                        //    дверей ОДНОГО файла было два соглашения. Импорт N42
                        //    (`A156`) и импорт GBS пишут прочитанное И в StartTime, И в
                        //    SampleInfo.Time; здесь заполнялся только StartTime, а
                        //    SampleInfo.Time оставался умолчанием ResultData, то есть
                        //    «сейчас». Измерено 05.09.2026 на ВСЕХ входах, включая 12
                        //    корпусных: слепок давал «начало ПОТЕРЯНО (сейчас)» у
                        //    12 из 12, тогда как та же дюжина, импортированная соседней
                        //    дверью, показывала настоящую дату.
                        //    ⚠ Это не косметика: SampleInfo.Time — то, что человек
                        //    видит на вкладке пробы и что уезжает в отчёт; открыв
                        //    один и тот же файл двумя пунктами меню, он получал две
                        //    разные даты набора.
                        resultData.StartTime = startTime;
                        resultData.SampleInfo.Time = startTime;
                        resultData.EndTime = startTime.AddSeconds(energySpectrum.MeasurementTime);
                    }

                    // Calibration part
                    int energyCalType = SpecUtilsNative.GetEnergyCalType(file_h, m);

                    // ⛔ `A216` (06.09.2026): ШКАЛА, ВЗЯТАЯ НЕ ИЗ ФАЙЛА,
                    //    НАЗЫВАЕТСЯ ВСЛУХ — КАК У СОСЕДНЕЙ ДВЕРИ.
                    //
                    //    Измерено 06.09.2026 на 31 сочинённом входе, обеими
                    //    дверьми поимённо: приговоры разошлись у СЕМИ файлов, и
                    //    все семь одного рода — дверь N42 отказывает словами,
                    //    дверь SpecUtils импортирует МОЛЧА. Шесть из семи импортируются со
                    //    шкалой, которой в файле НЕТ: case4_empty, case6_nocalib,
                    //    case23_rad_declared, case28_rad_shortener и
                    //    case29_2006_nocoeff получают ОДНУ И ТУ ЖЕ прямую
                    //    [0, 47.619049072265625] — это умолчание самой SpecUtils
                    //    «0…3000 кэВ на 64 канала», а не число из файла;
                    //    case3_order5 получает приближение полинома 5-го порядка
                    //    четвёртым, дающее на канале 0 энергию 2.0E+7 кэВ вместо
                    //    записанной в файле единицы. Дверь N42 в этих шести
                    //    положениях отказывает и НАЗЫВАЕТ причину (`A136`,
                    //    `A140`, `A141`, `A151`, `A208`), а здесь человек получал
                    //    правдоподобную шкалу без единого слова — и по ней
                    //    подписывались пики, набиралась библиотека и считалось
                    //    разложение.
                    //
                    //    ⛔ Отказывать здесь НЕЛЬЗЯ, и это тоже замер, а не
                    //    осторожность: 12 корпусных .n42 этой дверью импортируются 12
                    //    из 12, и всякий отказ закрыл бы файлы, которые сегодня
                    //    работают. Дверь поэтому та же, что у `A160`/`A175`/`A207`
                    //    строкой ниже: ГОЛОС ОДИН РАЗ НА ФАЙЛ, работа
                    //    продолжается.
                    //
                    //    ⚠ Признак взят у САМОЙ SpecUtils, а не выведен из
                    //    коэффициентов: значение 3 её перечисления и есть
                    //    «UnspecifiedUsingDefaultPolynomial» — библиотека прямо
                    //    сообщает, что шкалы в файле не было и она подставила
                    //    свою. Значение 4 — «InvalidEquationType», то же самое.
                    //    Седьмое расхождение (case1_boundary) сюда НЕ попадает
                    //    нарочно: там SpecUtils читает границы энергий каналов из
                    //    файла и восстанавливает настоящую шкалу 12.5 кэВ/канал —
                    //    это положительный контроль, на котором признак обязан
                    //    МОЛЧАТЬ. Молчит он и на case5_healthy ([3.5, 12.5] из
                    //    файла), и на всех 12 корпусных .n42.
                    //
                    //    ⚠ ЗАДЕТ ЦЕЛЫЙ ИЗВОД, А НЕ ТОЛЬКО ПОРЧЕНЫЕ ФАЙЛЫ, И ЭТО
                    //    ИЗМЕРЕНО, А НЕ ПОБОЧНО. Всякий файл извода Alpha Hound
                    //    (RadiologicalInstrumentData) этой дверью получает ту же
                    //    подставную прямую [0, 47.619049072265625]: SpecUtils
                    //    списка ChannelEnergies из него не берёт, хотя список в
                    //    файле есть и дверь N42 читает его целиком. Из 33
                    //    сочинённых входов голос звучит у 15 — восемь из них
                    //    здоровые файлы Alpha Hound. Это не шум: человек,
                    //    открывший такой файл пунктом «Import spectrum file»,
                    //    получает шкалу 0…3000 кэВ вместо своей и до 06.09.2026
                    //    не узнавал об этом ничего.
                    if (energyCalType == 3)
                    {
                        substitutedScale++;
                    }
                    else if (energyCalType == 4)
                    {
                        invalidScale++;
                    }

                    switch (energyCalType)
                    {
                        // Polynomial
                        // UnspecifiedUsingDefaultPolynomial
                        case 0:
                        case 3:
                            {
                                IntPtr cal_p = SpecUtilsNative.GetEnergyCalibrationCoefficients(file_h, m, out int cal_size);
                                if (cal_p == IntPtr.Zero) throw new Exception("Error reading calibration coefficients array.");

                                float[] cal = new float[cal_size];
                                Marshal.Copy(cal_p, cal, 0, cal_size);

                                PolynomialEnergyCalibration calibration = new PolynomialEnergyCalibration();

                                // ⛔ (`AMBER269`, 02.11.2026) ПОЛИНОМ ВЫШЕ ЧЕТВЁРТОЙ СТЕПЕНИ —
                                //    ЦЕЛИКОМ, как у полинома попроще. Здесь при cal_size > 5
                                //    шкала ПРИБЛИЖАЛАСЬ четвёртой степенью подгонкой по
                                //    точкам (ch, poly(ch)) и звучал голос `A216` «ПРИБЛИЖЕНА
                                //    четвёртым»: тогда приложение выше четвёртой степени не
                                //    считало. Теперь считает, а SpecUtils отдаёт ВЕСЬ набор
                                //    коэффициентов файла (замер `A269Fix3Probe`: N42 пятой
                                //    степени — cal_size 6, числа файла с точностью float, как
                                //    у любой степени этой двери; на «прибор-подобной» пятой
                                //    степени шкала расходится с дверью N42 на 1.1E-4 кэВ).
                                //    Подгонка давала другую шкалу: на `case3_order5`
                                //    (`N42RoundTripProbe --mode=cases`, «1 2 3 4 5 6» на 64
                                //    каналах) E(0) = 1.5E+7 кэВ вместо 3.75 кэВ файла. Годность
                                //    шкалы судит окно правки после разбора — ниже, у всех
                                //    степеней разом.
                                {
                                    // (`AMBER201`, подозрение 2, 05.10.2026) «Шкала есть» —
                                    // хоть один ненулевой коэффициент, а не ненулевая СУММА:
                                    // годная шкала E = 3·ch − 3 даёт сумму 0 и уходила в y = x.
                                    if (cal.Any(c => c != 0f))
                                    {
                                        // ⛔ `AMBER73` (П138, 22.09.2026): SpecUtils
                                        //    отдаёт полином файла как есть, а номер
                                        //    канала в нём — НИЖНИЙ КРАЙ (это и её
                                        //    собственное соглашение: тот же полином
                                        //    она кладёт в channel energies ветви
                                        //    LowerChannelEdge). Приложение читает
                                        //    номер канала ЦЕНТРОМ, поэтому здесь
                                        //    перекладка — тем же вызовом, что у
                                        //    двери N42 (`A253`: одна шкала на две
                                        //    двери).
                                        //    ⚠ Положение 3 (UnspecifiedUsingDefault
                                        //    Polynomial) сюда попадает вместе с
                                        //    остальными нарочно: подставную прямую
                                        //    [0, 47.619…] SpecUtils понимает теми же
                                        //    краями, а о том, что шкалы в файле нет,
                                        //    человеку говорится отдельно (`A216`).
                                        //    ⚠ `AMBER86` (П146, 24.09.2026): перекладка
                                        //    — только у N42 (`toAppChannels`). У прочих
                                        //    форматов полином файла идёт как есть: так
                                        //    его читает соседняя родная дверь того же
                                        //    файла (свой XML, свой ECSV), и так было до
                                        //    П137/П138.
                                        double[] fileCoefficients = new double[cal_size];
                                        for (int i = 0; i < cal_size; i++) fileCoefficients[i] = (double)cal[i];
                                        calibration.PolynomialOrder = cal_size - 1;
                                        calibration.Coefficients = toAppChannels(fileCoefficients);
                                    }
                                    else if (energyCalType != 3)
                                    {
                                        // `A216`: коэффициентов не прочитано, и в
                                        //   документе остаётся умолчание
                                        //   PolynomialEnergyCalibration — y = x,
                                        //   то есть номер канала объявлен
                                        //   энергией. Ровно то, что дверь N42
                                        //   называет вслух (`A141`).
                                        identityScale++;
                                    }
                                }

                                energySpectrum.EnergyCalibration = calibration.Clone();
                                // ⛔ `AMBER112` (П170, 28.09.2026): ШКАЛА УЗНАЁТ ЧИСЛО КАНАЛОВ
                                //    ДОКУМЕНТА. `ChannelToEnergy` зажимает канал по своему
                                //    `maxChannels` (умолчание 8192), а ставит его `CheckCalibration`,
                                //    которую эта дверь не звала: у 16384-канального SPE и CSV
                                //    E(12000) = E(8192) = 1478 кэВ вместо 2171 (`CalibPeaksProbeP170
                                //    --maxch`), пока кто-нибудь не спросит EnergyToChannel(…, N).
                                //    Ответ проверки здесь НЕ читается нарочно: дверь говорит о
                                //    шкале своими счётчиками `A216`, и нового отказа здесь нет.
                                ((PolynomialEnergyCalibration)energySpectrum.EnergyCalibration)
                                    .CheckCalibration(channels: energySpectrum.NumberOfChannels);
                                break;
                            }
                        // LowerChannelEdge
                        // FullRangeFraction
                        // InvalidEquationType
                        case 1:
                        case 2:
                        case 4:
                            {
                                IntPtr ch_en_p = SpecUtilsNative.GetEnergyCalibrationChannelEnergies(file_h, m, out int cal_ch_energy_size);
                                if (ch_en_p == IntPtr.Zero) throw new Exception("Error reading calibration channel-energies array.");

                                float[] energies = new float[cal_ch_energy_size];
                                Marshal.Copy(ch_en_p, energies, 0, cal_ch_energy_size);

                                PolynomialEnergyCalibration calibration = new PolynomialEnergyCalibration();

                                // ⛔ `A254` (06.09.2026): ГРАНИЦЫ ПРОВЕРЯЮТСЯ ДО
                                //    ПОДГОНКИ, А НЕ ПОЛИНОМ ПОСЛЕ НЕЁ. Найдено
                                //    полосой G6 на входе case34_boundary_nonmono:
                                //    границы «… 362.5 362.5 …» не возрастают, дверь
                                //    N42 такой файл отказывает словами (`A253`), а
                                //    здесь полином 4-го порядка подгонялся СКВОЗЬ
                                //    провал, выходил монотонным ([−0.224, 12.627, …]),
                                //    CheckCalibration его пропускал — и человек
                                //    получал правдоподобную чужую шкалу без единого
                                //    слова: новое молчаливое расхождение дверей рода
                                //    `A216`. Условие годности взято у соседней двери
                                //    (FitEnergyBoundaryValues): конечные числа,
                                //    строго возрастающие. Негодные границы в шкалу
                                //    НЕ идут — остаётся y = x, и об этом говорится
                                //    ниже ОДИН РАЗ НА ФАЙЛ, как у прочих четырёх
                                //    положений `A216`.
                                //    ⚠ Проверка стоит ВНУТРИ ветви «границы
                                //    прочитаны» нарочно: список из одних нулей — это
                                //    «не прочитано» (identityScale), а не «не
                                //    возрастают», и человеку это разные вещи.
                                // (`AMBER201`) «прочитано» — хоть одна ненулевая граница, не сумма.
                                bool edgesRead = energies.Any(x => x != 0f);
                                string edgeTrouble = edgesRead ? ChannelEdgesTrouble(energies) : null;
                                if (edgeTrouble != null)
                                {
                                    badEdgesScale++;
                                    if (badEdgesSample == null)
                                    {
                                        badEdgesSample = edgeTrouble;
                                    }
                                }
                                else if (edgesRead)
                                {
                                    List<CalibrationPoint> listCalibration = new List<CalibrationPoint>();
                                    for (int ch = 0; ch < cal_ch_energy_size - 1; ch++)
                                    {
                                        CalibrationPoint calibrationPoint = new CalibrationPoint(ch, (decimal)energies[ch], energySpectrum.Spectrum[ch]);
                                        listCalibration.Add(calibrationPoint);
                                    }

                                    if (listCalibration.Count >= 5)
                                    {
                                        // ⛔ `AMBER73` (П137, 22.09.2026): ПОЛИНОМ ПО
                                        //    ГРАНИЦАМ ПЕРЕКЛАДЫВАЕТСЯ НА ЦЕНТРЫ КАНАЛОВ
                                        //    — ТЕМ ЖЕ ВЫЗОВОМ, ЧТО И У СОСЕДНЕЙ ДВЕРИ.
                                        //    Список, который сюда приходит, — channel
                                        //    energies SpecUtils, то есть НИЖНИЕ ГРАНИЦЫ
                                        //    каналов (их N + 1, и цикл выше последнюю
                                        //    отбрасывает нарочно), а приложение всюду
                                        //    понимает номер канала ЦЕНТРОМ: его
                                        //    собственная шкала строится парами
                                        //    (центроид пика, энергия линии), центрами
                                        //    читают PeakDetector и FsaAnalyzer.Edges.
                                        //    Без перекладки образ разбора и энергии
                                        //    пиков стояли на h/2 ниже данных — замер
                                        //    П137 на сочинённом файле с точно
                                        //    известными краями: −0.25 кэВ при h = 0.5.
                                        //    ⚠ Вызов ОДИН И ТОТ ЖЕ у обеих дверей
                                        //    нарочно (`A253`): двери обязаны давать на
                                        //    одном файле одну шкалу, и перекладка,
                                        //    сделанная здесь своими руками, развела бы
                                        //    их молча — ровно та беда, от которой
                                        //    `A253` и заведена.
                                        //    ⚠ `AMBER86` (П146, 24.09.2026): границы
                                        //    `EnergyBoundaryValues` — края по самому
                                        //    стандарту N42, и перекладка здесь только у
                                        //    N42 (`toAppChannels`). Столбец Energy CSV
                                        //    SpecUtils тоже зовёт «нижним краем», но
                                        //    это её соглашение: свой ECSV пишет туда
                                        //    ЦЕНТРЫ (`ChannelToEnergy(i)`), и сдвиг
                                        //    ставил его на h/2 правее исходного.
                                        double[] matrix = toAppChannels(
                                            CalibrationSolver.Solve(listCalibration, 4));
                                        calibration.Coefficients = new double[matrix.Length];
                                        calibration.Coefficients = matrix;
                                        calibration.PolynomialOrder = matrix.Length - 1;
                                    }
                                    else if (energyCalType != 4)
                                    {
                                        // `A216`: точек меньше пяти — полином не
                                        //   подгоняется, и остаётся y = x.
                                        identityScale++;
                                    }
                                }
                                else if (energyCalType != 4)
                                {
                                    // `A216`: границ энергий не прочитано — та же
                                    //   y = x, что и в ветви коэффициентов.
                                    identityScale++;
                                }

                                energySpectrum.EnergyCalibration = calibration.Clone();
                                // ⛔ `AMBER112` (П170, 28.09.2026): ШКАЛА УЗНАЁТ ЧИСЛО КАНАЛОВ
                                //    ДОКУМЕНТА. `ChannelToEnergy` зажимает канал по своему
                                //    `maxChannels` (умолчание 8192), а ставит его `CheckCalibration`,
                                //    которую эта дверь не звала: у 16384-канального SPE и CSV
                                //    E(12000) = E(8192) = 1478 кэВ вместо 2171 (`CalibPeaksProbeP170
                                //    --maxch`), пока кто-нибудь не спросит EnergyToChannel(…, N).
                                //    Ответ проверки здесь НЕ читается нарочно: дверь говорит о
                                //    шкале своими счётчиками `A216`, и нового отказа здесь нет.
                                ((PolynomialEnergyCalibration)energySpectrum.EnergyCalibration)
                                    .CheckCalibration(channels: energySpectrum.NumberOfChannels);
                                break;
                            }
                    }

                    // `A175`: сколько измерений действительно легло в документ.
                    imported++;
                }

                if (skippedAtEntryLimit > 0)
                {
                    string limitMessage = Resources.ResourceManager.GetString(
                        "ERRSpecUtilsSpectrumEntryLimit", CultureInfo.CurrentUICulture);
                    AppUi.Report(string.Format(CultureInfo.CurrentCulture, limitMessage,
                                               AppUi.Where(filepath), skippedAtEntryLimit, maxSpectrumEntries),
                                 "", MessageBoxIcon.None);
                }

                // ⛔ ГОЛОС ЗВУЧИТ ОДИН РАЗ НА ФАЙЛ, а не по числу измерений —
                //    соглашение то же, что у разбора N42 (`A160`).
                if (skippedSources.Count > 0)
                {
                    AppUi.Report(string.Format(CultureInfo.InvariantCulture, Resources.ERRSkippedMeasurementClassN42,
                                               string.Join(", ", skippedSources.ToArray()),
                                               imported),
                                 "", MessageBoxIcon.None);
                }
                // `A207`: времени начала в файле нет — тот же голос и тот же ключ
                //   ресурса, что у двери N42, и тоже ОДИН РАЗ на файл.
                if (noStart > 0)
                {
                    AppUi.Report(string.Format(CultureInfo.InvariantCulture, Resources.ERRMissingStartDateTime, noStart),
                                 "", MessageBoxIcon.None);
                }

                // ⛔ `A216`: ШКАЛА НЕ ИЗ ФАЙЛА — ОДИН ГОЛОС НА ФАЙЛ.
                //    Четыре положения названы по отдельности нарочно: человеку
                //    они разные, и починка у них разная. Соглашение о голосе —
                //    то же, что двумя проверками выше (`A160`, `A175`, `A207`):
                //    один раз на файл, работа продолжается.
                //    ⛔ (`AMBER269`, 02.11.2026) Текст — КЛЮЧАМИ РЕСУРСА, обе культуры
                //    (`MSGScale*SpecUtils`). Прежде он стоял здесь русской строкой
                //    («resx правит соседняя полоса»), и в английском интерфейсе окно
                //    говорило по-русски; найдено проверкой экраном на двух языках.
                if (substitutedScale + invalidScale + identityScale + badEdgesScale > 0)
                {
                    List<string> scaleTrouble = new List<string>();
                    if (badEdgesScale > 0)
                    {
                        // `A254`: пятое положение, и оно первым — у него единственного
                        //   названа причина по числам файла. Голос — ключом ресурса
                        //   (остаток `A254`, полоса G10 06.09.2026), обе культуры.
                        scaleTrouble.Add(string.Format(CultureInfo.InvariantCulture,
                                                       Resources.ERRChannelEdgesInvalidSpecUtils,
                                                       badEdgesSample, badEdgesScale));
                    }
                    if (substitutedScale > 0)
                    {
                        // (`AMBER269`, 02.11.2026) «Нет ИЛИ не принята»: замер `A269Fix3Probe` —
                        //   немонотонный полином в файле SpecUtils отвергает сама и отдаёт тот же
                        //   признак 3, что у файла без шкалы. Прежний текст «шкалы в файле нет»
                        //   говорил неправду о файле, где шкала есть.
                        scaleTrouble.Add(string.Format(CultureInfo.InvariantCulture,
                                                       Resources.MSGScaleSubstitutedSpecUtils, substitutedScale));
                    }
                    if (invalidScale > 0)
                    {
                        scaleTrouble.Add(string.Format(CultureInfo.InvariantCulture,
                                                       Resources.MSGScaleInvalidSpecUtils, invalidScale));
                    }
                    if (identityScale > 0)
                    {
                        scaleTrouble.Add(string.Format(CultureInfo.InvariantCulture,
                                                       Resources.MSGScaleIdentitySpecUtils, identityScale));
                    }
                    // ⚠ Без приставки «BecqMoni: » — её без окон дописывает сам
                    //   AppUi.Report, а в окне сообщение показывается как есть.
                    AppUi.Report(
                        string.Format(CultureInfo.InvariantCulture, Resources.MSGScaleNotFromFileSpecUtils,
                                      AppUi.Where(filepath), string.Join("; ", scaleTrouble.ToArray())),
                        "", MessageBoxIcon.None);
                }

                // ⛔ `A176`/`A175`: ПУСТОЙ ДОКУМЕНТ НЕ ВЫДАЁТСЯ ЗА ИМПОРТИРОВАННЫЙ ФАЙЛ.
                //    Измерено 05.09.2026: файл из одних калибровочных измерений
                //    проходил этой дверью БЕЗ ЕДИНОГО СЛОВА и отдавал документ,
                //    в котором ничего не прочитано (8192 канала умолчания, сумма
                //    0). Соглашение то же, что заведено у разбора N42: причина
                //    бросается, а называет её дверь, которая уже стоит ниже.
                if (imported == 0)
                {
                    throw new Exception(
                        "в файле не осталось ни одного импортируемого спектра"
                        + (skippedSources.Count > 0
                           ? ": все измерения имеют вид "
                             + string.Join(", ", skippedSources.ToArray())
                             + ", а приложение импортирует только передние и фоновые"
                           : ": импортируемых измерений в файле нет")
                        + " — документ остался бы пустым, и считать по нему нечего");
                }

                // ⛔ (`AMBER269`, 02.11.2026) НЕГОДНАЯ ШКАЛА — ОБЫЧНЫМ ОКНОМ ПРАВКИ, как у
                //    дверей N42, Atom Spectra и «Открыть»: «было → станет» (`RepairQuestion`),
                //    «Да» ставит ровно сказанное (`CheckDocument` с правкой). Прежде дверь
                //    ответ проверки шкалы не читала (`AMBER112`: «нового отказа здесь
                //    нет»), и полином, негодный на [0, N], уходил в документ молча; выше
                //    четвёртой степени он ещё и приближался четвёртой. Теперь полином
                //    файла берётся целиком, и негодный не проходит молча. Окно звучит,
                //    ТОЛЬКО когда править есть что (`DescribeRepairs`): годная шкала идёт
                //    прежним путём, без `CheckDocument`, — числа и голоса прежние.
                //    Без окон — отказ: вопрос задать некому (`AppUi.AskYesNo`).
                if (DescribeRepairs(doc.ResultDataFile).Count > 0)
                {
                    string repair = RepairQuestion(doc.ResultDataFile, filepath);
                    if (!AppUi.AskYesNo(repair, Resources.ResetCalibrationQuestion))
                    {
                        Cursor.Current = Cursors.Default;
                        return false;
                    }
                    this.CheckDocument(doc.ResultDataFile, doCorrections: true);
                    doc.Dirty = true;
                }

                // `A234`: та же дверь, что у импорта N42 — одна на обе.
                this.ReportMissingFwhmCalibration(doc, filepath);
                return true;
            }
            catch (Exception ex)
            {
                // ⛔ ОТКАЗ без окон, и здесь он нужнее прочего: метод ничего не
                //    возвращает, а на беде НЕ ПРЕРЫВАЕТСЯ — документ остаётся
                //    ровно в том виде, в каком его застал сбой: часть спектров
                //    прочитана, часть нет, калибровка может быть от предыдущего
                //    измерения. Снаружи это неотличимо от удачного импорта.
                string text = string.Format(Resources.ERRFileOpenFailure, filepath, DetailWithStack(ex));
                if (!AppUi.HasWindows)
                {
                    throw new InvalidOperationException(
                        "BecqMoni: импорт через SpecUtils оборвался (" + AppUi.Where(filepath)
                        + "): " + Detail(ex) + ". Документ остался разобранным наполовину.", ex);
                }
                AppUi.Report(text, Resources.ErrorDialogTitle, MessageBoxIcon.Error); // П319 Н6: отказ — с заголовком
                return false;
            }
            finally
            {
                if (file_h != IntPtr.Zero) SpecUtilsNative.Close(file_h);
                // `AMBER75`: временная копия снимается ВСЕГДА — и после отказа
                //   тоже. Она нужна только на время разбора: содержимое уже
                //   лежит в документе, а файл в TEMP остался бы мусором.
                SpecUtilsPath.Drop(tempCopy);
                Cursor.Current = Cursors.Default;
            }
        }

        public void ImportDocumentGBS(DocEnergySpectrum doc, string filePath)
        {
            ImportReplacing(doc, () => ImportDocumentGBSCore(doc, filePath));
        }

        bool ImportDocumentGBSCore(DocEnergySpectrum doc, string filePath)
        {

            SampleInfoData info = doc.ActiveResultData.SampleInfo;

            try
            {
                Cursor.Current = Cursors.WaitCursor;
                using (StreamReader streamReader = new StreamReader(filePath, Encoding.GetEncoding("UTF-8")))
                {
                    string fileName = Path.GetFileNameWithoutExtension(filePath);
                    info.Name = fileName;
                    doc.Filename = fileName + ".xml";
                    doc.Text = fileName;

                    // From https://www.gbs-elektronik.de/media/download_gallery/Ritecdat_e.pdf
                    // $SPEC_ID: or $APPLICATION_ID: or $DEVICE_ID:
                    string fileheader = streamReader.ReadLine();
                    if (fileheader != "$SPEC_ID:" && fileheader != "$APPLICATION_ID:" && fileheader != "$DEVICE_ID:")
                    {
                        throw new Exception(String.Format(Resources.ERROpenGBSFormat, fileheader));
                    }

                    string SpectrumSummaryText = streamReader.ReadLine();
                    info.Note = SpectrumSummaryText;

                    // $DATE_MEA:
                    fileheader = this.ReadUntilSection(streamReader, "$DATE_MEA:");

                    // 11/30/2024 21:02:07
                    string Time1 = streamReader.ReadLine();
                    // `AMBER201` Р1: пояса у записи GBS нет — время местное этого
                    //   ПК (AssumeLocal: Kind = Local, стена не сдвигается).
                    info.Time = DateTime.ParseExact(Time1, "MM/dd/yyyy H:mm:ss", System.Globalization.CultureInfo.InvariantCulture,
                                                    DateTimeStyles.AssumeLocal);
                    doc.ActiveResultData.StartTime = info.Time;

                    // $MEAS_TIM:
                    fileheader = this.ReadUntilSection(streamReader, "$MEAS_TIM:");

                    string LiveTimeRealTime = streamReader.ReadLine();

                    // $DATA:
                    fileheader = this.ReadUntilSection(streamReader, "$DATA:");

                    int numberOfChannels = XmlConvert.ToInt32(streamReader.ReadLine().Split(new string[] { " " }, StringSplitOptions.RemoveEmptyEntries)[1].Trim()) + 1;

                    bool importWithEmtyConfig = GlobalConfigManager.GetInstance().GlobalConfig.ImportSpectrumWithEmptyConfig;
                    bool channelMismatch = doc.ActiveResultData.EnergySpectrum.NumberOfChannels != numberOfChannels;
                    if (channelMismatch || importWithEmtyConfig)
                    {
                        this.ResetSpectrumConfig(doc.ActiveResultData, numberOfChannels);
                    }

                    EnergySpectrum energySpectrum = doc.ActiveResultData.EnergySpectrum;
                    energySpectrum.Initialize();
                    ResultDataStatus resultDataStatus = doc.ActiveResultData.ResultDataStatus;

                    energySpectrum.LiveTime = XmlConvert.ToDouble(LiveTimeRealTime.Split(new string[] { "  " }, StringSplitOptions.RemoveEmptyEntries)[0].Trim());
                    energySpectrum.MeasurementTime = XmlConvert.ToDouble(LiveTimeRealTime.Split(new string[] { "  " }, StringSplitOptions.RemoveEmptyEntries)[1].Trim());
                    resultDataStatus.TotalTime = TimeSpan.FromSeconds(energySpectrum.MeasurementTime);
                    resultDataStatus.ElapsedTime = TimeSpan.FromSeconds(energySpectrum.MeasurementTime);
                    resultDataStatus.PresetTime = (int)energySpectrum.MeasurementTime;
                    doc.ActiveResultData.EndTime = doc.ActiveResultData.StartTime.AddSeconds(energySpectrum.MeasurementTime);

                    for (int i = 0; i < energySpectrum.Spectrum.Length; i++)
                    {
                        energySpectrum.Spectrum[i] = XmlConvert.ToInt32(streamReader.ReadLine());
                    }

                    // $ENER_DATA:
                    fileheader = this.ReadUntilSection(streamReader, "$ENER_DATA_X:");

                    int numpoints = XmlConvert.ToInt32(streamReader.ReadLine().Trim());

                    // read base calibration
                    List<CalibrationPoint> points = new List<CalibrationPoint>();
                    for (int i = 0; i < numpoints; i++)
                    {
                        string calibrationData = streamReader.ReadLine();
                        int channel = XmlConvert.ToInt32(calibrationData.Split(new string[] { " " }, StringSplitOptions.RemoveEmptyEntries)[0].Trim());
                        decimal energy = XmlConvert.ToDecimal(calibrationData.Split(new string[] { " " }, StringSplitOptions.RemoveEmptyEntries)[1].Trim());
                        int count = energySpectrum.Spectrum[channel];
                        CalibrationPoint point = new CalibrationPoint(channel, energy, count);
                        points.Add(point);
                    }

                    // Clamp the polynomial order to 4 (the maximum PolynomialEnergyCalibration
                    // supports): "order = number of points - 1" without a limit produced a
                    // calibration that crashed later at draw time.
                    //
                    // ⛔ `S42` (полоса F77, 06.09.2026): степень ещё и ЗАПРАШИВАЕТСЯ, а
                    //    не берётся силой. Точки здесь — настоящие опоры из файла GBS
                    //    ($ENER_DATA_X), и «степень = число точек − 1» означало
                    //    интерполяцию через все опоры: кривая проходит через каждую
                    //    точку и врёт там, где точек нет. Принимается наибольшая
                    //    степень, чья кривая годна и не гнётся за своими опорами сверх
                    //    меры (`CalibrationSolver.SolveGuarded`, перенос `bend_ok` из
                    //    конвейера корпуса). Отказ ниже (`CheckCalibration`) остаётся на
                    //    месте: сторож ищет ГОДНУЮ степень, а не выдаёт негодную.
                    int usedCalibrationOrder;
                    double[] matrix = Utils.CalibrationSolver.SolveGuarded(
                        points, Math.Min(4, numpoints - 1), energySpectrum.NumberOfChannels,
                        false, out usedCalibrationOrder);
                    if (matrix == null)
                    {
                        matrix = Utils.CalibrationSolver.Solve(points, Math.Min(4, numpoints - 1));
                    }
                    PolynomialEnergyCalibration energyCalibration = (PolynomialEnergyCalibration)energySpectrum.EnergyCalibration;
                    energyCalibration.Coefficients = new double[matrix.Length];
                    energyCalibration.PolynomialOrder = matrix.Length - 1;
                    energyCalibration.Coefficients = matrix;

                    if (!energyCalibration.CheckCalibration(channels: energySpectrum.NumberOfChannels))
                    {
                        // ОТКАЗ без окон: калибровка из файла GBS не годится, а
                        // импорт ПРОДОЛЖАЕТСЯ — спектр ложится в документ с
                        // негодной энергетической шкалой и молчит об этом.
                        if (!AppUi.HasWindows)
                        {
                            throw new InvalidOperationException(
                                "BecqMoni: " + Resources.CalibrationFunctionError
                                + " (GBS, " + AppUi.Where(filePath) + ", порядок "
                                + energyCalibration.PolynomialOrder.ToString(CultureInfo.InvariantCulture)
                                + "). Дальше по этому спектру считать нельзя: шкала энергий негодна.");
                        }
                        AppUi.Report(Resources.CalibrationFunctionError, Resources.ErrorDialogTitle, MessageBoxIcon.Error); // П319 Н6: отказ — с заголовком
                    }

                    // $COUNTS:
                    fileheader = this.ReadUntilSection(streamReader, "$COUNTS:");

                    long TotalPulseCount = XmlConvert.ToInt64(streamReader.ReadLine().Trim());
                    energySpectrum.TotalPulseCount = TotalPulseCount;
                    energySpectrum.ValidPulseCount = TotalPulseCount;

                    streamReader.Close();
                }

                // `A260`: ЧИТАТЕЛЬ у пятой двери. До 06.09.2026 голоса тут не
                //   было, и он был не нужен: сброс настройки спектра кривую
                //   оставлял. Теперь сброс её СНИМАЕТ, и без этой строки дверь
                //   молча отдавала бы документ без модели разрешения — та самая
                //   немота, ради которой заведён `ReportMissingFwhmCalibration`
                //   (~~`A234`~~). Метод и текст те же, что у четырёх соседних
                //   дверей (соглашение `A160`/`A175`), место — конец разбора:
                //   на брошенном на полпути импорте голос не звучит.
                this.ReportMissingFwhmCalibration(doc, filePath);
                return true;
            }
            catch (Exception ex)
            {
                // ОТКАЗ без окон: метод пустой (void) и на беде не
                // прерывается — документ остаётся разобранным наполовину.
                string text = string.Format(Resources.ERRFileOpenFailure, filePath, DetailWithStack(ex));
                if (!AppUi.HasWindows)
                {
                    throw new InvalidOperationException(
                        "BecqMoni: импорт GBS оборвался (" + AppUi.Where(filePath)
                        + "): " + Detail(ex) + ". Документ остался разобранным наполовину.", ex);
                }
                AppUi.Report(text, Resources.ErrorDialogTitle, MessageBoxIcon.Error); // П319 Н6: отказ — с заголовком
                return false;
            }
            finally
            {
                Cursor.Current = Cursors.Default;
            }
        }

        public void ImportDocumentAtomSpectra(DocEnergySpectrum doc, string filePath)
        {
            ImportReplacing(doc, () => ImportDocumentAtomSpectraCore(doc, filePath));
        }

        bool ImportDocumentAtomSpectraCore(DocEnergySpectrum doc, string filePath)
        {

            try
            {
                using (StreamReader streamReader = new StreamReader(filePath, Encoding.GetEncoding("UTF-8")))
                {
                    string NumOfChannels = streamReader.ReadLine();
                    for (int i = 0; i < 9; i++)
                    {
                        NumOfChannels = streamReader.ReadLine();
                    }

                    bool importWithEmtyConfig = GlobalConfigManager.GetInstance().GlobalConfig.ImportSpectrumWithEmptyConfig;
                    bool channelMismatch = doc.ActiveResultData.EnergySpectrum.NumberOfChannels != int.Parse(NumOfChannels, NumberStyles.Integer, CultureInfo.InvariantCulture);
                    if (importWithEmtyConfig || channelMismatch)
                    {
                        if (!importWithEmtyConfig)
                        {
                            // УВЕДОМЛЕНИЕ, а не отказ: это единственное окно на
                            // всю прослойку, которое НИЧЕГО не отменяет. Оно
                            // предупреждает, что число каналов в файле не то,
                            // — и настройка спектра тут же сбрасывается под
                            // файл следующей строкой, при любом ответе. Работа
                            // продолжается, значит хватит строки в stderr.
                            AppUi.Report(String.Format(CultureInfo.InvariantCulture, Resources.ERRImportAtomSpectra,
                                doc.ActiveResultData.EnergySpectrum.NumberOfChannels,
                                NumOfChannels), Resources.Warning, MessageBoxIcon.Warning);
                        }

                        this.ResetSpectrumConfig(doc.ActiveResultData, int.Parse(NumOfChannels, NumberStyles.Integer, CultureInfo.InvariantCulture));
                    }
                }
                if (!this.CheckDocument(doc.ResultDataFile))
                {
                    string text = RepairQuestion(doc.ResultDataFile, filePath);
                    // Дверь та же (AppUi.AskYesNo): без окон отвечать некому.
                    if (!AppUi.AskYesNo(text, Resources.ResetCalibrationQuestion)) return false;
                    this.CheckDocument(doc.ResultDataFile, doCorrections: true);
                    doc.Dirty = true;
                }
            }
            catch (Exception ex)
            {
                // ОТКАЗ без окон: шапка файла Atom Spectra не прочиталась,
                // импорт брошен, документ остался прежним — а метод пустой.
                string text = string.Format(Resources.ERRFileOpenFailure, filePath, Detail(ex));
                if (!AppUi.HasWindows)
                {
                    throw new InvalidOperationException(
                        "BecqMoni: " + text + " (Atom Spectra, " + AppUi.Where(filePath) + ")", ex);
                }
                AppUi.Report(text, Resources.ErrorDialogTitle, MessageBoxIcon.Error); // П319 Н6: отказ — с заголовком
                return false;
            }
            

            EnergySpectrum energySpectrum = doc.ActiveResultData.EnergySpectrum;
            ResultDataStatus resultDataStatus = doc.ActiveResultData.ResultDataStatus;
            SampleInfoData info = doc.ActiveResultData.SampleInfo;
            // `AMBER167`/`A207`: времени начала в файле нет (ноль) или оно вне
            //   пределов окна — голос звучит в конце импорта, один раз.
            bool atomStartKnown = true;

            try
            {
                Cursor.Current = Cursors.WaitCursor;
                using (StreamReader streamReader = new StreamReader(filePath, Encoding.GetEncoding("UTF-8")))
                {

                    string fileformat = streamReader.ReadLine();
                    if (fileformat != "FORMAT: 3")
                    {
                        // Note: Initialize() used to run BEFORE this check, so opening a
                        // file of the wrong format wiped the current spectrum.
                        throw new Exception(String.Format(Resources.ERROpenAtomSpectraFormat, fileformat));
                    }
                    else
                    {
                        string SpectrumSummaryText = streamReader.ReadLine();
                        string Time1 = streamReader.ReadLine();
                        string Time2 = streamReader.ReadLine();
                        string Lattitude = streamReader.ReadLine();
                        string Longitude = streamReader.ReadLine();
                        string SpectrumName = streamReader.ReadLine();

                        // ⛔ `AMBER167` (05.10.2026): ДАТА ФАЙЛА — В ОБА ПОЛЯ И В
                        //    КОНЕЦ НАБОРА, КАК У СОСЕДНИХ ДВЕРЕЙ. Прежде здесь
                        //    заполнялся только SampleInfo.Time, а StartTime и
                        //    EndTime оставались умолчанием ResultData — «сейчас»:
                        //    поправка на распад (EnergySpectrumView,
                        //    MeasurementResultManager) считала от дня импорта, а
                        //    экспорт N42 писал в файл текущее время. Соглашение
                        //    взято у соседей целиком: StartTime = дата файла,
                        //    EndTime = StartTime + полное время набора
                        //    (ImportDocumentSpecUtils ниже по `A156`/`A177`,
                        //    N42.Util). Дату файла читает и пишет свой экспорт
                        //    (ExportDocumentAtomSpectra) как SampleInfo.Time —
                        //    значит, это время НАЧАЛА, иначе круг .txt → .txt
                        //    сдвигал бы её на длину набора.
                        //    ⚠ Ноль (так пишет экспорт без даты) и дата вне
                        //    пределов окна (`AMBER175`) — «времени нет»: значение
                        //    ResultData.UnknownStartTime и голос `A207`, как у
                        //    двери SpecUtils.
                        DateTime startTime = ResultData.UnknownStartTime;
                        bool startKnown = false;
                        double startMs = double.Parse(Time1, NumberStyles.Float, CultureInfo.InvariantCulture);
                        if (startMs != 0)
                        {
                            try
                            {
                                DateTime fileTime = new DateTime(1970, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc)
                                                    .Add(TimeSpan.FromMilliseconds(startMs)).ToLocalTime();
                                if (IsStartTimeDisplayable(fileTime))
                                {
                                    startTime = fileTime;
                                    startKnown = true;
                                }
                            }
                            catch (ArgumentOutOfRangeException) { }
                            catch (OverflowException) { }
                        }
                        atomStartKnown = startKnown;
                        info.Time = startTime;
                        doc.ActiveResultData.StartTime = startTime;


                        info.Note = SpectrumSummaryText;
                        info.Name = SpectrumName;
                        string fileName = Path.GetFileNameWithoutExtension(filePath);
                        doc.Filename = fileName + ".xml";
                        doc.Text = fileName;
                        info.Location = Lattitude + ", " + Longitude;

                        string deviceInfo = streamReader.ReadLine();

                        // ⛔ `AMBER167`: ВРЕМЯ НАБОРА — ДРОБНОЕ. Прежде здесь
                        //    стоял `(int)`, и 30.9 с становились 30 с — +3 % к
                        //    скорости счёта и к Бк, молча; свой экспорт пишет время
                        //    дробным, и круг .txt → .txt терял дробь. Целым
                        //    остаётся только уставка PresetTime (поле int), как у
                        //    двери SpecUtils.
                        double ElapsedTime = XmlConvert.ToDouble(streamReader.ReadLine());
                        resultDataStatus.TotalTime = TimeSpan.FromSeconds(ElapsedTime);
                        resultDataStatus.ElapsedTime = TimeSpan.FromSeconds(ElapsedTime);
                        resultDataStatus.PresetTime = (int)ElapsedTime;
                        doc.ActiveResultData.EndTime = startTime.AddSeconds(ElapsedTime);

                        int NumberOfChanels = int.Parse(streamReader.ReadLine(), NumberStyles.Integer, CultureInfo.InvariantCulture);
                        int PolynomialOrder = int.Parse(streamReader.ReadLine(), NumberStyles.Integer, CultureInfo.InvariantCulture);

                        // ⛔ (`AMBER269`, 02.11.2026) СТЕПЕНЬ ВЫШЕ ЧЕТВЁРТОЙ — ЦЕЛИКОМ. Здесь
                        //    стоял отказ `ERRUnsupportedCalibrationOrder` («такое количество
                        //    точек калибровки не поддерживается»): `ChannelToEnergy` тогда
                        //    такую степень не считал. Теперь считает, и годность судит
                        //    `CheckCalibration` ниже — теми же условиями, что у степеней 1…4.
                        double[] coefficients = new double[PolynomialOrder + 1];

                        for (int i = 0; i < coefficients.Length; i++)
                        {
                            coefficients[i] = XmlConvert.ToDouble(streamReader.ReadLine().Replace(',', '.'));
                        }

                        // Wipe the old spectrum only now, when the header has been parsed
                        // and channel data is about to be read.
                        energySpectrum.Initialize();
                        // Initialize() zeroes MeasurementTime among everything else, so the
                        // time has to be applied AFTER the wipe. It used to be assigned right
                        // where it is read (above), which was correct only while Initialize()
                        // still ran before the parse; moving the wipe down left every imported
                        // Atom Spectra spectrum with MeasurementTime = 0, and the chart divides
                        // by it in cps mode.
                        energySpectrum.MeasurementTime = ElapsedTime;
                        long TotalPulseCount = 0;
                        for (int i = 0; i < energySpectrum.Spectrum.Length; i++)
                        {
                            energySpectrum.Spectrum[i] = XmlConvert.ToInt32(streamReader.ReadLine());
                            TotalPulseCount += energySpectrum.Spectrum[i];
                        }
                        energySpectrum.TotalPulseCount = TotalPulseCount;
                        energySpectrum.ValidPulseCount = TotalPulseCount;

                        streamReader.Close();

                        PolynomialEnergyCalibration energyCalibration = (PolynomialEnergyCalibration)energySpectrum.EnergyCalibration;
                        energyCalibration.PolynomialOrder = PolynomialOrder;
                        energyCalibration.Coefficients = new double[PolynomialOrder + 1];
                        for (int i = 0; i < coefficients.Length; i++)
                        {
                            energyCalibration.Coefficients[i] = coefficients[i];
                        }

                        if (!energyCalibration.CheckCalibration(channels: energySpectrum.NumberOfChannels))
                        {
                            // ⛔ (`AMBER269`, 02.11.2026) НЕГОДНАЯ ШКАЛА — ОБЫЧНЫМ ОКНОМ
                            //    ПРАВКИ, как у двери N42 и у «Открыть»: «было → станет»
                            //    (`RepairQuestion`), «Да» ставит ровно то, что сказано
                            //    (`CheckDocument` с правкой). Прежде здесь было окно «функция
                            //    калибровки должна монотонно возрастать», и спектр оставался
                            //    в документе с негодной шкалой: проверка `CheckDocument`
                            //    этой двери стоит ДО чтения файла и шкалу файла не видела.
                            //    Без окон — тот же отказ, что прежде: вопрос задать некому
                            //    (`AppUi.AskYesNo` бросает с текстом вопроса), и считать по
                            //    такому спектру нельзя.
                            string repair = RepairQuestion(doc.ResultDataFile, filePath);
                            if (!AppUi.AskYesNo(repair, Resources.ResetCalibrationQuestion))
                            {
                                Cursor.Current = Cursors.Default;
                                return false;
                            }
                            this.CheckDocument(doc.ResultDataFile, doCorrections: true);
                            doc.Dirty = true;
                        }

                    }
                }
                // `A240` (полоса F66, 06.09.2026): ЧИТАТЕЛЬ ПРИЧИНЫ у третьей
                //   двери импорта. `CheckDocument` выше уже пробовал построить
                //   кривую разрешения и, если не построил, положил причину в
                //   `fwhmRefusals`; без этой строки причина оставалась в поле, а
                //   человек — без слова. Соглашение дверей (`A160`/`A175`) требует
                //   ОДНОГО голоса на все двери импорта: `ImportDocumentN42` и
                //   `ImportDocumentSpecUtils` говорят тем же методом.
                //   Место — КОНЕЦ импорта, а не сразу за `CheckDocument`: у этой
                //   двери отсчёты читаются ПОСЛЕ проверки, и голос на импорте,
                //   который тут же оборвётся, был бы про документ, которого нет.
                //   Состояние кривой чтение отсчётов не меняет.
                this.ReportMissingFwhmCalibration(doc, filePath);
                // `AMBER167`/`A207`: тот же голос, что у дверей N42 и SpecUtils.
                if (!atomStartKnown)
                {
                    AppUi.Report(string.Format(CultureInfo.InvariantCulture, Resources.ERRMissingStartDateTime, 1),
                                 "", MessageBoxIcon.None);
                }
                Cursor.Current = Cursors.Default;
                return true;
            }
            catch (Exception ex)
            {
                // ОТКАЗ без окон: чтение отсчётов оборвалось на полпути —
                // спектр в документе неполон, а метод пустой.
                string text = string.Format(Resources.ERRFileOpenFailure, filePath, Detail(ex));
                if (!AppUi.HasWindows)
                {
                    throw new InvalidOperationException(
                        "BecqMoni: импорт Atom Spectra оборвался (" + AppUi.Where(filePath)
                        + "): " + Detail(ex) + ". Спектр в документе неполон.", ex);
                }
                AppUi.Report(text, Resources.ErrorDialogTitle, MessageBoxIcon.Error); // П319 Н6: отказ — с заголовком
                return false;
            }
        }

        public Type GetN42Type(string filename)
        {
            // ⛔ П146 (24.09.2026): ПОТОК ЗАКРЫВАЕТСЯ. Здесь стоял голый
            //    `File.OpenRead` без `using`, и файл оставался открытым до сборки
            //    мусора: сразу после импорта N42 его нельзя было ни удалить, ни
            //    перезаписать (замер `ImportConventionProbeP146 --lock=`: `File.Delete`
            //    сразу после `GetN42Type` — IOException до правки, удалён после).
            string rootName;
            string ns;
            using (FileStream stream = File.OpenRead(filename))
            using (XmlReader reader = XmlReader.Create(stream))
            {
                reader.MoveToContent();
                rootName = reader.LocalName;
                ns = reader.NamespaceURI;
            }

            if (rootName == "RadiologicalInstrumentData")
            {
                return typeof(RadiologicalInstrumentData);
            } else if (rootName == "RadInstrumentData")
            {
                return typeof(RadInstrumentData);
            } else if (rootName == "N42InstrumentData")
            {
                return typeof(N42InstrumentData);
            }

            // Not found
            else
            {
                throw new InvalidOperationException($"Unknown root element in N42 format: {rootName}, namespace: {ns}");
            }
        }

        /// <summary>
        /// ⛔ `AMBER86` (П146, 24.09.2026): ЯВЛЯЕТСЯ ЛИ ФАЙЛ N42 — по корневому
        /// элементу, тем же признаком, что `GetN42Type`, но без броска: двери
        /// SpecUtils нужно знать, чьё соглашение о номере канала у полинома
        /// файла. Не XML, битый XML, DTD, другой корень — «не N42».
        /// </summary>
        /// <summary>
        /// ⛔ `AMBER113` (П170, 28.09.2026): CSV записан SpecUtils/InterSpec — первая
        /// непустая строка ровно «Energy, Data» (так её пишет
        /// `Measurement::write_csv`, SpecFile_csv.cpp; за ней — «нижний край, отсчёты»).
        /// Не читается, другая шапка, не CSV — «нет».
        /// </summary>
        internal static bool IsSpecUtilsCsv(string filename)
        {
            if (!string.Equals(Path.GetExtension(filename), ".csv", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            try
            {
                using (StreamReader reader = new StreamReader(filename, Encoding.UTF8, true))
                {
                    string line;
                    for (int i = 0; i < 16 && (line = reader.ReadLine()) != null; i++)
                    {
                        if (line.Trim().Length == 0)
                        {
                            continue;
                        }
                        return string.Equals(line.Trim(), "Energy, Data", StringComparison.Ordinal);
                    }
                }
            }
            catch (Exception)
            {
            }
            return false;
        }

        internal static bool IsN42File(string filename)
        {
            try
            {
                using (FileStream stream = File.OpenRead(filename))
                using (XmlReader reader = XmlReader.Create(stream))
                {
                    reader.MoveToContent();
                    string rootName = reader.LocalName;
                    return rootName == "RadInstrumentData"
                        || rootName == "N42InstrumentData"
                        || rootName == "RadiologicalInstrumentData";
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        public void ImportDocumentN42(DocEnergySpectrum doc, string filename)
        {
            ImportReplacing(doc, () => ImportDocumentN42Core(doc, filename));
        }

        bool ImportDocumentN42Core(DocEnergySpectrum doc, string filename)
        {

            EnergySpectrum energySpectrum = doc.ActiveResultData.EnergySpectrum;

            bool importWithEmtyConfig = GlobalConfigManager.GetInstance().GlobalConfig.ImportSpectrumWithEmptyConfig;

            try
            {
                Cursor.Current = Cursors.WaitCursor;

                Type n42Type = GetN42Type(filename);
                XmlSerializer ser = new XmlSerializer(n42Type);
                Util util = new Util();

                // Wipe the current spectrum only AFTER deserialization has succeeded.
                // Initialize() used to run before Deserialize, so a file with a recognized
                // root element but a broken body zeroed the open document before throwing.
                if (n42Type == typeof(RadInstrumentData))
                {
                    //Add DHS namespace for Interspec compatibility
                    XmlDocument xmldoc = new XmlDocument();
                    XmlReaderSettings settings = new XmlReaderSettings { NameTable = new NameTable() };
                    XmlNamespaceManager xmlns = new XmlNamespaceManager(settings.NameTable);
                    xmlns.AddNamespace("DHS", "http://www.w3.org/2001/XMLSchema-instance");
                    xmlns.AddNamespace("H3D", "http://hz/XMLSchema-instance");
                    XmlParserContext context = new XmlParserContext(null, xmlns, "", XmlSpace.Default);
                    //Add DHS namespace for Interspec compatibility

                    RadInstrumentData n42object = new RadInstrumentData();
                    using (XmlReader reader = XmlReader.Create(filename, settings, context))
                    {
                        n42object = (RadInstrumentData)ser.Deserialize(reader);
                    }
                    int fileChannels2012 = ChannelsOrZero(() => util.N42_2012_getChannels(n42object));
                    ResultData template = doc.ActiveResultData;
                    if ((importWithEmtyConfig && fileChannels2012 > 0) || this.ResetForChannelMismatch(doc, fileChannels2012))
                    {
                        template = NewResultDataLike(template);
                        this.ResetSpectrumConfig(template, fileChannels2012);
                    }
                    ResultDataFile prepared = util.ReadN42Spectra(n42object, filename, template);
                    bool corrected = !this.CheckDocument(prepared);
                    if (corrected)
                    {
                        string text = RepairQuestion(prepared, filename);
                        if (!AppUi.AskYesNo(text, Resources.ResetCalibrationQuestion))
                            return false;
                        this.CheckDocument(prepared, doCorrections: true);
                    }
                    Util.CommitN42Spectra(doc, filename, prepared);
                    if (corrected)
                        doc.Dirty = true;
                } else if (n42Type == typeof(RadiologicalInstrumentData))
                {
                    RadiologicalInstrumentData n42object = new RadiologicalInstrumentData();
                    using (XmlReader reader = XmlReader.Create(filename))
                    {
                        n42object = (RadiologicalInstrumentData)ser.Deserialize(reader);
                    }
                    energySpectrum.Initialize();
                    // (П319) то же правило, что у 2012 выше: каналы — один раз и через ChannelsOrZero.
                    int fileChannelsRad = ChannelsOrZero(() => n42object.MeasurementGroup.Measurement.Spectrum.ChannelData.NumberOfChannels);
                    if ((importWithEmtyConfig && fileChannelsRad > 0) || this.ResetForChannelMismatch(doc, fileChannelsRad))
                    {
                        this.ResetSpectrumConfig(doc.ActiveResultData, fileChannelsRad);
                    }
                    util.ImportFromN42(n42object, doc, filename);
                } else if (n42Type == typeof(N42InstrumentData))
                {
                    N42InstrumentData n42object = new N42InstrumentData();
                    using (XmlReader reader = XmlReader.Create(filename))
                    {
                        n42object = (N42InstrumentData)ser.Deserialize(reader);
                    }
                    Util.ValidateN42_2006Fields(n42object);
                    energySpectrum.Initialize();
                    // (П319) то же правило, что у 2012 выше: каналы — один раз и через ChannelsOrZero.
                    int fileChannels2006 = ChannelsOrZero(() => util.N42_2006_getChannels(n42object));
                    if ((importWithEmtyConfig && fileChannels2006 > 0) || this.ResetForChannelMismatch(doc, fileChannels2006))
                    {
                        this.ResetSpectrumConfig(doc.ActiveResultData, fileChannels2006);
                    }
                    util.ImportFromN42(n42object, doc, filename);
                }


                if (n42Type != typeof(RadInstrumentData) && !this.CheckDocument(doc.ResultDataFile))
                {
                    string text = RepairQuestion(doc.ResultDataFile, filename);
                    // Дверь та же (AppUi.AskYesNo): без окон отвечать некому.
                    if (!AppUi.AskYesNo(text, Resources.ResetCalibrationQuestion)) return false;
                    this.CheckDocument(doc.ResultDataFile, doCorrections: true);
                    doc.Dirty = true;
                }

                // `A234`: та же дверь, что у импорта через SpecUtils — одна на обе.
                this.ReportMissingFwhmCalibration(doc, filename);
                return true;
            }
            catch (Exception ex)
            {
                // ⛔ ОТКАЗ без окон: разбор N42 оборвался, метод пустой, документ
                //    остался с тем, что успело прочитаться.
                //
                // ⛔ ЧТО ИМЕННО ОСТАЁТСЯ — ИЗМЕРЕНО, А НЕ ПРЕДПОЛОЖЕНО (05.09.2026).
                //    Выше по этому же методу вызывается energySpectrum.Initialize()
                //    ДО разбора тела файла, то есть открытый документ уже стёрт; а
                //    два разбора из трёх (RadiologicalInstrumentData и спецификация
                //    2006 года) пишут прочитанное ПРЯМО в doc.ActiveResultData, а не
                //    в свой ResultData. Поэтому отказ оставлял в документе числа
                //    ОТКАЗАВШЕГО файла, и снаружи это неотличимо от удачного импорта:
                //    вход case23_rad_declared давал после отказа «кан 9000, сумма
                //    253», вход case29_2006_nocoeff — «кан 64, сумма 253, изм 300,
                //    живое 295» при шкале y = x.
                //
                //    Обе эти половины закрыты в N42\Util.cs переносом проверок ПЕРЕД
                //    первой записью в документ. ⚠ ЧЕСТНО, ОСТАТОК ЕСТЬ: отказ
                //    CheckCalibration и разбор даты у обоих этих путей по-прежнему
                //    случаются ПОСЛЕ перезаписи, и вычистить их без разбора в
                //    отдельный документ с обменом по успеху нельзя. Остаток вынесен
                //    отдельной строкой реестра, а не оставлен этим замечанием.
                string text = string.Format(Resources.ERRFileOpenFailure, filename, Detail(ex));
                if (!AppUi.HasWindows)
                {
                    throw new InvalidOperationException(
                        "BecqMoni: импорт N42 оборвался (" + AppUi.Where(filename)
                        + "): " + Detail(ex), ex);
                }
                AppUi.Report(text, Resources.ErrorDialogTitle, MessageBoxIcon.Error); // П319 Н6: отказ — с заголовком
                return false;
            }
            finally
            {
                Cursor.Current = Cursors.Default;
            }
        }

        public void ExportDocumentAtomSpectra(DocEnergySpectrum doc)
        {
            SaveFileDialog saveFileDialog = new SaveFileDialog();
            saveFileDialog.Title = Resources.AtomSpectraExportDialogTitle;
            saveFileDialog.Filter = Resources.AtomSpectraFileFilter;
            saveFileDialog.FilterIndex = 1;
            saveFileDialog.RestoreDirectory = true;
            saveFileDialog.FileName = doc.Text.Trim(new char[] { '*', ' ' }) + ".txt";
            if (saveFileDialog.ShowDialog() != DialogResult.OK)
            {
                return;
            }
            Cursor.Current = Cursors.WaitCursor;
            string fileName = saveFileDialog.FileName;
            try
            {
                this.WriteAtomSpectraFile(doc, fileName);
            } catch (Exception ex)
            {
                // ОТКАЗ без окон: файла на диске НЕТ, а метод пустой — снаружи
                // экспорт выглядит состоявшимся. Оснастка, которая потом читает
                // этот файл, получит либо старый, либо ничего.
                if (!AppUi.HasWindows)
                {
                    throw new InvalidOperationException(
                        "BecqMoni: экспорт Atom Spectra не записан (" + AppUi.Where(fileName)
                        + "): " + ex.Message, ex);
                }
                AppUi.Report(string.Format(Resources.ERRFileSaveFailure, fileName, ex.Message), Resources.ErrorDialogTitle, MessageBoxIcon.Error); // П319 Н6: отказ — с заголовком
            }
            Cursor.Current = Cursors.Default;
        }

        /// <summary>
        /// ⛔ (П263, 14.10.2026) ЗАПИСЬ ФАЙЛА ЭКСПОРТА — АТОМАРНАЯ, КАК У «СОХРАНИТЬ».
        /// Прежде здесь стоял <c>new StreamWriter(имя)</c>: он ОБРЕЗАЕТ файл до нуля
        /// при открытии, и отказ посреди записи (полный диск, отвалившаяся сетевая
        /// папка, исключение на данных) оставлял на месте прежнего файла обрезок —
        /// человек, экспортировавший поверх своего файла, терял его. Теперь — тот
        /// же <see cref="Utils.AtomicFileWriter"/>, что у сохранения спектра и у
        /// экспорта N42: прежний файл остаётся целым, пока новый не дописан.
        /// Байты файла — прежние: UTF-8 без BOM, как у <c>StreamWriter(имя)</c>.
        /// Метод без диалога нарочно: его зовёт и пункт меню (через
        /// <see cref="ExportDocumentAtomSpectra"/>), и проба
        /// (<c>SpectrumFilesProbeP263</c>), которой нажимать диалог некому.
        /// Отказ — исключением.
        /// </summary>
        public void WriteAtomSpectraFile(DocEnergySpectrum doc, string fileName)
        {
            RequireReliableLiveTime(doc.ActiveResultData.EnergySpectrum);
            EnergySpectrum energySpectrum = doc.ActiveResultData.EnergySpectrum;
            SampleInfoData info = doc.ActiveResultData.SampleInfo;
            PolynomialEnergyCalibration polynomialEnergyCalibration = (PolynomialEnergyCalibration)energySpectrum.EnergyCalibration;
            Utils.AtomicFileWriter.Write(fileName, stream =>
            {
                // leaveOpen: поток закрывает AtomicFileWriter — после Flush(true).
                using (var writer = new System.IO.StreamWriter(stream, new UTF8Encoding(false), 4096, true))
                {
                    //FORMAT: 3
                    writer.WriteLine("FORMAT: 3");
                    //2022.02.04 14:21:15 +0300 Counts: 41129508, ~cps: 227.430, Time: 180845.00 s, Coord: 55°40'56.189" N 37°35'40.792" E at 2022.02.04 14:20:47 +0300
                    // ⛔ ВСЁ, ЧТО УХОДИТ В ФАЙЛ, — ИНВАРИАНТНОЙ КУЛЬТУРОЙ (`A242`).
                    // Прежде здесь печаталась культура потока, и файл выходил с
                    // точкой лишь потому, что `MainForm` подменяет разделитель
                    // клоном культуры СВОЕМУ потоку. Свой же импорт этих файлов
                    // (`ImportDocumentAtomSpectra` выше) разбирает `XmlConvert`,
                    // то есть ИНВАРИАНТОМ всегда, — и стоило экспорту уехать на
                    // поток без подмены, как записанное «227,430» перестало бы
                    // читаться собственным импортом. Половина правки тут опаснее
                    // целой, поэтому обе стороны сведены к точке разом.
                    // ⛔ `AMBER201` Р1: время — местное мгновение этого ПК.
                    //    Прежде стояло info.Time.ToLocalTime(), а оно время БЕЗ
                    //    пояса (Unspecified: импорт SpecUtils, GBS) считает UTC и
                    //    сдвигало шапку на пояс (+3 ч на этой машине), тогда как
                    //    число эпохи ниже (ToUniversalTime) считало то же время
                    //    местным — две строки одного файла расходились.
                    DateTime localStart = ToLocalInstant(info.Time);
                    string title = localStart.ToString("yyyy.MM.dd HH:mm:ss zzzz",
                                                       CultureInfo.InvariantCulture);
                    title += " Counts: " + energySpectrum.TotalPulseCount.ToString(CultureInfo.InvariantCulture);
                    // (`AMBER35`, 15.09.2026) «~cps» — по знаменателю разбора
                    // (`EffectiveLiveTime`: живое, если задано, иначе полное);
                    // «Time:» и строка времени ниже — ПОЛНОЕ время, это подпись
                    // формата, а не знаменатель, и свой импорт читает её как есть.
                    title += ", ~cps: " + (energySpectrum.TotalPulseCount / energySpectrum.EffectiveLiveTime).ToString("f3", CultureInfo.InvariantCulture);
                    title += ", Time: " + energySpectrum.MeasurementTime.ToString(CultureInfo.InvariantCulture) + " s";
                    writer.WriteLine(title);
                    //1643973675060 Measurement time
                    // `AMBER201` Р1: «времени нет» (ResultData.UnknownStartTime)
                    //   пишется нулём — так его и узнаёт свой импорт (голос `A207`).
                    //   Прежде эпоха без пояса уходила как местная полночь
                    //   1970-01-01, то есть −10800000 на этой машине, и импорт
                    //   принимал её за настоящую дату молча.
                    double miliseconds = info.Time == ResultData.UnknownStartTime
                        ? 0.0
                        : localStart.ToUniversalTime().Subtract(new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
                    writer.WriteLine(Math.Round(miliseconds).ToString(CultureInfo.InvariantCulture));
                    //1643973647530 GPS taken time
                    writer.WriteLine("0");
                    //55.682275
                    writer.WriteLine("0");
                    //37.594665
                    writer.WriteLine("0");
                    //Am241
                    writer.WriteLine(doc.Text.Trim(new char[] { '*', ' ' }));
                    //Device info
                    string deviceName = "UNKNOWN";
                    if (doc.ActiveResultData.DeviceConfig != null && !string.IsNullOrWhiteSpace(doc.ActiveResultData.DeviceConfig.Name))
                    {
                        deviceName = doc.ActiveResultData.DeviceConfig.Name;
                    } 
                    writer.WriteLine("BECQMONI: {0}", deviceName);
                    //180845.000000
                    writer.WriteLine(energySpectrum.MeasurementTime.ToString(CultureInfo.InvariantCulture));
                    //8192
                    writer.WriteLine(energySpectrum.NumberOfChannels.ToString(CultureInfo.InvariantCulture));
                    //4
                    writer.WriteLine(polynomialEnergyCalibration.PolynomialOrder.ToString(CultureInfo.InvariantCulture));
                    //Write coefficients
                    for (int i = 0; i <= polynomialEnergyCalibration.PolynomialOrder; i++)
                    {
                        // ⛔ КОЭФФИЦИЕНТЫ КАЛИБРОВКИ — самое дорогое число этого
                        // файла: с запятой вместо точки шкала энергий уезжает
                        // целиком, а отказа не будет ни при записи, ни при
                        // чтении (`A242`).
                        writer.WriteLine(polynomialEnergyCalibration.Coefficients[i].ToString(CultureInfo.InvariantCulture));
                    }
                    //Write Channels
                    for (int i = 0; i < energySpectrum.NumberOfChannels; i++)
                    {
                        writer.WriteLine(energySpectrum.Spectrum[i].ToString(CultureInfo.InvariantCulture));
                    }
                    writer.Flush();
                }
            });
        }

        /// <summary>
        /// Предупреждение о том, ЧЕГО файл N42 не понесёт (`AMBER14`, решение
        /// Amber 10.09.2026 вопросником: «Предупреждать при вывозе»; формат
        /// своим элементом НЕ расширяется).
        ///
        /// ⛔ Теряется не «кривая», а ЧЕТЫРЕ возможности разом, и предупреждение
        /// обязано называть их. Через <see cref="ResultData.Efficiency"/> в
        /// программу приходят не только точки эффективности, но и
        /// <c>Geometry</c>, и привязка к матрице отклика
        /// (<c>FsaAnalysisSession.MatrixFileStamp(resultData.Efficiency)</c>),
        /// поэтому экспортированный и импортированный В НОВЫЙ ДОКУМЕНТ файл остаётся без
        /// активности выделения, без активности зон, без полноспектрального
        /// разбора (гейт геометрии <c>FsaAnalyzer.RequireGeometry</c> без кривой
        /// с геометрией отказывает) и без нормировки по эффективности
        /// (<c>IsNormalizeByEfficiencyAvailable</c>).
        ///
        /// ⛔ НЕ ПУТАТЬ с ~~<c>A260</c>~~: при импорте в СУЩЕСТВУЮЩИЙ документ
        /// кривая документа СОХРАНЯЕТСЯ — это отдельное решение Amber, и его
        /// судит <c>N42RoundTripProbe</c>. Здесь речь о том, что несёт САМ ФАЙЛ.
        ///
        /// ⚠ Измерено 10.09.2026: во всех двенадцати файлах
        /// <c>BecquerelMonitor/N42/</c> слово <c>Efficiency</c> не встречается
        /// НИ РАЗУ (положительный контроль того же скана —
        /// <c>EnergyCalibration</c>, 57 совпадений), то есть терять нечему
        /// только тому документу, у которого кривой и нет.
        ///
        /// ⛔ П284 (14.10.2026): ТЕКСТ НАЗЫВАЕТ ВСЕ ПОТЕРИ, А НЕ ТОЛЬКО КРИВУЮ.
        /// Решение Amber 14.10.2026 вопросником, дословно: «Производитель по
        /// прибору + назвать потери (Рекомендую)» — «в предупреждении
        /// MSGN42ExportLosesEfficiency перечислить, что не уходит в N42». Список
        /// снят с кода писателя (<see cref="BecquerelMonitor.N42.Util.ExportToN42"/>
        /// против членов <see cref="ResultData"/>, которые пишет «Сохранить»):
        /// кроме кривой с геометрией и матрицей, в файл не уходят калибровка
        /// разрешения, привязка к конфигурации прибора (уходит только её имя) с
        /// серийным номером прибора и информация об образце — имя, место и дата
        /// отбора, вес, объём, заметки. Не названы нарочно (импорт восстанавливает
        /// их из того, что уходит): конец набора (= начало + полное время), уставка
        /// времени (= полное время), число годных импульсов (= всех), сам фон
        /// (уходит спектром, теряется лишь имя его файла).
        ///
        /// ⛔ УСЛОВИЕ ПОКАЗА — ПРЕЖНЕЕ: ЕСТЬ КРИВАЯ ЭФФЕКТИВНОСТИ. Решение Amber
        /// 14.10.2026 вопросником, дословно: «Как раньше — только при кривой».
        /// Первая редакция П284 говорила при ЛЮБОЙ потере — и, поскольку калибровку
        /// разрешения открытие достраивает каждому спектру, окно вставало при каждом
        /// экспорте (замер: 794 документа из 794 против прежних 110). Перечень потерь
        /// остался полным, а говорит он там же, где и прежде.
        ///
        /// Возвращает <c>null</c>, когда ни у одного спектра документа кривой нет.
        /// Метод отдельный и без окон нарочно — иначе положительный контроль
        /// («с кривой — говорит, без кривой — молчит») пришлось бы снимать нажатием
        /// на окно, а окна пробе нажимать некому.
        /// </summary>
        public static string N42ExportWarning(ResultDataFile resultDataFile)
        {
            if (resultDataFile == null || resultDataFile.ResultDataList == null)
            {
                return null;
            }

            int total = resultDataFile.ResultDataList.Count;
            int withCurve = 0;
            for (int i = 0; i < total; i++)
            {
                ResultData data = resultDataFile.ResultDataList[i];
                if (data != null && data.Efficiency != null)
                {
                    withCurve++;
                }
            }

            if (withCurve == 0)
            {
                return null;
            }

            // Числа печатаются инвариантной культурой — правило Amber
            // 05.09.2026 о разделителе; группировки разрядов нет.
            return string.Format(CultureInfo.InvariantCulture,
                                 Resources.MSGN42ExportLosesEfficiency,
                                 withCurve, total);
        }

        public void ExportDocumentN42(DocEnergySpectrum doc)
        {
            // Предупреждение ДО выбора файла: человек, узнавший о потере, ещё
            // может отказаться от экспорта в диалоге сохранения. После записи
            // предупреждать было бы поздно.
            string efficiencyWarning = DocumentManager.N42ExportWarning(
                doc != null ? doc.ResultDataFile : null);
            if (efficiencyWarning != null)
            {
                // (П319, П312 Н6/Н13) заголовок — тот же, что у окна сохранения N42,
                // значок — предупреждение: прежде окно шло с пустой строкой заголовка.
                AppUi.Report(efficiencyWarning, Resources.N42ExportDialogTitle, MessageBoxIcon.Warning);
            }

            SaveFileDialog saveFileDialog = new SaveFileDialog();
            saveFileDialog.Title = Resources.N42ExportDialogTitle;
            saveFileDialog.Filter = Resources.N42FileFilter;
            saveFileDialog.FilterIndex = 1;
            saveFileDialog.RestoreDirectory = true;
            saveFileDialog.FileName = doc.Text.Trim(new char[] { '*', ' ' }) + ".N42";
            if (saveFileDialog.ShowDialog() != DialogResult.OK)
            {
                return;
            }
            Cursor.Current = Cursors.WaitCursor;
            string fileName = saveFileDialog.FileName;
            try
            {
                this.WriteN42File(doc, fileName);
            }
            catch (Exception ex)
            {
                // ОТКАЗ без окон — та же беда, что и у экспорта Atom Spectra:
                // файла нет, а метод пустой.
                if (!AppUi.HasWindows)
                {
                    throw new InvalidOperationException(
                        "BecqMoni: экспорт N42 не записан (" + AppUi.Where(fileName)
                        + "): " + ex.Message, ex);
                }
                AppUi.Report(string.Format(Resources.ERRFileSaveFailure, fileName, ex.Message), Resources.ErrorDialogTitle, MessageBoxIcon.Error); // П319 Н6: отказ — с заголовком
            }
            Cursor.Current = Cursors.Default;
        }

        /// <summary>
        /// (П263, 14.10.2026) Запись файла N42 без диалога — тело прежнего
        /// <see cref="ExportDocumentN42"/>, вынесенное дословно, чтобы круг
        /// «экспорт → импорт» мерился пробой (<c>SpectrumFilesProbeP263</c>)
        /// ТЕМ ЖЕ путём, каким пишет пункт меню. Отказ — исключением.
        /// </summary>
        public void WriteN42File(DocEnergySpectrum doc, string fileName)
        {
            foreach (var result in doc.ResultDataFile.ResultDataList)
            {
                RequireReliableLiveTime(result.EnergySpectrum);
                RequireReliableLiveTime(result.BackgroundEnergySpectrum);
            }
            Util util = new Util();
            RadInstrumentData radN42Object = util.ExportToN42(doc);
            XmlSerializer xmlSerializer = new XmlSerializer(typeof(RadInstrumentData));

            Utils.AtomicFileWriter.Write(fileName, fileStream =>
            {
                using (XmlWriter writer = XmlWriter.Create(fileStream, xmlSettings))
                {
                    xmlSerializer.Serialize(writer, radN42Object);
                    writer.Flush();
                }
            });
        }

        // Token: 0x06000272 RID: 626 RVA: 0x00009FD4 File Offset: 0x000081D4
        public void CloseDocument(DocEnergySpectrum doc)
        {
            foreach (ResultData result in doc.ResultDataFile.ResultDataList)
            {
                if (result.ResultDataStatus.AudioStartCleanupPending && !result.MeasurementController.TryStopRecording(true))
                {
                    return;
                }
            }
            this.documentList.Remove(doc);
            doc.Close();
            doc.Dispose();
        }

        static string CsvExposureMarker(EnergySpectrum spectrum)
        {
            if (!spectrum.HasUnreliableLiveTime) return "";
            var status = spectrum.Exposure.Status;
            if (status != LiveTimeStatus.Saturated && status != LiveTimeStatus.Pending)
                status = LiveTimeStatus.Invalid;
            return " [LiveTimeUnreliable] [LiveTimeStatus=" + status + "]";
        }

        static LiveTimeStatus? CsvExposureStatus(string header)
        {
            if (header == null || !header.Contains("[LiveTimeUnreliable]")) return null;
            if (header.Contains("[LiveTimeStatus=Saturated]")) return LiveTimeStatus.Saturated;
            if (header.Contains("[LiveTimeStatus=Pending]")) return LiveTimeStatus.Pending;
            return LiveTimeStatus.Invalid;
        }

        // Форматы без признака отказа Live Time не могут безопасно передать такой спектр.
        internal static void RequireReliableLiveTime(EnergySpectrum spectrum)
        {
            if (spectrum != null && spectrum.HasUnreliableLiveTime)
                throw new InvalidOperationException(Resources.LiveTimeUnreliable);
        }

        static bool CanSaveAfterDeviceStop(DocEnergySpectrum doc)
        {
            string message;
            if (doc.ResultDataFile.ResultDataList.Any(r => r.ResultDataStatus.AudioStopRequestedAt.HasValue))
            {
                message = Resources.ERRAudioStopPending;
            }
            else if (doc.ResultDataFile.ResultDataList.Any(r => r.MeasurementController?.DeferredStopPending == true))
            {
                message = Resources.ERRAmplitudaSerialSaveWhileStopping;
            }
            else
            {
                return true;
            }
            if (!AppUi.HasWindows)
            {
                throw new InvalidOperationException(message);
            }

            AppUi.Report(message, Resources.ErrorDialogTitle, MessageBoxIcon.Error);
            return false;
        }

        internal void SaveAfterMeasurementStop(DocEnergySpectrum doc, bool requested)
        {
            doc.SaveAfterPendingMeasurements |= requested;
            if (!doc.SaveAfterPendingMeasurements || doc.ResultDataFile.ResultDataList.Any(r =>
                r.MeasurementController?.DeferredStopPending == true || r.ResultDataStatus.AudioStopRequestedAt.HasValue))
            {
                return;
            }
            doc.SaveAfterPendingMeasurements = false;
            this.SaveDocument(doc);
        }

        // Token: 0x06000273 RID: 627 RVA: 0x00009FF4 File Offset: 0x000081F4
        public bool SaveDocument(DocEnergySpectrum doc)
        {
            if (!CanSaveAfterDeviceStop(doc))
            {
                return false;
            }

            ResultDataFile resultDataFile = doc.ResultDataFile;
            Cursor.Current = Cursors.WaitCursor;
            try
            {
                XmlSerializer xmlSerializer = new XmlSerializer(typeof(ResultDataFile));

                // Atomic save: the old FileMode.Create truncated the target before
                // serialization, so any error destroyed the last good spectrum file.
                Utils.AtomicFileWriter.Write(doc.Filename, fileStream =>
                {
                    using (XmlWriter writer = XmlWriter.Create(fileStream, xmlSettings))
                    {
                        xmlSerializer.Serialize(writer, resultDataFile);
                        writer.Flush();
                    }
                });
            }
            catch (Exception ex)
            {
                // ОТКАЗ без окон: спектр НЕ записан. `false` возвращается и
                // сейчас, но читают его не все — `DCControlPanel` (автосохранение),
                // `MeasurementController` и кнопка сохранения в самом документе
                // зовут этот метод как пустой. Молчаливая потеря записи — та же
                // беда, что и молчаливое чтение не того файла.
                if (!AppUi.HasWindows)
                {
                    throw new InvalidOperationException(
                        "BecqMoni: спектр НЕ записан (" + AppUi.Where(doc.Filename)
                        + "): " + ex.Message, ex);
                }
                AppUi.Report(string.Format(Resources.ERRFileSaveFailure, doc.Filename, ex.Message), Resources.ErrorDialogTitle, MessageBoxIcon.Error); // П319 Н6: отказ — с заголовком
                return false;
            }
            finally
            {
                Cursor.Current = Cursors.Default;
            }
            // Выбранная кривая уехала в файл — теперь родная для спектра именно
            // она. Без этого строка «из файла» в списке продолжала бы называть
            // прежнюю, которой в файле уже нет, и «вернуться к родной» вернуло
            // бы не то, что лежит на диске.
            this.PrepareEfficiency(resultDataFile);
            // (`AMBER271`) κ, которую файл унёс, — теперь своя у спектра: экран и
            // диск не расходятся при последующей правке κ в окне прибора.
            foreach (ResultData written in resultDataFile.ResultDataList)
            {
                written.KeepWrittenTractCurvature();
                // (`AMBER269`) Так же и кривая FWHM: записанная в файл — своя у
                // спектра, и смена прибора в панели её больше не перестраивает.
                this.fwhmStandIns.Remove(written);
            }
            // A document stays dirty if ANY of its spectra is still recording,
            // not only the active one.
            doc.Dirty = resultDataFile.ResultDataList.Any(rd => rd.ResultDataStatus.Recording);
            return true;
        }

        // Token: 0x06000274 RID: 628 RVA: 0x0000A0A4 File Offset: 0x000082A4
        public bool SaveDocumentWithName(DocEnergySpectrum doc)
        {
            if (!CanSaveAfterDeviceStop(doc))
            {
                return false;
            }

            SaveFileDialog saveFileDialog = new SaveFileDialog();
            saveFileDialog.Title = Resources.SaveFileDialogTitle;
            saveFileDialog.Filter = Resources.SpectrumFileFilter;
            saveFileDialog.FilterIndex = 1;
            saveFileDialog.RestoreDirectory = true;
            if (doc.Filename.Length > 1)
            {
                saveFileDialog.FileName = doc.Filename;

            }
            if (saveFileDialog.ShowDialog() != DialogResult.OK)
            {
                return false;
            }
            string fileName = saveFileDialog.FileName;
            foreach (DocEnergySpectrum docEnergySpectrum in this.documentList)
            {
                if (docEnergySpectrum.IsNamed && docEnergySpectrum.Filename == fileName && doc.Filename != fileName)
                {
                    // ОТКАЗ без окон: записи не было. ⚠ Досюда безоконный
                    // запуск не доходит — выше стоит `SaveFileDialog.ShowDialog()`,
                    // и он повиснет раньше; строка написана на тот случай, когда
                    // имя файла станет приходить доводом.
                    if (!AppUi.HasWindows)
                    {
                        throw new InvalidOperationException(
                            "BecqMoni: " + Resources.ERRCannotOverwrite + " "
                            + AppUi.Where(fileName) + " — под этим именем открыт другой документ, "
                            + "запись не состоялась.");
                    }
                    AppUi.Report(Resources.ERRCannotOverwrite, Resources.ErrorDialogTitle, MessageBoxIcon.Exclamation);
                    return false;
                }
            }
            string originalFilename = doc.Filename;
            doc.Filename = fileName;
            if (this.SaveDocument(doc))
            {
                doc.IsNamed = true;
                return true;
            }
            doc.Filename = originalFilename;
            return false;
        }

        /// <summary>
        /// Подставить спектрам прочитанного файла их конфигурацию прибора
        /// (<see cref="MatchDeviceConfig"/>). Возвращает текст о неоднозначности —
        /// какому спектру прибор НЕ назначен, потому что подходят несколько
        /// конфигураций, — или <c>null</c>. Говорит его дверь, один раз на файл
        /// (<see cref="ReportDeviceAmbiguity"/>), после открытия.
        /// </summary>
        // Token: 0x06000275 RID: 629 RVA: 0x0000A19C File Offset: 0x0000839C
        string PrepareDeviceConfig(ResultDataFile resultDataFile)
        {
            DeviceConfigManager deviceConfigManager = DeviceConfigManager.GetInstance();
            List<string> ambiguous = new List<string>();
            for (int k = 0; k < resultDataFile.ResultDataList.Count; k++)
            {
                ResultData resultData = resultDataFile.ResultDataList[k];
                DeviceMatch how;
                List<DeviceConfigInfo> candidates;
                DeviceConfigInfo deviceConfigInfo = AttachDeviceConfig(resultData, deviceConfigManager.DeviceConfigList, out how, out candidates);
                if (deviceConfigInfo == null && resultData.FromWaterfall) resultData.DeviceConfigWiped = true;
                if (deviceConfigInfo == null && how == DeviceMatch.Ambiguous)
                {
                    ambiguous.Add(DescribeDeviceAmbiguity(resultData, k, candidates));
                }
                // (`AMBER269`, полоса a269fix6) прибор не найден — для голоса об условной ширине
                // пиков (ReportFileStandInFwhm, решение Amber «Строить по числам, но сказать»)
                this.devicesNotFound.Remove(resultData);
                if (deviceConfigInfo == null && how == DeviceMatch.None)
                {
                    this.devicesNotFound.Add(resultData, FileStandInMark);
                }
            }
            return ambiguous.Count == 0 ? null : string.Join("\n\n", ambiguous);
        }

        /// <summary>
        /// ⛔ (`AMBER269`, 02.11.2026) ПРИБОР СПЕКТРА ИЗ ФАЙЛА — ОДНО ДВИЖЕНИЕ НА ВСЕХ:
        /// дверь открытия (<see cref="PrepareDeviceConfig"/>), загрузчик оснастки
        /// (<c>EfficiencyCurveIo.LoadResultData</c>) и пробы
        /// (<c>ProbeDeviceConfig.Attach</c>). Прибор ищется
        /// <see cref="MatchDeviceConfig"/> (Guid, затем номер, затем имя); найденный
        /// становится прибором спектра, его настройки поиска пиков — копией у
        /// спектра, пометка сброса снимается. Прежде загрузчик и пробы искали только
        /// по Guid, и экспорт RadiaCode (в ссылке одно имя модели, номер — в
        /// спектре) проба разбирала без прибора, а окно — с прибором: проба ≠ экран.
        /// Не найден — спектр не трогается (<paramref name="how"/> говорит, почему:
        /// <see cref="DeviceMatch.None"/> или <see cref="DeviceMatch.Ambiguous"/> с
        /// кандидатами). Без окон и без голоса — говорит вызывающий.
        /// </summary>
        public static DeviceConfigInfo AttachDeviceConfig(ResultData resultData, IList<DeviceConfigInfo> devices,
                                                          out DeviceMatch how, out List<DeviceConfigInfo> candidates)
        {
            DeviceConfigInfo deviceConfigInfo = MatchDeviceConfig(resultData, devices, out how, out candidates);
            if (deviceConfigInfo == null)
            {
                return null;
            }
            resultData.DeviceConfig = deviceConfigInfo;
            if (how != DeviceMatch.Guid)
            {
                // Найден не по Guid — ссылка спектра становится ссылкой на этот
                // прибор: панель («Применить», выбор фона), список кривых,
                // «Нормировать», окно выбора прибора и правка прибора
                // (`MainForm.ApplyDeviceConfigToDocuments`) узнают прибор
                // спектра по Guid ссылки. В файл она уйдёт при записи — как
                // после выбора прибора в панели руками.
                resultData.DeviceConfigReference = deviceConfigInfo.CreateReference();
            }
            FWHMPeakDetectionMethodConfig simplePeakDetectionMethodConfig = (FWHMPeakDetectionMethodConfig)deviceConfigInfo.PeakDetectionMethodConfig;
            resultData.PeakDetectionMethodConfig = (FWHMPeakDetectionMethodConfig)simplePeakDetectionMethodConfig.Clone();
            // `A260`: прибор у спектра снова есть, и настройки поиска
            //   пиков теперь ЕГО — значит запрет строить умолчание
            //   снимается вместе с пометкой. Иначе спектр, однажды
            //   прошедший сброс, остался бы без кривой навсегда.
            resultData.DeviceConfigWiped = false;
            return deviceConfigInfo;
        }

        /// <summary>
        /// (`AMBER269`) Текст о неоднозначном приборе — спектр <paramref name="index"/>
        /// (с нуля), имя и номер из файла, кандидаты (<see cref="AttachDeviceConfig"/>).
        /// </summary>
        public static string DescribeDeviceAmbiguity(ResultData resultData, int index, IEnumerable<DeviceConfigInfo> candidates)
        {
            string serial = SerialOfSpectrum(resultData);
            return string.Format(Resources.MSGDeviceMatchAmbiguous,
                SpectrumLabel(resultData, index),
                resultData.DeviceConfigReference != null ? resultData.DeviceConfigReference.Name : "",
                serial ?? "—",
                string.Join("; ", (candidates ?? Enumerable.Empty<DeviceConfigInfo>()).Select(c => c.Name)));
        }

        /// <summary>(`AMBER269`) Голос о неоднозначном приборе — один раз на файл.</summary>
        static void ReportDeviceAmbiguity(string text)
        {
            if (!string.IsNullOrEmpty(text))
            {
                AppUi.Report(text, "", MessageBoxIcon.Exclamation);
            }
        }

        /// <summary>Как найден прибор спектра (<see cref="MatchDeviceConfig"/>).</summary>
        public enum DeviceMatch
        {
            None,
            Guid,
            Serial,
            Name,
            Ambiguous
        }

        /// <summary>
        /// ⛔ (`AMBER269`, дефект 1, 01.11.2026) КАКАЯ КОНФИГУРАЦИЯ ПРИБОРА У СПЕКТРА
        /// ИЗ ФАЙЛА. Прежде — только по Guid ссылки (<c>DeviceConfigReference</c>), а
        /// экспорт приложения RadiaCode несёт в ссылке одно имя модели
        /// («RadiaCode-110»), без Guid; номер прибора лежит в
        /// <c>EnergySpectrum/SerialNumber</c>. Спектр открывался со встроенными
        /// настройками (FWHM 15/3756/103, κ = 0, без кристалла и кривой), и FSA
        /// отказывал: «нужна геометрия прибора».
        ///
        /// Решение Amber 01.11.2026 вопросником, дословно: «По серийному номеру
        /// (Рекомендую)» — нет Guid, ищется прибор с тем же серийным номером, затем
        /// по имени. Порядок:
        /// <list type="number">
        /// <item>Guid в ссылке есть и такая конфигурация здесь есть — она, как
        /// прежде; имя и номер в файле тогда не смотрятся.</item>
        /// <item>Guid, которого здесь НЕТ (файл снят на другом компьютере), — та же
        /// цепочка, что для файла без Guid: номер, затем имя. Решение Amber
        /// 01.11.2026 вопросником, дословно: «По номеру, затем имени
        /// (Рекомендую)». Прежде такой Guid прибора не давал вовсе, и спектр с
        /// чужой машины открывался со встроенными настройками, хотя его прибор
        /// здесь заведён. Прибор с другим номером не подхватывается (пункт 4), а
        /// ссылка спектра переписывается на найденный прибор
        /// (<see cref="PrepareDeviceConfig"/>), как у файла без Guid.</item>
        /// <item>Номер в файле есть — конфигурация с тем же номером
        /// (<see cref="InputDeviceConfig.InstrumentSerialNumber"/>; без учёта
        /// регистра и пробелов по краям). Одна — она. Несколько (у одного прибора
        /// бывает по конфигурации на геометрию) — та из них, чьё имя совпало с
        /// именем в ссылке, если такая одна; иначе неоднозначность.</item>
        /// <item>Тем же номером не нашлось — по имени, и только при ОДНОМ
        /// совпадении. ⛔ Конфигурация с ДРУГИМ номером в имя-кандидаты не
        /// входит: это чужой прибор той же модели (замер 01.11.2026: два файла из
        /// семи сняты другим экземпляром той же модели, и к конфигурации прибора
        /// владельца они не относятся).</item>
        /// <item>Неоднозначность — прибор НЕ подставляется (<see cref="DeviceMatch.Ambiguous"/>,
        /// кандидаты — в <paramref name="candidates"/>), дверь говорит это окном.</item>
        /// </list>
        /// Статический и без окон — чтобы его мерила проба.
        /// </summary>
        internal static DeviceConfigInfo MatchDeviceConfig(ResultData data, IList<DeviceConfigInfo> devices,
                                                           out DeviceMatch how, out List<DeviceConfigInfo> candidates)
        {
            how = DeviceMatch.None;
            candidates = new List<DeviceConfigInfo>();
            if (data == null || devices == null)
            {
                return null;
            }
            DeviceConfigReference reference = data.DeviceConfigReference;
            string guid = reference != null ? reference.Guid : null;
            if (!string.IsNullOrEmpty(guid))
            {
                foreach (DeviceConfigInfo device in devices)
                {
                    if (device != null && device.Guid == guid)
                    {
                        how = DeviceMatch.Guid;
                        return device;
                    }
                }
                // Guid здесь неизвестен — дальше та же цепочка, что у файла без Guid.
            }

            string serial = SerialOfSpectrum(data);
            string name = Clean(reference != null ? reference.Name : null);
            if (serial != null)
            {
                List<DeviceConfigInfo> bySerial = devices.Where(d => d != null && SameText(SerialOfDevice(d), serial)).ToList();
                if (bySerial.Count == 1)
                {
                    how = DeviceMatch.Serial;
                    return bySerial[0];
                }
                if (bySerial.Count > 1)
                {
                    List<DeviceConfigInfo> alsoByName = name == null
                        ? new List<DeviceConfigInfo>()
                        : bySerial.Where(d => SameText(d.Name, name)).ToList();
                    if (alsoByName.Count == 1)
                    {
                        how = DeviceMatch.Serial;
                        return alsoByName[0];
                    }
                    how = DeviceMatch.Ambiguous;
                    candidates = bySerial;
                    return null;
                }
            }

            if (name == null)
            {
                return null;
            }
            // Тем же номером не нашлось: конфигурация, у которой номер ЕСТЬ, — чужой
            // прибор (свой нашёлся бы выше); по имени — только без номера.
            List<DeviceConfigInfo> byName = devices.Where(d => d != null && SameText(d.Name, name)
                                                               && (serial == null || SerialOfDevice(d) == null)).ToList();
            if (byName.Count == 1)
            {
                how = DeviceMatch.Name;
                return byName[0];
            }
            if (byName.Count > 1)
            {
                how = DeviceMatch.Ambiguous;
                candidates = byName;
            }
            return null;
        }

        internal static string SerialOfSpectrum(ResultData data)
        {
            EnergySpectrum spectrum = data != null ? data.EnergySpectrum : null;
            return spectrum != null && spectrum.SerialNumber != null ? Clean(spectrum.SerialNumber.ToString()) : null;
        }

        static string SerialOfDevice(DeviceConfigInfo device)
        {
            return device.InputDeviceConfig != null ? Clean(device.InputDeviceConfig.InstrumentSerialNumber) : null;
        }

        static string Clean(string text)
        {
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        }

        static bool SameText(string a, string b)
        {
            return a != null && b != null && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Запомнить кривую, с которой файл спектра пришёл.
        ///
        /// Зовётся рядом с <see cref="PrepareDeviceConfig"/> — там же, где
        /// разбираются остальные ссылки прочитанного файла. Кривая в отличие от
        /// них лежит в файле целиком, и «подготовка» здесь одна: пометить, что
        /// это РОДНАЯ кривая спектра. По этой пометке она попадает в список
        /// панели измерения отдельной строкой и остаётся в нём, даже когда на
        /// спектре выбрали другую (см. ResultData.FileEfficiency).
        /// </summary>
        void PrepareEfficiency(ResultDataFile resultDataFile)
        {
            foreach (ResultData resultData in resultDataFile.ResultDataList)
            {
                resultData.FileEfficiency = resultData.Efficiency;
            }
        }

        // Token: 0x06000277 RID: 631 RVA: 0x0000A318 File Offset: 0x00008518
        public void LoadBackgroundSpectrum(ResultData resultData)
        {
            TryLoadBackground(resultData, resultData.BackgroundSpectrumPathname);
        }

        internal bool TrySelectBackground(ResultData data, string path)
        {
            if (!TryLoadBackground(data, path)) return false;
            data.BackgroundSpectrumPathname = path;
            data.BackgroundSpectrumFile = Path.GetFileName(path);
            return true;
        }

        private bool TryLoadBackground(ResultData resultData, string backgroundSpectrumPathname)
        {
            if (backgroundSpectrumPathname != null && backgroundSpectrumPathname != "")
            {
                ResultDataFile resultDataFile;
                try
                {
                    // `T266`: только на чтение — довод в OpenDocument выше. Фон
                    // особенно часто открыт в нескольких местах сразу: один файл
                    // фона у многих спектров и у второго экземпляра программы.
                    // (П268) Поток открывает ReadResultDataFile — тем же режимом;
                    // от фона берётся только спектр, времена его не нужны.
                    resultDataFile = ReadResultDataFile(backgroundSpectrumPathname);

                    // (`AMBER201`, мелочь 2.12, 05.10.2026) Файл без единого спектра
                    // (его пишет «Сохранить спектры в файл» без выбранных) проходит
                    // CheckDocument пустым циклом, а `[0]` ниже стоял ВНЕ try —
                    // необработанное исключение. Теперь это отказ загрузки фона
                    // тем же окном, что у нечитаемого файла.
                    if (resultDataFile == null || resultDataFile.ResultDataList == null
                        || resultDataFile.ResultDataList.Count == 0
                        || resultDataFile.ResultDataList[0].EnergySpectrum == null)
                    {
                        throw new InvalidDataException(Resources.ERRSpectrumCheck);
                    }

                    if (!this.CheckDocument(resultDataFile))
                    {
                        string text = RepairQuestion(resultDataFile, Path.GetFileName(backgroundSpectrumPathname));
                        // Дверь та же (AppUi.AskYesNo): без окон отвечать некому.
                        if (!AppUi.AskYesNo(text, Resources.ResetCalibrationQuestion)) return false;
                        if (!this.CheckDocument(resultDataFile, doCorrections: true))
                            throw new InvalidDataException(Resources.ERRSpectrumCheck);
                    }
                }
                catch (Exception ex)
                {
                    // ⛔ ОТКАЗ без окон, и это самое дорогое место прослойки для
                    //    корпусного счёта: фон НЕ загружен, `BackgroundEnergySpectrum`
                    //    остаётся null — и вычитание фона молча выключается.
                    //    Спектр после этого считается целиком, числа получаются
                    //    правдоподобные и другие (строка `B17`: треть невязки
                    //    приходится на вычтенный фон). Сказать об этом некому:
                    //    метод пустой, признака «фон не взялся» у него нет.
                    if (!AppUi.HasWindows)
                    {
                        throw new InvalidOperationException(
                            "BecqMoni: фон НЕ загружен (" + AppUi.Where(backgroundSpectrumPathname)
                            + "): " + ex.Message
                            + ". Вычитание фона молча выключилось бы, а числа спектра "
                            + "изменились бы без единого слова.", ex);
                    }
                    try
                    {
                        AppUi.Report(string.Format(Resources.ERRBackgroundLoadFailure, backgroundSpectrumPathname, ex.Message), Resources.ErrorDialogTitle, MessageBoxIcon.Error); // П319 Н6: отказ — с заголовком
                    }
                    catch
                    {
                        // Строка ресурса без нужных подстановок: сообщение всё
                        // равно должно дойти. Ловушка оставлена такой же
                        // широкой, какой была.
                        AppUi.Report(Resources.ERRBackgroundLoadFailure, Resources.ErrorDialogTitle, MessageBoxIcon.Error); // П319 Н6: отказ — с заголовком
                    }

                    return false;
                }
                if (resultDataFile.ResultDataList[0].EnergySpectrum.TotalPulseCount == 0)
                {
                    resultDataFile.ResultDataList[0].EnergySpectrum.TotalPulseCount = resultDataFile.ResultDataList[0].EnergySpectrum.Spectrum.Sum(x => (long)x);
                    resultDataFile.ResultDataList[0].EnergySpectrum.ValidPulseCount = resultDataFile.ResultDataList[0].EnergySpectrum.TotalPulseCount;
                }
                var previous = resultData.BackgroundEnergySpectrum;
                resultData.BackgroundEnergySpectrum = resultDataFile.ResultDataList[0].EnergySpectrum;
                try { AlignBackgroundChannels(resultData); }
                catch (OverflowException)
                {
                    resultData.BackgroundEnergySpectrum = previous;
                    if (!AppUi.HasWindows) throw;
                    AppUi.Report(Resources.ERRChannelLimit, Resources.ErrorDialogTitle, MessageBoxIcon.Error);
                    return false;
                }
                return true;
            }
            return false;
        }

        /// <summary>
        /// ⛔ (`AMBER256`, 20.10.2026) ФОН С ДРУГИМ ЧИСЛОМ КАНАЛОВ ПРИНИМАЕТСЯ
        /// ВЕЗДЕ — переложенным по энергии в шкалу спектра
        /// (<see cref="SpectrumAriphmetics.BackgroundInScaleOf"/>: раскладка по
        /// перекрытию энергий, интеграл сохранён, калибровка — копия калибровки
        /// спектра, времена фона прежние). Решение Amber 20.10.2026
        /// вопросником, дословно: «Принимать везде (Рекомендую)».
        ///
        /// Было шесть поведений одного и того же фона: вкладка «Ссылки» брала
        /// его молча; новый спектр и новый документ грузили без проверки, и
        /// график, поиск пиков и вычитание клали его по энергии (`AMBER109`);
        /// ⟳ на панели молча снимал; «Выбрать...» и «Обновить фон» отказывали
        /// «Несовместимые параметры каналов.»; FSA его не брал («Фон не взят»)
        /// и считал без фона — то есть график показывал вычтенный фон, которого
        /// разбор не видел. Теперь у документа фон всегда в числе каналов
        /// спектра, и три отказа сняты.
        ///
        /// Зовётся из двух дверей: <see cref="LoadBackgroundSpectrum"/> (новый
        /// спектр и документ, панель, ⟳, «Обновить фон») и
        /// <see cref="CheckDocument"/> (открытие файла и все импорты — фон,
        /// встроенный в файл). Фон с тем же числом каналов не трогается вовсе,
        /// даже при другой калибровке: его кладут по энергии сами читатели, как
        /// и прежде, — у корпуса (0 из 136 спектров с другим числом каналов
        /// фона) числа побитово прежние.
        /// </summary>
        static void AlignBackgroundChannels(ResultData data)
        {
            EnergySpectrum background = data.BackgroundEnergySpectrum;
            EnergySpectrum spectrum = data.EnergySpectrum;
            // Меньше двух каналов у любой стороны — раскладке не из чего строить
            // границы (`RebinByEnergy` вернул бы нули): такой фон остаётся как был.
            if (background == null || spectrum == null || background.Spectrum == null
                || background.NumberOfChannels == spectrum.NumberOfChannels
                || spectrum.NumberOfChannels < 2 || background.Spectrum.Length < 2)
            {
                return;
            }

            data.BackgroundEnergySpectrum = SpectrumAriphmetics.BackgroundInScaleOf(background, spectrum);
        }

        public void SplitDocEnergySpectrum(DocEnergySpectrum doc)
        {
            ResultData resultData = doc.ActiveResultData.Clone();
            resultData.EnergySpectrum = resultData.BackgroundEnergySpectrum.Clone();
            string backgroundName = ResultData.BackgroundFileLabel(resultData.BackgroundSpectrumFile);
            int dot = backgroundName?.LastIndexOf('.') ?? -1;
            resultData.SampleInfo.Name = dot < 0 ? backgroundName : backgroundName.Substring(0, dot);
            // ⛔ `AMBER173` (05.10.2026): отделённый фон получал контроллер
            //   АКТИВНОГО спектра — «Пуск» на нём писал в активный, «Стоп» не
            //   действовал. Теперь свой: брат контроллера активного спектра
            //   (документ и подписка окна — те же).
            resultData.MeasurementController = doc.ActiveResultData.MeasurementController != null
                ? doc.ActiveResultData.MeasurementController.CreateSibling(resultData)
                : new MeasurementController(doc, resultData);
            resultData.ResultDataStatus = doc.ActiveResultData.ResultDataStatus.Clone();
            resultData.ResultDataStatus.TotalTime = TimeSpan.FromSeconds(resultData.EnergySpectrum.MeasurementTime);
            resultData.ResultDataStatus.ElapsedTime = TimeSpan.FromSeconds(resultData.EnergySpectrum.MeasurementTime);
            resultData.ResultDataStatus.TimeInSamples = resultData.EnergySpectrum.NumberOfSamples;
            resultData.BackgroundEnergySpectrum = null;
            resultData.BackgroundSpectrumFile = "";
            resultData.BackgroundSpectrumPathname = "";
            resultData.Dirty = true;
            doc.ResultDataFile.ResultDataList.Add(resultData);
            if (doc.ActiveResultData.SampleInfo.Name == "") doc.ActiveResultData.SampleInfo.Name = Path.GetFileNameWithoutExtension(doc.Filename);
            doc.ActiveResultData.BackgroundEnergySpectrum = null;
            doc.ActiveResultData.BackgroundSpectrumFile = "";
            doc.ActiveResultData.BackgroundSpectrumPathname = "";
            //doc.ActiveResultDataIndex = doc.ResultDataFile.ResultDataList.Count - 1;
            doc.Dirty = true;
        }

        // Token: 0x06000278 RID: 632 RVA: 0x0000A4F8 File Offset: 0x000086F8
        public void ExportDocumentToCsv(DocEnergySpectrum doc)
        {
            SaveFileDialog saveFileDialog = new SaveFileDialog();
            saveFileDialog.Title = Resources.CsvExportDialogTitle;
            saveFileDialog.Filter = Resources.CsvFileFilter;
            saveFileDialog.FilterIndex = 1;
            saveFileDialog.RestoreDirectory = true;
            saveFileDialog.FileName = doc.Text.Trim(new char[] { '*', ' ' }) + ".csv";
            if (saveFileDialog.ShowDialog() != DialogResult.OK)
            {
                return;
            }
            string fileName = saveFileDialog.FileName;
            try
            {
                this.WriteCsvFile(doc, fileName);
            }
            catch (Exception ex)
            {
                // ОТКАЗ без окон: CSV не записан, а метод пустой.
                if (!AppUi.HasWindows)
                {
                    throw new InvalidOperationException(
                        "BecqMoni: экспорт CSV не записан (" + AppUi.Where(fileName)
                        + "): " + ex.Message, ex);
                }
                AppUi.Report(string.Format(Resources.ERRFileSaveFailure, fileName, ex.Message), Resources.ErrorDialogTitle, MessageBoxIcon.Error); // П319 Н6: отказ — с заголовком
            }
        }

        public void ExportDocumentToECSV(DocEnergySpectrum doc, BackgroundMode bgMode, SmoothingMethod smoothMethod)
        {
            SaveFileDialog saveFileDialog = new SaveFileDialog();
            saveFileDialog.Title = Resources.CsvExportDialogTitle;
            saveFileDialog.Filter = Resources.CsvFileFilter;
            saveFileDialog.FilterIndex = 1;
            saveFileDialog.RestoreDirectory = true;
            saveFileDialog.FileName = doc.Text.Trim(new char[] { '*', ' ' }) + ".csv";
            if (saveFileDialog.ShowDialog() != DialogResult.OK)
            {
                return;
            }
            string fileName = saveFileDialog.FileName;
            try
            {
                this.WriteEnergyCsvFile(doc, fileName, bgMode, smoothMethod);
            }
            catch (Exception ex)
            {
                // ОТКАЗ без окон: CSV с энергиями не записан, метод пустой.
                if (!AppUi.HasWindows)
                {
                    throw new InvalidOperationException(
                        "BecqMoni: экспорт CSV с энергиями не записан (" + AppUi.Where(fileName)
                        + "): " + ex.Message, ex);
                }
                AppUi.Report(string.Format(Resources.ERRFileSaveFailure, fileName, ex.Message), Resources.ErrorDialogTitle, MessageBoxIcon.Error); // П319 Н6: отказ — с заголовком
            }
        }

        /// <summary>
        /// (П263, 14.10.2026) Запись CSV «канал, отсчёты» без диалога — атомарно
        /// (<see cref="Utils.AtomicFileWriter"/>; довод — у <see cref="WriteAtomSpectraFile"/>:
        /// прежний <c>StreamWriter(имя, false, …)</c> обрезал файл до нуля при
        /// открытии). Байты прежние: UTF-8 С BOM (кодовая страница 65001), шапка
        /// и строки — инвариантной культурой. Отказ — исключением.
        /// </summary>
        public void WriteCsvFile(DocEnergySpectrum doc, string fileName)
        {
            EnergySpectrum energySpectrum = doc.ActiveResultData.EnergySpectrum;
            Utils.AtomicFileWriter.Write(fileName, stream =>
            {
                using (StreamWriter streamWriter = new StreamWriter(stream, Encoding.GetEncoding(65001), 4096, true))
                {
                    // (П263) Время — до восьми знаков после точки, а не до одного: «0.0»
                    //   округляло 3600.25 до 3600.3, и свой импорт CSV (он читает это
                    //   число в знаменатель скорости счёта) получал другое время — у
                    //   короткого набора до процентов (1.25 с → 1.3 с, +4 %). Вид прежний:
                    //   один знак после точки остаётся всегда («3600.0»).
                    streamWriter.WriteLine(String.Format(CultureInfo.InvariantCulture, "Channel,Counts (TotalTime={0:0.0#######}s){1}",
                        energySpectrum.MeasurementTime, CsvExposureMarker(energySpectrum)));
                    for (int i = 0; i < energySpectrum.NumberOfChannels; i++)
                    {
                        streamWriter.WriteLine(String.Format(CultureInfo.InvariantCulture, "{0},{1}", i, energySpectrum.Spectrum[i]));
                    }
                }
            });
        }

        /// <summary>
        /// (П263, 14.10.2026) Запись CSV «канал, энергия, отсчёты» без диалога —
        /// счёт прежнего <see cref="ExportDocumentToECSV"/> дословно, запись
        /// атомарная (см. <see cref="WriteCsvFile"/>). Отказ — исключением.
        /// </summary>
        public void WriteEnergyCsvFile(DocEnergySpectrum doc, string fileName, BackgroundMode bgMode, SmoothingMethod smoothMethod)
        {
            var source = doc.ActiveResultData.EnergySpectrum;
            if (source.HasUnreliableLiveTime || (bgMode == BackgroundMode.Substract && doc.ActiveResultData.BackgroundEnergySpectrum != null))
            {
                if (bgMode == BackgroundMode.Substract && doc.ActiveResultData.BackgroundEnergySpectrum != null)
                    RequireReliableLiveTime(doc.ActiveResultData.BackgroundEnergySpectrum);
                if (bgMode == BackgroundMode.Substract || smoothMethod != SmoothingMethod.None)
                    RequireReliableLiveTime(source);
            }
            PolynomialEnergyCalibration cal = (PolynomialEnergyCalibration)source.EnergyCalibration;

            EnergySpectrum energySpectrum;
            double[] dSpectrum = new double[doc.ActiveResultData.EnergySpectrum.NumberOfChannels];
            SpectrumAriphmetics sa = new SpectrumAriphmetics();
            if (bgMode == BackgroundMode.Substract && doc.ActiveResultData.BackgroundEnergySpectrum != null)
            {
                sa = new SpectrumAriphmetics(doc.ActiveResultData.EnergySpectrum);
                energySpectrum = sa.Substract(doc.ActiveResultData.BackgroundEnergySpectrum);
            }
            else
            {
                energySpectrum = doc.ActiveResultData.EnergySpectrum.Clone();
            }
            int countlimit = GlobalConfigManager.GetInstance().GlobalConfig.ChartViewConfig.CountLimit;
            bool progressiveSmooth = GlobalConfigManager.GetInstance().GlobalConfig.ChartViewConfig.ProgresiveSmooth;
            switch (smoothMethod)
            {
                case SmoothingMethod.SimpleMovingAverage:
                    int points = GlobalConfigManager.GetInstance().GlobalConfig.ChartViewConfig.NumberOfSMADataPoints;
                    dSpectrum = sa.SMA2(Array.ConvertAll(energySpectrum.Spectrum, i => (double)i), points, countlimit: countlimit, progressive: progressiveSmooth);
                    break;
                case SmoothingMethod.WeightedMovingAverage:
                    points = GlobalConfigManager.GetInstance().GlobalConfig.ChartViewConfig.NumberOfWMADataPoints;
                    dSpectrum = sa.WMA2(Array.ConvertAll(energySpectrum.Spectrum, i => (double)i), points, countlimit: countlimit, progressive: progressiveSmooth);
                    break;
                default:
                    dSpectrum = Array.ConvertAll(energySpectrum.Spectrum, i => (double)i);
                    break;
            }

            try
            {
                Utils.AtomicFileWriter.Write(fileName, stream =>
                {
                    using (StreamWriter streamWriter = new StreamWriter(stream, Encoding.GetEncoding(65001), 4096, true))
                    {
                        streamWriter.WriteLine(String.Format(CultureInfo.InvariantCulture, "Channel,Energy,Counts (TotalTime={0:0.0#######}s){1}",
                            energySpectrum.MeasurementTime, CsvExposureMarker(source)));
                        for (int i = 0; i < energySpectrum.NumberOfChannels; i++)
                        {
                            streamWriter.WriteLine(String.Format(CultureInfo.InvariantCulture, "{0},{1},{2}", i, cal.ChannelToEnergy(i), dSpectrum[i]));
                        }
                    }
                });
            }
            finally
            {
                sa.Dispose();
            }
        }

        // Token: 0x06000279 RID: 633 RVA: 0x0000A5F0 File Offset: 0x000087F0
        public void ImportCsvToDocument(DocEnergySpectrum doc, int presetTime, string fileName)
        {
            ImportReplacing(doc, () => ImportCsvToDocumentCore(doc, presetTime, fileName));
        }

        bool ImportCsvToDocumentCore(DocEnergySpectrum doc, int presetTime, string fileName)
        {
            LiveTimeStatus? exposureStatus = null;
            List<int> list = new List<int>();
            long totalpulsecount = 0;
            double totalTime = 0;
            try
            {
                using (StreamReader streamReader = new StreamReader(fileName, Encoding.GetEncoding(65001)))
                {
                    string headerLine = streamReader.ReadLine();
                    exposureStatus = CsvExposureStatus(headerLine);
                    string[] header = headerLine.Split(new char[] { ',' });
                    if (header.Length != 2) {
                        throw new ArgumentException("Wrong header format");
                    }
                    string totalTimePrefix = "(TotalTime=";
                    string totalTimeSuffix = "s)";
                    int totalTimeStartIndex = header[1].IndexOf(totalTimePrefix);
                    int totalTimeEndIndex = totalTimeStartIndex != -1
                        ? header[1].IndexOf(totalTimeSuffix, totalTimeStartIndex + totalTimePrefix.Length) 
                        : -1;
                    if (totalTimeStartIndex != -1 && totalTimeEndIndex != -1 && totalTimeEndIndex > totalTimeStartIndex)
                    {
                        totalTimeStartIndex += totalTimePrefix.Length;
                        string totalTimeStr = header[1].Substring(totalTimeStartIndex, totalTimeEndIndex - totalTimeStartIndex);
                        if (!double.TryParse(totalTimeStr, NumberStyles.Float, CultureInfo.InvariantCulture, out totalTime))
                        {
                            throw new ArgumentException(string.Format("Wrong total time format: {0}", totalTimeStr));
                        }
                    } 
                    else
                    {
                        throw new ArgumentException("Wrong header format");
                    }

                    int lineNumber = 1;
                    string line;
                    while ((line = streamReader.ReadLine()) != null)
                    {
                        lineNumber++;
                        if (string.IsNullOrWhiteSpace(line))
                            continue;

                        string[] fields = line.Split(',');
                        if (fields.Length < 2)
                            throw new ArgumentException(string.Format(CultureInfo.InvariantCulture,
                                "CSV line {0}: expected a channel and a count.", lineNumber));

                        if (!int.TryParse(fields[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int channel)
                            || channel != list.Count)
                            throw new ArgumentException(string.Format(CultureInfo.InvariantCulture,
                                "CSV line {0}: expected channel {1}, found '{2}'.", lineNumber, list.Count, fields[0]));

                        if (!int.TryParse(fields[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int count))
                            throw new ArgumentException(string.Format(CultureInfo.InvariantCulture,
                                "CSV line {0}: invalid count '{1}'.", lineNumber, fields[1]));

                        list.Add(count);
                        totalpulsecount += count;
                    }
                    // ⛔ (П319, 15.10.2026) ФАЙЛ БЕЗ СТРОК ДАННЫХ — ОТКАЗ, а не спектр.
                    //    Одна шапка проходила разбор без слова: при «импорте с пустой
                    //    конфигурацией» документ становился спектром из НУЛЯ каналов,
                    //    без неё — прежний спектр стирался в нули (замер
                    //    `P319AppDefectsProbe --mode=n42`). Тот же разряд, что пустой
                    //    ChannelData у N42 (П311, `A176`): отказ до первой записи в
                    //    документ, причина — той же строкой разбора, что «Wrong header format».
                    if (list.Count == 0)
                    {
                        throw new ArgumentException("No data lines (Channel,Counts) after the header");
                    }
                }
            }
            catch (Exception ex)
            {
                string message = string.Format(Resources.ERRFileOpenFailure, fileName, Detail(ex));

                message += "\n\n---\nExpected format:\nChannel,Counts (TotalTime=3600.3s)\n0,0\n1,324\n2,376\n...\n";
                // ⛔ ОТКАЗ без окон. Метод пустой (void), и на беде он БРОСАЕТ
                //    импорт строкой ниже — документ остаётся ровно тем, чем был.
                //    Измерено 27.08.2026 плечом `csvstate` пробы
                //    `HeadlessDocProbe` (отказ ловится нарочно, спектр
                //    опрашивается после него): отсчётов 9360945 -> 9360945,
                //    время 10205 -> 10205, каналов 8192 -> 8192. Снаружи «CSV
                //    не разобрался» неотличимо от «CSV разобрался, файл был
                //    такой же», а единственный вызывающий (пункт меню
                //    `MainForm.cs:2491`) кода возврата не читает — признака
                //    отказа у этого пути нет вовсе. В окнах его роль играет
                //    само окно; без окон её обязан играть код возврата.
                //
                //    ⚠ ДО правки то же плечо (`csv`, сборка без этой правки)
                //    висело: 20,4 с до убийства, `reached` есть, `returned`
                //    нет, окно класса `#32770` видно в перечне окон процесса.
                if (!AppUi.HasWindows)
                {
                    throw new InvalidOperationException(
                        "BecqMoni: импорт CSV не состоялся (" + AppUi.Where(fileName)
                        + "): " + Detail(ex)
                        + ". Ожидается шапка «Channel,Counts (TotalTime=3600.3s)». "
                        + "Документ остался с ПРЕЖНИМ спектром, и молчание здесь "
                        + "неотличимо от удачного импорта.", ex);
                }
                AppUi.Report(message, Resources.ErrorDialogTitle, MessageBoxIcon.Error); // П319 Н6: отказ — с заголовком
                // Abort the import: falling through used to wipe the current spectrum
                // (Initialize below) and write partially parsed data into the document.
                return false;
            }
            
            bool importWithEmtyConfig = GlobalConfigManager.GetInstance().GlobalConfig.ImportSpectrumWithEmptyConfig;
            // (`S200`, П174) та же беда и то же правило, что у двери «CSV с
            //   энергиями» ниже: файл длиннее документа терял хвост молча.
            if (importWithEmtyConfig || this.ResetForChannelMismatch(doc, list.Count))
            {
                this.ResetSpectrumConfig(doc.ActiveResultData, list.Count);
            }

            EnergySpectrum energySpectrum = doc.ActiveResultData.EnergySpectrum;
            energySpectrum.Initialize();
            long validpulsecount = 0;
            for (int i = 0; i < list.Count; i++)
            {
                if (i < energySpectrum.NumberOfChannels)
                {
                    energySpectrum.Spectrum[i] = list[i];
                    validpulsecount += list[i];
                }
            }
            energySpectrum.MeasurementTime = totalTime > 0 ? totalTime : presetTime;
            energySpectrum.TotalPulseCount = totalpulsecount;
            energySpectrum.ValidPulseCount = validpulsecount;
            if (exposureStatus.HasValue)
            {
                energySpectrum.LiveTime = 0;
                energySpectrum.Exposure = new LiveTimeRecord { Status = exposureStatus.Value };
            }
            ResultDataStatus resultDataStatus = doc.ActiveResultData.ResultDataStatus;
            resultDataStatus.TotalTime = TimeSpan.FromSeconds(energySpectrum.MeasurementTime);
            resultDataStatus.ElapsedTime = TimeSpan.FromSeconds(energySpectrum.MeasurementTime);
            this.MarkCsvStartTimeUnknown(doc.ActiveResultData);

            // `A260`: ЧИТАТЕЛЬ у двери «CSV со счётом». Довод тот же, что у
            //   двери GBS строками выше: сброс настройки спектра теперь снимает
            //   кривую разрешения, и молчать об этом дверь не вправе. Сброс
            //   здесь зовётся только под галкой «импортировать с пустой
            //   конфигурацией»; без неё кривая цела, и метод молчит сам.
            this.ReportMissingFwhmCalibration(doc, fileName);
            // (П263) `A207`: времени начала в CSV нет — один голос на файл.
            ReportCsvStartTimeUnknown();
            return true;
        }

        /// <summary>
        /// ⛔ (П263, 14.10.2026) CSV НЕ НЕСЁТ ДАТЫ НАБОРА — У СПЕКТРА «ВРЕМЕНИ
        /// НЕТ», А НЕ «СЕЙЧАС». Обе двери CSV (со счётом и с энергиями) оставляли
        /// <c>StartTime</c>, <c>EndTime</c> и <c>SampleInfo.Time</c> умолчанием
        /// <see cref="ResultData"/> — мгновением создания документа, то есть
        /// ДНЁМ ИМПОРТА, молча: спектр двухлетней давности уезжал на вкладку пробы,
        /// в отчёт и в N42 с сегодняшней датой, которую не отличить от измеренной.
        /// Ровно это закрыто у остальных дверей соглашением `A207` (решение Amber
        /// 06.09.2026 «говорить один раз на файл»; <see cref="ResultData.UnknownStartTime"/>
        /// — единственное значение «времени нет»), а у дверей CSV осталось — и тот же
        /// CSV, открытый дверью SpecUtils, уже давал 1970-01-01 с голосом
        /// (`AMBER169`, замер `notime.csv`): два пункта меню, две даты. Поправка
        /// на распад от этого не меняется: время пробы и начало набора по-прежнему
        /// равны друг другу. Конец набора — начало плюс полное время, как у соседей
        /// (`A177`).
        /// </summary>
        void MarkCsvStartTimeUnknown(ResultData data)
        {
            data.StartTime = ResultData.UnknownStartTime;
            data.SampleInfo.Time = ResultData.UnknownStartTime;
            data.EndTime = ResultData.UnknownStartTime.AddSeconds(data.EnergySpectrum.MeasurementTime);
        }

        /// <summary>(П263) Голос `A207` двери CSV — текст тот же, что у дверей N42, SpecUtils и Atom Spectra.</summary>
        static void ReportCsvStartTimeUnknown()
        {
            AppUi.Report(string.Format(CultureInfo.InvariantCulture, Resources.ERRMissingStartDateTime, 1),
                         "", MessageBoxIcon.None);
        }

        // csv format energy, channel
        public void ImportCsvEnergyToDocument(DocEnergySpectrum doc, int presetTime, string fileName)
        {
            ImportReplacing(doc, () => ImportCsvEnergyToDocumentCore(doc, presetTime, fileName));
        }

        bool ImportCsvEnergyToDocumentCore(DocEnergySpectrum doc, int presetTime, string fileName)
        {
            LiveTimeStatus? exposureStatus = null;
            bool channelColumn = false;
            List<int> listCounts = new List<int>();
            List<CalibrationPoint> listCalibration = new List<CalibrationPoint>();
            long totalpulsecount = 0;
            double totalTime = 0;

            try
            {
                using (StreamReader streamReader = new StreamReader(fileName, Encoding.GetEncoding(65001)))
                {
                    string headerLine = streamReader.ReadLine();
                    exposureStatus = CsvExposureStatus(headerLine);
                    string[] header = headerLine.Split(new char[] { ',' });

                    // Собственный экспорт содержит канал, энергию и отсчёты.
                    channelColumn = header.Length == 3 && header[0] == "Channel" && header[1] == "Energy";
                    if (channelColumn)
                    {
                        const string prefix = "(TotalTime=";
                        int start = header[2].IndexOf(prefix, StringComparison.Ordinal);
                        int end = start < 0 ? -1 : header[2].IndexOf("s)", start, StringComparison.Ordinal);
                        if (end < 0 || !double.TryParse(header[2].Substring(start + prefix.Length,
                            end - start - prefix.Length), NumberStyles.Float, CultureInfo.InvariantCulture, out totalTime))
                            throw new ArgumentException("Wrong total time format");
                    }
                    // ожидается: Energy,Count #0d6h13m30s
                    string timePrefix = "#";
                    int timeStartIndex = header[1].IndexOf(timePrefix);

                    if (timeStartIndex != -1)
                    {
                        timeStartIndex += timePrefix.Length;
                        string timeStr = header[1].Substring(timeStartIndex);
                        int days = 0;
                        int hours = 0;
                        int minutes = 0;
                        int seconds = 0;

                        int dIndex = timeStr.IndexOf('d');
                        int hIndex = timeStr.IndexOf('h');
                        int mIndex = timeStr.IndexOf('m');
                        int sIndex = timeStr.IndexOf('s');

                        // TODO тут нужно давать внятные объяснения
                        if (dIndex != -1 && hIndex != -1 && mIndex != -1 && sIndex != -1)
                        {
                            if (!int.TryParse(timeStr.Substring(0, dIndex), NumberStyles.Integer, CultureInfo.InvariantCulture, out days))
                                throw new ArgumentException(string.Format("Wrong total time format: {0}", timeStr));

                            if (!int.TryParse(timeStr.Substring(dIndex + 1, hIndex - dIndex - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out hours))
                                throw new ArgumentException(string.Format("Wrong total time format: {0}", timeStr));

                            if (!int.TryParse(timeStr.Substring(hIndex + 1, mIndex - hIndex - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out minutes))
                                throw new ArgumentException(string.Format("Wrong total time format: {0}", timeStr));

                            if (!int.TryParse(timeStr.Substring(mIndex + 1, sIndex - mIndex - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out seconds))
                                throw new ArgumentException(string.Format("Wrong total time format: {0}", timeStr));

                            totalTime = new TimeSpan(days, hours, minutes, seconds).TotalSeconds;
                        }
                        else
                        {
                            throw new ArgumentException("Wrong header format");
                        }
                    }
                    else if (!channelColumn)
                    {
                        // нет времени экспозиции
                        totalTime = 0;
                    }

                    int channel = 0;

                    while (streamReader.Peek() != -1)
                    {
                        string[] array = streamReader.ReadLine().Split(new char[] { ',' });

                        if (array.Length >= 2)
                        {
                            if (channelColumn && (array.Length != 3 || array[0] != channel.ToString(CultureInfo.InvariantCulture)))
                                throw new ArgumentException("Invalid channel sequence");
                            int energyIndex = channelColumn ? 1 : 0;
                            int countIndex = channelColumn ? 2 : 1;
                            if (!decimal.TryParse(array[energyIndex], NumberStyles.Float, CultureInfo.InvariantCulture, out decimal energy))
                            {
                                throw new ArgumentException(String.Format(CultureInfo.InvariantCulture, "Wrong energy format: {0} at line {1}", array[0], channel + 1));
                            }

                            if (!int.TryParse(array[countIndex], NumberStyles.Integer, CultureInfo.InvariantCulture, out int count))
                            {
                                throw new ArgumentException(String.Format(CultureInfo.InvariantCulture, "Wrong count format: {0} at line {1}", array[1], channel + 1));
                            }

                            CalibrationPoint calibrationPoint = new CalibrationPoint(channel, energy, count);
                            listCalibration.Add(calibrationPoint);
                            listCounts.Add(count);
                            totalpulsecount += count;
                            channel++;
                        }
                    }
                    // (П319) Файл без строк данных — отказ, а не спектр из нуля каналов
                    // (или стёртый в нули прежний): то же правило, что у двери каналов выше.
                    if (listCounts.Count == 0)
                    {
                        throw new ArgumentException("No data lines (Energy,Count) after the header");
                    }
                }
            }
            catch (Exception ex)
            {
                string message = string.Format(Resources.ERRFileOpenFailure, fileName, Detail(ex));

                message += "\n\n---\nExpected format:\nEnergy,Count #0d6h13m30s\n5.65,2933\n...\n";

                // ⛔ ОТКАЗ без окон — та же беда, что и у импорта CSV с номерами
                //    каналов, и она здесь ДОРОЖЕ: этот путь несёт не только
                //    отсчёты, но и КАЛИБРОВКУ — точки «энергия — канал» из
                //    файла ложатся в `EnergyCalibration` ниже. Импорт брошен —
                //    у спектра остаётся прежняя шкала энергий при прежних
                //    отсчётах (мера на соседнем импорте CSV — плечо `csvstate`,
                //    9360945 -> 9360945; здесь неизменной остаётся ещё и
                //    калибровка, потому что подстановка её стоит ниже).
                //
                //    ⚠ ДО правки плечо `csvenergy` висело: 20,3 с до убийства,
                //    `reached` есть, `returned` нет, окно `#32770` видно.
                if (!AppUi.HasWindows)
                {
                    throw new InvalidOperationException(
                        "BecqMoni: импорт CSV с энергиями не состоялся (" + AppUi.Where(fileName)
                        + "): " + Detail(ex)
                        + ". Ожидается шапка «Energy,Count #0d6h13m30s». Документ остался "
                        + "с ПРЕЖНИМ спектром и ПРЕЖНЕЙ калибровкой, и молчание здесь "
                        + "неотличимо от удачного импорта.", ex);
                }
                AppUi.Report(message, Resources.ErrorDialogTitle, MessageBoxIcon.Error); // П319 Н6: отказ — с заголовком
                // Abort the import: falling through used to wipe the current spectrum
                // and write partially parsed data into the document.
                return false;
            }

            bool importWithEmtyConfig = GlobalConfigManager.GetInstance().GlobalConfig.ImportSpectrumWithEmptyConfig;

            // ⛔ (`S200`, П174 28.09.2026) ФАЙЛ С ДРУГИМ ЧИСЛОМ КАНАЛОВ — документ
            //    по числу каналов ФАЙЛА. См. <see cref="ResetForChannelMismatch"/>.
            if (importWithEmtyConfig || this.ResetForChannelMismatch(doc, listCounts.Count))
            {
                this.ResetSpectrumConfig(doc.ActiveResultData, listCounts.Count);
            }

            EnergySpectrum energySpectrum = doc.ActiveResultData.EnergySpectrum;
            energySpectrum.Initialize();

            long validpulsecount = 0;

            for (int i = 0; i < listCounts.Count; i++)
            {
                if (i < energySpectrum.NumberOfChannels)
                {
                    energySpectrum.Spectrum[i] = listCounts[i];
                    validpulsecount += listCounts[i];
                }
            }

            energySpectrum.MeasurementTime = totalTime > 0 ? totalTime : presetTime;
            energySpectrum.TotalPulseCount = totalpulsecount;
            energySpectrum.ValidPulseCount = validpulsecount;
            if (exposureStatus.HasValue)
            {
                energySpectrum.LiveTime = 0;
                energySpectrum.Exposure = new LiveTimeRecord { Status = exposureStatus.Value };
            }

            ResultDataStatus resultDataStatus = doc.ActiveResultData.ResultDataStatus;

            resultDataStatus.TotalTime = TimeSpan.FromSeconds(energySpectrum.MeasurementTime);
            resultDataStatus.ElapsedTime = TimeSpan.FromSeconds(energySpectrum.MeasurementTime);
            this.MarkCsvStartTimeUnknown(doc.ActiveResultData);

            // calibration part
            PolynomialEnergyCalibration calibration = new PolynomialEnergyCalibration();
            if (listCalibration.Count >= 5 || (channelColumn && listCalibration.Count >= 2))
            {
                double[] matrix = CalibrationSolver.Solve(listCalibration, Math.Min(4, listCalibration.Count - 1));
                calibration.Coefficients = new double[matrix.Length];
                calibration.Coefficients = matrix;
                calibration.PolynomialOrder = matrix.Length - 1;
            }

            energySpectrum.EnergyCalibration = calibration.Clone();
            this.CheckDocument(doc.ResultDataFile, doCorrections: true);

            // `A240` (полоса F66, 06.09.2026): ЧИТАТЕЛЬ ПРИЧИНЫ у четвёртой двери
            //   импорта. Тот же метод и тот же текст, что у N42, Atom Spectra и
            //   SpecUtils, — соглашение `A160`/`A175`: разойтись дверям нечем.
            //   `CheckDocument` строкой выше уже назвал причину себе в
            //   `fwhmRefusals`; здесь она звучит.
            this.ReportMissingFwhmCalibration(doc, fileName);
            // (П263) `A207`: времени начала в CSV нет — один голос на файл.
            ReportCsvStartTimeUnknown();
            return true;
        }

        /// <summary>
        /// ⛔ (`S200`, П174 28.09.2026) ДВЕРИ «CSV» И ФАЙЛ С ДРУГИМ ЧИСЛОМ КАНАЛОВ.
        /// Обе двери CSV (со счётом и с энергиями) при снятой настройке «Import
        /// spectrum with empty config» клали строки файла в документ прибора как
        /// есть: лишние строки ОТБРАСЫВАЛИСЬ МОЛЧА. Замер
        /// `CsvChannelsProbeP174` на сборке до правки: файл 16384 строк в
        /// документ 1024 канала — Σ 999417 → 62449 отсчётов (94 % потеряно),
        /// TotalPulseCount 999417 при ValidPulseCount 62449, ни слова; у двери с
        /// энергиями шкала при этом подогнана по всем 16384 точкам. Файл короче
        /// документа (512 строк) давал полдокумента нулей и шкалу, продолженную
        /// за последнюю точку файла (E(1023) = 5995 кэВ при полиноме 2995).
        ///
        /// Правило то же, что у дверей SPE и Atom Spectra: число каналов не
        /// совпало — настройка спектра сбрасывается ПОД ФАЙЛ
        /// (<see cref="ResetSpectrumConfig"/>), и об этом говорится тем же
        /// уведомлением, что у Atom Spectra (<c>ERRImportAtomSpectra</c>),
        /// нового текста не заводится. Уведомление, а не отказ: импорт
        /// продолжается, данные целы. Правило «свой ECSV этой дверью не читать»
        /// (таблица «Чего делать НЕ надо») не затронуто — сюда приходят только
        /// файлы, которые дверь уже разобрала.
        ///
        /// Пустой файл (строк 0) сбросом не встречается — документ из нуля
        /// каналов строить нельзя; там всё как прежде.
        /// </summary>
        /// <returns>true — число каналов разошлось, настройку надо сбросить.</returns>
        /// <summary>
        /// (`AMBER201`) Число каналов файла N42 для сверки с документом; не прочиталось — 0,
        /// то есть «не сверять»: отказ разбора скажет сам импорт ниже, своими словами.
        /// </summary>
        static int ChannelsOrZero(Func<int> count)
        {
            try
            {
                return count();
            }
            catch (Exception)
            {
                return 0;
            }
        }

        bool ResetForChannelMismatch(DocEnergySpectrum doc, int fileChannels)
        {
            int documentChannels = doc.ActiveResultData.EnergySpectrum.NumberOfChannels;
            if (fileChannels <= 0 || fileChannels == documentChannels)
            {
                return false;
            }

            AppUi.Report(String.Format(CultureInfo.InvariantCulture, Resources.ERRImportAtomSpectra,
                                       documentChannels, fileChannels),
                         Resources.Warning, MessageBoxIcon.Warning);
            return true;
        }

        /// <summary>
        /// СБРОС НАСТРОЙКИ СПЕКТРА — им обе двери импорта встречают файл с ДРУГИМ
        /// числом каналов (и любой файл при настройке «импортировать с пустой
        /// конфигурацией»).
        ///
        /// ⛔ КРИВАЯ РАЗРЕШЕНИЯ СНИМАЕТСЯ ВМЕСТЕ С ПРИБОРОМ (`A260`, решение
        /// Amber 06.09.2026, дословно: «Снять кривую вместе с прибором»).
        /// До этого сброс стирал фон, ROI и прибор, но <c>FwhmCalibration</c> и
        /// настройки поиска пиков оставлял, и <c>CheckDocument</c> следом их не
        /// трогал (он строит умолчание только когда кривой нет вовсе).
        /// Измерено 06.09.2026 полосой F66: до импорта 8192 канала, прибор
        /// «1.Atom Spectra Nano 16 Pro RadiaScan 701A», кривая
        /// <c>SimpleSqrtFwhmCalibration[0:15 3756:103]</c>; после импорта 1024
        /// канала, прибор «», а кривая ТА ЖЕ — с опорой на канал 3756, которого
        /// на новой шкале нет вовсе. Поиск пиков считал ширины окна по кривой
        /// прибора, которого у документа больше нет.
        ///
        /// Цена решения названа Amber и принята: после такого импорта поиск пиков
        /// не работает, пока человек не выберет прибор, — зато ничего не
        /// считается по чужой модели с опорой вне шкалы. О снятой кривой
        /// говорит УЖЕ ГОТОВЫЙ голос <see cref="ReportMissingFwhmCalibration"/>
        /// (~~`A234`~~), нового текста не заводится.
        ///
        /// ⛔ Вариант «перестроить кривую по прибору документа» отвергнут: к
        /// этому мгновению прибор уже стёрт, и строить пришлось бы по
        /// встроенным умолчаниям 15/3756/103 — ровно та беда, что закрыта
        /// ~~`A257`~~. Поэтому же спектр помечается
        /// <see cref="ResultData.DeviceConfigWiped"/>: без пометки
        /// <c>CheckDocument</c> тут же выдумал бы кривую по трём числам свежих
        /// настроек, и снятие обернулось бы подменой.
        ///
        /// ⛔ ПИКИ И ТОЧКИ КАЛИБРОВКИ СНИМАЮТСЯ ТОЖЕ (`A260`, остаток; решение
        /// Amber 06.09.2026, дословно: «Снять пики и точки калибровки»). Опись
        /// спектра из 19 полей показала, что от прежнего прибора сброс
        /// переживали ещё <c>DetectedPeaks</c>, <c>CalibrationPeaks</c> и
        /// <c>CalibrationPoints</c> — измерено на каналах 5000 и 6000 при новой
        /// шкале в 1024, то есть ВНЕ шкалы, ровно как кривая.
        ///
        /// ⚠ А вот <c>DeviceConfigReference</c>, <c>Efficiency</c> с
        /// <c>FileEfficiency</c> и <c>DetectorFeature</c> сброс НЕ трогает — то
        /// же решение Amber, с названной ценой: ссылка на прибор
        /// (в отличие от <c>DeviceConfig</c>) СОХРАНЯЕТСЯ В ФАЙЛ и сегодня
        /// единственный след стёртого прибора, вернуть его после импорта больше
        /// нечем.
        /// </summary>
        private void ResetSpectrumConfig(ResultData data, int numberOfChannels)
        {
            data.EnergySpectrum = new EnergySpectrum(1.0, numberOfChannels);
            data.EnergySpectrum.EnergyCalibration = new PolynomialEnergyCalibration();
            data.BackgroundEnergySpectrum = null;
            data.BackgroundSpectrumPathname = null;
            data.BackgroundSpectrumFile = null;
            data.DeviceConfig = new DeviceConfigInfo();
            // `A260`: прибор снят — снимаются и его модель разрешения, и его
            //   настройки поиска пиков. Настройки заводятся свежие, а НЕ null:
            //   null в них ловится не всюду (`DocEnergySpectrum`, кнопка пиков
            //   на панели графика приводит его к типу без проверки), а пометка
            //   ниже и без того держит `CheckDocument` от выдумывания кривой.
            data.FwhmCalibration = null;
            data.PeakDetectionMethodConfig = new FWHMPeakDetectionMethodConfig();
            data.DeviceConfigWiped = true;
            // `A260`, остаток: решение Amber 06.09.2026, вопросником, дословно —
            //   «Снять пики и точки калибровки». Спектр заведён новый и другой
            //   длины, а найденные пики, пики и точки калибровки остались от
            //   ПРЕЖНЕГО: измерено на канале 5000 при новой шкале в 1024 —
            //   ровно та же беда, что была с кривой разрешения. Точки
            //   калибровки к тому же поехали бы в подгонку шкалы энергий.
            //   ⛔ Списки заводятся ПУСТЫЕ, а не null: к ним приводят без
            //   проверки на null вид калибровки (`Count`, `Sort`, `Add`) — null
            //   был бы новым падением сразу после импорта. (`AMBER280`: пики
            //   стабилизатора `CalibrationPeaks` сняты вместе с ним.)
            //   ⚠ Ссылка на прибор `DeviceConfigReference`, кривая
            //   эффективности (`Efficiency`/`FileEfficiency`) и
            //   `DetectorFeature` сбросом НЕ трогаются — решение Amber того же
            //   вопросника: ссылка сегодня единственный след стёртого прибора
            //   в файле, и вернуть его после импорта больше нечем.
            data.DetectedPeaks = new List<Peak>();
            data.CalibrationPoints = new List<CalibrationPoint>();
            // (`AMBER276`) строки единой калибровки у спектра без кривой — тем же
            //   решением `A260` («Снять пики и точки калибровки»): строки С кривой
            //   ушли вместе с ней (`FwhmCalibration = null` выше)
            data.PendingCalibrationLines = new List<CalibrationPeak>();
            // (`AMBER271`) кривизна тракта — часть калибровки прибора и снимается с
            //   ним: спектр без прибора разбирается с κ = 0, как до правки, и
            //   поля в файл не получает (`ResultData.TractCurvatureSpecified`)
            data.ForgetTractCurvature();
        }

        public bool ImportDocumentLsrmSpe(DocEnergySpectrum doc, string filePath)
        {
            try
            {
                Cursor.Current = Cursors.WaitCursor;
                SampleInfoData info = doc.ActiveResultData.SampleInfo;

                Utils.LsrmSpeData data = Utils.LsrmSpeFile.Parse(File.ReadAllBytes(filePath));

                string fileName = Path.GetFileNameWithoutExtension(filePath);

                StringBuilder note = new StringBuilder();
                if (!string.IsNullOrEmpty(data.Comment))
                {
                    note.AppendLine(data.Comment);
                }
                if (!string.IsNullOrEmpty(data.Nomer))
                {
                    note.AppendLine(string.Format(CultureInfo.InvariantCulture, Resources.LsrmSpeNoteNomer, data.Nomer));
                }
                if (!string.IsNullOrEmpty(data.Geometry))
                {
                    note.AppendLine(string.Format(CultureInfo.InvariantCulture, Resources.LsrmSpeNoteGeometry, data.Geometry));
                }
                if (!string.IsNullOrEmpty(data.Detector))
                {
                    note.AppendLine(string.Format(CultureInfo.InvariantCulture, Resources.LsrmSpeNoteDetector, data.Detector));
                }
                if (!string.IsNullOrEmpty(data.Operator))
                {
                    note.AppendLine(string.Format(CultureInfo.InvariantCulture, Resources.LsrmSpeNoteOperator, data.Operator));
                }

                foreach (KeyValuePair<string, string> bad in data.RejectedFields)
                {
                    note.AppendLine(string.Format(CultureInfo.InvariantCulture, Resources.LsrmSpeNoteBadMassVolume, bad.Key, bad.Value));
                }
                // Проверяем представимость отсчётов и шкалу до изменения документа.
                int numberOfChannels = data.Counts.Length;
                for (int i = 0; i < numberOfChannels; i++)
                {
                    if (data.Counts[i] > int.MaxValue)
                        throw new InvalidDataException(string.Format(CultureInfo.InvariantCulture,
                            Resources.ERRLsrmSpeCountRange, i, data.Counts[i]));
                }

                PolynomialEnergyCalibration energyCalibration = null;
                if (data.EnergyCoefficients != null)
                {
                    double[] coefs = data.EnergyCoefficients;
                    if (coefs.Length > 5)
                    {
                        List<CalibrationPoint> points = new List<CalibrationPoint>();
                        for (int k = 0; k < 9; k++)
                        {
                            int ch = (int)Math.Round((numberOfChannels - 1) * k / 8.0);
                            double energy = 0;
                            for (int j = coefs.Length - 1; j >= 0; j--)
                            {
                                energy = energy * ch + coefs[j];
                            }
                            points.Add(new CalibrationPoint(ch, (decimal)energy, (int)data.Counts[ch]));
                        }
                        coefs = Utils.CalibrationSolver.Solve(points, 4);
                        note.AppendLine(string.Format(CultureInfo.InvariantCulture, Resources.LsrmSpeNoteEnergyFit, data.EnergyCoefficients.Length - 1));
                    }
                    if (coefs.Length < 2)
                    {
                        coefs = new double[] { coefs[0], 0.0 };
                    }

                    energyCalibration = new PolynomialEnergyCalibration();
                    energyCalibration.PolynomialOrder = coefs.Length - 1;
                    energyCalibration.Coefficients = (double[])coefs.Clone();
                    if (!energyCalibration.CheckCalibration(channels: numberOfChannels))
                        throw new InvalidDataException(Resources.CalibrationFunctionError);
                }

                DateTime startTime = ResultData.UnknownStartTime;
                bool startKnown = false;
                if (data.Start.HasValue)
                {
                    DateTime t = DateTime.SpecifyKind(data.Start.Value, DateTimeKind.Local);
                    if (IsStartTimeDisplayable(t))
                    {
                        startTime = t;
                        startKnown = true;
                    }
                }
                TimeSpan elapsed = TimeSpan.FromSeconds(data.RealTime);
                DateTime endTime = startTime.AddSeconds(data.RealTime);
                int presetTime = checked((int)data.RealTime);

                doc.Filename = fileName + ".xml";
                doc.Text = fileName;
                info.Name = string.IsNullOrEmpty(data.Shifr) ? fileName : data.Shifr;
                // масса и объём прежнего документа к новому файлу не относятся: нет в файле — значения по умолчанию
                info.WeightEntered = data.SampleMassGrams.HasValue;
                info.VolumeEntered = data.SampleVolumeMl.HasValue;
                info.Weight = data.SampleMassGrams.HasValue ? data.SampleMassGrams.Value / 1000.0 : 1.0;
                info.Volume = data.SampleVolumeMl.HasValue ? data.SampleVolumeMl.Value / 1000.0 : 1.0;

                bool importWithEmtyConfig = GlobalConfigManager.GetInstance().GlobalConfig.ImportSpectrumWithEmptyConfig;
                bool channelMismatch = doc.ActiveResultData.EnergySpectrum.NumberOfChannels != numberOfChannels;
                if (channelMismatch || importWithEmtyConfig)
                {
                    this.ResetSpectrumConfig(doc.ActiveResultData, numberOfChannels);
                }

                EnergySpectrum energySpectrum = doc.ActiveResultData.EnergySpectrum;
                energySpectrum.Initialize();
                ResultDataStatus resultDataStatus = doc.ActiveResultData.ResultDataStatus;

                long total = 0;
                for (int i = 0; i < numberOfChannels; i++)
                {
                    uint count = data.Counts[i];
                    total += count;
                    energySpectrum.Spectrum[i] = (int)count;
                }
                energySpectrum.TotalPulseCount = total;
                energySpectrum.ValidPulseCount = total;
                energySpectrum.LiveTime = data.LiveTime;
                energySpectrum.MeasurementTime = data.RealTime;
                resultDataStatus.TotalTime = elapsed;
                resultDataStatus.ElapsedTime = elapsed;
                resultDataStatus.PresetTime = presetTime;

                info.Time = startTime;
                doc.ActiveResultData.StartTime = startTime;
                doc.ActiveResultData.EndTime = endTime;

                if (energyCalibration != null) energySpectrum.EnergyCalibration = energyCalibration;

                string rejectedFwhmReason = null;
                // Кривая ЛСРМ прежнего импорта к новому файлу не относится.
                DropLsrmFwhm(doc.ActiveResultData);
                if (data.FwhmCoefficients != null && energyCalibration != null)
                {
                    string fwhmWhy;
                    FwhmCalibration fwhm = LsrmFwhmModel(data.FwhmCoefficients, energyCalibration, numberOfChannels, out fwhmWhy);
                    if (fwhm != null)
                    {
                        doc.ActiveResultData.FwhmCalibration = fwhm;
                    }
                    else
                    {
                        note.AppendLine(fwhmWhy ?? Resources.LsrmSpeNoteFwhmSkipped);
                        rejectedFwhmReason = fwhmWhy;
                    }
                }

                // Предупреждения об отсутствующих данных
                List<string> missing = LsrmImportMarks.MissingDataWarnings(data);
                missing.ForEach(s => note.AppendLine(s));
                info.Note = note.ToString();
                doc.ActiveResultData.LsrmMarks = new LsrmImportMarks
                {
                    HadMass = data.SampleMassGrams.HasValue,
                    HadVolume = data.SampleVolumeMl.HasValue,
                    WeightAtImport = info.Weight,
                    VolumeAtImport = info.Volume
                };
                LsrmCompleteMarks(doc.ActiveResultData, data, (string)info.Note);
                doc.ActiveResultData.LsrmMarks.RememberEnergy(data, energySpectrum.EnergyCalibration);
                if (missing.Count > 0) AppUi.Report(filePath + Environment.NewLine + string.Join(Environment.NewLine, missing), "", MessageBoxIcon.Warning);

                if (rejectedFwhmReason != null) RememberFwhmRefusal(doc.ActiveResultData, rejectedFwhmReason);
                this.ReportMissingFwhmCalibration(doc, filePath);
                if (!startKnown)
                {
                    AppUi.Report(string.Format(CultureInfo.InvariantCulture, Resources.ERRMissingStartDateTime, 1), "", MessageBoxIcon.None);
                }
                return true;
            }
            catch (Utils.LsrmSpeFormatException ex)
            {
                string text;
                switch (ex.Failure)
                {
                    case Utils.LsrmSpeFailure.TextVariant:
                        text = string.Format(Resources.ERRLsrmSpeTextVariant, filePath);
                        break;
                    case Utils.LsrmSpeFailure.NoMarker:
                        text = string.Format(Resources.ERRLsrmSpeNoMarker, filePath);
                        break;
                    case Utils.LsrmSpeFailure.Truncated:
                        text = string.Format(Resources.ERRLsrmSpeTruncated, filePath);
                        break;
                    case Utils.LsrmSpeFailure.NoData:
                        text = string.Format(Resources.ERRLsrmSpeNoData, filePath);
                        break;
                    default:
                        text = ex.Message;
                        break;
                }
                if (!AppUi.HasWindows)
                {
                    throw new InvalidOperationException("BecqMoni: импорт LSRM .spe не выполнен (" + AppUi.Where(filePath) + "): " + ex.Message, ex);
                }
                AppUi.Report(text, Resources.ErrorDialogTitle, MessageBoxIcon.Error);
                return false;
            }
            catch (Exception ex)
            {
                string text = string.Format(Resources.ERRFileOpenFailure, filePath, DetailWithStack(ex));
                if (!AppUi.HasWindows)
                {
                    throw new InvalidOperationException("BecqMoni: импорт LSRM .spe оборвался (" + AppUi.Where(filePath) + "): " + Detail(ex) + ". Документ остался разобранным наполовину.", ex);
                }
                AppUi.Report(text, Resources.ErrorDialogTitle, MessageBoxIcon.Error);
                return false;
            }
            finally
            {
                Cursor.Current = Cursors.Default;
            }
        }

        public void ExportDocumentLsrmSpe(DocEnergySpectrum doc)
        {
            SaveFileDialog saveFileDialog = new SaveFileDialog();
            saveFileDialog.Title = Resources.LsrmSpeExportDialogTitle;
            saveFileDialog.Filter = Resources.LsrmSpeFileFilter;
            saveFileDialog.FilterIndex = 1;
            saveFileDialog.RestoreDirectory = true;
            saveFileDialog.FileName = doc.Text.Trim(new char[] { '*', ' ' }) + ".spe";

            if (saveFileDialog.ShowDialog() != DialogResult.OK)
            {
                return;
            }

            string fileName = saveFileDialog.FileName;
            Cursor.Current = Cursors.WaitCursor;
            try
            {
                this.WriteLsrmSpeFile(doc, fileName);
                if (this.LastLsrmExportNote != null)
                {
                    AppUi.Report(this.LastLsrmExportNote, Resources.LsrmSpeExportDialogTitle, MessageBoxIcon.Warning);
                }
            }
            catch (Exception ex)
            {
                if (!AppUi.HasWindows)
                {
                    throw new InvalidOperationException("BecqMoni: экспорт LSRM .spe не записан (" + AppUi.Where(fileName) + "): " + ex.Message, ex);
                }
                AppUi.Report(string.Format(Resources.ERRFileSaveFailure, fileName, ex.Message), Resources.ErrorDialogTitle, MessageBoxIcon.Error);
            }
            finally
            {
                Cursor.Current = Cursors.Default;
            }
        }

        public void WriteLsrmSpeFile(DocEnergySpectrum doc, string fileName)
        {
            RequireReliableLiveTime(doc.ActiveResultData.EnergySpectrum);
            ResultData resultData = doc.ActiveResultData;
            EnergySpectrum energySpectrum = resultData.EnergySpectrum;
            SampleInfoData info = resultData.SampleInfo;

            Utils.LsrmSpeData data = new Utils.LsrmSpeData();

            uint[] counts = new uint[energySpectrum.Spectrum.Length];
            for (int i = 0; i < energySpectrum.Spectrum.Length; i++)
            {
                int val = energySpectrum.Spectrum[i];
                counts[i] = val < 0 ? 0u : (uint)val;
            }
            data.Counts = counts;

            data.LiveTime = energySpectrum.LiveTime;
            data.RealTime = energySpectrum.MeasurementTime;

            // Начало измерения — StartTime результата; время пробы — только если его нет
            DateTime startMoment = resultData.StartTime != ResultData.UnknownStartTime ? resultData.StartTime : info.Time;
            data.Start = startMoment == ResultData.UnknownStartTime ? (DateTime?)null : ToLocalInstant(startMoment);

            data.Shifr = info.Name ?? "";
            data.Comment = info.Note ?? "";

            data.SampleMassGrams = LsrmMassForExport(resultData);
            data.SampleVolumeMl = LsrmVolumeForExport(resultData);

            PolynomialEnergyCalibration cal = energySpectrum.EnergyCalibration as PolynomialEnergyCalibration;
            if (cal != null && cal.Coefficients != null)
            {
                int len = Math.Min(cal.Coefficients.Length, cal.PolynomialOrder + 1);
                data.EnergyCoefficients = new double[len];
                Array.Copy(cal.Coefficients, data.EnergyCoefficients, len);
                data.EnergyMaxKeV = cal.ChannelToEnergy(data.Counts.Length - 1);
            }

            this.LastLsrmExportNote = null;
            if (cal != null)
            {
                string fwhmRefusal;
                data.FwhmCoefficients = LsrmFwhmForExport(resultData, cal, data.Counts.Length, out fwhmRefusal);
                this.LastLsrmExportNote = fwhmRefusal;
            }

            LsrmFillCard(resultData, data);
            // Шкала, которую программа подставила вместо отсутствующей в файле, в новый файл не пишется.
            if (resultData.LsrmMarks != null && resultData.LsrmMarks.EnergyIsStandIn(cal))
            {
                data.EnergyCoefficients = null;
                data.FwhmCoefficients = null;
                data.EnergyMaxKeV = null;
            }
            if (Utils.LsrmSpeFile.HasUnsupportedDegree(data.EnergyCoefficients) ||
                Utils.LsrmSpeFile.HasUnsupportedDegree(data.FwhmCoefficients))
                throw new InvalidDataException(Resources.ERRLsrmSpeDegree);
            byte[] bytes = Utils.LsrmSpeFile.Build(data);
            Utils.AtomicFileWriter.Write(fileName, stream =>
            {
                stream.Write(bytes, 0, bytes.Length);
            });
        }


        /// <summary>
        /// Кривая ширины LSRM переносится в модель документа как есть, без подгонки: коэффициенты файла (кэВ, полином от √E)
        /// и снимок энергетической калибровки на момент импорта. null — модель негодна (ширина не положительна или не монотонна).
        /// </summary>
        static FwhmCalibration LsrmFwhmModel(double[] c, PolynomialEnergyCalibration cal, int channels, out string why)
        {
            why = null;
            if (c == null || cal == null || cal.Coefficients == null || channels <= 0) return null;
            int len = Math.Min(cal.PolynomialOrder + 1, cal.Coefficients.Length);
            double[] energy = new double[len];
            Array.Copy(cal.Coefficients, energy, len);
            LsrmSqrtPolyFwhmCalibration model = LsrmSqrtPolyFwhmCalibration.Create(c, energy, channels);
            if (model.PerformCalibration(channels)) return model;
            why = string.Format(CultureInfo.InvariantCulture, Resources.LsrmSpeFwhmRejected, model.FirstValidChannel, model.LastValidChannel, channels);
            return null;
        }

        static double[] LsrmFwhmFromCalibration(FwhmCalibration f, PolynomialEnergyCalibration cal, int channels)
        {
            if (f == null || cal == null || channels <= 0) return null;

            List<double> xs = new List<double>();
            List<double> ys = new List<double>();
            HashSet<int> usedChannels = new HashSet<int>();

            for (int k = 0; k < 12; k++)
            {
                int ch = (int)Math.Round((channels - 1) * (k + 1) / 12.0);
                if (usedChannels.Contains(ch)) continue;
                usedChannels.Add(ch);

                double e = cal.ChannelToEnergy(ch);
                if (e <= 0) continue;

                double de = cal.ChannelToEnergy(ch + 0.5) - cal.ChannelToEnergy(ch - 0.5);
                if (de <= 0) continue;

                double w = f.ChannelToFwhm(ch) * de;
                if (w <= 0 || double.IsNaN(w) || double.IsInfinity(w)) continue;

                xs.Add(Math.Sqrt(e));
                ys.Add(w);
            }

            if (xs.Count < 4) return null;

            double[] xArr = xs.ToArray();
            double[] yArr = ys.ToArray();

            return MathNet.Numerics.Fit.Polynomial(xArr, yArr, 3);
        }

        public string LastLsrmExportNote { get; private set; }

        // допуск расхождения пересчитанной кривой с кривой документа 5 %: порядок погрешности подгонки ширины пика по спектру, шире — уже другая кривая.
        const double LsrmFwhmTolerance = 0.05;

        // Старые импортёры могут вернуть отказ уже после записи части каналов.
        // При замене спектра с карточкой пробы разбираем файл на отдельном шаблоне.
        // N42 и SpecUtils копируют именно его, поэтому старая кривая не попадёт и
        // в дополнительные спектры. Обычный импорт в пустую вкладку остаётся прежним.
        void ImportReplacing(DocEnergySpectrum doc, Func<bool> core)
        {
            ResultData original = doc.ActiveResultData;
            SampleInfoData info = original.SampleInfo;
            if (original.LsrmMarks == null && !(original.FwhmCalibration is LsrmSqrtPolyFwhmCalibration)
                && !info.WeightEntered && !info.VolumeEntered && info.Weight == 1.0 && info.Volume == 1.0)
            {
                core();
                return;
            }

            ResultDataFile previous = doc.ResultDataFile;
            int index = doc.ActiveResultDataIndex;
            string filename = doc.Filename, title = doc.Text;
            bool dirty = doc.Dirty;
            ResultData template = NewResultDataLike(original);
            template.Visible = original.Visible;
            template.Selected = original.Selected;
            template.Efficiency = original.Efficiency;
            template.FileEfficiency = original.FileEfficiency;
            template.EnergySpectrum = new EnergySpectrum(1.0, original.EnergySpectrum.NumberOfChannels);
            template.EnergySpectrum.EnergyCalibration = original.EnergySpectrum.EnergyCalibration?.Clone();
            DropLsrmFwhm(template);
            var prepared = new ResultDataFile { FormatVersion = previous.FormatVersion };
            prepared.ResultDataList.Add(template);
            try
            {
                doc.ResultDataFile = prepared;
                doc.ActiveResultDataIndex = 0;
                if (!core()) return;
                previous.ResultDataList.RemoveAt(index);
                previous.ResultDataList.InsertRange(index, prepared.ResultDataList);
            }
            finally
            {
                doc.ResultDataFile = previous;
                doc.ActiveResultDataIndex = index;
                if (ReferenceEquals(doc.ActiveResultData, original))
                {
                    if (doc.Filename != filename) doc.Filename = filename;
                    if (doc.Dirty != dirty) doc.Dirty = dirty;
                    doc.Text = title;
                }
            }
        }

        // Кривая ЛСРМ прежнего файла новому спектру не принадлежит. На её место встаёт то же, что у спектра без своей
        // кривой, — кривая прибора (она и сама может быть кривой ЛСРМ, сохранённой в настройки прибора).
        void DropLsrmFwhm(ResultData data)
        {
            if (!(data.FwhmCalibration is LsrmSqrtPolyFwhmCalibration)) return;
            var cfg = data.DeviceConfig != null ? data.DeviceConfig.PeakDetectionMethodConfig as FWHMPeakDetectionMethodConfig : null;
            string refusal = null;
            data.FwhmCalibration = cfg != null && data.EnergySpectrum != null ? StandInFwhm(data, cfg, out refusal) : null;
            RememberFwhmRefusal(data, refusal);
        }

        static void LsrmCompleteMarks(ResultData rd, Utils.LsrmSpeData data, string noteText)
        {
            var m = rd.LsrmMarks;
            if (m == null) return;

            m.Nomer = data.Nomer;
            m.Geometry = data.Geometry;
            m.Detector = data.Detector;
            m.Operator = data.Operator;
            m.TypeName = data.TypeName;
            m.ConfigName = data.ConfigName;
            m.Comment = data.Comment;
            m.NoteAtImport = noteText;
        }

        static bool IsDefaultFwhmCurve(ResultData resultData, PolynomialEnergyCalibration cal)
        {
            if (resultData.FwhmCalibration == null || cal == null)
                return false;

            var cfg = resultData.PeakDetectionMethodConfig as FWHMPeakDetectionMethodConfig;
            if (cfg == null)
                return false;

            var def = FwhmCalibration.DefaultCalibration(cfg, cal);
            if (def == null)
                return false;

            if (resultData.FwhmCalibration.GetType() != def.GetType())
                return false;

            if (resultData.FwhmCalibration.Coefficients == null || def.Coefficients == null)
                return false;

            if (resultData.FwhmCalibration.Coefficients.Length != def.Coefficients.Length)
                return false;

            for (int i = 0; i < resultData.FwhmCalibration.Coefficients.Length; i++)
            {
                double a = resultData.FwhmCalibration.Coefficients[i];
                double b = def.Coefficients[i];
                if (Math.Abs(a - b) > 1e-9 * Math.Max(1.0, Math.Abs(a)))
                    return false;
            }

            return true;
        }

        static bool LsrmFwhmSane(double[] c, ResultData rd, PolynomialEnergyCalibration cal, int channels, out string why)
        {
            why = null;
            double emin = cal.ChannelToEnergy(0);
            double emax = cal.ChannelToEnergy(channels - 1);

            // проверка положительности ширины пика
            double eStart = Math.Max(30.0, emin);
            double eEnd = Math.Min(3000.0, emax);
            for (double e = eStart; e <= eEnd; e += 10.0)
            {
                double w = 0;
                for (int k = 0; k < c.Length; k++)
                {
                    w += c[k] * Math.Pow(Math.Sqrt(e), k);
                }
                if (!(w > 0))
                {
                    why = string.Format(CultureInfo.InvariantCulture, Resources.LsrmSpeReasonNegative, e.ToString("0.#", CultureInfo.InvariantCulture));
                    return false;
                }
            }

            // проверка согласованности с кривой документа
            if (rd.FwhmCalibration != null)
            {
                double[] targets = { 100.0, 661.7, 1460.0, 2614.0 };
                foreach (double e in targets)
                {
                    if (e < emin || e > emax) continue;

                    int ch = -1;
                    for (int i = 1; i < channels; i++)
                    {
                        if (cal.ChannelToEnergy(i) >= e)
                        {
                            ch = i;
                            break;
                        }
                    }
                    if (ch == -1) continue;

                    // ширина кривой документа — при самой энергии e (линейная доля канала), а не на первом канале с E >= e:
                    // иначе граница допуска зависит от шага шкалы и ±5 % ведут себя несимметрично
                    double e0 = cal.ChannelToEnergy(ch - 1), e1 = cal.ChannelToEnergy(ch);
                    double chf = e1 > e0 ? (ch - 1) + (e - e0) / (e1 - e0) : ch;
                    double docW = rd.FwhmCalibration.ChannelToFwhm(chf) * (cal.ChannelToEnergy(chf + 0.5) - cal.ChannelToEnergy(chf - 0.5));
                    if (!(docW > 0)) continue;

                    double w = 0;
                    for (int k = 0; k < c.Length; k++)
                    {
                        w += c[k] * Math.Pow(Math.Sqrt(e), k);
                    }

                    double dev = Math.Abs(w - docW) / docW;
                    if (dev > LsrmFwhmTolerance + 1e-9) // граница включена с обеих сторон; 1e-9 — шум округления
                    {
                        why = string.Format(CultureInfo.InvariantCulture, Resources.LsrmSpeReasonDeviation,
                            (dev * 100.0).ToString("0.#", CultureInfo.InvariantCulture),
                            e.ToString("0.#", CultureInfo.InvariantCulture),
                            (LsrmFwhmTolerance * 100.0).ToString("0.#", CultureInfo.InvariantCulture));
                        return false;
                    }
                }
            }

            return true;
        }

        static double[] LsrmFwhmForExport(ResultData rd, PolynomialEnergyCalibration cal, int channels, out string refusal)
        {
            refusal = null;
            if (rd == null) return null;

            LsrmSqrtPolyFwhmCalibration lsrmModel = rd.FwhmCalibration as LsrmSqrtPolyFwhmCalibration;
            if (lsrmModel != null)
            {
                // Исходная кривая ЛСРМ пишется как есть (кэВ, полином от √E): энергетическая калибровка здесь ни при чём.
                return (double[])lsrmModel.Coefficients.Clone();
            }

            if (cal == null || rd.FwhmCalibration == null)
                return null;

            if (IsDefaultFwhmCurve(rd, cal))
            {
                refusal = string.Format(CultureInfo.InvariantCulture, Resources.LsrmSpeFwhmNotWritten, Resources.LsrmSpeReasonDefault);
                return null;
            }

            var c = LsrmFwhmFromCalibration(rd.FwhmCalibration, cal, channels);
            if (c == null)
            {
                refusal = string.Format(CultureInfo.InvariantCulture, Resources.LsrmSpeFwhmNotWritten, Resources.LsrmSpeReasonFit);
                return null;
            }

            if (!LsrmFwhmSane(c, rd, cal, channels, out string why))
            {
                refusal = string.Format(CultureInfo.InvariantCulture, Resources.LsrmSpeFwhmNotWritten, why);
                return null;
            }

            return c;
        }

        static double? LsrmMassForExport(ResultData rd)
        {
            double w = rd.SampleInfo.Weight;
            if (w <= 0) return null;

            bool write = rd.SampleInfo.WeightEntered || (rd.LsrmMarks != null && rd.LsrmMarks.HadMass) || w != 1.0;
            return write ? (double?)(w * 1000.0) : null;
        }

        static double? LsrmVolumeForExport(ResultData rd)
        {
            double v = rd.SampleInfo.Volume;
            if (v <= 0) return null;

            bool write = rd.SampleInfo.VolumeEntered || (rd.LsrmMarks != null && rd.LsrmMarks.HadVolume) || v != 1.0;
            return write ? (double?)(v * 1000.0) : null;
        }

        static void LsrmFillCard(ResultData rd, Utils.LsrmSpeData data)
        {
            if (rd.LsrmMarks == null) return;

            data.Nomer = rd.LsrmMarks.Nomer;
            data.Geometry = rd.LsrmMarks.Geometry;
            data.Detector = rd.LsrmMarks.Detector;
            data.Operator = rd.LsrmMarks.Operator;
            data.TypeName = rd.LsrmMarks.TypeName;
            data.ConfigName = rd.LsrmMarks.ConfigName;

            // После чтения .xml переносы строк в примечании и в его снимке могут различаться.
            if (((string)rd.SampleInfo.Note ?? "").Replace("\r\n", "\n") == (rd.LsrmMarks.NoteAtImport ?? "").Replace("\r\n", "\n"))
            {
                data.Comment = rd.LsrmMarks.Comment ?? "";
            }
        }

        string ReadUntilSection(StreamReader streamReader, string sectionHeader)
        {
            string line;
            while ((line = streamReader.ReadLine()) != null)
            {
                if (line == sectionHeader)
                {
                    return line;
                }
            }
            throw new InvalidDataException(string.Format("Section '{0}' was not found in the GBS file.", sectionHeader));
        }

        // Token: 0x040000B9 RID: 185
        const string extension = ".xml";

        // Token: 0x040000BA RID: 186
        int serial = 1;

        // Token: 0x040000BB RID: 187
        List<DocEnergySpectrum> documentList = new List<DocEnergySpectrum>();

        // Token: 0x040000BC RID: 188
        static DocumentManager instance = new DocumentManager();

        // Token: 0x040000BD RID: 189
        double defaultEnergyScale;

        XmlWriterSettings xmlSettings = new XmlWriterSettings
        {
            Encoding = Encoding.UTF8,
            Indent = true
        };
    }
}
