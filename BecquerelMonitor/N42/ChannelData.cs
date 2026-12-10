using System;

namespace BecquerelMonitor.N42
{
    /// <summary>
    /// (`AMBER201`, подозрение полосы 2, 05.10.2026) Разделители списков чисел N42.
    /// Списки N42 — <c>xs:list</c>, то есть числа через ЛЮБОЙ пробельный символ:
    /// пробел, табуляцию, перевод строки, возврат каретки. Прежде все семь мест
    /// разбора делили только по пробелу (перевод строки заменялся пробелом), и
    /// файл с табуляцией между отсчётами не импортировался вовсе: «1\t2» шло в
    /// <c>int.Parse</c> одним словом. Пустые слова снимаются тут же.
    /// </summary>
    static class N42Whitespace
    {
        public static readonly char[] Separators = { ' ', '\t', '\r', '\n', '\f', '\v' };
    }

    /// <remarks/>
    [System.CodeDom.Compiler.GeneratedCodeAttribute("xsd", "4.8.3928.0")]
    [System.SerializableAttribute()]
    [System.Diagnostics.DebuggerStepThroughAttribute()]
    [System.ComponentModel.DesignerCategoryAttribute("code")]
    [System.Xml.Serialization.XmlTypeAttribute(AnonymousType = true, Namespace = "http://physics.nist.gov/N42/2011/N42")]
    public partial class ChannelData
    {

        private string compressionCodeField;

        private string valueField;

        public ChannelData()
        {
            this.compressionCode = "None";
            this.valueField = "";
        }

        /// <remarks/>
        [System.Xml.Serialization.XmlAttributeAttribute()]
        public string compressionCode
        {
            get
            {
                return this.compressionCodeField;
            }
            set
            {
                this.compressionCodeField = value;
            }
        }

        /// <remarks/>
        [System.Xml.Serialization.XmlTextAttribute()]
        public string Value
        {
            get
            {
                return this.valueField;
            }
            set
            {
                this.valueField = value;
            }
        }

        public int[] SpectrumToArray()
        {
            string[] n42SpectrimCounts = this.valueField.Split(N42Whitespace.Separators, StringSplitOptions.RemoveEmptyEntries);
            n42SpectrimCounts = Array.FindAll(n42SpectrimCounts, isNotN42SpectrumValid);

            if (this.compressionCodeField == "CountedZeroes")
            {
                // N42 run-length encoding: a zero is followed by the number of zeros it
                // represents. This used to be silently ignored, producing a wrong spectrum.
                System.Collections.Generic.List<int> expanded = new System.Collections.Generic.List<int>();
                for (int i = 0; i < n42SpectrimCounts.Length; i++)
                {
                    // `A158`: ЧТЕНИЕ ИНВАРИАНТНОЙ КУЛЬТУРОЙ — то же правило, что у
                    //   записи в SpectrumFromArray ниже (`A146`) и у коэффициентов
                    //   в Util.cs (`A142`). В N42 число записано по спецификации, а
                    //   int.Parse без культуры берёт у машины знак минуса
                    //   (NegativeSign) — на отсчётах это сегодня не стреляет только
                    //   потому, что они неотрицательны, то есть держится не на
                    //   разборе, а на данных.
                    int channelValue = int.Parse(n42SpectrimCounts[i], System.Globalization.CultureInfo.InvariantCulture);
                    if (channelValue == 0 && i + 1 < n42SpectrimCounts.Length)
                    {
                        int zeroCount = int.Parse(n42SpectrimCounts[++i], System.Globalization.CultureInfo.InvariantCulture);
                        CheckExpandedChannelCount(expanded.Count, zeroCount);
                        for (int z = 0; z < zeroCount; z++)
                        {
                            expanded.Add(0);
                        }
                    }
                    else
                    {
                        CheckExpandedChannelCount(expanded.Count, 1);
                        expanded.Add(channelValue);
                    }
                }
                return expanded.ToArray();
            }

            int NumberOfChanels = n42SpectrimCounts.Length;

            int[] returnvalue = new int[NumberOfChanels];

            for (int i = 0; i < NumberOfChanels; i++)
            {
                // `A158`: та же инвариантная культура, что и в сжатой ветви выше.
                returnvalue[i] = int.Parse(n42SpectrimCounts[i], System.Globalization.CultureInfo.InvariantCulture);
            }

            return returnvalue;
        }

        static void CheckExpandedChannelCount(int channels, int additional)
        {
            if (additional < 0 || additional > ChannelCountLimits.Max - channels)
            {
                throw new FormatException(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    Properties.Resources.ERRN42ExpandedChannelCount, ChannelCountLimits.Max));
            }
        }

        public void SpectrumFromArray(int[] inputSpectra)
        {
            // (П311, 15.10.2026) Строка собирается StringBuilder'ом, а не склейкой в цикле:
            // склейка копировала всю строку на каждом канале (квадрат по числу каналов), и
            // экспорт документа «3 спектра + 3 фона × 16384 канала» занимал 0.8–0.9 с (замер
            // P311SpectrumListN42Probe). Байты файла — прежние: то же число, тот же пробел
            // после каждого, включая последний.
            System.Text.StringBuilder text = new System.Text.StringBuilder(inputSpectra.Length * 6);
            for (int i = 0; i < inputSpectra.Length; i++)
            {
                // `A146`: в файл пишем ИНВАРИАНТНОЙ культурой. ⚠ У целого «G» не
                // ставит разделителей разрядов ни в одной культуре, то есть здесь
                // от прежнего ToString() отличается только знак минуса, а отсчёты
                // неотрицательны. Правило всё равно применяется целиком: разбирать
                // поштучно, у какого поля культура сегодня не видна, дороже, чем
                // писать инвариантно везде.
                text.Append(inputSpectra[i].ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(' ');
            }
            this.valueField = text.ToString();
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
    }
}
