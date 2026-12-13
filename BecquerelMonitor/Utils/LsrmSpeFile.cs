using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace BecquerelMonitor.Utils
{
    // Коды ошибок при разборе файла
    public enum LsrmSpeFailure { NoMarker, TextVariant, NoData, Truncated }

    // Исключение формата файла
    public class LsrmSpeFormatException : Exception
    {
        // Код ошибки
        public LsrmSpeFailure Failure { get; }
        // Конструктор
        public LsrmSpeFormatException(LsrmSpeFailure failure, string message) : base(message) { Failure = failure; }
    }

    // Данные спектра
    public class LsrmSpeData
    {
        // Счётчики по каналам
        public uint[] Counts;
        // Живое время, с
        public double LiveTime;
        // В файле есть годный ключ TLIVE
        public bool HasLiveTime;
        // Реальное время, с
        public double RealTime;
        // Начало измерения
        public DateTime? Start;
        // Коэффициенты энергии
        public double[] EnergyCoefficients;
        // Коэффициенты FWHM
        public double[] FwhmCoefficients;
        // Максимальная энергия, кэВ
        public double? EnergyMaxKeV;
        // Шифр
        public string Shifr = "";
        // Номер
        public string Nomer = "";
        // Тип
        public string TypeName = "";
        // Конфигурация
        public string ConfigName = "";
        // Оператор
        public string Operator = "";
        // Геометрия
        public string Geometry = "";
        // Детектор
        public string Detector = "";
        // Комментарий
        public string Comment = "";
        // Масса пробы, г
        public double? SampleMassGrams;
        // Объём пробы, мл
        public double? SampleVolumeMl;

        /// <summary>Поля (ключ, исходный текст), которые в файле есть, но не положительное число: не перенесены, об этом сообщается пользователю.</summary>
        public List<KeyValuePair<string, string>> RejectedFields = new List<KeyValuePair<string, string>>();
        // Заголовок
        public List<KeyValuePair<string, string>> Header = new List<KeyValuePair<string, string>>();
    }

    // Кодирование/декодирование .spe
    public static class LsrmSpeFile
    {
        // Разбор файла
        public static LsrmSpeData Parse(byte[] raw)
        {
            if (raw == null) throw new ArgumentNullException("raw");
            if (raw.Length > 0 && raw[0] == 0x24)
                throw new LsrmSpeFormatException(LsrmSpeFailure.TextVariant, "Неподдерживаемый текстовый вариант");

            byte[] marker = { (byte)'S', (byte)'P', (byte)'E', (byte)'C', (byte)'T', (byte)'R', (byte)'=' };
            int idx = FindLineStart(raw, marker);
            if (idx < 0) throw new LsrmSpeFormatException(LsrmSpeFailure.NoMarker, "Маркер SPECTR= не найден");

            int headerLen = idx;
            int binStart = idx + 7;
            int binLen = raw.Length - binStart;
            int n = binLen / 4;
            if (n == 0) throw new LsrmSpeFormatException(LsrmSpeFailure.NoData, "Нет данных");

            uint[] counts = new uint[n];
            for (int i = 0; i < n; i++)
            {
                int o = binStart + 4 * i;
                counts[i] = (uint)(raw[o] | (raw[o + 1] << 8) | (raw[o + 2] << 16) | (raw[o + 3] << 24));
            }

            string headerText = Encoding.GetEncoding(1251).GetString(raw, 0, headerLen);
            // Строки кончаются CRLF или одним LF; оставшийся \r снимается ниже.
            string[] lines = headerText.Split('\n');

            var result = new LsrmSpeData { Counts = counts };
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            int skip = 0;

            foreach (string rawLine in lines)
            {
                string line = rawLine.EndsWith("\r") ? rawLine.Substring(0, rawLine.Length - 1) : rawLine;

                if (line.Length == 0)
                {
                    skip = 0;
                    continue;
                }

                if (skip > 0)
                {
                    char c = line[0];
                    bool isTableRow = char.IsDigit(c) || c == '-' || c == '+' || c == '.' || c == ' ';
                    if (isTableRow)
                    {
                        skip--;
                        continue;
                    }
                    skip = 0;
                }

                int eq = line.IndexOf('=');
                if (eq < 0) continue;

                string key = line.Substring(0, eq).Trim();
                // Управляющие символы в значении не дали бы потом записать спектр в .xml.
                string value = Regex.Replace(line.Substring(eq + 1), @"[\x00-\x08\x0B\x0C\x0E-\x1F]", "").Trim();
                result.Header.Add(new KeyValuePair<string, string>(key, value));
                fields[key] = value;

                if (key == "PEAKS" || key == "ZONES")
                {
                    int cnt;
                    if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out cnt) && cnt > 0)
                        skip = cnt;
                }
            }

            // Обрезанный файл: данных меньше объявленного SPECTRSIZE, или последний канал неполный и число каналов
            // не степень двойки (лишние байты после полного спектра обрезкой не считаются).
            int declared;
            bool shortData = fields.ContainsKey("SPECTRSIZE") && int.TryParse(fields["SPECTRSIZE"], NumberStyles.Integer, CultureInfo.InvariantCulture, out declared) && n < declared;
            if (shortData || (binLen % 4 != 0 && (n & (n - 1)) != 0)) throw new LsrmSpeFormatException(LsrmSpeFailure.Truncated, "Файл обрезан");

            double? live = SafeFloat(fields.ContainsKey("TLIVE") ? fields["TLIVE"] : null);
            result.HasLiveTime = live.HasValue && live.Value >= 0.0;
            result.LiveTime = result.HasLiveTime ? live.Value : 0.0;
            result.RealTime = SafeFloat(fields.ContainsKey("TREAL") ? fields["TREAL"] : null) ?? 0.0;
            result.Shifr = fields.ContainsKey("SHIFR") ? fields["SHIFR"] : "";
            result.Nomer = fields.ContainsKey("NOMER") ? fields["NOMER"] : "";
            result.TypeName = fields.ContainsKey("TYPE") ? fields["TYPE"] : "";
            result.ConfigName = fields.ContainsKey("CONFIGNAME") ? fields["CONFIGNAME"] : "";
            result.Operator = fields.ContainsKey("OPERATOR") ? fields["OPERATOR"] : "";
            result.Geometry = fields.ContainsKey("GEOMETRY") ? fields["GEOMETRY"] : "";
            result.Detector = fields.ContainsKey("DETECTOR") ? fields["DETECTOR"] : "";
            result.Comment = fields.ContainsKey("COMMENT") ? fields["COMMENT"] : "";
            result.Start = ParseDate(fields.ContainsKey("MEASBEGIN") ? fields["MEASBEGIN"] : null);
            result.EnergyCoefficients = ParsePolynomial(fields.ContainsKey("ENERGY") ? fields["ENERGY"] : null);
            result.FwhmCoefficients = ParsePolynomial(fields.ContainsKey("FWHM") ? fields["FWHM"] : null);

            // Масса (г) и объём (мл): принимается любое положительное число, диапазона формат и донор не задают.
            // Есть в файле, но не положительное число (0 — «не задано», отрицательное, не число) — не переносится
            // и попадает в RejectedFields, чтобы пользователь увидел причину.
            result.SampleMassGrams = ParsePositiveField(fields, "SAMPLEMASS", result.RejectedFields);
            result.SampleVolumeMl = ParsePositiveField(fields, "SAMPLEVOLUME", result.RejectedFields);

            return result;
        }

        public static bool HasUnsupportedDegree(double[] coefficients)
        {
            return coefficients != null && coefficients.Length > 7;
        }

        // Сборка файла
        public static byte[] Build(LsrmSpeData data)
        {
            if (data == null) throw new ArgumentNullException("data");
            if (data.Counts == null || data.Counts.Length == 0) throw new ArgumentException("Counts");

            if (HasUnsupportedDegree(data.EnergyCoefficients) || HasUnsupportedDegree(data.FwhmCoefficients))
                throw new ArgumentException("LSRM .spe supports at most seven coefficients per polynomial.");

            var sb = new StringBuilder();
            void Add(string key, string value)
            {
                if (value == null || value.Length == 0) return;
                value = value.Replace("\r", " ").Replace("\n", " ");
                sb.Append(key).Append('=').Append(value).Append("\r\n");
            }

            Add("SHIFR", data.Shifr);
            Add("NOMER", data.Nomer);
            Add("TYPE", data.TypeName);
            Add("CONFIGNAME", data.ConfigName);
            if (data.Start.HasValue) Add("MEASBEGIN", FormatDate(data.Start.Value));
            Add("TLIVE", data.LiveTime.ToString("F2", CultureInfo.InvariantCulture));
            Add("TREAL", data.RealTime.ToString("F2", CultureInfo.InvariantCulture));
            Add("OPERATOR", data.Operator);
            Add("GEOMETRY", data.Geometry);
            Add("DETECTOR", data.Detector);
            if (data.SampleMassGrams.HasValue) Add("SAMPLEMASS", FormatFloat(data.SampleMassGrams.Value));
            if (data.SampleVolumeMl.HasValue) Add("SAMPLEVOLUME", FormatFloat(data.SampleVolumeMl.Value));
            if (data.EnergyMaxKeV.HasValue && data.EnergyMaxKeV.Value > 0)
                Add("ENBOUNDS", "0," + ((long)Math.Round(data.EnergyMaxKeV.Value)).ToString(CultureInfo.InvariantCulture));

            if (data.EnergyCoefficients != null && data.EnergyCoefficients.Length > 0)
            {
                int degree = data.EnergyCoefficients.Length - 1;
                var slots = new double[7];
                for (int i = 0; i < 7; i++)
                    slots[i] = i < data.EnergyCoefficients.Length ? data.EnergyCoefficients[i] : 0.0;
                var parts = new List<string> { degree.ToString(CultureInfo.InvariantCulture) };
                for (int i = 0; i < 7; i++) parts.Add(FormatFloat(slots[i]));
                Add("ENERGY", string.Join(",", parts));
            }

            if (data.FwhmCoefficients != null && data.FwhmCoefficients.Length > 0)
            {
                int degree = data.FwhmCoefficients.Length - 1;
                var slots = new double[7];
                for (int i = 0; i < 7; i++)
                    slots[i] = i < data.FwhmCoefficients.Length ? data.FwhmCoefficients[i] : 0.0;
                var parts = new List<string> { degree.ToString(CultureInfo.InvariantCulture) };
                for (int i = 0; i < 7; i++) parts.Add(FormatFloat(slots[i]));
                Add("FWHM", string.Join(",", parts));
            }

            Add("COMMENT", data.Comment);
            Add("SPECTRSIZE", data.Counts.Length.ToString(CultureInfo.InvariantCulture));

            byte[] headerBytes = Encoding.GetEncoding(1251).GetBytes(sb.ToString());
            byte[] marker = { (byte)'S', (byte)'P', (byte)'E', (byte)'C', (byte)'T', (byte)'R', (byte)'=' };
            int total = headerBytes.Length + marker.Length + data.Counts.Length * 4;
            byte[] outBuf = new byte[total];
            int p = 0;
            Array.Copy(headerBytes, 0, outBuf, p, headerBytes.Length); p += headerBytes.Length;
            Array.Copy(marker, 0, outBuf, p, marker.Length); p += marker.Length;
            foreach (uint v in data.Counts)
            {
                outBuf[p++] = (byte)(v & 0xFF);
                outBuf[p++] = (byte)((v >> 8) & 0xFF);
                outBuf[p++] = (byte)((v >> 16) & 0xFF);
                outBuf[p++] = (byte)((v >> 24) & 0xFF);
            }
            return outBuf;
        }

        // SPECTR= внутри названия пробы или комментария не открывает блок отсчётов.
        static int FindLineStart(byte[] hay, byte[] needle)
        {
            if (hay == null || needle == null || needle.Length == 0) return -1;
            int limit = hay.Length - needle.Length;
            for (int i = 0; i <= limit; i++)
            {
                if (i > 0 && hay[i - 1] != (byte)'\n') continue;
                bool ok = true;
                for (int j = 0; j < needle.Length; j++)
                    if (hay[i + j] != needle[j]) { ok = false; break; }
                if (ok) return i;
            }
            return -1;
        }

        // Безопасный парсинг числа
        public static double? SafeFloat(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            string s2 = s.Replace('D', 'E').Replace('d', 'E');
            double v;
            if (double.TryParse(s2, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && !double.IsNaN(v) && !double.IsInfinity(v))
                return v;
            if (s2.IndexOf(',') >= 0 && s2.IndexOf('.') < 0)
            {
                string s3 = s2.Replace(',', '.');
                if (double.TryParse(s3, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && !double.IsNaN(v) && !double.IsInfinity(v))
                    return v;
            }
            return null;
        }

        // Парсинг полинома
        public static double[] ParsePolynomial(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            string[] parts = value.Split(',');
            int end = parts.Length;
            while (end > 0 && string.IsNullOrWhiteSpace(parts[end - 1])) end--;
            if (end == 0) return null;
            int start = 0;
            if (int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                start = 1;

            var coeffs = new List<double>();
            for (int i = start; i < end; i++)
            {
                double? v = SafeFloat(parts[i]);
                // Нечитаемый коэффициент нельзя пропустить: старшие сдвинулись бы на степень вниз.
                if (!v.HasValue) return null;
                coeffs.Add(v.Value);
            }

            while (coeffs.Count > 1 && coeffs[coeffs.Count - 1] == 0.0)
                coeffs.RemoveAt(coeffs.Count - 1);

            if (coeffs.Count == 0) return null;
            return coeffs.ToArray();
        }

        // Первая часть пары
        static double? ParsePositiveField(Dictionary<string, string> fields, string key, List<KeyValuePair<string, string>> rejected)
        {
            string raw;
            if (!fields.TryGetValue(key, out raw) || string.IsNullOrWhiteSpace(raw)) return null;
            double? v = ParseFirstOfPair(raw);
            if (v.HasValue && v.Value > 0.0) return v;
            rejected.Add(new KeyValuePair<string, string>(key, raw.Trim()));
            return null;
        }

        public static double? ParseFirstOfPair(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            int semi = raw.IndexOf(';');
            string part = semi >= 0 ? raw.Substring(0, semi) : raw;
            return SafeFloat(part);
        }

        // Парсинг даты
        public static DateTime? ParseDate(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            s = s.Trim();
            var m = Regex.Match(s, @"^(\d{2})-(\d{2})-(\d{2})(.*)$");
            if (!m.Success) return null;
            int yy = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            int year = yy >= 69 ? 1900 + yy : 2000 + yy;
            string rest = m.Groups[4].Value;
            string rebuilt = m.Groups[1].Value + "-" + m.Groups[2].Value + "-" + year.ToString(CultureInfo.InvariantCulture) + rest;
            string[] formats = { "dd-MM-yyyy H:mm:ss.fff", "dd-MM-yyyy H:mm:ss.ff", "dd-MM-yyyy H:mm:ss.f", "dd-MM-yyyy H:mm:ss", "dd-MM-yyyy" };
            DateTime dt;
            if (DateTime.TryParseExact(rebuilt, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                return dt;
            return null;
        }

        // Форматирование даты
        public static string FormatDate(DateTime dt)
        {
            string day = dt.Day.ToString("00", CultureInfo.InvariantCulture);
            string month = dt.Month.ToString("00", CultureInfo.InvariantCulture);
            string year = (dt.Year % 100).ToString("00", CultureInfo.InvariantCulture);
            string hour = dt.Hour.ToString("00", CultureInfo.InvariantCulture);
            string min = dt.Minute.ToString("00", CultureInfo.InvariantCulture);
            string sec = dt.Second.ToString("00", CultureInfo.InvariantCulture);
            string cent = (dt.Millisecond / 10).ToString("00", CultureInfo.InvariantCulture);
            return day + "-" + month + "-" + year + " " + hour + ":" + min + ":" + sec + "." + cent;
        }

        // Форматирование числа
        public static string FormatFloat(double x)
        {
            return x.ToString("G10", CultureInfo.InvariantCulture);
        }
    }
}
