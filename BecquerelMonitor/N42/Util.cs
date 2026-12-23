using BecquerelMonitor.Properties;
using BecquerelMonitor.Utils;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Remoting.Channels;
using System.Windows.Forms;
using System.Xml;
using Windows.Networking;

namespace BecquerelMonitor.N42
{
    public class Util
    {
        public Util()
        {

        }

        public RadInstrumentData ExportToN42(DocEnergySpectrum doc)
        {
            foreach (var result in doc.ResultDataFile.ResultDataList)
            {
                DocumentManager.RequireReliableLiveTime(result.EnergySpectrum);
                DocumentManager.RequireReliableLiveTime(result.BackgroundEnergySpectrum);
            }
            RadInstrumentData rad = new RadInstrumentData();

            //RadInstrumentInformation
            rad.RadInstrumentInformation = new RadInstrumentInformation[1];
            rad.RadInstrumentInformation[0] = new RadInstrumentInformation();
            // П284: производитель и модель — по типу прибора документа, а не
            //   «KB Radar / ATOM Spectra» у всех (см. InstrumentMakerAndModel).
            InstrumentMakerAndModel(doc.ActiveResultData, out string manufacturer, out string model);
            rad.RadInstrumentInformation[0].RadInstrumentManufacturerName = manufacturer;
            rad.RadInstrumentInformation[0].RadInstrumentModelName = model;
            rad.RadInstrumentInformation[0].RadInstrumentVersion = new RadInstrumentVersion[3];
            rad.RadInstrumentInformation[0].RadInstrumentVersion[0] = new RadInstrumentVersion();
            rad.RadInstrumentInformation[0].RadInstrumentVersion[0].RadInstrumentComponentName = "Hardware";
            rad.RadInstrumentInformation[0].RadInstrumentVersion[0].RadInstrumentComponentVersion = doc.ActiveResultData.DeviceConfig.Name;
            rad.RadInstrumentInformation[0].RadInstrumentVersion[1] = new RadInstrumentVersion();
            rad.RadInstrumentInformation[0].RadInstrumentVersion[1].RadInstrumentComponentName = "SoftwareName";
            rad.RadInstrumentInformation[0].RadInstrumentVersion[1].RadInstrumentComponentVersion = "BecqMoni";
            rad.RadInstrumentInformation[0].RadInstrumentVersion[2] = new RadInstrumentVersion();
            rad.RadInstrumentInformation[0].RadInstrumentVersion[2].RadInstrumentComponentName = "Software";
            rad.RadInstrumentInformation[0].RadInstrumentVersion[2].RadInstrumentComponentVersion = GlobalConfigManager.GetInstance().VersionString;

            int SpectrumCount = doc.ResultDataFile.ResultDataList.Count;

            int bgcount = 0;
            for (int i = 0; i < SpectrumCount; i++)
            {
                if (doc.ResultDataFile.ResultDataList[i].BackgroundEnergySpectrum != null)
                {
                    bgcount++;
                }
            }

            rad.EnergyCalibration = new EnergyCalibration[SpectrumCount + bgcount];
            rad.RadMeasurement = new RadMeasurement[SpectrumCount + bgcount];

            int j = 0;
            for (int i = 0; i < SpectrumCount; i++)
            {
                string calibrationId = "SpectrumCalibration-" + i.ToString(CultureInfo.InvariantCulture);
                string idMeasurement = "SpectrumMeasurement-" + i.ToString(CultureInfo.InvariantCulture);
                string measurementClassCode = "Foreground";
                string idSpectrum = "SpectrumData";
                string idGrossCounts = "GrossForeground";
                rad.EnergyCalibration[j] = AddCalibration(doc.ResultDataFile.ResultDataList[i].EnergySpectrum, calibrationId);
                rad.RadMeasurement[j] = AddMeasurement(doc.ResultDataFile.ResultDataList[i], idMeasurement, measurementClassCode, idSpectrum, calibrationId, idGrossCounts);
                j++;

                if (doc.ResultDataFile.ResultDataList[i].BackgroundEnergySpectrum != null)
                {
                    calibrationId = "BackgroundCalibration-" + i.ToString(CultureInfo.InvariantCulture);
                    idMeasurement = "BackgroundMeasurement-" + i.ToString(CultureInfo.InvariantCulture);
                    measurementClassCode = "Background";
                    idSpectrum = "BackgroundData";
                    idGrossCounts = "GrossBackground";
                    rad.EnergyCalibration[j] = AddCalibration(doc.ResultDataFile.ResultDataList[i].BackgroundEnergySpectrum, calibrationId);
                    rad.RadMeasurement[j] = AddMeasurement(doc.ResultDataFile.ResultDataList[i], idMeasurement, measurementClassCode, idSpectrum, calibrationId, idGrossCounts);
                    j++;
                }
            }

            return rad;
        }

        /// <summary>
        /// Производитель, который пишется в N42 за любой прибор, у которого точное
        /// название изготовителя в дереве не установлено (П284).
        /// </summary>
        internal const string FallbackManufacturer = "BecqMoni";

        /// <summary>
        /// ⛔ П284 (14.10.2026): ПРОИЗВОДИТЕЛЬ И МОДЕЛЬ В N42 — ПО ТИПУ ПРИБОРА
        /// ДОКУМЕНТА. Решение Amber 14.10.2026 вопросником, дословно:
        /// «Производитель по прибору + назвать потери (Рекомендую)» — описание
        /// выбранного: «Производитель/модель по типу прибора, иначе «BecqMoni /
        /// имя конфигурации»». Прежде экспорт писал «KB Radar / ATOM Spectra» за
        /// ЛЮБОЙ прибор (замер П263: 785 файлов из 785, в том числе RadiaCode,
        /// Obsidian, Amplituda).
        ///
        /// ⛔ НАЗВАНИЯ НЕ ВЫДУМАНЫ — только те, что есть в дереве (таблица с
        /// источниками — журнал `handover/handover-2026-10-14-p284-n42-maker-losses.md`):
        /// * <c>AtomSpectraVCP</c> — «KB Radar» / «ATOM Spectra»: прежняя запись
        ///   автора этого кода; так же («KB Radar») подписывает свои N42 сама
        ///   программа AtomSpectra (журналы П137, П151);
        /// * <c>AmplitudaUSB</c> — «Amplituda» / «Progress spectrometer»: так блок
        ///   называет себя по USB (PR #34, шапки <c>AmplitudaUsbDeviceConfig</c> и
        ///   <c>AmplitudaUsbProtocol</c>);
        /// * прочие (<c>AmplitudaSerial</c> — «БДЭГ-3-2 НПП «Доза» и родственные», то
        ///   есть изготовитель типом не определён; <c>RadiaCode</c>,
        ///   <c>Obsidian</c> — изготовителя в дереве нет; звуковой вход — прибора
        ///   нет вовсе) — «BecqMoni» / имя конфигурации прибора.
        ///
        /// ⚠ Прибор спектра не найден в конфигурации (<c>DeviceConfig</c> — пустая
        /// заготовка без <c>Guid</c>: файл с чужой машины, сброс `A260`) — тип
        /// неизвестен, и модель берётся из ссылки на прибор, сохранённой в файле
        /// (<c>DeviceConfigReference.Name</c>, единственный след прибора). Нет и
        /// её — «Unknown», умолчание схемы (<see cref="RadInstrumentInformation"/>).
        ///
        /// ⚠ Признак происхождения файла для импорта — НЕ изготовитель, а
        /// «SoftwareName» = «BecqMoni» (<see cref="IsWrittenByAtomSpectra"/>,
        /// `AMBER87`), поэтому смена изготовителя круг «мы → файл → мы» не трогает.
        /// </summary>
        internal static void InstrumentMakerAndModel(ResultData data, out string manufacturer, out string model)
        {
            DeviceConfigInfo config = data != null ? data.DeviceConfig : null;
            bool resolved = config != null && !string.IsNullOrEmpty(config.Guid);
            InputDeviceConfig input = resolved ? config.InputDeviceConfig : null;

            if (input is AtomSpectraDeviceConfig)
            {
                manufacturer = "KB Radar";
                model = "ATOM Spectra";
                return;
            }
            if (input is AmplitudaUsbDeviceConfig)
            {
                manufacturer = "Amplituda";
                model = "Progress spectrometer";
                return;
            }

            manufacturer = FallbackManufacturer;
            string name = resolved ? config.Name : null;
            if (string.IsNullOrWhiteSpace(name) && data != null && data.DeviceConfigReference != null)
            {
                name = data.DeviceConfigReference.Name;
            }
            model = string.IsNullOrWhiteSpace(name) ? new RadInstrumentInformation().RadInstrumentModelName : name;
        }

        private RadMeasurement AddMeasurement(ResultData data, string idMeasurement, string measurementClassCode, string idSpectrum, string idEnergyCalibration, string idGrossCounts)
        {
            RadMeasurement rad;
            if (measurementClassCode == "Foreground")
            {
                rad = new RadMeasurement
                {
                    id = idMeasurement, //"SpectrumMeasurement",
                    MeasurementClassCode = measurementClassCode, // "Foreground",
                    StartDateTime = N42DateTime(data.StartTime),
                    RealTimeDuration = N42Duration(data.EnergySpectrum.MeasurementTime),
                    //RadMeasurement -> Spectrum
                    Spectrum = new Spectrum[1]
                };
                rad.Spectrum[0] = new Spectrum
                {
                    id = idSpectrum, //"SpectrumData",
                    energyCalibrationReference = idEnergyCalibration, //rad.EnergyCalibration[0].id,
                    // ⛔ (П322, решение Amber 15.10.2026 «Живое или полное (Рекомендую)»)
                    //    В ФАЙЛ ИДЁТ ЗНАМЕНАТЕЛЬ ПРИЛОЖЕНИЯ, А НЕ ПОЛЕ КАК ЕСТЬ. Живое
                    //    время 0 у приложения значит «не задано», и делит оно тогда на
                    //    ПОЛНОЕ (`EffectiveLiveTime`, `AMBER35`). Прежде сюда писалось
                    //    поле LiveTime как есть, и у спектров без живого времени (585
                    //    из 907 у Amber и в корпусе, П311) в файле стояло «PT0S»:
                    //    SpecUtils / InterSpec читали «детектор был жив 0 секунд».
                    //    Спектр с заданным живым временем пишется побайтно как прежде;
                    //    при повторном импорте у спектра без живого времени поле
                    //    «живое» станет равным полному — знаменатель тот же, числа
                    //    разбора те же (`P322N42LiveProbe`).
                    LiveTimeDuration = N42Duration(data.EnergySpectrum.EffectiveLiveTime)
                };
                rad.Spectrum[0].ChannelData.SpectrumFromArray(data.EnergySpectrum.Spectrum);

                //RadMeasurement -> GrossCounts
                rad.GrossCounts = new GrossCounts[1];
                rad.GrossCounts[0] = new GrossCounts
                {
                    id = idGrossCounts, //"GrossForeground",
                    TotalCounts = N42Count(data.EnergySpectrum.TotalPulseCount)
                };
            } else
            {
                rad = new RadMeasurement
                {
                    id = idMeasurement, //"SpectrumMeasurement",
                    MeasurementClassCode = measurementClassCode, // "Background",
                    StartDateTime = N42DateTime(data.StartTime),
                    RealTimeDuration = N42Duration(data.BackgroundEnergySpectrum.MeasurementTime),
                    //RadMeasurement -> Spectrum
                    Spectrum = new Spectrum[1]
                };
                rad.Spectrum[0] = new Spectrum
                {
                    id = idSpectrum, //"SpectrumData",
                    energyCalibrationReference = idEnergyCalibration, //rad.EnergyCalibration[0].id,
                    // ⛔ `A155`: ЖИВОЕ ВРЕМЯ ФОНА — ЖИВОЕ, А НЕ ПОЛНОЕ. Прежде сюда
                    //    писалось BackgroundEnergySpectrum.MeasurementTime, то есть
                    //    ПОЛНОЕ время фона, а поле LiveTime фона не выгружалось
                    //    ВООБЩЕ. Измерено 05.09.2026 на 11 файлах дерева с фоном: у
                    //    экспортированного фона «изм» и «живое» после круга равнялись друг
                    //    другу, потому что в файл уходило одно и то же число.
                    //    ⚠ Это не косметика: живое время стоит в ЗНАМЕНАТЕЛЕ скорости
                    //    счёта фона, и подмена его полным занижает скорость ровно на
                    //    мёртвое время прибора — у переднего спектра то же поле
                    //    выгружается честно (ветка Foreground выше), то есть разница
                    //    вносилась ТОЛЬКО в фон и вычитание фона переставало быть
                    //    вычитанием той же величины.
                    // ⛔ (П322) Как у переднего спектра выше: живое, если задано, иначе
                    //    полное — знаменатель, на который фон делит само приложение.
                    LiveTimeDuration = N42Duration(data.BackgroundEnergySpectrum.EffectiveLiveTime)
                };
                rad.Spectrum[0].ChannelData.SpectrumFromArray(data.BackgroundEnergySpectrum.Spectrum);

                //RadMeasurement -> GrossCounts
                rad.GrossCounts = new GrossCounts[1];
                rad.GrossCounts[0] = new GrossCounts
                {
                    id = idGrossCounts, //"GrossBackground",
                    TotalCounts = N42Count(data.BackgroundEnergySpectrum.TotalPulseCount)
                };
            }
            return rad;
        }

        private EnergyCalibration AddCalibration(EnergySpectrum input, string id)
        {
            PolynomialEnergyCalibration energyCalibration = (PolynomialEnergyCalibration)input.EnergyCalibration;
            EnergyCalibration output = new EnergyCalibration();
            output.id = id;
            // ⛔ `AMBER73` (П138, 22.09.2026): В ФАЙЛ ИДЁТ ПОЛИНОМ ПО НИЖНИМ
            //    КРАЯМ КАНАЛОВ, А НЕ ПО ЦЕНТРАМ. Приложение свою шкалу строит
            //    и читает ЦЕНТРАМИ (пары «центроид пика — энергия линии»), а
            //    CoefficientValues файла с этого дня понимается краями на обоих
            //    импортах — решение Amber 22.09.2026 «ввоз и вывоз согласованно».
            //    Перекладка стоит ЗДЕСЬ, в единственном месте экспорта, и тем же
            //    приёмом, что у импорта (ChannelCentrePolynomialToEdges — точная
            //    обратная к EdgePolynomialToChannelCentres), иначе круг
            //    «мы → файл → мы» разъехался бы на h/2.
            double[] edgeCoefficients = ChannelCentrePolynomialToEdges(energyCalibration.Coefficients);
            for (int i = 0; i < edgeCoefficients.Length; i++)
            {
                // ⛔ `A148`: ФОРМАТ "R", А НЕ ToString(). Без формата double
                //    печатается как «G15», то есть пятнадцатью значащими
                //    цифрами, а для точного обратного чтения их нужно
                //    семнадцать. Измерено 05.09.2026 на 12 выгруженных файлах:
                //    коэффициенты расходились у 9 из 12, относительно до
                //    3.451E-15, а по шкале — до 7.7E-12 кэВ. Величина физически
                //    ничтожна, но круг «экспорт → импорт» из-за неё не сходился
                //    ТОЧНО, и всякая побайтовая приёмка на нём слепла.
                output.CoefficientValues = output.CoefficientValues
                    + N42Number(edgeCoefficients[i]) + " ";

            }
            // ⛔ `A146`: ЗДЕСЬ БЫЛА .Replace(',', '.') — ПОЛОВИНА ПОЧИНКИ, И ЕЁ БОЛЬШЕ НЕТ.
            //    Про запятую в этом классе знали и правили её ровно у коэффициентов,
            //    а у длительностей и даты нет. Подмена символа лечила только те
            //    культуры, у которых разделитель дробной части — запятая: у fa-IR
            //    это U+066B, и там она не помогала вовсе. Теперь число печатается
            //    инвариантной культурой ИЗНАЧАЛЬНО, и подменять в нём нечего.
            return output;
        }

