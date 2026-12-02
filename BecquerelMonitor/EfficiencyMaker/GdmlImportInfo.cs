using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Xml.Serialization;

namespace BecquerelMonitor.EfficiencyMaker
{
    /// <summary>
    /// (`AMBER322`, решение Amber 07.11.2026 «Поля + копия GDML», 11.11.2026 «Файлом рядом с конфигом») Из какого
    /// файла GDML импортирована геометрия кривой: имя, sha256 копии (<see cref="GdmlCopyStore"/>), какие части взяты
    /// из файла и какие детали выбраны кристаллом, пробой и началом защиты. Сами числа геометрии лежат в полях
    /// (<see cref="GeometryModel"/>), как у любой кривой: расчёт идёт по полям, копия нужна показу и сверке.
    /// У кривой без импорта блока нет вовсе — её XML побайтно прежний.
    /// </summary>
    public sealed class GdmlImportInfo
    {
        /// <summary>Имя исходного файла без пути (путь — личное, в конфигурацию не идёт).</summary>
        [XmlAttribute]
        public string FileName = "";

        /// <summary>sha256 содержимого файла, строчными шестнадцатеричными: имя копии на складе.</summary>
        [XmlAttribute]
        public string Sha256 = "";

        /// <summary>Образец взят из файла: вкладки «Источник» нет.</summary>
        [XmlAttribute]
        public bool Sample;

        /// <summary>Защита взята из файла: вкладки «Защита» нет.</summary>
        [XmlAttribute]
        public bool Shield;

        /// <summary>Деталь-кристалл, выбранная человеком; пусто — узнанная программой.</summary>
        [XmlAttribute]
        public string CrystalPart = "";

        /// <summary>Деталь-проба, выбранная человеком; пусто — узнанная программой.</summary>
        [XmlAttribute]
        public string SamplePart = "";

        /// <summary>Деталь, с которой начинается защита, выбранная человеком; пусто — найдено лучами.</summary>
        [XmlAttribute]
        public string ShieldPart = "";

        /// <summary>
        /// (`AMBER332`) Вещество пробы, выбранное человеком из веществ редактора вместо вещества детали файла (имя вещества
        /// библиотеки); пусто — вещество из файла. Запись без атрибута (кривые до `AMBER332`) читается как «из файла».
        /// </summary>
        [XmlAttribute]
        public string SampleMaterial = "";

        public bool ShouldSerializeSampleMaterial()
        {
            return !string.IsNullOrEmpty(this.SampleMaterial);
        }

        public bool ShouldSerializeCrystalPart()
        {
            return !string.IsNullOrEmpty(this.CrystalPart);
        }

        public bool ShouldSerializeSamplePart()
        {
            return !string.IsNullOrEmpty(this.SamplePart);
        }

        public bool ShouldSerializeShieldPart()
        {
            return !string.IsNullOrEmpty(this.ShieldPart);
        }

        [XmlIgnore]
        public GdmlParts Parts
        {
            get { return GdmlParts.Detector | (this.Sample ? GdmlParts.Sample : 0) | (this.Shield ? GdmlParts.Shield : 0); }
        }

        public GdmlImportInfo Clone()
        {
            return (GdmlImportInfo)this.MemberwiseClone();
        }
    }

    /// <summary>
    /// (`AMBER322`) Склад копий импортированных файлов GDML — каталог <c>gdml</c> рядом с конфигурациями приборов.
    /// Имя копии — sha256 содержимого: две кривые из одного файла делят одну копию, дубликат кривой ничего не теряет,
    /// а правка исходного файла копию не меняет. Файл спектра копию не несёт: у получателя поля работают, картинок
    /// импорта нет.
    /// </summary>
    public static class GdmlCopyStore
    {
        /// <summary>Подмена каталога для проб: настоящий каталог конфигурации пробы не трогают.</summary>
        public static string DirectoryOverride;

        public static string Directory
        {
            get
            {
                return string.IsNullOrEmpty(DirectoryOverride)
                    ? Path.Combine(Package.GetInstance().DeviceDir, "gdml")
                    : DirectoryOverride;
            }
        }

        public static string Sha256Of(byte[] content)
        {
            using (SHA256 sha = SHA256.Create())
            {
                return FormatHash(sha.ComputeHash(content));
            }
        }

        private static string FormatHash(byte[] hash)
        {
            StringBuilder text = new StringBuilder();
            foreach (byte b in hash)
            {
                text.Append(b.ToString("x2", CultureInfo.InvariantCulture));
            }

            return text.ToString();
        }

        public static string PathOf(string sha256)
        {
            return Path.Combine(Directory, sha256 + ".gdml");
        }

        /// <summary>Положить копию или восстановить повреждённую. Возвращает sha256.</summary>
        public static string Put(byte[] content)
        {
            string sha = Sha256Of(content);
            string path = PathOf(sha);
            if (HasExpectedHash(path, sha))
            {
                return sha;
            }

            string directory = Path.GetDirectoryName(path);
            System.IO.Directory.CreateDirectory(directory);
            string temp = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                using (stream)
                {
                    stream.Write(content, 0, content.Length);
                    stream.Flush(true);
                }

                PublishCopy(temp, path, sha);
            }
            finally
            {
                try { File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            return sha;
        }

        private static void PublishCopy(string temp, string path, string sha)
        {
            // ReplaceFile can leave a system temporary file if two writers replace the target at once.
            using (var publication = new Mutex(false, @"Local\BecqMoni_GdmlCopy_" + sha))
            {
                try
                {
                    if (!publication.WaitOne(TimeSpan.FromSeconds(2)))
                    {
                        if (HasExpectedHash(path, sha))
                        {
                            return;
                        }
                        throw new IOException("Timed out waiting to publish the GDML copy.");
                    }
                }
                catch (AbandonedMutexException)
                {
                    // This thread owns the mutex. Check the copy left by the previous process.
                }

                try
                {
                    if (HasExpectedHash(path, sha))
                    {
                        return;
                    }
                    if (File.Exists(path))
                    {
                        File.Replace(temp, path, null);
                    }
                    else
                    {
                        File.Move(temp, path);
                    }
                }
                finally
                {
                    publication.ReleaseMutex();
                }
            }
        }

        /// <summary>Путь копии, если она лежит на складе и её содержимое то самое; иначе null.</summary>
        public static string Find(string sha256)
        {
            if (string.IsNullOrEmpty(sha256) || sha256.Length != 64)
            {
                return null;
            }

            foreach (char c in sha256)
            {
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                {
                    return null;
                }
            }

            string path = PathOf(sha256);
            return HasExpectedHash(path, sha256) ? path : null;
        }

        private static bool HasExpectedHash(string path, string expected)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                using (SHA256 sha = SHA256.Create())
                {
                    return string.Equals(FormatHash(sha.ComputeHash(stream)), expected, StringComparison.Ordinal);
                }
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }
    }
}
