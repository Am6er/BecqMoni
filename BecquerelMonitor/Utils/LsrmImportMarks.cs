using System;

namespace BecquerelMonitor
{
    /// <summary>
    /// Пометки импорта из бинарного LSRM .spe: что было в файле и каким документ был сразу после импорта.
    /// Сохраняются в .xml вместе со спектром; нужны экспорту, чтобы вернуть содержимое файла, а не пересчёт и не значения по умолчанию, пока документ не менялся.
    /// </summary>
    public class LsrmImportMarks
    {
        /// <summary>В файле была масса пробы.</summary>
        public bool HadMass { get; set; }

        /// <summary>В файле был объём пробы.</summary>
        public bool HadVolume { get; set; }

        /// <summary>Масса (кг) документа сразу после импорта.</summary>
        public double WeightAtImport { get; set; }

        /// <summary>Объём (л) документа сразу после импорта.</summary>
        public double VolumeAtImport { get; set; }

        /// <summary>Ключ NOMER файла.</summary>
        public string Nomer { get; set; }

        /// <summary>Ключ GEOMETRY файла.</summary>
        public string Geometry { get; set; }

        /// <summary>Ключ DETECTOR файла.</summary>
        public string Detector { get; set; }

        /// <summary>Ключ OPERATOR файла.</summary>
        public string Operator { get; set; }

        /// <summary>Ключ TYPE файла.</summary>
        public string TypeName { get; set; }

        /// <summary>Ключ CONFIGNAME файла.</summary>
        public string ConfigName { get; set; }

        // В файле не было калибровки энергии
        public bool NoEnergyInFile { get; set; }
        // Коэффициенты шкалы документа сразу после импорта
        public double[] EnergyAtImport { get; set; }
        // Предупреждения о недостающих данных в файле
        public static System.Collections.Generic.List<string> MissingDataWarnings(Utils.LsrmSpeData data)
        {
            var result = new System.Collections.Generic.List<string>();
            if (data.EnergyCoefficients == null)
                result.Add(Properties.Resources.LsrmSpeNoteNoEnergy);
            if (!data.HasLiveTime)
                result.Add(Properties.Resources.LsrmSpeNoteNoLiveTime);
            return result;
        }
        // Запомнить состояние шкалы при импорте
        public void RememberEnergy(Utils.LsrmSpeData data, EnergyCalibration calibration)
        {
            NoEnergyInFile = data.EnergyCoefficients == null;
            var poly = calibration as PolynomialEnergyCalibration;
            EnergyAtImport = (NoEnergyInFile && poly != null && poly.Coefficients != null && poly.Coefficients.Length > 0)
                ? (double[])poly.Coefficients.Clone()
                : null;
        }
        // Шкала — заглушка программы, пользователь её не менял
        public bool EnergyIsStandIn(EnergyCalibration calibration)
        {
            if (!NoEnergyInFile || EnergyAtImport == null)
                return false;
            var poly = calibration as PolynomialEnergyCalibration;
            if (poly == null || poly.Coefficients == null || poly.Coefficients.Length != EnergyAtImport.Length)
                return false;
            for (int i = 0; i < EnergyAtImport.Length; i++)
                if (poly.Coefficients[i] != EnergyAtImport[i])
                    return false;
            return true;
        }
        /// <summary>Исходный COMMENT файла.</summary>
        public string Comment { get; set; }

        /// <summary>Текст примечания документа, который собрал импорт.</summary>
        public string NoteAtImport { get; set; }

        /// <summary>
        /// Возвращает новый экземпляр с копией всех свойств; массивы копируются, если не null.
        /// </summary>
        public LsrmImportMarks Clone()
        {
            return new LsrmImportMarks
            {
                HadMass = HadMass,
                HadVolume = HadVolume,
                WeightAtImport = WeightAtImport,
                VolumeAtImport = VolumeAtImport,
                Nomer = Nomer,
                Geometry = Geometry,
                Detector = Detector,
                Operator = Operator,
                TypeName = TypeName,
                ConfigName = ConfigName,
                Comment = Comment,
                NoteAtImport = NoteAtImport,
                NoEnergyInFile = NoEnergyInFile,
                EnergyAtImport = EnergyAtImport != null ? (double[])EnergyAtImport.Clone() : null
            };
        }
    }
}