        // ==================================================================
        // ЧИСЛО, ДЛИТЕЛЬНОСТЬ И ДАТА В ФАЙЛ N42 (`A146`, `A148`)
        //
        // ⛔ ФАЙЛ ПИШЕТСЯ ИНВАРИАНТНОЙ КУЛЬТУРОЙ, А НЕ КУЛЬТУРОЙ МАШИНЫ.
        //    В N42 число записано с ТОЧКОЙ по спецификации, а double.ToString()
        //    без культуры печатает разделителем то, что стоит у машины. Измерено
        //    05.09.2026: под ru-RU экспорт давал
        //    <LiveTimeDuration>PT356491,21293S</LiveTimeDuration>, и такой файл не
        //    читается ни нами, ни кем-либо ещё.
        //
        // ⛔ ЭТО ХУЖЕ ЧТЕНИЯ (`A142`). Там отказывал ИМПОРТ, и человек это видел
        //    сразу; здесь порченый файл молча ложится на диск и обнаруживается у
        //    получателя, когда исходного спектра под рукой уже нет.
        //
        // ⚠ В окнах дефект не проявлялся только потому, что MainForm.cs:162-164
        //    при запуске глобально ставит разделителем точку: экспорт ФАЙЛА держался
        //    на настройке, сделанной в другом месте и по другому поводу. Всякий
        //    безоконный вызывающий этой подпорки не имеет.
        // ==================================================================

