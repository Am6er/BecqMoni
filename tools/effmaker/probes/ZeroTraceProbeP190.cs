using BecquerelMonitor.FullSpectrumAnalysis;
using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;

namespace ZeroTraceProbeP190
{
    /// <summary>
    /// (`S205`, П190) Трасса НУЛЯ СЪЁМКИ: гонит `CorpusFsaProbe.exe` (лежит
    /// рядом), загруженный отражением, с теми же ключами, и на время разбора
    /// ставит приёмник `FsaAnalyzer.ZeroTraceSink`. Каждая строка трассы идёт
    /// в stdout с префиксом `ZT\t` — между строкой пробы «полоса ПЕРВОГО
    /// разбора (СПЕКТР)» и строкой итога этого спектра; проба спектры гонит
    /// по одному, так что трасса ложится под свой спектр без перемешивания.
    ///
    ///     zerotraceprobep190 [--exe=&lt;проба рядом&gt;] &lt;ключи пробы&gt;
    ///
    /// `--exe=` (первым ключом) — другая безоконная проба того же каталога,
    /// например `FsaStackShot.exe` витрины (`tools/fsa_showcase/wd`): её
    /// разбор идёт тем же приёмником; умолчание — `CorpusFsaProbe.exe`.
    ///
    /// Запускать ИЗ каталога оснастки (как и саму пробу — `run_appwd.ps1`),
    /// иначе проба не найдёт `config\`. Код возврата — код пробы; ничего не
    /// пишет, кроме того, что пишет сама проба в свой `--out=`.
    /// </summary>
    static class Program
    {
        static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;

            string here = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            string exe = "CorpusFsaProbe.exe";
            if (args.Length > 0 && args[0].StartsWith("--exe=", StringComparison.Ordinal))
            {
                exe = args[0].Substring(6);
                string[] rest = new string[args.Length - 1];
                Array.Copy(args, 1, rest, 0, rest.Length);
                args = rest;
            }

            string probePath = Path.Combine(here, exe);
            if (!File.Exists(probePath))
            {
                Console.Error.WriteLine("нет {0}", probePath);
                return 2;
            }

            object gate = new object();
            FsaAnalyzer.ZeroTraceSink = line =>
            {
                lock (gate)
                {
                    Console.Out.WriteLine("ZT\t" + line);
                }
            };

            try
            {
                Assembly probe = Assembly.LoadFrom(probePath);
                MethodInfo entry = probe.EntryPoint;
                ParameterInfo[] parameters = entry?.GetParameters();
                if (parameters == null || (parameters.Length != 0
                    && (parameters.Length != 1 || parameters[0].ParameterType != typeof(string[]))))
                {
                    Console.Error.WriteLine("{0}: нужна точка входа Main() или Main(string[])", exe);
                    return 2;
                }

                if (parameters.Length == 0 && args.Length > 0)
                {
                    Console.Error.WriteLine("{0}: точка входа Main() не принимает аргументы", exe);
                    return 2;
                }

                object result = entry.Invoke(null, parameters.Length == 0 ? null : new object[] { args });
                return result is int ? (int)result : 0;
            }
            finally
            {
                FsaAnalyzer.ZeroTraceSink = null;
            }
        }
    }
}