        /// <summary>
        /// Вещественное число в файл N42: инвариантная культура и формат "R".
        /// </summary>
        private static string N42Number(double value)
        {
            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Целое число отсчётов в файл N42.
        ///
        /// ⚠ У целого «G» разделителей разрядов не ставит ни в одной культуре, то
        /// есть отличие от прежнего <c>ToString()</c> тут только в знаке минуса —
        /// а отсчёты неотрицательны. Инвариантная культура ставится всё равно:
        /// правило «в файл пишем инвариантно» дороже поштучного разбора, у какого
        /// именно поля культура сегодня не видна.
        /// </summary>
        private static string N42Count(long value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Длительность в файл N42 — xs:duration вида <c>PT1234.5S</c>.
        ///
        /// ⛔ ФОРМАТ ЗДЕСЬ НЕ "R", И ЭТО ИЗМЕРЕНО, А НЕ ВЫБРАНО (05.09.2026).
        /// Две причины, каждая — отказ:
        ///
        /// 1. "R" ПЕЧАТАЕТ ПОКАЗАТЕЛЬ СТЕПЕНИ, а xs:duration его не принимает.
        ///    Замер: <c>(1e-7).ToString("R")</c> даёт «1E-07», и
        ///    <c>XmlConvert.ToTimeSpan("PT1E-07S")</c> бросает FormatException —
        ///    то есть «R» у длительностей завело бы ровно тот же дефект, ради
        ///    которого затевалась `A146`: нечитаемый файл на диске.
        /// 2. ЧИТАТЕЛЬ ЖИВЁТ НА СЕТКЕ 100 нс. TimeSpan хранит целые «тики» по
        ///    100 нс, и цифры мельче отбрасываются ОБРЕЗАНИЕМ, а не округлением:
        ///    55470.709087999996 доезжало обратно как 55470.7090879, то есть
        ///    потеря 1E-7 с. Семь знаков после запятой — это ровно сетка тика:
        ///    больше писать нечего, и округление до неё даёт остаток 7E-12 с
        ///    вместо 1E-7 с.
        ///
        /// ⚠ ЧЕСТНО: круг «экспорт → импорт» сходится ТОЧНО только для значений,
        /// уже лежащих на сетке 100 нс. У корпусных времён в XML записаны все
        /// 17 значащих цифр double (55470.709087999996), и такое значение на
        /// сетку не ложится — остаётся 7E-12 с, предел самой сетки. Со ВТОРОГО
        /// круга значение уже на сетке и сходится точно.
        /// </summary>
        private static string N42Duration(double seconds)
        {
            return "PT" + seconds.ToString("0.#######", CultureInfo.InvariantCulture) + "S";
        }

        /// <summary>
        /// Длительность ИЗ файла N42 в секунды (`A147`).
        ///
        /// ⛔ ДЕЛЕНИЕ, А НЕ <c>TotalSeconds</c>, и это тоже замер. Свойство
        /// <c>TimeSpan.TotalSeconds</c> считает УМНОЖЕНИЕМ на 1E-7, а само 1E-7
        /// в double неточно — поэтому обратное чтение промахивалось на единицу
        /// младшего разряда даже там, где строка была короткой и на сетку
        /// ложилась: «PT3599.996S» давало 3599.9959999999996 вместо
        /// 3599.9960000000001. Деление целого числа тиков на 10000000.0
        /// округляется правильно и промаха не даёт. Измерено 05.09.2026 на 18
        /// значениях: умножение промахнулось у 8 из 18, деление — ни у одного.
        /// </summary>
        private static double N42Seconds(string duration)
        {
            return XmlConvert.ToTimeSpan(duration).Ticks / (double)TimeSpan.TicksPerSecond;
        }

        /// <summary>
        /// Длительность из файла, записанная ЛИБО как xs:duration («PT295S»),
        /// ЛИБО голыми секундами («295», «295.5») — извод Alpha Hound (05.09.2026).
        ///
        /// ⛔ ДВЕ ЗАПИСИ ПРИНИМАЮТСЯ НЕ ИЗ ВЕЖЛИВОСТИ. В том же элементе
        /// Spectrum этот прибор пишет LiveTime ГОЛЫМ ЧИСЛОМ (модель читает его
        /// как <c>double</c> и годами читала успешно), а спецификация N42-2006
        /// для обоих времён требует xs:duration. Читатель, знающий одну запись,
        /// на половине настоящих файлов отказал бы — и отказал бы разбором
        /// ВСЕГО документа, а не одного поля.
        ///
        /// ⛔ НЕЧИТАЕМАЯ ЗАПИСЬ — ОТКАЗ, НАЗЫВАЮЩИЙ СЕБЯ, а не молчаливая
        /// подстановка. Оба соседних разбора этого файла на негодной
        /// длительности отказывают (<c>N42Seconds</c> бросает), и третьего
        /// соглашения тут быть не должно; отличие лишь в том, что причина
        /// названа словами (`A140`), а не оставлена именем исключения.
        /// </summary>
        private static double N42SecondsLoose(string value, string what, string filename)
        {
            string s = value.Trim();
            try
            {
                // xs:duration всегда начинается с 'P' (или '-P' у отрицательной).
                if (s.StartsWith("P", StringComparison.Ordinal)
                    || s.StartsWith("-P", StringComparison.Ordinal))
                {
                    return N42Seconds(s);
                }
                return double.Parse(s, CultureInfo.InvariantCulture);
            }
            catch (Exception ex)
            {
                throw new Exception(
                    "в файле N42 (" + AppUi.Where(filename) + ") запись " + what
                    + " «" + value + "» не читается ни как xs:duration (вида PT295S), "
                    + "ни как число секунд (вида 295): " + ex.GetType().Name);
            }
        }

        /// <summary>
        /// Дата и время начала набора в файл N42 — xs:dateTime.
        ///
        /// ⛔ Прежде здесь стояло <c>data.StartTime.ToString()</c>, и это было
        /// негодно во ВСЯКОЙ культуре, а не только в культуре с запятой. Измерено
        /// 05.09.2026 на одном и том же спектре: под ru-RU выходило
        /// «28.11.2022 10:07:57», под en-US «11/28/2022 10:07:57 AM». Ни то, ни
        /// другое не есть xs:dateTime, которого ждёт спецификация, и хуже того —
        /// эти две записи ЧИТАЮТСЯ ПО-РАЗНОМУ: «28.11.2022», прочитанное культурой
        /// с порядком месяц-день, либо даёт другую дату, либо не читается вовсе, а
        /// разбор в <c>ParseMeasurementStartDateTime</c> обёрнут в пустой
        /// <c>catch</c> — то есть время начала подменяется на «сейчас» МОЛЧА.
        ///
        /// <c>RoundtripKind</c> взят затем, что ровно им и читает
        /// <c>ParseMeasurementStartDateTime</c> ПЕРВОЙ попыткой: пишущий и
        /// читающий спрашивают об одном одинаково.
        ///
        /// ⛔ `AMBER201` Р1 (05.10.2026, решение Amber «Местное этого ПК
        /// (Рекомендую)»): пишется МЕСТНОЕ мгновение СО СМЕЩЕНИЕМ ПОЯСА
        /// («2024-01-15T13:00:00+03:00»). Прежде <c>RoundtripKind</c> писал вид
        /// значения как есть, и время, пришедшее без пояса (импорт SpecUtils,
        /// GBS), уходило без пояса: чужая программа читала его в СВОЁМ поясе, а
        /// время из «…Z», потерявшее пояс в SpecUtils, — со сдвигом на пояс
        /// (−3 ч на этой машине, замер fix201tz). Время без пояса считается
        /// местным (<see cref="DocumentManager.ToLocalInstant"/>), стена не
        /// сдвигается.
        /// </summary>
        private static string N42DateTime(DateTime value)
        {
            return XmlConvert.ToString(DocumentManager.ToLocalInstant(value), XmlDateTimeSerializationMode.RoundtripKind);
        }

        public DocEnergySpectrum ImportFromN42(RadiologicalInstrumentData rad, DocEnergySpectrum doc, string filename)
        {
            string SpectrumName = Path.GetFileNameWithoutExtension(filename);
            doc.Filename = SpectrumName + ".xml";
            doc.Text = SpectrumName;

            if (rad.MeasurementGroup.Measurement.Spectrum.EnergyCalibration.CalibrationEquation != "List")
            {
                throw new InvalidOperationException("Unsupported type of calibration. Expected CalibrationEquation = List.");
            }

            string[] chanEnergy = rad.MeasurementGroup.Measurement.Spectrum.EnergyCalibration.ChannelEnergies.Split(N42Whitespace.Separators, StringSplitOptions.RemoveEmptyEntries);
            chanEnergy = Array.FindAll(chanEnergy, isNotN42SpectrumValid);

            string[] chanData = rad.MeasurementGroup.Measurement.Spectrum.ChannelData.Data.Split(N42Whitespace.Separators, StringSplitOptions.RemoveEmptyEntries);
            chanData = Array.FindAll(chanData, isNotN42SpectrumValid);

            int NumberOfChanels = rad.MeasurementGroup.Measurement.Spectrum.ChannelData.NumberOfChannels;

            // ⛔ ОБЪЯВЛЕННОЕ ЧИСЛО КАНАЛОВ СВЕРЯЕТСЯ С ЗАПИСАННЫМ, И СВЕРЯЕТСЯ
            //    ДО ПЕРВОЙ ЗАПИСИ В ДОКУМЕНТ (05.09.2026).
            //
            //    Длину массива этот разбор берёт у АТРИБУТА NumberOfChannels, а
            //    отсчёты и энергии читает ПО ИНДЕКСУ из двух отдельных списков.
            //    Файл, объявивший 9000 каналов и записавший 64, выходил за конец
            //    обоих: человек читал «Index was outside the bounds of the array»
            //    и не мог узнать ни что не так с файлом, ни какой файл виноват.
            //    Тот же разряд, что `A140`: второй двери здесь НЕ заводится —
            //    заводится ПРИЧИНА для той, что уже стоит в
            //    DocumentManager.ImportDocumentN42.
            //
            //    ⛔ МЕСТО ПРОВЕРКИ — ЧАСТЬ ПОЧИНКИ, А НЕ ВКУС. Ниже идут
            //    energySpectrum.NumberOfChannels = … и Initialize(), то есть
            //    ПЕРЕЗАПИСЬ открытого документа. Пока проверка стояла после них,
            //    отказавший импорт оставлял в документе числа отказавшего файла:
            //    измерено 05.09.2026 входом case23_rad_declared — «кан 9000,
            //    сумма 253» ПОСЛЕ отказа. Снаружи такой документ неотличим от
            //    удачного импорта.
            //
            //    ⚠ НЕДОСТАЧА — ОТКАЗ, ИЗБЫТОК — ГОЛОС; см. следующую проверку.
            if (NumberOfChanels < 0
                || chanData.Length < NumberOfChanels
                || chanEnergy.Length < NumberOfChanels)
            {
                throw new Exception(
                    "в файле N42 (" + AppUi.Where(filename) + ") объявлено каналов "
                    + NumberOfChanels.ToString(CultureInfo.InvariantCulture) + " (атрибут ChannelData/@NumberOfChannels), а записано "
                    + "отсчётов " + chanData.Length.ToString(CultureInfo.InvariantCulture) + " и энергий " + chanEnergy.Length.ToString(CultureInfo.InvariantCulture)
                    + " — читать нечего, и достраивать недостающие каналы нулями нельзя: "
                    + "это был бы выдуманный спектр");
            }

            // ⛔ (П311, 15.10.2026) НОЛЬ КАНАЛОВ — ОТКАЗ, А НЕ ПУСТОЙ ДОКУМЕНТ. Проверка выше
            //    пропускала NumberOfChannels = 0, и документ выходил «импортированным» с нулём
            //    каналов — тот же разряд, что `A176` (пустой документ не выдаётся за спектр).
            ThrowIfNoChannels(NumberOfChanels, filename, "ChannelData/@NumberOfChannels");

            // ⛔ `A213` (06.09.2026): ЗАПИСАНО БОЛЬШЕ ОБЪЯВЛЕННОГО — ХВОСТ
            //    ОТБРАСЫВАЕТСЯ, И ТЕПЕРЬ ОБ ЭТОМ ГОВОРИТСЯ.
            //
            //    Обратная половина той же беды, что закрыта `A208` строкой
            //    выше. Длина массива берётся у атрибута NumberOfChannels, а
            //    отсчёты и энергии читаются по индексу, — значит при
            //    записано > объявленного цикл ниже проходит только по первым
            //    NumberOfChannels, а остаток списка ПРОПАДАЕТ. Измерено
            //    06.09.2026 входом case31_rad_extra (объявлено 64, записано
            //    100): в документ ложились 64 канала и сумма 253 при сумме
            //    всего файла 395, то есть терялось 142 отсчёта из 395 — 35.9 %,
            //    и ни слова об этом сказано не было.
            //
            //    ⛔ ПОЧЕМУ ГОЛОС, А НЕ ОТКАЗ. Соглашение выбрано ЗАМЕРОМ, а не
            //    вкусом. Недостача — это «читать нечего»: спектра на объявленную
            //    длину в файле НЕТ, и достроить его можно только выдумав. Избыток
            //    — это «прочитано не всё»: спектр на объявленную длину в файле
            //    ЕСТЬ и прочитан целиком, лишним оказывается хвост. Отказ на нём
            //    закрыл бы файлы, которые сегодня импортируются, а замера, говорящего,
            //    что такие файлы негодны, нет вовсе — настоящих файлов этого
            //    прибора в дереве НЕТ (`T184`). Дверь поэтому та же, что у
            //    `A160`/`A175`/`A207`: голос ОДИН РАЗ НА ФАЙЛ, работа
            //    продолжается, а число потерянных отсчётов названо, чтобы
            //    урезанный спектр не приняли за измеренный.
            //
            //    ⚠ Голос стоит ЗДЕСЬ, до первой записи в документ, по той же
            //    причине, что и отказ выше: `AppUi.Report` без окон пишет в
            //    поток ошибок, но с окнами он МОДАЛЕН, и говорить о файле надо
            //    прежде, чем открытый документ будет затёрт.
            if (chanData.Length > NumberOfChanels || chanEnergy.Length > NumberOfChanels)
            {
                long droppedCounts = 0;
                for (int i = NumberOfChanels; i < chanData.Length; i++)
                {
                    int tail;
                    if (int.TryParse(chanData[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out tail))
                    {
                        droppedCounts += tail;
                    }
                }
                AppUi.Report(
                    "в файле N42 (" + AppUi.Where(filename) + ") объявлено каналов "
                    + NumberOfChanels.ToString(CultureInfo.InvariantCulture)
                    + " (атрибут ChannelData/@NumberOfChannels), а записано отсчётов "
                    + chanData.Length.ToString(CultureInfo.InvariantCulture)
                    + " и энергий " + chanEnergy.Length.ToString(CultureInfo.InvariantCulture)
                    + " — импортировано объявленное число каналов, хвост отброшен; "
                    + "в отброшенных каналах " + droppedCounts.ToString(CultureInfo.InvariantCulture)
                    + " отсчётов, и в сумме спектра их нет.",
                    "", MessageBoxIcon.None);
            }

            // ⛔ ЖИВОЕ ВРЕМЯ — В ПОЛЕ ЖИВОГО, ПОЛНОЕ — В ПОЛЕ ПОЛНОГО (05.09.2026).
            //
            //    Прежде здесь была ОДНА величина: Spectrum.LiveTime файла
            //    записывалась в energySpectrum.MeasurementTime, то есть в поле
            //    ПОЛНОГО времени, а energySpectrum.LiveTime не заполнялась вовсе
            //    и оставалась нулём. Измерено 05.09.2026 входами
            //    case8_rad_many и case9_rad_over: слепок давал «изм 295, живое 0».
            //    Оба соседних разбора этого же файла (2006 и 2012 годов) держат
            //    две величины ОТДЕЛЬНО — третьего соглашения тут быть не должно.
            //
            //    ⚠ ЦЕНА ИЗМЕРИМА И УЕЗЖАЕТ ИЗ ПРИЛОЖЕНИЯ. Живое время стоит в
            //    знаменателе скорости счёта; нулём оно попадало в поле «Live
            //    time» окна (DCControlPanel.cs:366 — «0.00»), складывалось нулём
            //    при сложении спектров (SpectrumAriphmetics.cs:303) и, что хуже
            //    всего, УХОДИЛО В ФАЙЛ: ExportToN42 писал (до П322; теперь —
            //    EffectiveLiveTime, живое или полное)
            //    LiveTimeDuration = N42Duration(LiveTime), то есть импортированный
            //    Alpha Hound выгружался обратно с «PT0S». Получатель такого
            //    файла восстановить живое время уже ниоткуда не может.
            //
            //    ⚠ ЧЕСТНО: ПОЛНОГО ВРЕМЕНИ В ЭТОМ ИЗВОДЕ ЧАЩЕ ВСЕГО НЕТ. Если
            //    элемента RealTime в файле нет, полное время приравнивается
            //    живому — ровно то число, что стояло в этом поле и до правки,
            //    то есть НИ ОДНО сегодняшнее число не сдвигается. Выдумать
            //    мёртвое время не из чего, а обнулить полное нельзя: на него
            //    делит весь показ спектра (EnergySpectrumView), доза
            //    (DoseRateManager) и нормировка фона.
            //    ⛔ `A214` (06.09.2026): ЖИВОЕ ВРЕМЯ ЧИТАЕТСЯ ТЕМ ЖЕ ПУТЁМ, ЧТО
            //       И ПОЛНОЕ. Поле AH_Spectrum.LiveTime было объявлено double, и
            //       файл, записавший живое время по спецификации N42-2006
            //       (xs:duration, «PT295S»), ронял разбор ВСЕГО документа ещё в
            //       XmlSerializer — до этой строки дело не доходило вовсе.
            //       Теперь поле строковое, а обе записи разбирает
            //       N42SecondsLoose; отсутствующий элемент даёт НОЛЬ — ровно то,
            //       что давал double, — и ни одно число входа без живого времени
            //       не сдвигается (контроль case26_rad_nolive).
            double lifetime = 0.0;
            string liveTimeText = rad.MeasurementGroup.Measurement.Spectrum.LiveTime;
            if (liveTimeText != null && liveTimeText.Trim().Length > 0)
            {
                lifetime = N42SecondsLoose(liveTimeText, "LiveTime", filename);
            }
            double realtime = lifetime;
            string realTimeText = rad.MeasurementGroup.Measurement.Spectrum.RealTime;
            if (realTimeText != null && realTimeText.Trim().Length > 0)
            {
                realtime = N42SecondsLoose(realTimeText, "RealTime", filename);
            }
            string spectrumtype = rad.MeasurementGroup.Measurement.Spectrum.SpectrumType;
            AH_InstrumentInformation instrument = rad.MeasurementGroup.Measurement.Spectrum.InstrumentInformation;
            // ⛔ (П311, 15.10.2026) ПРИМЕЧАНИЕ СЧИТАЕТСЯ ДО ПЕРЕЗАПИСИ И БЕЗ БРОСКА (`A217`).
            //    Элемента InstrumentInformation в файле может не быть, и разыменование
            //    его ниже черты перезаписи бросало NullReferenceException УЖЕ ПОСЛЕ того,
            //    как отсчёты легли в документ: отказ «Object reference not set…», а в
            //    документе — спектр отказавшего файла. Нет элемента — примечание пустое,
            //    как у разбора 2012 года без RadInstrumentInformation.
            string note = instrument == null ? ""
                : $"Manufacturer = {instrument.Manufacturer}, Model = {instrument.Model}, SerialNumber = {instrument.SerialNumber}";

            // ⛔ `A217` (06.09.2026): ВСЁ, ЧТО МОЖЕТ ОТКАЗАТЬ, СЧИТАЕТСЯ В СВОЁ,
            //    И ТОЛЬКО ПОТОМ ДОКУМЕНТ ПЕРЕЗАПИСЫВАЕТСЯ.
            //
            //    `A208`/`A210` вынесли перед перезаписью сверку числа каналов;
            //    остатком были разбор чисел и отказ CheckCalibration — они
            //    случались УЖЕ ПОСЛЕ того, как отсчёты легли в документ, и после
            //    такого отказа документ нёс числа отказавшего файла. Теперь
            //    отсчёты, энергии и подогнанная шкала считаются в СВОИ величины
            //    (counts, listCalibration, calibration), проверяются здесь же, и
            //    только пройдя проверку попадают в doc.ActiveResultData.
            //
            //    ⚠ Что от этого НЕ меняется: ни одно число удачного импорта.
            //    CheckCalibration звалась с energySpectrum.NumberOfChannels,
            //    которому строкой выше присваивался тот же NumberOfChanels, —
            //    значение то же самое, и `A152`/`A172` этим не задеты.
            List<CalibrationPoint> listCalibration = new List<CalibrationPoint>();
            long totalpulsecount = 0;
            int[] counts = new int[NumberOfChanels];

            for (int i = 0; i < NumberOfChanels; i++)
            {
                // `A158`: ОТСЧЁТЫ ЧИТАЮТСЯ ИНВАРИАНТНОЙ КУЛЬТУРОЙ — как и энергии
                //   строкой ниже. Разбор ЧИСЛА в файле не смеет зависеть от того,
                //   какая культура стоит у машины: у целого расходится знак минуса
                //   (NegativeSign), а у чтения вообще — правило одно на весь файл.
                int count = int.Parse(chanData[i], CultureInfo.InvariantCulture);
                // `A142`: разбор ЧИСЛА в файле не зависит от культуры машины.
                decimal energy = decimal.Parse(chanEnergy[i], CultureInfo.InvariantCulture);

                counts[i] = count;
                totalpulsecount += count;

                CalibrationPoint calibrationPoint = new CalibrationPoint(i, energy, count);
                listCalibration.Add(calibrationPoint);
            }

            // calibration part
            PolynomialEnergyCalibration calibration = new PolynomialEnergyCalibration();
            if (listCalibration.Count >= 5)
            {
                double[] matrix = CalibrationSolver.Solve(listCalibration, 4);
                calibration.Coefficients = new double[matrix.Length];
                calibration.Coefficients = matrix;
                calibration.PolynomialOrder = matrix.Length - 1;

                // ⛔ `A141`: ТА ЖЕ ПРОВЕРКА, ЧТО У ОБОИХ СОСЕДНИХ ПУТЕЙ РАЗБОРА.
                //    Подогнанный полином 4-го порядка здесь НЕ ПРОВЕРЯЛСЯ вовсе,
                //    тогда как разборы 2006 и 2012 годов зовут CheckCalibration и
                //    без окон отказывают. Третьего соглашения в одном файле быть
                //    не должно: негодная шкала задаёт подписи пиков, состав
                //    библиотеки и разложение — по ней получаются правдоподобные
                //    и чужие числа.
                if (!calibration.CheckCalibration(channels: NumberOfChanels))
                {
                    if (!AppUi.HasWindows)
                    {
                        throw new InvalidOperationException(
                            "BecqMoni: " + Resources.CalibrationFunctionError
                            + " (N42 RadiologicalInstrumentData, " + AppUi.Where(filename)
                            + ", порядок " + calibration.PolynomialOrder.ToString(CultureInfo.InvariantCulture)
                            + "). Дальше по этому спектру считать нельзя: энергетическая шкала негодна.");
                    }
                    // ⛔ (`AMBER269`, 02.11.2026) В ОКНАХ ЗДЕСЬ НЕ ГОВОРИТСЯ — говорит
                    //    дверь (`DocumentManager.ImportDocumentN42`): CheckDocument
                    //    видит ту же шкалу и показывает окно правки «было → станет»
                    //    (`RepairQuestion`). Прежде перед ним шло это уведомление
                    //    («функция калибровки…»), и одна беда давала ДВА окна подряд.
                    //    Безоконный отказ выше (`A217`) остаётся.
                }
            }
            else
            {
                // ⛔ `A141`: y = x ПОДСТАВЛЯЛАСЬ МОЛЧА. Конструктор
                //    PolynomialEnergyCalibration ставит порядок 1 и коэффициенты
                //    { 0, 1 } — то есть номер канала объявляется энергией, и об
                //    этом не говорилось ни слова. Дверь ТА ЖЕ, что у соседей
                //    (`A137`, `A95`): без окон отказ с кодом возврата, в окнах —
                //    вслух, и работа продолжается.
                if (!AppUi.HasWindows)
                {
                    throw new InvalidOperationException(
                        "BecqMoni: в файле N42 (" + AppUi.Where(filename) + ") точек калибровки "
                        + listCalibration.Count + ", а подгонка полинома требует не меньше пяти: "
                        + "подстановка y = x объявляет номер канала энергией — "
                        + "считать по такому спектру нельзя.");
                }
                AppUi.Report(Resources.ERRTooFewCalibrationPointsN42, "", MessageBoxIcon.None);
            }

            // ==========================================================
            // ⛔ ОТСЮДА И НИЖЕ ДОКУМЕНТ ПЕРЕЗАПИСЫВАЕТСЯ. Выше этой черты
            //    doc не менялся ничем, кроме имени (`A217`).
            // ==========================================================
            ResultData resultData = doc.ActiveResultData;
            EnergySpectrum energySpectrum = doc.ActiveResultData.EnergySpectrum;

            // ⛔ `A152`: ЧИСЛО КАНАЛОВ БЕРЁТСЯ У ФАЙЛА, КАК У СОСЕДА.
            //    Прежде этой строки здесь не было: файл на 1024 канала ложился в
            //    документ, объявляющий 8192, каналы 1024…8191 оставались нулями, а
            //    длина шкалы у документа была чужая. Разбор 2012 года в этом же
            //    файле число каналов ФАЙЛА записывает — третьего соглашения быть
            //    не должно.
            //    ⛔ И это портило заведённую `A141` проверку: CheckCalibration
            //    судит по числу каналов ДОКУМЕНТА, а полином подгонялся по точкам
            //    ФАЙЛА, — то есть проверялась экстраполяция за край подгонки, а не
            //    то, что подгоняли.
            //    ⚠ Сверх того снимается падение: файл, у которого каналов БОЛЬШЕ,
            //    чем у документа, ронял разбор IndexOutOfRangeException в цикле
            //    ниже.
            //    ⚠ ChannelPitch НЕ трогается нарочно: строка про него не говорит, а
            //    у файлов, которые импортировались и раньше, это сдвинуло бы шаг шкалы.
            energySpectrum.NumberOfChannels = NumberOfChanels;
            energySpectrum.Initialize();

            for (int i = 0; i < NumberOfChanels; i++)
            {
                energySpectrum.Spectrum[i] = counts[i];
            }

            // См. пояснение выше: полное — в поле полного, живое — в поле живого.
            energySpectrum.MeasurementTime = realtime;
            energySpectrum.LiveTime = lifetime;
            energySpectrum.TotalPulseCount = totalpulsecount;
            energySpectrum.ValidPulseCount = totalpulsecount;
            ResultDataStatus resultDataStatus = doc.ActiveResultData.ResultDataStatus;
            resultDataStatus.TotalTime = TimeSpan.FromSeconds(energySpectrum.MeasurementTime);
            resultDataStatus.ElapsedTime = TimeSpan.FromSeconds(energySpectrum.MeasurementTime);
            // ⛔ `A207`: ВРЕМЕНИ НАЧАЛА У ЭТОГО ФОРМАТА НЕТ ВОВСЕ, И ТЕПЕРЬ ЭТО
            //    ВИДНО. Модель RadiologicalInstrumentData такого элемента не
            //    несёт; до 06.09.2026 сюда молча ложилось «сейчас» — то есть
            //    спектр, набранный два года назад, получал СЕГОДНЯШНЮЮ дату,
            //    неотличимую от измеренной, и уезжал с ней в отчёт и в экспорт.
            //    Теперь ставится единое значение «время начала неизвестно»
            //    (ResultData.UnknownStartTime), и об этом говорится один раз на
            //    файл — решение Amber 06.09.2026.
            resultData.StartTime = ResultData.UnknownStartTime;
            resultData.SampleInfo.Time = ResultData.UnknownStartTime;
            // ⚠ `A177`: КОНЕЦ НАБОРА — то же правило, что у двух других разборов
            //    и у соседей в DocumentManager: начало плюс полное время набора.
            //    Начало неизвестно, поэтому и конец неизвестен вместе с ним, но
            //    ДЛИТЕЛЬНОСТЬ в паре полей сохраняется — она из файла честная.
            resultData.EndTime = resultData.StartTime.AddSeconds(energySpectrum.MeasurementTime);
            resultData.SampleInfo.Note = note;

            energySpectrum.EnergyCalibration = calibration.Clone();

            // ⛔ `A207`: ГОЛОС ОДИН РАЗ НА ФАЙЛ И В КОНЦЕ — как у двух соседних
            //    разборов. Файл этого формата несёт ровно один спектр, поэтому
            //    «один раз на файл» здесь и есть «один раз»; счётчик всё равно
            //    печатается числом, чтобы текст был тем же самым у всех дверей.
            //    ⚠ Голос стоит ПОСЛЕ отказов шкалы нарочно: если файл не доехал
            //    сюда, человеку названа та беда, из-за которой он не доехал.
            AppUi.Report(string.Format(CultureInfo.InvariantCulture, Resources.ERRMissingStartDateTime, 1),
                         "", MessageBoxIcon.None);
            return doc;
        }

        public int N42_2006_getChannels(N42InstrumentData rad)
        {
            return rad.Measurement?.Spectrum?.ChannelData?.Split(N42Whitespace.Separators,
                StringSplitOptions.RemoveEmptyEntries).Length ?? 0;
        }

        internal static N42_2006_EnergyCalibration ValidateN42_2006Fields(N42InstrumentData rad)
        {
            string missing = null;
            if (rad.Measurement == null)
                missing = "Measurement";
            else if (rad.Measurement.Spectrum == null)
                missing = "Measurement/Spectrum";
            else if (string.IsNullOrWhiteSpace(rad.Measurement.Spectrum.ChannelData))
                missing = "Measurement/Spectrum/ChannelData";

            N42_2006_EnergyCalibration calibration = null;
            if (missing == null)
            {
                calibration = Array.Find(rad.Calibration ?? Array.Empty<N42_2006_EnergyCalibration>(), c => c?.Type == "Energy");
                if (calibration == null)
                    missing = "Calibration (Energy)";
                else if (calibration.Equation == null)
                    missing = "Calibration/Equation";
                else if (string.IsNullOrWhiteSpace(calibration.Equation.Coefficients))
                    missing = "Calibration/Equation/Coefficients";
            }

            if (missing != null)
                throw new FormatException(string.Format(CultureInfo.InvariantCulture, Resources.ERRN42MissingField2006, missing));
            return calibration;
        }

        public DocEnergySpectrum ImportFromN42(N42InstrumentData rad, DocEnergySpectrum doc, string filename)
        {
            N42_2006_EnergyCalibration calibration = ValidateN42_2006Fields(rad);
            string SpectrumName = Path.GetFileNameWithoutExtension(filename);
            N42_2006_Spectrum spectrum = rad.Measurement.Spectrum;
            string[] enCalibrationCoeff = calibration.Equation.Coefficients.Split(N42Whitespace.Separators, StringSplitOptions.RemoveEmptyEntries);

            // ⛔ ШКАЛА РАЗБИРАЕТСЯ ДО ТОГО, КАК ДОКУМЕНТ ПЕРЕЗАПИСАН (05.09.2026).
            //
            //    Ниже идут energySpectrum.NumberOfChannels = … , Initialize() и
            //    цикл записи отсчётов — то есть ПЕРЕЗАПИСЬ открытого документа.
            //    Все три проверки шкалы (пустой список `A140`, порядок больше
            //    четырёх `A151`, нечисло в коэффициентах `A142`) стояли ПОСЛЕ
            //    неё, и отказ оставлял в документе весь спектр отказавшего файла:
            //    измерено 05.09.2026 входом case29_2006_nocoeff — после ОТКАЗА
            //    слепок показывал «кан 64, сумма 253, изм 300, живое 295, шкала
            //    порядок 1 [0, 1]». Снаружи это неотличимо от удачного импорта, а
            //    шкала при этом y = x, то есть номер канала объявлен энергией.
            //
            //    ⚠ Ни одна из трёх проверок не смотрит на число каналов — им
            //    нужен только разобранный список коэффициентов, — поэтому
            //    перенос ничего не меняет ни в одном исходе, кроме состояния
            //    документа после отказа. CheckCalibration остаётся ниже: ей
            //    число каналов НУЖНО (`A141`, `A172`).
            //
            //    ⚠ ЧЕСТНО: сдвинуть за эту черту удалось не всё. Отказ
            //    CheckCalibration и отказ разбора даты по-прежнему случаются
            //    после перезаписи, и остаток вынесен отдельной строкой реестра.
            if (enCalibrationCoeff.Length == 0)
            {
                // ⛔ `A140`: БРОСОК БЕЗ СООБЩЕНИЯ НЕ НАЗЫВАЕТ НИЧЕГО. Отсюда
                //    исключение уходит наружу и ловится дверью AppUi в
                //    DocumentManager.ImportDocumentN42, которая вставляет его
                //    текст в свою строку; пустое сообщение доезжало до человека
                //    как «Выдано исключение типа "System.Exception"».
                //    Второй двери здесь НЕ заводится — заводится ПРИЧИНА для
                //    той, что уже стоит.
                throw new Exception(
                    "в разделе Calibration файла N42 (спецификация 2006) пуст список "
                    + "коэффициентов Equation/Coefficients — энергетической шкалы нет");
            }
            int PolynomialOrder = enCalibrationCoeff.Length - 1;

            // ⛔ (`AMBER269`, 02.11.2026) СТЕПЕНЬ ВЫШЕ ЧЕТВЁРТОЙ ЧИТАЕТСЯ ЦЕЛИКОМ. Здесь
            //    стоял отказ `ERRUnsupportedPolynomialOrderN42` («приложение читает
            //    полиномы не выше четвёртого», `A151`): тогда `ChannelToEnergy` такую
            //    степень не считал. Теперь считает (Горнер по всему набору), обратное
            //    ищет корень на [0, N], и `CheckCalibration` судит её теми же
            //    условиями, что степени 1…4. Годная шкала идёт в документ как есть;
            //    негодная — тем же путём, что негодная второй степени: отказ без окон
            //    ниже (`A217`), в окнах — окно правки двери (`ImportDocumentN42`).
            double[] coefficients = new double[PolynomialOrder + 1];

            for (int k = 0; k < coefficients.Length; k++)
            {
                // `A142`: см. пояснение у разбора 2012 года ниже.
                coefficients[k] = double.Parse(enCalibrationCoeff[k], CultureInfo.InvariantCulture);
            }

            // ⛔ `AMBER73` (П138, 22.09.2026): НОМЕР КАНАЛА В ПОЛИНОМЕ ФАЙЛА —
            //    НИЖНИЙ КРАЙ, а приложение читает его ЦЕНТРОМ. Перекладка та же
            //    и тем же вызовом, что у разбора 2012 года ниже и у двери
            //    SpecUtils: разойтись трём положениям одного соглашения нельзя
            //    (`A253`). Здесь условия «шкала из файла» не нужно — список
            //    коэффициентов у этого извода берётся только из
            //    Equation/Coefficients, и пустой отвергнут выше (`A140`).
            coefficients = EdgePolynomialToChannelCentres(coefficients);

            string[] chanData = spectrum.ChannelData.Split(N42Whitespace.Separators, StringSplitOptions.RemoveEmptyEntries);
            chanData = Array.FindAll(chanData, isNotN42SpectrumValid);

            int NumberOfChanels = chanData.Length;
            // (П311) Ноль каналов — отказ до перезаписи документа (см. ThrowIfNoChannels).
            ThrowIfNoChannels(NumberOfChanels, filename, "Measurement/Spectrum/ChannelData");
            // `A147`: тот же читатель длительности, что и у разбора 2012 года, —
            //   деление вместо TotalSeconds. Здесь дробная часть не терялась
            //   (приведения к int не было), но промах на единицу младшего разряда
            //   был тот же, и второго соглашения о чтении времени в одном файле
            //   быть не должно.
            bool noLiveTime = string.IsNullOrWhiteSpace(spectrum.LiveTime);
            bool noRealTime = string.IsNullOrWhiteSpace(spectrum.RealTime);
            double lifetime = noLiveTime ? 0.0 : N42Seconds(spectrum.LiveTime);
            double realtime = noRealTime ? 0.0 : N42Seconds(spectrum.RealTime);
            string starttime = spectrum.StartTime;
            N42_2006_InstrumentInformation instrument = rad.Measurement.InstrumentInformation;
            // ⛔ (П311, 15.10.2026) ПРИМЕЧАНИЕ — ДО ПЕРЕЗАПИСИ И БЕЗ БРОСКА (`A217`): без
            //    элемента InstrumentInformation разыменование ниже черты перезаписи бросало
            //    NullReferenceException, когда спектр отказавшего файла уже лежал в документе
            //    (замер П311: «кан 64, сумма 253» после отказа). Нет элемента — примечание
            //    пустое.
            string note = instrument == null ? ""
                : $"InstrumentType = {instrument.InstrumentType}, " +
                  $"Manufacturer = {instrument.Manufacturer}, " +
                  $"InstrumentModel = {instrument.InstrumentModel}, " +
                  $"InstrumentID = {instrument.InstrumentID}, " +
                  $"ProbeType = {instrument.ProbeType}";

            string spectrumtype = spectrum.Type;

            // ⛔ `A217` (06.09.2026): ОТСЧЁТЫ И ШКАЛА ПРОВЕРЯЮТСЯ ДО ПЕРЕЗАПИСИ
            //    ДОКУМЕНТА, А НЕ ПОСЛЕ.
            //
            //    `A210` вынесла сюда три проверки шкалы (пустой список, порядок
            //    больше четырёх, нечисло в коэффициентах); остатком были разбор
            //    отсчётов и отказ CheckCalibration — они случались уже после
            //    того, как спектр лёг в документ, и после такого отказа документ
            //    нёс числа отказавшего файла (замер `case29_2006_nocoeff`,
            //    05.09.2026). Теперь отсчёты читаются в СВОЙ массив, шкала
            //    собирается и проверяется здесь же, и в документ попадает только
            //    то, что проверку прошло.
            //
            //    ⚠ Ни одно число удачного импорта не меняется: CheckCalibration
            //    звалась с resultData.EnergySpectrum.NumberOfChannels, которому
            //    строкой ниже присваивался тот же NumberOfChanels (`A172`).
            long totalpulsecount = 0;
            int[] counts = new int[NumberOfChanels];
            for (int i = 0; i < NumberOfChanels; i++)
            {
                // `A158`: инвариантная культура — то же правило, что у коэффициентов
                //   этого же разбора выше (`A142`) и у отсчётов разбора 2012 года.
                int count = int.Parse(chanData[i], CultureInfo.InvariantCulture);
                counts[i] = count;
                totalpulsecount += count;
            }

            PolynomialEnergyCalibration energyCalibration = new PolynomialEnergyCalibration();
            energyCalibration.PolynomialOrder = PolynomialOrder;
            energyCalibration.Coefficients = coefficients;

            if (!energyCalibration.CheckCalibration(channels: NumberOfChanels))
            {
                // ОТКАЗ без окон, а не уведомление: калибровка в файле есть, но
                // она не годится, — а документ отсюда возвращается КАК УДАЧНЫЙ,
                // и дальше по нему считают. Шкала энергий задаёт всё: подписи
                // пиков, состав библиотеки, разложение. Молча посчитать по
                // негодной шкале значит выдать правдоподобные и чужие числа.
                if (!AppUi.HasWindows)
                {
                    throw new InvalidOperationException(
                        "BecqMoni: " + Resources.CalibrationFunctionError
                        + " (N42, " + AppUi.Where(filename) + ", порядок " + PolynomialOrder.ToString(CultureInfo.InvariantCulture)
                        + "). Дальше по этому спектру считать нельзя: энергетическая шкала негодна.");
                }
                // (`AMBER269`, 02.11.2026) В окнах говорит дверь — окно правки
                // `RepairQuestion` у ImportDocumentN42; см. разбор RadiologicalInstrumentData.
            }

            // ==========================================================
            // ⛔ ОТСЮДА И НИЖЕ ДОКУМЕНТ ПЕРЕЗАПИСЫВАЕТСЯ. Выше этой черты
            //    doc не менялся ничем, кроме имени (`A217`).
            // ==========================================================
            ResultData resultData = doc.ActiveResultData;
            EnergySpectrum energySpectrum = doc.ActiveResultData.EnergySpectrum;
            // ⛔ `A172`: ЧИСЛО КАНАЛОВ ФАЙЛА ПИШЕТСЯ В СПЕКТР — ТА ЖЕ ПРАВКА, ЧТО
            //    `A152` СДЕЛАЛА У РАЗБОРА RadiologicalInstrumentData. Здесь её не
            //    было, и разборов с ТРЕТЬИМ соглашением о числе каналов
            //    оставалось два из трёх.
            //    ⛔ Цена измерена 05.09.2026 двумя видами беды сразу:
            //    файл на 9000 и на 16384 канала РОНЯЛ импорт
            //    IndexOutOfRangeException (цикл ниже пишет по индексу в массив
            //    документа, а у пустого DocEnergySpectrum он на 8192), а файл
            //    на 64 и на 1024 канала не падал вовсе и ложился в документ,
            //    объявляющий 8192, — каналы файла кончались, остаток оставался
            //    нулями МОЛЧА. Вторая половина хуже первой: падение видно, а
            //    лишние семь тысяч нулевых каналов выглядят как спектр.
            //    ⚠ И это же чинит происхождение шкалы: CheckCalibration ниже
            //    зовётся с energySpectrum.NumberOfChannels, то есть до правки
            //    проверяла полином на 8192 каналах у файла, где их 64, —
            //    судила экстраполяцию, а не то, что прочитано.
            //    ⚠ ChannelPitch не трогается: у разбора 2012 года он ставится
            //    в 1, здесь исторически не ставится вовсе, и менять шаг шкалы
            //    у файлов, которые импортировались и раньше, эта строка не просит.
            energySpectrum.NumberOfChannels = NumberOfChanels;
            energySpectrum.Initialize();

            for (int i = 0; i < NumberOfChanels; i++)
            {
                energySpectrum.Spectrum[i] = counts[i];
            }

            resultData.EnergySpectrum.MeasurementTime = realtime;
            resultData.EnergySpectrum.LiveTime = lifetime;
            resultData.ResultDataStatus.TotalTime = TimeSpan.FromSeconds(realtime);
            resultData.ResultDataStatus.ElapsedTime = TimeSpan.FromSeconds(realtime);
            resultData.ResultDataStatus.PresetTime = (int)realtime;
            energySpectrum.TotalPulseCount = totalpulsecount;
            energySpectrum.ValidPulseCount = totalpulsecount;
            ResultDataStatus resultDataStatus = doc.ActiveResultData.ResultDataStatus;
            // `A156`: время начала кладётся в ОБА поля — то же соглашение, что у
            //   разбора 2012 года ниже и у соседнего импорта GBS в DocumentManager.
            //   Прежде здесь заполнялся только SampleInfo.Time, а ResultData.StartTime
            //   оставался «сейчас» — то есть экспорт этого же документа записал бы в
            //   файл текущее время вместо прочитанного.
            //
            // ⛔ `A171`: ОТКАЗ РАЗБОРА ДАТЫ БОЛЬШЕ НЕ ВАЛИТ ВЕСЬ ИМПОРТ. Прежде здесь
            //    стоял голый XmlConvert.ToDateTime, и негодная запись времени
            //    уносила файл ЦЕЛИКОМ: измерено 05.09.2026 входом
            //    case19_2006_baddate — ОТКАЗ FormatException, тогда как тот же
            //    файл в записи 2012 года импортировался и говорил вслух (`A157`). Два
            //    соглашения об одном положении в одном файле — тот же разряд, что
            //    `A137` и `A141`. Соглашение взято У РАЗБОРА 2012 ГОДА ЦЕЛИКОМ:
            //    та же попытка чтения (ParseMeasurementStartDateTime), тот же
            //    счётчик, тот же ключ ресурса, тот же голос один раз на файл.
            //
            //    ⚠ Довод «импортируем, сказав вслух, а не отказываем» тот же, что у
            //    `A157`, и здесь он ЕЩЁ прямее: время начала не входит ни в одно
            //    вычисление, а нечитаемую дату несут файлы, которые BecqMoni сам
            //    выгружал до `A146`.
            //
            //    ⚠ Читатель сменился с XmlDateTimeSerializationMode.Utc на
            //    ParseMeasurementStartDateTime (RoundtripKind + запасные попытки).
            //    Для записи без часового пояса и для записи с «Z» это ОДНО И ТО ЖЕ
            //    значение — проверено замером на входе case18_n42_2006; расходятся
            //    они только на записи со смещением вида «+03:00», где Utc приводил
            //    к UTC, а RoundtripKind оставляет местное. Второго соглашения о
            //    чтении даты в одном файле быть не должно, и выбрано то, которым
            //    читают два других разбора и пишет наш собственный экспорт.
            //
            // ⛔ `A207`: НЕИЗВЕСТНОЕ ВРЕМЯ НАЧАЛА — ОДНО ЗНАЧЕНИЕ НА ВСЁ
            //    ПРИЛОЖЕНИЕ, И ОБ ЭТОМ ГОВОРИТСЯ. Здесь стояло «сейчас» и для
            //    отсутствующей записи (молча), и для нечитаемой; вторая дверь
            //    того же файла (DocumentManager.ImportDocumentSpecUtils) для
            //    того же положения ставила 1970-01-01. Оба случая кончаются
            //    одним и тем же — времени начала у документа НЕТ, — и значение
            //    теперь одно: ResultData.UnknownStartTime.
            DateTime startTime = ResultData.UnknownStartTime;
            int badStart = 0;
            int noStart = 0;
            string badStartSample = null;
            if (!string.IsNullOrEmpty(starttime))
            {
                try
                {
                    startTime = ParseMeasurementStartDateTime(starttime);
                }
                catch (Exception ex)
                {
                    badStart++;
                    badStartSample = starttime + " — " + ex.GetType().Name;
                }
            }
            else
            {
                noStart++;
            }
            resultData.SampleInfo.Time = startTime;
            resultData.StartTime = startTime;
            // ⚠ `A177`: КОНЕЦ НАБОРА — ТО ЖЕ ПРАВИЛО, ЧТО У СОСЕДЕЙ.
            //    DocumentManager при импорте GBS и через SpecUtils ставит
            //    EndTime = StartTime + полное время набора; импорт N42 не ставил его
            //    ВООБЩЕ, и поле оставалось умолчанием ResultData, то есть
            //    «сейчас». Берётся полное время (realtime), а не живое: EndTime —
            //    момент по часам, а не сумма зачтённого времени.
            resultData.EndTime = startTime.AddSeconds(realtime);
            resultData.SampleInfo.Note = note;



            // Порядок полинома, коэффициенты И проверка CheckCalibration —
            // ВЫШЕ, до перезаписи документа (`A210`, `A217`); здесь шкала только
            // ставится на место.
            resultData.EnergySpectrum.EnergyCalibration = energyCalibration;

            // `A171`: дата не прочитана — спектр импортирован, но с чужим временем.
            //   Голос стоит В КОНЦЕ, как у разбора 2012 года: если файл не
            //   доехал до этой точки, человеку названа та беда, из-за которой
            //   он не доехал, а не эта.
            if (badStart > 0)
            {
                AppUi.Report(string.Format(CultureInfo.InvariantCulture, Resources.ERRUnreadableStartDateTimeN42,
                                           badStart, badStartSample),
                             "", MessageBoxIcon.None);
            }
            // `A207`: записи времени начала в файле НЕТ — тот же голос, что у
            //   двух других дверей, и тоже один раз на файл.
            if (noStart > 0)
            {
                AppUi.Report(string.Format(CultureInfo.InvariantCulture, Resources.ERRMissingStartDateTime, noStart),
                             "", MessageBoxIcon.None);
            }

            doc.Filename = SpectrumName + ".xml";
            doc.Text = SpectrumName;
            if (noLiveTime || noRealTime)
            {
                string fields = noLiveTime && noRealTime ? "LiveTime, RealTime" : noLiveTime ? "LiveTime" : "RealTime";
                AppUi.Report(string.Format(CultureInfo.InvariantCulture, Resources.ERRN42MissingDuration2006, fields),
                             "", MessageBoxIcon.None);
            }
            return doc;
        }

        public int N42_2012_getChannels(RadInstrumentData rad)
        {
            // Use ChannelData.SpectrumToArray() so CountedZeroes (N42 run-length) files
            // report the expanded channel count, not the compressed token count.
            if (rad.RadMeasurement != null)
            {
                foreach (RadMeasurement measurement in rad.RadMeasurement)
                {
                    if (SkipMeasurementClass(measurement))
                        continue;
                    Spectrum spectrum = MeasurementSpectrum(measurement);
                    if (spectrum != null)
                        return spectrum.ChannelData.SpectrumToArray().Length;
                }
            }
            return 0;
        }

        static bool SkipMeasurementClass(RadMeasurement measurement)
        {
            return measurement?.MeasurementClassCode == "Calibration"
                || measurement?.MeasurementClassCode == "IntrinsicActivity";
        }

        static Spectrum MeasurementSpectrum(RadMeasurement measurement)
        {
            return measurement?.Spectrum == null ? null : Array.Find(measurement.Spectrum, s => s?.ChannelData != null);
        }

        public DocEnergySpectrum ImportFromN42(RadInstrumentData rad, DocEnergySpectrum doc, string filename)
        {
            ResultDataFile prepared = ReadN42Spectra(rad, filename, doc.ActiveResultData);
            CommitN42Spectra(doc, filename, prepared);
            return doc;
        }

        internal ResultDataFile ReadN42Spectra(RadInstrumentData rad, string filename, ResultData template)
        {
            // ⛔ ФАЙЛ БЕЗ ЭЛЕМЕНТА EnergyCalibration — ТО ЖЕ ПОЛОЖЕНИЕ,
            //    что и в catch ниже, и соглашение здесь ТО ЖЕ (`A137`).
            //    Ниже по тексту такому файлу подставляется
            //    CoefficientValues = "0 1", то есть y = x: номер канала
            //    объявляется энергией, спектр выглядит целым и все
            //    числа по нему не о том. До 04.09.2026 это делалось МОЛЧА,
            //    тогда как соседний catch то же самое считал опасным, —
            //    два соглашения об одном положении в одном методе.
            //
            //    Проверка стоит ДО цикла нарочно: отсутствие калибровки —
            //    свойство ВСЕГО файла, а не отдельного измерения,
            //    и говориться оно обязано один раз, а не по числу спектров.
            if (rad.EnergyCalibration == null)
            {
                if (!AppUi.HasWindows)
                {
                    throw new InvalidOperationException(
                        "BecqMoni: в файле N42 нет энергетической калибровки ("
                        + AppUi.Where(filename)
                        + "): подстановка y = x объявляет номер канала энергией — "
                        + "считать по такому спектру нельзя.");
                }
                AppUi.Report(Resources.ERRNoEnergyCalibrationN42, "", MessageBoxIcon.None);
            }

            // (П311, 15.10.2026) Файл без единого RadMeasurement — RadMeasurement null, и
            // `.Length` бросал NullReferenceException без причины; теперь цикл пуст, и отказ
            // называет себя ниже (`A176`: «импортируемых измерений в файле нет»).
            int SpectrumCount = rad.RadMeasurement == null ? 0 : rad.RadMeasurement.Length;

            // ⛔ `AMBER87` (П151, 24.09.2026): ФАЙЛ, ЗАПИСАННЫЙ AtomSpectra, —
            //    ЦЕНТРАМИ, без перекладки. Признак программы — свойство файла,
            //    берётся один раз; разбор — <see cref="IsWrittenByAtomSpectra"/>.
            bool writtenByAtomSpectra = IsWrittenByAtomSpectra(filename);

            string SpectrumName = Path.GetFileNameWithoutExtension(filename);
            // Спектры и их фоны переходят в документ после успешного разбора файла.
            var imported = new List<ResultData>();
            int missingSpectrum = 0;

            // `A160`: какие классы измерений пропущены — говорится ОДИН раз на файл.
            // `A157`: у скольких измерений не прочиталось время начала — тоже.
            List<string> skippedClasses = new List<string>();
            int badStart = 0;
            // `A207`: у скольких измерений записи времени начала НЕТ вовсе —
            //   счётчик отдельный от badStart: положение то же (времени нет), а
            //   сказать о нём надо иначе, чем о нечитаемой записи.
            int noStart = 0;
            string badStartSample = null;
            // `AMBER172`(а): у скольких измерений ссылка на калибровку ведёт в
            //   никуда (шкала взята по номеру) — говорится один раз на файл.
            int badCalibrationRef = 0;
            string badCalibrationRefSample = null;

            for (int i = 0; i < SpectrumCount; i++)
            {
                RadMeasurement radMeasurement = rad.RadMeasurement[i];

                // ⛔ `A160`: КЛАСС ИЗМЕРЕНИЯ СУДИТСЯ ТАК ЖЕ, КАК У СОСЕДА.
                //    DocumentManager.ImportDocumentSpecUtils источники вида
                //    Calibration и IntrinsicActivity ПРОПУСКАЕТ (`continue`), а этот
                //    разбор делал из них равноправные спектры списка: два соглашения
                //    об одном положении в одном приложении — тот же разряд, что
                //    `A137` и `A141`. Соглашение взято У СОСЕДА, своего не заводится.
                //    ⚠ Всё, что не Background и не в этом списке (Foreground,
                //    NotSpecified, пустое поле, чужое значение), остаётся передним
                //    спектром — у соседа «Unknown» тоже идёт в передний.
                //    ⚠ Пропуск — НЕ молчаливый: разбор, отбрасывающий часть файла
                //    без единого слова, есть отказ без читателя, а список импортируемого
                //    здесь меняется НАРОЧНО.
                if (SkipMeasurementClass(radMeasurement))
                {
                    if (!skippedClasses.Contains(radMeasurement.MeasurementClassCode))
                    {
                        skippedClasses.Add(radMeasurement.MeasurementClassCode);
                    }
                    continue;
                }
                Spectrum spectrum = MeasurementSpectrum(radMeasurement);
                if (spectrum == null)
                {
                    missingSpectrum++;
                    continue;
                }

                EnergyCalibration radCalibration;
                if (rad.EnergyCalibration == null)
                {
                    // No energy calibration, according N42 spec, create empty one.
                    radCalibration = new EnergyCalibration
                    {
                        CoefficientValues = "0 1",
                        id = "Empty"
                    };
                }
                else
                {
                    // ⛔ `AMBER172`(а) (05.10.2026): КАЛИБРОВКА — ПО ССЫЛКЕ
                    //    СПЕКТРА, А НЕ ПО НОМЕРУ ИЗМЕРЕНИЯ. По N42-2012 спектр
                    //    называет свою шкалу атрибутом energyCalibrationReference
                    //    (id элемента EnergyCalibration), и число калибровок с
                    //    числом измерений не связано: файл с двумя шкалами на три
                    //    измерения, или с калибровочным измерением впереди (оно
                    //    пропускается `A160`, а номер i — нет), получал ЧУЖУЮ
                    //    шкалу молча. Свой экспорт пишет ссылку всегда (ExportToN42).
                    //    Номер измерения (и [0] за краем) остаётся запасным путём —
                    //    для файлов без ссылки или со ссылкой в никуда; во втором
                    //    случае об этом говорится один раз на файл.
                    radCalibration = null;
                    string calibrationRef = spectrum.energyCalibrationReference;
                    if (!string.IsNullOrEmpty(calibrationRef))
                    {
                        radCalibration = Array.Find(rad.EnergyCalibration,
                            c => c != null && string.Equals(c.id, calibrationRef, StringComparison.Ordinal));
                        if (radCalibration == null)
                        {
                            badCalibrationRef++;
                            if (badCalibrationRefSample == null) badCalibrationRefSample = calibrationRef;
                        }
                    }
                    if (radCalibration == null)
                    {
                        radCalibration = rad.EnergyCalibration.Length <= i
                                         ? rad.EnergyCalibration[0]
                                         : rad.EnergyCalibration[i];
                    }
                }
                // `A239`: наследник настроек документа, а не голый `new ResultData()`.
                ResultData resultData = DocumentManager.NewResultDataLike(template);

                // ⛔ `A156`: ВРЕМЯ НАЧАЛА КЛАДЁТСЯ В ТО ЖЕ ПОЛЕ, ИЗ КОТОРОГО ЕГО
                //    БЕРЁТ ЭКСПОРТ. Прежде импорт клал прочитанное ТОЛЬКО в
                //    SampleInfo.Time, а ExportToN42 пишет в файл ResultData.StartTime,
                //    у импортированного документа так и остававшееся «сейчас»
                //    (умолчание ResultData.cs). Круг «экспорт → импорт → экспорт» терял
                //    дату на ВТОРОМ обороте независимо от того, что починила `A146`.
                //    Соглашение взято У СОСЕДА ЦЕЛИКОМ: DocumentManager при импорте
                //    формата GBS пишет прочитанное И в SampleInfo.Time, И в
                //    StartTime одним движением (`info.Time = …; StartTime = info.Time`),
                //    а импорт через SpecUtils заполняет StartTime. Здесь заполняются
                //    оба поля: у них разный смысл (время ПРОБЫ и время НАБОРА), но
                //    файл N42 несёт одно StartDateTime, и терять его нельзя ни в том,
                //    ни в другом.
                //
                // ⛔ `A157`: ОТКАЗ РАЗБОРА ДАТЫ БОЛЬШЕ НЕ СЪЕДАЕТСЯ. Прежде здесь
                //    стоял пустой `catch { }`: время начала молча подменялось на
                //    «сейчас». Измерено 05.09.2026 перекрёстной культурой — файл,
                //    выгруженный старой сборкой под ar-SA (год по хиджре), импортировался
                //    под en-US без единого слова и с чужой датой.
                //
                //    ⚠ ИМПОРТИРУЕМ, СКАЗАВ ВСЛУХ, а не отказываем — и это выбор с ценой,
                //    а не осторожность. Соседние ветви ЭТОГО файла (`A137`, `A141`,
                //    CheckCalibration) без окон бросают, потому что там негодна
                //    ЭНЕРГЕТИЧЕСКАЯ ШКАЛА: по ней считают всё, и молчаливый счёт по
                //    ней даёт правдоподобные чужие числа. Время начала в счёт не
                //    входит ни одним числом — оно паспортное. А цена отказа
                //    измерима: нечитаемую дату несут файлы, которые BecqMoni сам
                //    выгружал ДО `A146` (под ru-RU дата «28.11.2022 10:07:57»
                //    культурой с порядком месяц-день не читается вовсе), — отказ
                //    сделал бы собственные старые файлы приложения неимпортируемыми.
                //    Дверь та же, что у соседей, — AppUi; второго соглашения не
                //    заводится, меняется только строгость.
                //
                // ⛔ `A207`: ЗАПИСИ ВРЕМЕНИ НЕТ ЛИБО ОНА ПУСТА — ТО ЖЕ САМОЕ
                //    ПОЛОЖЕНИЕ, И ЗНАЧЕНИЕ У НЕГО ОДНО. Прежде здесь стояло
                //    «сейчас» и об этом не говорилось ни слова: измерено
                //    05.09.2026 входом case24_nostart — ИМПОРТИРОВАН, начало «сейчас»,
                //    молчание. Теперь ставится ResultData.UnknownStartTime, а
                //    голос звучит один раз на файл, ниже по тексту.
                DateTime startTime = ResultData.UnknownStartTime;
                if (!string.IsNullOrEmpty(radMeasurement.StartDateTime))
                {
                    try
                    {
                        startTime = ParseMeasurementStartDateTime(radMeasurement.StartDateTime);
                    }
                    catch (Exception ex)
                    {
                        badStart++;
                        if (badStartSample == null)
                        {
                            badStartSample = radMeasurement.StartDateTime + " — "
                                             + ex.GetType().Name;
                        }
                    }
                }
                else
                {
                    // `A207`: считается ЗДЕСЬ, а говорится один раз на файл — как
                    //   и всё прочее, что есть свойство файла, а не измерения.
                    noStart++;
                }
                resultData.SampleInfo.Time = startTime;
                resultData.StartTime = startTime;

                resultData.SampleInfo.Name = SpectrumName;
                resultData.SampleInfo.Note = "";

                try
                {
                    foreach (RadInstrumentInformation radIterator in rad.RadInstrumentInformation)
                    {
                        resultData.SampleInfo.Note = resultData.SampleInfo.Note + radIterator.RadInstrumentManufacturerName + " - " + radIterator.RadInstrumentModelName + Environment.NewLine;
                        foreach (RadInstrumentVersion radInsIterator in radIterator.RadInstrumentVersion)
                        {
                            resultData.SampleInfo.Note = resultData.SampleInfo.Note + radInsIterator.RadInstrumentComponentName + " - " + radInsIterator.RadInstrumentComponentVersion + Environment.NewLine;
                        }

                    }

                    if (rad.RadDetectorInformation != null)
                    {
                        foreach (RadDetectorInformation radDetIterator in rad.RadDetectorInformation)
                        {
                            resultData.SampleInfo.Note = resultData.SampleInfo.Note + radDetIterator.RadDetectorCategoryCode + " - " + radDetIterator.RadDetectorKindCode + Environment.NewLine;
                        }
                    }
                }
                catch
                { }
                // ⛔ `A147`: ВРЕМЯ ХРАНИТСЯ ДРОБНЫМ, А НЕ ОБРЕЗАЕТСЯ ДО СЕКУНД.
                //    Прежде здесь стояло (int)…TotalSeconds, то есть 356 491.213
                //    превращалось в 356 491, а 3602.675 — в 3602. Измерено
                //    05.09.2026 на 9 файлах из 12 в дереве.
                //    ⚠ Это НЕ косметика: живое время стоит в знаменателе скорости
                //    счёта, и потеря доезжает до чисел на экране — до 1 с потери,
                //    то есть 0.03 % на часовом наборе и до 100 % на секундном.
                //    Оба соседних разбора N42 в этом же файле хранят время дробным
                //    (2006 — double lifetime/realtime, RadiologicalInstrumentData —
                //    double LiveTime), третьего соглашения тут быть не должно.
                //    ⚠ PresetTime остаётся целым: у ResultDataStatus это поле int
                //    по смыслу (заданная человеком уставка в секундах), и менять
                //    его вид — не эта работа.
                double LiveTime = 0.0;
                double ElapsedTime = 0.0;
                if (spectrum.LiveTimeDuration != null && spectrum.LiveTimeDuration != "")
                {
                    LiveTime = N42Seconds(spectrum.LiveTimeDuration);
                }
                if (radMeasurement.RealTimeDuration != null && radMeasurement.RealTimeDuration != "")
                {
                    ElapsedTime = N42Seconds(radMeasurement.RealTimeDuration);
                }
                resultData.EnergySpectrum.MeasurementTime = ElapsedTime;
                resultData.EnergySpectrum.LiveTime = LiveTime;
                resultData.ResultDataStatus.TotalTime = TimeSpan.FromSeconds(ElapsedTime);
                resultData.ResultDataStatus.ElapsedTime = TimeSpan.FromSeconds(ElapsedTime);
                resultData.ResultDataStatus.PresetTime = (int)ElapsedTime;
                // ⚠ `A177`: КОНЕЦ НАБОРА, соглашение соседей целиком —
                //    EndTime = StartTime + ПОЛНОЕ время набора (см. пояснение у
                //    разбора 2006 года выше). Стоит после ElapsedTime нарочно:
                //    полное время читается двумя строками выше, и поставить
                //    EndTime раньше значило бы прибавить ноль.
                resultData.EndTime = resultData.StartTime.AddSeconds(ElapsedTime);

                // ChannelData.SpectrumToArray() handles compressionCode="CountedZeroes"
                // (N42 run-length); the old manual split ignored it and produced a wrong
                // spectrum for compressed files.
                int[] n42Spectrum = spectrum.ChannelData.SpectrumToArray();
                int NumberOfChanels = n42Spectrum.Length;
                // (П311) Пустой ChannelData — отказ, а не спектр из нуля каналов (замер П311:
                // файл с пустым ChannelData импортировался документом «каналов 0, сумма 0»).
                ThrowIfNoChannels(NumberOfChanels, filename,
                    "RadMeasurement «" + radMeasurement.id + "»/Spectrum/ChannelData");
                resultData.EnergySpectrum.Spectrum = new int[NumberOfChanels];
                resultData.EnergySpectrum.NumberOfChannels = NumberOfChanels;
                resultData.EnergySpectrum.ChannelPitch = 1;
                for (int k = 0; k < NumberOfChanels; k++)
                {
                    resultData.EnergySpectrum.Spectrum[k] = n42Spectrum[k];
                }
                resultData.EnergySpectrum.TotalPulseCount = 0;
                // TotalCounts is xs:double per the N42 standard (e.g. "52341.0");
                // long.Parse used to throw on it and was culture-dependent. Fall back to
                // the array sum when the field is missing or unparsable.
                if (radMeasurement.GrossCounts != null && radMeasurement.GrossCounts.Length > 0
                    && double.TryParse(radMeasurement.GrossCounts[0].TotalCounts,
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out double totalCountsValue))
                {
                    resultData.EnergySpectrum.TotalPulseCount = (long)Math.Round(totalCountsValue);
                } else
                {
                    resultData.EnergySpectrum.TotalPulseCount = resultData.EnergySpectrum.Spectrum.Sum(x => (long)x);
                }
                resultData.EnergySpectrum.ValidPulseCount = resultData.EnergySpectrum.TotalPulseCount;

                try
                {
                    resultData.EnergySpectrum.EnergyCalibration = new PolynomialEnergyCalibration();

                    // ⛔ `A136` → `A253`: ШКАЛА, ЗАДАННАЯ ГРАНИЦАМИ КАНАЛОВ, —
                    //    ЗАКОННОЕ ПОЛОЖЕНИЕ N42-2012, И ОНА ЧИТАЕТСЯ. Объект
                    //    EnergyCalibration несёт ЛИБО CoefficientValues, ЛИБО
                    //    EnergyBoundaryValues — список энергий границ каналов.
                    //    ⚠ До 05.09.2026 (`A136`) разбор этого положения НЕ
                    //    РАЗЛИЧАЛ вовсе: поля EnergyBoundaryValues в модели не было,
                    //    XmlSerializer пропускал элемент МОЛЧА, и файл попадал в
                    //    один catch с нечислом в коэффициентах. `A136` завела поле
                    //    и ОТКАЗЫВАЛА словами. Но измерено 06.09.2026 (`A216`):
                    //    вторая дверь приложения, ImportDocumentSpecUtils, тот же
                    //    файл ЧИТАЕТ и восстанавливает настоящую шкалу — то есть
                    //    приложение умело открыть файл, а обычным пунктом меню
                    //    его не открывало. Решение Amber 06.09.2026: «читать
                    //    границы, отказ снять» (`A253`).
                    //
                    //    Приём взят у соседей целиком, а не заведён свой: границы
                    //    читаются как список ChannelEnergies в разборе
                    //    RadiologicalInstrumentData выше — точка на канал,
                    //    полином 4-го порядка подгоняется CalibrationSolver.Solve,
                    //    и он же проверяется CheckCalibration ниже. Ровно так же
                    //    считает и дверь SpecUtils (DocumentManager, ветвь
                    //    LowerChannelEdge), поэтому у двух дверей на одном файле
                    //    ОДНА шкала — сверено побайтно на case1_boundary.
                    //    Отказы ОСТАЮТСЯ там, где границ нет или они негодны:
                    //    число не сходится с каналами, нечисло, не возрастают —
                    //    см. FitEnergyBoundaryValues.
                    int PolynomialOrder;
                    double[] coefficients;
                    if (HasEnergyBoundaryValues(radCalibration))
                    {
                        coefficients = FitEnergyBoundaryValues(radCalibration.EnergyBoundaryValues, n42Spectrum, filename,
                                                               channelEdges: !writtenByAtomSpectra);
                        PolynomialOrder = coefficients.Length - 1;
                    }
                    else
                    {
                    string[] n42CalibrationCoeff = radCalibration.CoefficientValues.Split(N42Whitespace.Separators, StringSplitOptions.RemoveEmptyEntries);
                    n42CalibrationCoeff = Array.FindAll(n42CalibrationCoeff, isNotN42SpectrumValid);
                    if (n42CalibrationCoeff.Length == 0)
                    {
                        // ⛔ `A140`: то же положение и ТА ЖЕ причина словами, что
                        //    и в разборе 2006 года выше. Сообщение отсюда читает
                        //    соседний catch — и в окне, и без окон, — поэтому
                        //    второго соглашения здесь не заводится.
                        throw new Exception(
                            "в объекте EnergyCalibration файла N42 пуст список "
                            + "коэффициентов CoefficientValues — энергетической шкалы нет");
                    }
                    PolynomialOrder = n42CalibrationCoeff.Length - 1;

                    // (`AMBER269`, 02.11.2026) Степень выше четвёртой — целиком, как у
                    // разбора 2006 года выше: отказ `ERRUnsupportedPolynomialOrderN42`
                    // снят, годность судит `CheckCalibration` ниже.

                    coefficients = new double[PolynomialOrder + 1];

                    for (int k = 0; k < coefficients.Length; k++)
                    {
                        // ⛔ `A142`: ИНВАРИАНТНАЯ КУЛЬТУРА, А НЕ КУЛЬТУРА МАШИНЫ.
                        //    В N42 число записано с ТОЧКОЙ по спецификации, а
                        //    double.Parse без культуры читает разделителем то, что
                        //    стоит у машины. Измерено 04.09.2026: под ru-RU ни один
                        //    из 12 выгруженных корпусных файлов не импортировался
                        //    (FormatException), под en-US импортировались все 12.
                        //    ⚠ В окнах это не проявлялось только потому, что
                        //    MainForm.cs:162-164 глобально ставит разделителем точку
                        //    при запуске: разбор ФАЙЛА держался на настройке,
                        //    сделанной в другом месте и по другому поводу.
                        coefficients[k] = double.Parse(n42CalibrationCoeff[k], CultureInfo.InvariantCulture);
                    }

                    // ⛔ П151 (24.09.2026): СТАРШИЙ НОЛЬ — НЕ СТЕПЕНЬ. AtomSpectra
                    //    6.2.3 пишет прямую тремя числами («-26.5 0.294 0.00»), и
                    //    полином второй степени с нулевым старшим членом
                    //    CheckCalibration отвергает (`Coefficients[2] == 0`) — дверь
                    //    N42 отказывала словами «функция калибровки должна
                    //    монотонно возрастать» семи файлам Amber
                    //    (`Разное с канала\MCA-2022-06-*.N42.N42`), которые дверь
                    //    SpecUtils того же приложения читает прямой. Точные нули
                    //    сверху снимаются до первой степени; ненулевой старший член
                    //    не трогается.
                    int topOrder = coefficients.Length - 1;
                    while (topOrder > 1 && coefficients[topOrder] == 0.0)
                    {
                        topOrder--;
                    }
                    if (topOrder < coefficients.Length - 1)
                    {
                        Array.Resize(ref coefficients, topOrder + 1);
                        PolynomialOrder = topOrder;
                    }

                    // ⛔ `AMBER73` (П138, 22.09.2026): НОМЕР КАНАЛА В
                    //    CoefficientValues — НИЖНИЙ КРАЙ, а приложение читает
                    //    его ЦЕНТРОМ; перекладка тем же вызовом, что у ветви
                    //    границ выше и у двери SpecUtils.
                    //    ⛔ УСЛОВИЕ ЗДЕСЬ ОБЯЗАТЕЛЬНО: у файла БЕЗ элемента
                    //    EnergyCalibration подставляется CoefficientValues
                    //    «0 1» (`A137`), то есть намеренная y = x — «номер
                    //    канала объявлен энергией». Сдвинуть подстановку
                    //    значило бы превратить её в y = x + ½: шкала всё так же
                    //    выдуманная, но уже и не та, о которой говорит отказ.
                    //    ⛔ `AMBER87` (П151): у файла AtomSpectra — БЕЗ
                    //    перекладки (решение Amber 24.09.2026 «N42 AtomSpectra
                    //    без сдвига»), см. IsWrittenByAtomSpectra.
                    if (rad.EnergyCalibration != null && !writtenByAtomSpectra)
                    {
                        coefficients = EdgePolynomialToChannelCentres(coefficients);
                    }
                    }

                    PolynomialEnergyCalibration energyCalibration = (PolynomialEnergyCalibration)resultData.EnergySpectrum.EnergyCalibration;
                    energyCalibration.PolynomialOrder = PolynomialOrder;
                    energyCalibration.Coefficients = coefficients;

                    if (!energyCalibration.CheckCalibration(channels: resultData.EnergySpectrum.NumberOfChannels))
                    {
                        // ОТКАЗ без окон — по той же причине, что и в разборе
                        // 2006 года: спектр уходит в документ и считается по
                        // негодной шкале, а сказать об этом некому.
                        if (!AppUi.HasWindows)
                        {
                            throw new InvalidOperationException(
                                "BecqMoni: " + Resources.CalibrationFunctionError
                                + " (N42-2012, " + AppUi.Where(filename) + ", порядок " + PolynomialOrder.ToString(CultureInfo.InvariantCulture)
                                + "). Дальше по этому спектру считать нельзя: энергетическая шкала негодна.");
                        }
                        // (`AMBER269`, 02.11.2026) В окнах говорит дверь — окно правки
                        // `RepairQuestion` у ImportDocumentN42; см. разбор RadiologicalInstrumentData.
                    }
                }
                catch (Exception ex)
                {
                    // ⛔ САМОЕ ОПАСНОЕ МЕСТО ВСЕГО РАЗБОРА N42, и оно же самое
                    //    тихое: калибровка не прочиталась — и подставляется
                    //    y = x, то есть НОМЕР КАНАЛА объявляется энергией.
                    //    Спектр после этого выглядит целым, счёт идёт, числа
                    //    получаются, и все они не о том. В окнах человек хотя
                    //    бы читает предупреждение; без окон читать некому,
                    //    поэтому здесь отказ с кодом возврата.
                    //
                    //    ⚠ Отказ бросается ИЗ catch: `throw` внутри `catch`
                    //    уходит наружу, минуя остаток блока, — подстановка
                    //    y = x при этом не выполняется вовсе.
                    // `A135`: текст берётся из ресурса, а не из литерала:
                    // литерал не переводится, и русское значение ключа годами
                    // лежало в ru.resx без читателя. ⚠ Значение ключа тем же
                    // движением приведено к поведению (`A138`): оно говорило
                    // «Using current calibration», а код подставляет y = x.
                    // `A136`: ПРИЧИНЫ РАЗВЕДЕНЫ — каждая называет себя САМА,
                    // сообщением своего исключения: нечисло в коэффициентах,
                    // пустой список (`A140`), порядок полинома больше четырёх
                    // (`A151`), негодные границы энергий каналов (`A253`:
                    // число не сходится с каналами, нечисло, не возрастают).
                    // ⚠ `A253`: переведённый текст ERRUnsupportedEnergyBoundaryN42
                    // здесь БОЛЬШЕ НЕ ЧИТАЕТСЯ — он говорил «границы не
                    // поддерживаются», а они читаются; годные границы сюда не
                    // попадают вовсе, а негодные называют, ЧТО в них негодно.
                    string text = ex.Message;
                    if (!AppUi.HasWindows)
                    {
                        throw new InvalidOperationException(
                            "BecqMoni: калибровка N42 не прочитана (" + AppUi.Where(filename)
                            + "): " + ex.Message
                            + ". Подстановка y = x объявляет номер канала энергией — "
                            + "считать по такому спектру нельзя.", ex);
                    }
                    AppUi.Report(text, "", MessageBoxIcon.None);
                }
                // ⛔ `A150`: ФОН ВОЗВРАЩАЕТСЯ ФОНОМ, А НЕ ВТОРЫМ ОБЫЧНЫМ СПЕКТРОМ.
                //
                //    Признак фона в N42 ЕСТЬ и он законный: MeasurementClassCode
                //    со значением Background — и наш собственный экспорт его пишет
                //    (см. ExportToN42 выше). Прежде разбор это поле не читал вовсе,
                //    и всякий RadMeasurement становился равноправным спектром
                //    списка: круг «экспорт → импорт» превращал «спектр + фон» в «два
                //    спектра» у 11 файлов из 12, и человеку об этом не говорилось.
                //    Поэтому правильная правка здесь — ПЕРЕНОСИТЬ признак, а не
                //    объявлять его невыразимым: невыразимым он не был.
                //
                //    Соглашение взято У СОСЕДА ЦЕЛИКОМ, а не заведено своё:
                //    DocumentManager.ImportDocumentSpecUtils на источнике вида
                //    «Background» кладёт спектр в ResultData.BackgroundEnergySpectrum
                //    и подписывает его BackgroundSpectrumFile тем же образом. Модель
                //    приложения такой признак носит; выдумывать поле не требуется.
                //
                //    ⚠ Фон, которому не к чему прицепиться (файл начинается с
                //    Background или у хозяина фон уже есть), кладётся ОБЫЧНЫМ
                //    спектром — так же, как у соседа. Иначе файл из одних только
                //    фоновых измерений импортировался бы пустым.
                bool isBackground = radMeasurement.MeasurementClassCode == "Background";
                ResultData host = imported.Count > 0 ? imported[imported.Count - 1] : null;
                if (isBackground && host != null && host.BackgroundEnergySpectrum == null)
                {
                    host.BackgroundEnergySpectrum = resultData.EnergySpectrum;
                    host.BackgroundSpectrumFile = "BackgroundEnergySpectrum" + " (" + (imported.Count - 1) + ")";
                }
                else
                {
                    imported.Add(resultData);
                }
            }

            // ⛔ ГОЛОСА ЗВУЧАТ ОДИН РАЗ НА ФАЙЛ, А НЕ ПО ЧИСЛУ ИЗМЕРЕНИЙ.
            //    Соглашение то же, что у проверки «нет калибровки» выше (`A137`):
            //    свойство ВСЕГО файла говорится один раз. Модальное окно на каждое
            //    измерение файла из десяти спектров было бы наказанием, а не
            //    сообщением.
            if (skippedClasses.Count > 0)
            {
                // `A160`: что именно выброшено из файла и сколько осталось.
                AppUi.Report(string.Format(CultureInfo.InvariantCulture, Resources.ERRSkippedMeasurementClassN42,
                                           string.Join(", ", skippedClasses.ToArray()),
                                           imported.Count),
                             "", MessageBoxIcon.None);
            }
            if (missingSpectrum > 0 && imported.Count > 0)
            {
                AppUi.Report(string.Format(CultureInfo.InvariantCulture, Resources.ERRSkippedNoSpectrumN42,
                                           missingSpectrum, imported.Count),
                             "", MessageBoxIcon.None);
            }
            if (badStart > 0)
            {
                // `A157`: дата не прочитана — спектр импортирован, но с чужим временем.
                AppUi.Report(string.Format(CultureInfo.InvariantCulture, Resources.ERRUnreadableStartDateTimeN42,
                                           badStart, badStartSample),
                             "", MessageBoxIcon.None);
            }
            if (noStart > 0)
            {
                // `A207`: записи времени начала в файле нет — один голос на файл,
                //   сколько бы измерений без неё ни было.
                AppUi.Report(string.Format(CultureInfo.InvariantCulture, Resources.ERRMissingStartDateTime, noStart),
                             "", MessageBoxIcon.None);
            }
            if (badCalibrationRef > 0)
            {
                // `AMBER172`(а): ссылка спектра на шкалу не нашла адресата.
                AppUi.Report(string.Format(CultureInfo.InvariantCulture, Resources.ERRCalibrationReferenceNotFoundN42,
                                           badCalibrationRef, badCalibrationRefSample),
                             "", MessageBoxIcon.None);
            }

            // ⛔ `A176`: ПУСТОЙ ДОКУМЕНТ НЕ ВЫДАЁТСЯ ЗА ИМПОРТИРОВАННЫЙ СПЕКТР.
            //
            //    Файл из одних калибровочных измерений после `A160` отдавал
            //    документ, в котором НИЧЕГО не прочитано: 8192 канала умолчания,
            //    сумма 0, шкала от прежнего состояния, — и дальше по нему
            //    считали. Измерено 05.09.2026 входом case12_calibonly.
            //    Тот же разряд, что `A137`: молчаливая подстановка негодных
            //    данных вместо отказа.
            //
            //    ⛔ ВТОРОЙ ДВЕРИ ЗДЕСЬ НЕ ЗАВОДИТСЯ — заводится ПРИЧИНА для той,
            //    что уже стоит, ровно как у `A140`: бросок отсюда ловит
            //    DocumentManager.ImportDocumentN42, и он же без окон отказывает
            //    кодом возврата, а в окнах называет причину человеку. Свой
            //    AppUi.Report тут был бы ТРЕТЬИМ соглашением об одном положении.
            //
            //    ⚠ Голос `A160` («Спектров импортировано: 0») звучит ПЕРЕД этим и
            //    остаётся: он говорит, ЧТО выброшено, а бросок — что показывать
            //    после этого нечего.
            if (imported.Count == 0)
            {
                throw new Exception(
                    "в файле N42 не осталось ни одного импортируемого спектра"
                    + (missingSpectrum > 0
                       ? ": измерений без спектра с данными каналов " + missingSpectrum
                       : skippedClasses.Count > 0
                       ? ": все измерения файла имеют класс "
                         + string.Join(", ", skippedClasses.ToArray())
                         + ", а приложение импортирует только передние и фоновые"
                       : ": импортируемых измерений в файле нет")
                    + " — документ остался бы пустым, и считать по нему нечего");
            }

            return new ResultDataFile { ResultDataList = imported };
        }

        internal static void CommitN42Spectra(DocEnergySpectrum doc, string filename, ResultDataFile prepared)
        {
            string spectrumName = Path.GetFileNameWithoutExtension(filename);
            doc.Filename = spectrumName + ".xml";
            doc.Text = spectrumName;
            List<ResultData> imported = prepared.ResultDataList;
            doc.ResultDataFile.ResultDataList[0] = imported[0];
            for (int i = 1; i < imported.Count; i++)
                doc.ResultDataFile.ResultDataList.Add(imported[i]);
            imported[0].Visible = true;
        }

        /// <summary>
        /// Задана ли шкала ГРАНИЦАМИ ЭНЕРГИЙ КАНАЛОВ (`A136`, `A253`).
        ///
        /// Одно условие на одно положение, нарочно одним местом: до `A253` оно
        /// спрашивалось дважды (в try — чтобы отказать, в catch — чтобы выбрать
        /// текст); теперь по нему ВЫБИРАЕТСЯ ЧТЕНИЕ, а текст отказа даёт само
        /// исключение. Два разных условия об одном положении уже расходились в
        /// этом дереве молча.
        /// </summary>
        /// <summary>
        /// ⛔ (П311, 15.10.2026) СПЕКТР ИЗ НУЛЯ КАНАЛОВ — НЕ СПЕКТР. Все три разбора
        /// пропускали пустой ChannelData (2012, 2006) и NumberOfChannels = 0 (Alpha Hound):
        /// документ выходил «импортированным» с нулём каналов и нулём отсчётов, а голоса не
        /// было. Это тот же разряд, что `A176` (пустой документ не выдаётся за
        /// импортированный спектр) и недостача `A208` («читать нечего»), и дверь та же:
        /// исключение с причиной, его ловит <c>DocumentManager.ImportDocumentN42</c> — без
        /// окон отказ с кодом возврата, в окнах причина человеку. Своего голоса здесь нет.
        /// </summary>
        private static void ThrowIfNoChannels(int channels, string filename, string where)
        {
            if (channels > 0)
            {
                return;
            }

            throw new Exception(
                "в файле N42 (" + AppUi.Where(filename) + ") спектр пуст: в " + where
                + " нет ни одного канала — читать нечего, и документ из нуля каналов "
                + "был бы выдан за импортированный спектр");
        }

        private static bool HasEnergyBoundaryValues(EnergyCalibration radCalibration)
        {
            return radCalibration != null
                   && radCalibration.EnergyBoundaryValues != null
                   && radCalibration.EnergyBoundaryValues.Trim().Length > 0;
        }

        /// <summary>
        /// `A253`: шкала из ГРАНИЦ ЭНЕРГИЙ КАНАЛОВ (EnergyBoundaryValues,
        /// N42-2012) — полином 4-го порядка, подогнанный по точке на канал.
        ///
        /// ⛔ ТРАКТОВКА ГРАНИЦ ВЗЯТА У ВТОРОЙ ДВЕРИ, ЧТОБЫ ШКАЛА БЫЛА ОДНА.
        /// По N42-2012 список несёт границы каналов, и их на одну больше, чем
        /// каналов: значение i — НИЖНЯЯ граница канала i, последнее — верхняя
        /// граница последнего. SpecUtils (дверь ImportDocumentSpecUtils, ветвь
        /// LowerChannelEdge в DocumentManager) кладёт точку (i, граница i) на
        /// каждый из первых N значений и подгоняет 4-й порядок тем же
        /// CalibrationSolver.Solve — здесь сделано в точности то же, и на
        /// case1_boundary обе двери дают одни коэффициенты побайтно.
        ///
        /// ⛔ `AMBER73` (П137, 22.09.2026): ПОДОГНАННЫЙ ПОЛИНОМ ПЕРЕКЛАДЫВАЕТСЯ
        /// НА ЦЕНТРЫ КАНАЛОВ — <see cref="EdgePolynomialToChannelCentres"/>. До
        /// этой правки здесь стояло «центры каналов НЕ берутся», и держалось оно
        /// на верной посылке (одно соглашение у двух дверей) с неверным выводом:
        /// согласовывать двери надо было НЕ на соглашении файла, а на соглашении
        /// ПРИЛОЖЕНИЯ. Приложение всюду понимает номер канала ЦЕНТРОМ —
        /// собственная калибровка строится парами (центроид пика, энергия линии)
        /// (вид калибровки; прежде и стабилизатор пиков, снятый `AMBER280`), центрами же
        /// читают шкалу <c>PeakDetector</c> и <c>FsaAnalyzer.Edges</c>, — а файл
        /// давал КРАЯ, и шкала стояла на полканала ниже данных. Замер П137 на
        /// сочинённом файле с точно известными краями: энергия линии выходила
        /// −0.25 кэВ при h = 0.5 кэВ, то есть ровно −h/2, обеими дверями.
        /// Перекладка идёт ПОСЛЕ подгонки, одна на обе двери, и согласие дверей
        /// ею не задето: вторая дверь перекладывает тот же полином тем же
        /// вызовом.
        ///
        /// ⛔ ОТКАЗЫ СЛОВАМИ, а не подстановка: список короче или длиннее
        /// каналов (принимается N+1 по спецификации; ровно N — без верхней
        /// границы — тоже, её для подгонки не нужно), нечисло, границы не
        /// возрастают, каналов меньше пяти (полином 4-го порядка не
        /// подогнать). Всё это — исключения с причиной, их ловит catch
        /// вызывающего: без окон отказ с кодом возврата, в окнах — вслух.
        /// ⚠ Убывающий, но численно годный список отвергается ЗДЕСЬ, а не
        /// CheckCalibration ниже: подогнанный полином мог бы оказаться
        /// монотонным при немонотонных границах, и файл прошёл бы молча.
        ///
        /// Числа — инвариантной культурой (`A142`), в decimal, как в разборе
        /// ChannelEnergies выше: (decimal)double округляет до 15 знаков, а
        /// прямой разбор текста ничего не теряет.
        /// </summary>
        private static double[] FitEnergyBoundaryValues(string boundaryText, int[] spectrum, string filename,
                                                        bool channelEdges = true)
        {
            int channels = spectrum.Length;
            string[] tokens = boundaryText.Replace("\r", " ").Replace("\n", " ").Replace("\t", " ")
                                          .Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length != channels + 1 && tokens.Length != channels)
            {
                throw new Exception(
                    "в файле N42 (" + AppUi.Where(filename) + ") список границ энергий каналов "
                    + "EnergyBoundaryValues содержит " + tokens.Length.ToString(CultureInfo.InvariantCulture)
                    + " чисел, а каналов в спектре " + channels.ToString(CultureInfo.InvariantCulture)
                    + " — по N42-2012 границ должно быть на одну больше, чем каналов, "
                    + "и достраивать недостающие или отбрасывать лишние нельзя: шкала стала бы выдуманной");
            }
            if (channels < 5)
            {
                throw new Exception(
                    "в файле N42 (" + AppUi.Where(filename) + ") шкала задана границами энергий каналов, "
                    + "а каналов всего " + channels.ToString(CultureInfo.InvariantCulture)
                    + " — полином 4-го порядка по ним не подогнать");
            }
            decimal[] edges = new decimal[tokens.Length];
            for (int i = 0; i < tokens.Length; i++)
            {
                if (!decimal.TryParse(tokens[i], NumberStyles.Float, CultureInfo.InvariantCulture, out edges[i]))
                {
                    throw new Exception(
                        "в файле N42 (" + AppUi.Where(filename) + ") граница энергии канала №"
                        + i.ToString(CultureInfo.InvariantCulture) + " в списке EnergyBoundaryValues — не число: «"
                        + tokens[i] + "»");
                }
                if (i > 0 && edges[i] <= edges[i - 1])
                {
                    throw new Exception(
                        "в файле N42 (" + AppUi.Where(filename) + ") границы энергий каналов "
                        + "EnergyBoundaryValues не возрастают: №" + (i - 1).ToString(CultureInfo.InvariantCulture)
                        + " = " + edges[i - 1].ToString(CultureInfo.InvariantCulture)
                        + ", №" + i.ToString(CultureInfo.InvariantCulture)
                        + " = " + edges[i].ToString(CultureInfo.InvariantCulture)
                        + " — такой шкалы у спектра быть не может");
                }
            }
            List<CalibrationPoint> points = new List<CalibrationPoint>();
            for (int ch = 0; ch < channels; ch++)
            {
                points.Add(new CalibrationPoint(ch, edges[ch], spectrum[ch]));
            }
            // `AMBER87` (П151): AtomSpectra пишет сюда poly(0..N) своего полинома
            // «центром» — перекладки у такого файла нет (IsWrittenByAtomSpectra).
            double[] fitted = CalibrationSolver.Solve(points, 4);
            return channelEdges ? EdgePolynomialToChannelCentres(fitted) : fitted;
        }

        /// <summary>
        /// ⛔ `AMBER87` (П151, 24.09.2026): ЗАПИСАН ЛИ ФАЙЛ N42 ПРОГРАММОЙ
        /// AtomSpectra («AtomSpectra KB Radar», она же пишет за «KB Radar
        /// Nano»). Решение Amber 24.09.2026 вопросником, дословно: «N42
        /// AtomSpectra без сдвига (Рекомендую)». Основание — исходники
        /// изготовителя (`github.com/Am6er/AtomSpectra`, П146): точки
        /// калибровки ставятся ЦЕЛЫМ номером канала вершины, то есть полином
        /// отображает центр канала, и тот же полином идёт в `.txt`, в XML
        /// приложения, в N42 `CoefficientValues` и (6.2.4) в
        /// `EnergyBoundaryValues = poly(0..N)`. Такой файл читается как `.txt`
        /// той же программы и живой ввод — без перекладки на полканала;
        /// прочие N42 — прежним правилом `AMBER73` (края).
        ///
        /// ⛔ ПРИЗНАК — ИМЯ ПРОГРАММЫ, А НЕ ИЗГОТОВИТЕЛЬ. `KB Radar` / `ATOM
        /// Spectra` в <c>RadInstrumentManufacturerName</c>/<c>ModelName</c>
        /// пишет и САМО ПРИЛОЖЕНИЕ при экспорте (<see cref="ExportToN42"/>; с П284 —
        /// у спектра прибора AtomSpectraVCP, прежде — у любого), а
        /// его файл несёт полином КРАЯМИ (<see cref="ChannelCentrePolynomialToEdges"/>):
        /// судить по изготовителю значило бы развести круг «мы → файл → мы» на
        /// h/2 (замер П151 на файлах Amber: 26 из 48 — наш экспорт с «KB Radar»).
        /// Признак — пара <c>RadInstrumentVersion</c> «SoftwareName» =
        /// «AtomSpectra» (так пишут все версии 6.2.2…6.5.0 в файлах Amber; наш
        /// экспорт пишет «BecqMoni»), и НИКАКОЙ другой программы-создателя:
        /// файл, пересохранённый InterSpec (<c>RadInstrumentDataCreatorName</c> =
        /// «InterSpec», «Original Software»), несёт полином по соглашению
        /// SpecUtils (край) и остаётся при `AMBER73`.
        ///
        /// Корень — только <c>RadInstrumentData</c> (N42-2012): других AtomSpectra
        /// не пишет. Чтение — потоком до первого измерения или калибровки, без
        /// броска: не N42, битый, нет файла — «не AtomSpectra», то есть прежнее
        /// правило.
        /// </summary>
        internal static bool IsWrittenByAtomSpectra(string filename)
        {
            if (string.IsNullOrEmpty(filename) || !File.Exists(filename))
            {
                return false;
            }
            try
            {
                string creator = null;
                bool softwareIsAtomSpectra = false;
                XmlReaderSettings settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore };
                using (FileStream stream = File.OpenRead(filename))
                using (XmlReader reader = XmlReader.Create(stream, settings))
                {
                    reader.MoveToContent();
                    if (reader.LocalName != "RadInstrumentData")
                    {
                        return false;
                    }
                    reader.Read();
                    while (!reader.EOF)
                    {
                        if (reader.NodeType != XmlNodeType.Element)
                        {
                            reader.Read();
                            continue;
                        }
                        string name = reader.LocalName;
                        if (name == "RadMeasurement" || name == "EnergyCalibration")
                        {
                            break;
                        }
                        if (name == "RadInstrumentDataCreatorName")
                        {
                            creator = reader.ReadElementContentAsString();
                            continue;
                        }
                        if (name == "RadInstrumentVersion")
                        {
                            string component = null;
                            string version = null;
                            using (XmlReader sub = reader.ReadSubtree())
                            {
                                sub.Read();
                                while (!sub.EOF)
                                {
                                    if (sub.NodeType == XmlNodeType.Element && sub.LocalName == "RadInstrumentComponentName")
                                    {
                                        component = sub.ReadElementContentAsString();
                                        continue;
                                    }
                                    if (sub.NodeType == XmlNodeType.Element && sub.LocalName == "RadInstrumentComponentVersion")
                                    {
                                        version = sub.ReadElementContentAsString();
                                        continue;
                                    }
                                    sub.Read();
                                }
                            }
                            if (string.Equals((component ?? "").Trim(), "SoftwareName", StringComparison.OrdinalIgnoreCase)
                                && string.Equals((version ?? "").Trim(), "AtomSpectra", StringComparison.OrdinalIgnoreCase))
                            {
                                softwareIsAtomSpectra = true;
                            }
                        }
                        reader.Read();
                    }
                }
                bool otherCreator = !string.IsNullOrWhiteSpace(creator)
                    && !string.Equals(creator.Trim(), "AtomSpectra", StringComparison.OrdinalIgnoreCase);
                return softwareIsAtomSpectra && !otherCreator;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// `AMBER73` (П137, 22.09.2026): ПОЛИНОМ, ПОДОГНАННЫЙ ПО ГРАНИЦАМ КАНАЛОВ,
        /// — В ПОЛИНОМ ПО ЦЕНТРАМ КАНАЛОВ. Возвращает коэффициенты f(x) = g(x + ½),
        /// где g — вход: f(ch) тем самым даёт середину канала ch, потому что
        /// g(ch) — его нижняя граница, а g(ch + 1) — верхняя.
        ///
        /// ⛔ ЗАЧЕМ ЭТО ВООБЩЕ НУЖНО — ДВА СОГЛАШЕНИЯ ВСТРЕЧАЮТСЯ ИМЕННО ЗДЕСЬ.
        /// Приложение понимает номер канала ЦЕНТРОМ: его собственная шкала
        /// строится парами (центроид пика, энергия линии), и центрами же её
        /// читают поиск пиков и полноспектральный разбор. Файл N42-2012 в
        /// положении EnergyBoundaryValues даёт ГРАНИЦЫ — по спецификации их на
        /// одну больше, чем каналов, и элемент так и назван. Величины разные, и
        /// разница ровно в полканала; не перевести одно в другое здесь — значит
        /// поставить образ разбора и энергии пиков на h/2 ниже данных.
        ///
        /// ⚠ ПОЧЕМУ СДВИГ ПОЛИНОМА, А НЕ ПОДГОНКА ПО СЕРЕДИНАМ ПАР. Списков
        /// границ бывает два вида — N + 1 значений (с верхней границей) и ровно
        /// N (без неё, тоже принимается), — и у второго вида середины последнего
        /// канала попросту нет. Сдвиг полинома даёт ОДНО правило на оба вида и
        /// ничего не достраивает. Для списка из N + 1 значений он равен подгонке
        /// по серединам с точностью до невязки самой подгонки.
        ///
        /// ⚠ Точность: ½ — точное двоичное число, биномиальные множители целые
        /// (порядок не выше 4), поэтому перекладка не вносит ничего сверх
        /// округления последнего разряда.
        ///
        /// ⛔ `AMBER73`, ВТОРАЯ ПОЛОВИНА (П138, 22.09.2026): ТЕПЕРЬ ЭТО ПРАВИЛО И
        /// ДЛЯ ПОЛИНОМА CoefficientValues — решение Amber 22.09.2026 вопросником,
        /// дословно: «Сдвинуть и полином тоже (ввоз и вывоз согласованно)».
        /// До этого дня сюда шёл только список границ, и вот почему решение
        /// понадобилось: П137, переложив границы, РАЗВЕЛА ДВОЙНЯШЕК — два файла
        /// одного измерения, записанные границами и полиномом, стали читаться
        /// по-разному. Измерено П138 на живых двойняшках Amber (`Подвал.N42` /
        /// `Подвал (2).N42`, `Th 232 Nos 12.N42` / `… (2).N42`): расхождение
        /// шкал 0.22178 кэВ на канале 8191 и 0.194087 кэВ на 662 при h/2 =
        /// 0.194088 — ровно полканала, обеими дверями. Основание выбора — замер
        /// П137: KB Radar Nano пишет CoefficientValues ровно тем же полиномом,
        /// что и свои границы (наибольшее |edges[i] − poly(i)| = 5.0E-07 кэВ
        /// против 0.22178 кэВ у гипотезы центров, отношение 443 592), и то же
        /// соглашение у SpecUtils — второй двери приложения.
        /// ⚠ Цена названа честно и Amber её приняла: изготовителю, который
        /// пишет CoefficientValues центрами, этот сдвиг ошибку УДВАИВАЕТ (с −h/2
        /// на +h/2). Прибора-свидетеля, пишущего оба положения и НЕ являющегося
        /// KB Radar, в наличии нет.
        ///
        /// ⛔ `AMBER86` (П146, 24.09.2026): ПРАВИЛО — ДЛЯ ФАЙЛОВ N42. Дверь
        /// SpecUtils зовёт эту перекладку только когда файл — N42
        /// (`DocumentManager.IsN42File`): у прочих форматов «край» — внутреннее
        /// соглашение SpecUtils, а не файла, и свой XML приложения вставал ею на
        /// h/2 правее, чем родным «Открыть».
        ///
        /// ⛔ `AMBER87` (П151, 24.09.2026): И НЕ ДЛЯ N42, ЗАПИСАННОГО AtomSpectra.
        /// Довод П137 выше («KB Radar Nano пишет CoefficientValues тем же
        /// полиномом, что свои границы») — одна программа, записавшая один
        /// полином в два элемента, а строит она его ЦЕНТРАМИ (П146, исходники
        /// изготовителя). Такой файл обе двери читают без перекладки
        /// (<see cref="IsWrittenByAtomSpectra"/>); наш экспорт по-прежнему краями.
        /// </summary>
        internal static double[] EdgePolynomialToChannelCentres(double[] edgePolynomial)
        {
            return ShiftPolynomial(edgePolynomial, 0.5);
        }

        /// <summary>
        /// `AMBER73` (П138, 22.09.2026): ОБРАТНАЯ ПЕРЕКЛАДКА ДЛЯ ЭКСПОРТА —
        /// полином по ЦЕНТРАМ каналов (соглашение приложения) в полином по
        /// НИЖНИМ КРАЯМ (соглашение файла). Возвращает g(x) = f(x − ½).
        ///
        /// ⛔ БЕЗ НЕЁ ПРАВКА ИМПОРТА БЫЛА БЫ ОДНОСТОРОННЕЙ, А ЭТО ЗАПРЕЩЕНО.
        /// Решение Amber 22.09.2026 сказано в одну фразу вместе: «ввоз и вывоз
        /// согласованно». Сдвинуть один импорт значило бы разорвать круг
        /// «мы → файл → мы» на h/2: до П138 он сходился ТОЧНО на 136 спектрах
        /// корпуса (`A148`), и всякая побайтовая приёмка держится на нём.
        ///
        /// ⚠ ЧТО ЭТО МЕНЯЕТ ДЛЯ УЖЕ ВЫГРУЖЕННЫХ НАМИ ФАЙЛОВ, И ЭТО НЕ ПОБОЧНО.
        /// Наши прежние выгрузки (12 `.n42` в `tools\CORPUS\n42`, часть спектров
        /// Amber) писаны ЦЕНТРАМИ, а читаться будут краями — то есть их шкала
        /// уезжает на +h/2. Средство одно: ПЕРЕВЫГРУЗИТЬ их этим же экспортом.
        /// Это смена содержимого файла, а не переписывание тем же, поэтому П138
        /// её не делала и доложила числами (журнал полосы).
        ///
        /// ⚠ ЧЕМ ЗА ЭТО ПЛАЧЕНО, И ЭТО ИЗМЕРЕНО, А НЕ ОЦЕНЕНО. Математически
        /// перекладка туда-обратно тождественна, но в double две перекладки
        /// подряд дают промах ПОСЛЕДНЕГО РАЗРЯДА, и круг «мы → файл → мы»
        /// перестал сходиться ТОЧНО: `N42RoundTripProbe --mode=export` по 136
        /// спектрам корпуса печатает «ШКАЛА разошлась у 98» вместо прежнего
        /// нуля, отношение коэффициентов ≈ 1E-16, наибольший сдвиг ЭНЕРГИИ по
        /// всем каналам 7.11E-15 кэВ (отсчёты и времена не тронуты, код 0).
        /// ⛔ ДОБИТЬСЯ ТОЧНОГО НУЛЯ ЗДЕСЬ НЕЛЬЗЯ, и это тоже замер, а не
        /// отговорка: П138 пробовала уточнение невязкой (98 → 20) и подгонку
        /// последнего разряда сверху вниз (98 → 18), и обе упираются в одно —
        /// у части наборов ТРЕБУЕМОГО ЗНАЧЕНИЯ СУММЫ ПРОСТО НЕ СУЩЕСТВУЕТ среди
        /// представимых: шаг на соседнее число переносит остаток через цель
        /// (замер: было −8.882E-16, стало +8.882E-16). Сорок строк подбора,
        /// не достигающие цели, сняты — осталась честная перекладка и это
        /// число. ⚠ Для сравнения: `A148` чинила потерю 7.7E-12 кэВ, то есть в
        /// тысячу раз бо́льшую.
        /// </summary>
        internal static double[] ChannelCentrePolynomialToEdges(double[] centrePolynomial)
        {
            return ShiftPolynomial(centrePolynomial, -0.5);
        }

        /// <summary>
        /// Коэффициенты f(x) = g(x + <paramref name="delta"/>) по коэффициентам g —
        /// биномиальным сдвигом: f_k = Σ_{j ≥ k} C(j, k)·g_j·delta^(j − k).
        ///
        /// До степени 61 целочисленная рекурсия для C(j,k) безопасна.
        /// Для более высокой степени перенос делается схемой Горнера с
        /// множителем (x + delta). Она не хранит независимый вес, который
        /// мог бы переполниться или обратиться в ноль до умножения на
        /// фактический коэффициент.
        /// </summary>
        private static double[] ShiftPolynomial(double[] coefficients, double delta)
        {
            if (coefficients == null || coefficients.Length == 0)
                return coefficients;

            int degree = coefficients.Length - 1;
            var shifted = new double[coefficients.Length];
            if (degree <= 61)
            {
                for (int k = 0; k <= degree; k++)
                {
                    double power = 1.0;
                    long binomial = 1L;
                    for (int j = k; j <= degree; j++)
                    {
                        if (j > k)
                        {
                            binomial = binomial * j / (j - k);
                            power *= delta;
                        }
                        double term = binomial * coefficients[j];
                        shifted[k] += double.IsInfinity(term)
                            ? (binomial * power) * coefficients[j]
                            : term * power;
                    }
                }
            }
            else
            {
                shifted[0] = coefficients[degree];
                for (int j = degree - 1; j >= 0; j--)
                {
                    int order = degree - j;
                    shifted[order] = shifted[order - 1];
                    for (int k = order - 1; k > 0; k--)
                        shifted[k] = shifted[k - 1] + delta * shifted[k];
                    shifted[0] = coefficients[j] + delta * shifted[0];
                }
            }

            foreach (double coefficient in shifted)
                if (double.IsInfinity(coefficient) || double.IsNaN(coefficient))
                    throw new FormatException(Resources.ERRN42ShiftNonFinite);
            return shifted;
        }

        private bool isNotN42SpectrumValid(string str)
        {
            if (str == "" || str == "\n")
            {
                return false;
            }
            else
            {
                return true;
            }
        }

        /// <remarks>
        /// ⛔ `AMBER175` (05.10.2026): ПРОЧИТАННАЯ, НО НЕПОКАЗУЕМАЯ ДАТА — ОТКАЗ
        /// ЧТЕНИЯ, А НЕ ЗНАЧЕНИЕ. <c>RoundtripKind</c> законно принимает
        /// <c>0001-01-01T00:00:00</c>, и такая дата доезжала до вкладки пробы, где
        /// <c>DateTimePicker</c> бросал <c>ArgumentOutOfRangeException</c> при каждой
        /// смене спектра. Теперь дата вне пределов окна
        /// (<see cref="DocumentManager.IsStartTimeDisplayable"/>) бросает здесь, и
        /// оба читателя ведут её путём нечитаемой (`A157`/`A171`): значение
        /// <see cref="ResultData.UnknownStartTime"/>, голос один раз на файл с
        /// самой записью в тексте.
        /// </remarks>
        private static DateTime ParseMeasurementStartDateTime(string startDateTime)
        {
            // ⛔ `AMBER201` Р1 (05.10.2026): мгновение — в местном времени этого
            //    ПК. «…Z» прежде доезжало до вкладки пробы видом Utc и стеной UTC
            //    (10:00 вместо местных 13:00), «+03:00» — местным, без пояса —
            //    Unspecified; теперь все три — Local (без пояса — не сдвигается).
            DateTime parsed = DocumentManager.ToLocalInstant(ParseMeasurementStartDateTimeRaw(startDateTime));
            if (!DocumentManager.IsStartTimeDisplayable(parsed))
            {
                throw new ArgumentOutOfRangeException(nameof(startDateTime), startDateTime,
                    "start time outside 1753-01-01 ... 9998-12-31");
            }
            return parsed;
        }

        private static DateTime ParseMeasurementStartDateTimeRaw(string startDateTime)
        {
            try
            {
                return XmlConvert.ToDateTime(startDateTime, XmlDateTimeSerializationMode.RoundtripKind);
            }
            catch (FormatException)
            {
                // ⛔ `AMBER201` Р1 (05.10.2026): ЗАПАСНОЙ РАЗБОР — ИНВАРИАНТНЫЙ,
                //    А НЕ КУЛЬТУРОЙ ПОТОКА. Запасные попытки нужны для файлов
                //    прежнего экспорта BecqMoni (`data.StartTime.ToString()`
                //    культурой потока — см. N42DateTime): «15.01.2024 13:00:00»
                //    (ru-RU и все культуры с точками) и «1/15/2024 1:00:00 PM»
                //    (en-US). Прежде первой стояла культура ПОТОКА — один и тот
                //    же файл читался по-разному на машинах с разной культурой.
                //    Точечная запись — всегда день.месяц.год, и она берётся
                //    ЯВНЫМ форматом раньше общего разбора: инвариант прочёл бы
                //    «01.02.2024» как 2 января.
                DateTime parsedDateTime;
                if (DateTime.TryParseExact(startDateTime,
                        new[] { "d.M.yyyy H:mm:ss", "d.M.yyyy H:mm", "d.M.yyyy" },
                        CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out parsedDateTime))
                {
                    return parsedDateTime;
                }

                if (DateTime.TryParse(startDateTime, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out parsedDateTime))
                {
                    return parsedDateTime;
                }

                throw;
            }
        }

    }
}
