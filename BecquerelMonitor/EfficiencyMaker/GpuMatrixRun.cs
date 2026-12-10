using BecquerelMonitor.EfficiencyMaker;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace BecquerelMonitor.EfficiencyMaker
{
    // ⚡ GPU-путь матрицы отклика — исполнитель (`AMBER160`, полоса П221; в приложении —
    // `AMBER219`, П245 07.10.2026). Упаковка — `GpuPack.cs`, натив — `tools/effmaker/gpu`
    // (поставочная копия `rmgpu_f.dll` лежит рядом с exe, решение Amber 07.10.2026 «В git,
    // как SpecUtilsNet.dll»).
    //
    // Что здесь и почему так:
    //   * `RmGpu` — нативная `rmgpu.dll` (double, ступень 1) или `rmgpu_f.dll` (float,
    //     рабочая), загружается ПО ЯВНОМУ ПУТИ (`LoadLibrary`); приложение берёт копию
    //     рядом с собой (`DefaultPath`), пробы — из `tools\effmaker\gpu\bin`;
    //   * `RmGpu.Probe` — годность GPU БЕЗ счёта: есть ли библиотека, грузится ли, есть ли
    //     устройство и драйвер, не старее ли карта той, под которую собрано ядро, та ли
    //     физика у сборки. Причина отказа — словами, галка «Use Nvidia GPU» показывает её
    //     подсказкой. Форма матрицы зовёт её ДОЧЕРНИМ процессом (`ProbeIsolated`,
    //     `AMBER261`): сбой в драйвере роняет ребёнка, а не приложение;
    //   * `GpuNode.ResponseByChannel` — замена `EfficiencySimulator.ResponseByChannel` для
    //     одного узла: GPU считает ОБА цикла `Run` (сырые суммы), а всё после циклов —
    //     зеркало хвоста `Run` (EfficiencySimulator.cs:8665–8774) и вызов
    //     `SmearedContinuumError`/`FinishRun` симулятора;
    //   * истории узла идут на устройство ПОРЦИЯМИ (`RmGpu.RunChunked`): Windows снимает
    //     ядро, работающее дольше двух секунд (TDR), а аналоговая ветвь верхних узлов на
    //     3 млн историй подходит к этому порогу даже на RTX 3070 — на карте слабее
    //     одиночный запуск убил бы контекст. Порция подбирается по времени предыдущей
    //     (цель ~0.4 с); Philox считает историю по счётчику «узел, история», так что
    //     суммы от разбиения не зависят (порядок атомарных сложений — ~1e-15);
    //   * `GpuBuild.Build` — зеркало ПЛОСКОГО пути `ResponseMatrixBuilder.Build`
    //     (`--target=0`, ResponseMatrixBuilder.cs:151–531): симулятор узла даёт
    //     `MakeSimulator` (те же настройки, что у CPU), после узлов — `RebuildTotals`,
    //     `FillResolutionPeak` и `BuildJoint` (κ пар на ЦП, одновременно с узлами); ход и
    //     отмена — те же `IProgress<ResponseMatrixProgress>` и `CancellationToken`, что у
    //     CPU-пути, узел — единица хода;
    //   * `GpuCheck` (проба `GpuMatrixCheck.cs`) — ступень 1 приёмки: CPU гонит историю,
    //     GPU повторяет её с тем же состоянием xorshift64*, истории сравниваются поштучно.
    //
    // ⛔ Адаптивный останов по шуму (`ContinuumErrorTarget > 0`) GPU-путь НЕ повторяет —
    // отказ, а не тихий плоский счёт: склад считается `--target=0`, и форма при галке GPU
    // ставит цель в ноль (решение Amber 07.10.2026, дословно: «Плоско, как склад»).
    //
    // ⚠ Состояние натива — одно на процесс (настройки, упаковка, буферы стадий): живым
    // держится ОДИН `RmGpu` за раз; `Dispose` зовёт `rm_shutdown` (сброс устройства).

    [StructLayout(LayoutKind.Sequential)]
    public struct GpuHistoryOut
    {
        public double Score;
        public double Weight;
        public double DepositA;
        public double Light;
        public double Cos;
        public int Channel;
        public int Bin;
        public int Flags;
        public ulong RngAfter;
    }

    public sealed class RmGpu : IDisposable
    {
        [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr LoadLibrary(string path);

        [DllImport("kernel32")]
        static extern bool FreeLibrary(IntPtr module);

        [DllImport("kernel32", CharSet = CharSet.Ansi, ExactSpelling = true)]
        static extern IntPtr GetProcAddress(IntPtr module, string name);

        [DllImport("kernel32")]
        static extern uint SetErrorMode(uint mode);

        const uint SEM_FAILCRITICALERRORS = 0x0001, SEM_NOGPFAULTERRORBOX = 0x0002, SEM_NOOPENFILEERRORBOX = 0x8000;

        [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "LoadLibraryExW")]
        static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);

        const uint LOAD_WITH_ALTERED_SEARCH_PATH = 0x00000008, LOAD_LIBRARY_SEARCH_SYSTEM32 = 0x00000800;

        // API драйвера NVIDIA (`nvcuda.dll`): CUDAAPI — __stdcall (на x64 совпадает с cdecl).
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CuOutIntFn(out int value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CuInitFn(uint flags);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr LastErrorFn();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void VoidFn();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int ProbeFn(out int count, out int ccMajor, out int ccMinor, out int driverVersion, out int runtimeVersion,
                             byte[] name, int nameLength);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int InitFn(int device, long stackBytes);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int CfgSetFn([MarshalAs(UnmanagedType.LPStr)] string name, double value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int VoidIntFn();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int LoadFn(byte[] blob, int length);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int SlotsFn(int branch);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int RunFn(int branch, double energyKev, double binKev, int bins, long n, long first, int rngMode,
                           ulong[] states, uint key0, uint key1,
                           double[] hist, double[] hist2, double[] chan, double[] light, double[] scal, int scalCount,
                           [In, Out] GpuHistoryOut[] perHistory, int blocks, int threads);
        // (`AMBER274`) Раздел электрона пробы — `rm_esrc` (api.cu).
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int EsrcFn(double te, int positron, double binKev, double lightPerKev, int bins, long n, long first,
                            uint key0, uint key1, double[] hist, double[] scal, int scalCount, int threads);
        // (`AMBER274` Ф8, полоса `f8cyl`) Строка ветви — событие целиком — `rm_ebranch` (api.cu).
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int EbranchFn(double endpointKev, double binKev, double lightPerKev, int bins, long n, long first,
                               uint key0, uint key1,
                               double[] betaT, double[] betaCdf, int betaN,
                               int[] levelFirst, int[] levelCount, int levels, int startLevel,
                               double[] trCdf, int[] trTo, int transitions,
                               double[] emitCdf, double[] emitKev,
                               double[] hist, double[] histGamma, double[] scal, int scalCount, int threads);

        static int contextInUse;
        readonly object nativeGate = new object();
        IntPtr module;
        readonly VoidFn shutdown;
        readonly LastErrorFn lastError;
        readonly InitFn init;
        readonly CfgSetFn cfgSet;
        readonly VoidIntFn cfgCommit;
        readonly LoadFn load;
        readonly RunFn run;
        readonly EsrcFn esrc;
        readonly EbranchFn ebranch;
        readonly SlotsFn slots;
        readonly VoidIntFn sizeofHistory;
        readonly VoidIntFn realBytes;

        public readonly string Path;
        public readonly int RealBytes;
        public int Blocks = 0;           // 0 — одна история на нить; < 0 — постоянные нити по занятости (api.cu, rm_run)
        public int Threads = 128;

        /// <summary>Имя рабочей (float) сборки; лежит рядом с приложением как поставочный файл.</summary>
        public const string FileName = "rmgpu_f.dll";

        /// <summary>Стек нити устройства, байт — умолчание пробы (`--gpu-stack`), хватает рекурсии переноса.</summary>
        public const long DefaultStackBytes = 65536;

        /// <summary>
        /// Наименьшая вычислительная способность карты, под которую собрано ядро
        /// (`build_gpu.cmd`: `-arch=sm_86`, RTX 30xx; решение Amber 07.10.2026 «RTX 30xx и
        /// новее»). Карта того же поколения новее (8.9) исполняет тот же машинный код, другого
        /// поколения — PTX через JIT драйвера (<see cref="DriverTooOldForJit"/>), старее — ядро
        /// не запустит.
        /// </summary>
        public const int MinComputeCapability = 86;

        /// <summary>
        /// (`AMBER262`) Рантайм CUDA, слинкованный в поставочную библиотеку статически (`cudart=`
        /// паспорта; `build_gpu.cmd`: `set CUDA_VER=13.5` → 13050, `AMBER331` 16.11.2026; прежде
        /// 13.4 → 13040). Нужен ДО загрузки библиотеки — предпроверке драйвера
        /// (<see cref="CheckDriver"/>); расхождение с паспортом ловит `tools/check_gpu_dll.py`.
        /// </summary>
        public const int LinkedCudaRuntime = 13050;

        /// <summary>Поставочная копия библиотеки — рядом с исполняемым файлом приложения.</summary>
        public static string DefaultPath
        {
            get { return System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, FileName); }
        }

        public RmGpu(string path, long stackBytes)
        {
            this.Path = System.IO.Path.GetFullPath(path);
            if (!File.Exists(this.Path))
            {
                throw new FileNotFoundException("GPU-путь: нет нативной библиотеки (собрать tools\\effmaker\\gpu\\build_gpu.cmd)", this.Path);
            }

            // Раскрой запуска для замеров: `BQ_GPU_LAUNCH=<блоков>,<нитей>`. `1,1` — одна нить
            // идёт по историям ПОДРЯД, как CPU: так отделяется состояние, переходящее из
            // истории в историю (кэш луча, кэши μ), от развилок на последнем разряде.
            string launch = Environment.GetEnvironmentVariable("BQ_GPU_LAUNCH");
            if (!string.IsNullOrEmpty(launch))
            {
                string[] parts = launch.Split(',');
                var culture = System.Globalization.CultureInfo.InvariantCulture;
                var numberStyle = System.Globalization.NumberStyles.Integer;
                if (parts.Length != 2
                    || !int.TryParse(parts[0], numberStyle, culture, out int blocks)
                    || !int.TryParse(parts[1], numberStyle, culture, out int threads))
                {
                    throw new FormatException("BQ_GPU_LAUNCH: ожидались два целых числа <блоков>,<нитей>.");
                }
                this.Blocks = blocks;
                this.Threads = threads;
            }

            // rm_init and rm_shutdown operate on process-wide CUDA state.
            if (Interlocked.CompareExchange(ref contextInUse, 1, 0) != 0)
                throw new InvalidOperationException("GPU-путь: устройство уже используется в этом процессе.");

            bool initAttempted = false;
            try
            {
                this.module = LoadLibrary(this.Path);
                IntPtr h = this.module;
                if (h == IntPtr.Zero)
                {
                    throw new InvalidOperationException("GPU-путь: LoadLibrary(" + this.Path + ") — код " + Marshal.GetLastWin32Error());
                }

                this.shutdown = Get<VoidFn>(h, "rm_shutdown");
                this.lastError = Get<LastErrorFn>(h, "rm_last_error");
                this.init = Get<InitFn>(h, "rm_init");
                this.cfgSet = Get<CfgSetFn>(h, "rm_cfg_set");
                this.cfgCommit = Get<VoidIntFn>(h, "rm_cfg_commit");
                this.load = Get<LoadFn>(h, "rm_load");
                this.run = Get<RunFn>(h, "rm_run");
                // (`AMBER274`) Необязательная точка: у DLL до физики 28 её нет — отказ только при вызове.
                IntPtr esrcPtr = GetProcAddress(h, "rm_esrc");
                this.esrc = esrcPtr != IntPtr.Zero ? Marshal.GetDelegateForFunctionPointer(esrcPtr, typeof(EsrcFn)) as EsrcFn : null;
                // (`Ф8`) Необязательная точка: у DLL до шва события её нет — отказ только при вызове.
                IntPtr ebranchPtr = GetProcAddress(h, "rm_ebranch");
                this.ebranch = ebranchPtr != IntPtr.Zero
                    ? Marshal.GetDelegateForFunctionPointer(ebranchPtr, typeof(EbranchFn)) as EbranchFn : null;
                this.slots = Get<SlotsFn>(h, "rm_slots");
                this.sizeofHistory = Get<VoidIntFn>(h, "rm_sizeof_history_out");
                this.realBytes = Get<VoidIntFn>(h, "rm_real_bytes");
                this.RealBytes = this.realBytes();
                if (this.sizeofHistory() != Marshal.SizeOf(typeof(GpuHistoryOut)))
                {
                    throw new InvalidOperationException("GPU-путь: HistoryOut — " + this.sizeofHistory()
                        + " байт в нативе против " + Marshal.SizeOf(typeof(GpuHistoryOut)) + " в C# (tally.cuh ↔ GpuHistoryOut)");
                }

                initAttempted = true;
                this.Ok(this.init(0, stackBytes), "rm_init");

                // (`AMBER161`, П227) Запись вызовов для нативного повторителя `gpu\rm_replay.cpp`:
                // `BQ_GPU_DUMP=<каталог>` — настройки, упаковка сцены, параметры каждого `rm_run`
                // и его суммы. Повторитель зовёт ту же DLL без .NET: под ним работает Nsight
                // Compute (проба AnyCPU с заголовком PE32 под `ncu` падает 0xC000007B), и он же —
                // быстрый стенд сверки ядра против записанных сумм.
                string dump = Environment.GetEnvironmentVariable("BQ_GPU_DUMP");
                if (!string.IsNullOrEmpty(dump))
                {
                    Directory.CreateDirectory(dump);
                    this.dumpDir = dump;
                    this.dumpLog = new StreamWriter(System.IO.Path.Combine(dump, "calls.txt"), false, new UTF8Encoding(false));
                    this.dumpLog.WriteLine("init " + stackBytes.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
            }
            catch
            {
                try { this.ReleaseNative(initAttempted); }
                catch (Exception) { } // Keep the setup exception.
                throw;
            }
        }

        static T Get<T>(IntPtr module, string name) where T : class
        {
            IntPtr p = GetProcAddress(module, name);
            if (p == IntPtr.Zero) throw new EntryPointNotFoundException("rmgpu: нет " + name);
            return Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T;
        }

        /// <summary>
        /// Годность GPU-пути БЕЗ счёта и без контекста устройства (`AMBER219`): форма
        /// матрицы зовёт это при открытии и по ответу включает или гасит галку «Use Nvidia
        /// GPU», показывая причину подсказкой. Проверки по порядку, первая отказавшая —
        /// причина: файл библиотеки, драйвер NVIDIA БЕЗ рантайма CUDA (<see cref="CheckDriver"/>:
        /// есть ли он, какой версии, видит ли устройство), загрузка библиотеки, сборка с
        /// `rm_build_info` (старая сборка без него — отказ), физика сборки против
        /// <see cref="ResponseMatrix.PhysicsVersion"/>, устройство и драйвер глазами рантайма
        /// (`cudaGetDeviceCount`), вычислительная способность карты не ниже
        /// <see cref="MinComputeCapability"/>.
        ///
        /// Ничего из этого не бросает: отказ — словами в <see cref="GpuProbe.Reason"/>.
        /// Положительный контроль отказа «устройства нет» снаружи — переменная среды
        /// `CUDA_VISIBLE_DEVICES=` (пустая) у процесса приложения: рантайм отвечает
        /// `cudaErrorNoDevice`, как на машине без карты NVIDIA.
        /// </summary>
        public static GpuProbe Probe(string path, Action<string> step = null)
        {
            var r = new GpuProbe { Path = path };
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    r.Reason = "library " + FileName + " is not next to the application";
                    r.ReasonCode = GpuProbeReason.NoLibrary;
                    return r;
                }

                // ⛔ (`AMBER262`) Драйвер — ДО загрузки библиотеки: рантайм CUDA 13.4, вшитый в
                // неё, на машине без драйвера NVIDIA падает нарушением доступа внутри `rm_probe`
                // (стенд 23.10.2026; 12.8 там же отвечал кодом 35). Решение Amber 23.10.2026,
                // дословно: «Делай базовые проверки сначала, что у пользователя вообще есть Cuda
                // какой-то версии. И только потом грузи библиотеку.»
                if (!CheckDriver(r, null, step))
                {
                    return r;
                }

                // (`AMBER261`) Шаги — для дочерней пробы: упавший ребёнок называет
                // последний начатый нативный вызов (`ProbeIsolated`).
                if (step != null) step("LoadLibrary");
                IntPtr h = LoadLibrary(System.IO.Path.GetFullPath(path));
                if (h == IntPtr.Zero)
                {
                    r.Reason = "library " + FileName + " failed to load (Win32 error "
                               + Marshal.GetLastWin32Error().ToString(CultureInfo.InvariantCulture) + ")";
                    r.ReasonCode = GpuProbeReason.LoadFailed;
                    return r;
                }

                IntPtr infoPtr = GetProcAddress(h, "rm_build_info");
                IntPtr probePtr = GetProcAddress(h, "rm_probe");
                if (infoPtr == IntPtr.Zero || probePtr == IntPtr.Zero)
                {
                    r.Reason = "library " + FileName + " is an old build without rm_build_info/rm_probe — rebuild it (tools\\effmaker\\gpu\\build_gpu.cmd)";
                    r.ReasonCode = GpuProbeReason.OldLibrary;
                    return r;
                }

                var info = (LastErrorFn)Marshal.GetDelegateForFunctionPointer(infoPtr, typeof(LastErrorFn));
                if (step != null) step("rm_build_info");
                r.BuildInfo = Utf8(info());
                int physics = BuildInfoInt(r.BuildInfo, "phys");
                r.LibraryPhysics = physics;
                if (physics != ResponseMatrix.PhysicsVersion)
                {
                    r.Reason = "library " + FileName + " was built for transport physics "
                               + physics.ToString(CultureInfo.InvariantCulture) + ", this build is physics "
                               + ResponseMatrix.PhysicsVersion.ToString(CultureInfo.InvariantCulture) + " — rebuild it";
                    r.ReasonCode = GpuProbeReason.PhysicsMismatch;
                    return r;
                }

                // ⛔ (`AMBER274`, физика 30, Н7 критика кода 02.11.2026) СОСТАВ НАСТРОЕК, а не только `phys=`:
                // библиотека знает те настройки симулятора, что были в `cfg.h` при её сборке. Ключ физики,
                // заведённый без подъёма поколения (так было с `mott` физики 29), библиотека прежней сборки
                // не знает, и прежде она отказывала только при распаковке — невнятным «контрольное слово не
                // сошлось». Отпечаток списка полей `cfg=` (вид:имя;… в порядке `cfg.h`, FNV-1a 64) сверяется
                // с тем же отпечатком полей этой сборки (<see cref="SettingsFingerprint"/>).
                string libCfg = BuildInfoText(r.BuildInfo, "cfg");
                string appCfg = SettingsFingerprint();
                if (libCfg != appCfg)
                {
                    r.Reason = "library " + FileName + " was built for another set of transport settings (cfg="
                               + (string.IsNullOrEmpty(libCfg) ? "none" : libCfg) + ", this build has cfg=" + appCfg
                               + ") — rebuild it";
                    r.ReasonCode = GpuProbeReason.PhysicsMismatch;
                    return r;
                }

                var probe = (ProbeFn)Marshal.GetDelegateForFunctionPointer(probePtr, typeof(ProbeFn));
                var nameBytes = new byte[256];
                int count, major, minor, driver, runtime;
                if (step != null) step("rm_probe");
                int code = probe(out count, out major, out minor, out driver, out runtime, nameBytes, nameBytes.Length);
                r.DriverVersion = driver;
                r.RuntimeVersion = runtime;
                if (code != 0)
                {
                    if (step != null) step("rm_last_error");
                    var lastError = (LastErrorFn)Marshal.GetDelegateForFunctionPointer(GetProcAddress(h, "rm_last_error"), typeof(LastErrorFn));
                    string text = Utf8(lastError());
                    // Коды cudaError_t: 100 — cudaErrorNoDevice, 35 — cudaErrorInsufficientDriver.
                    if (code == 100)
                    {
                        r.Reason = "no CUDA-capable NVIDIA GPU found (" + text + ")";
                        r.ReasonCode = GpuProbeReason.NoDevice;
                    }
                    else if (code == 35 && driver == 0)
                    {
                        // (`AMBER261`) Драйвера NVIDIA нет вовсе: `cudaDriverGetVersion`
                        // отдаёт 0, а `cudaGetDeviceCount` — тот же код 35, что у старого
                        // драйвера; подпись «драйвер 0.0 старее рантайма» на машине без
                        // карты NVIDIA врала бы.
                        r.Reason = "no NVIDIA driver installed (" + text + ")";
                        r.ReasonCode = GpuProbeReason.NoDevice;
                    }
                    else if (code == 35)
                    {
                        r.Reason = "the NVIDIA driver is older than the CUDA runtime " + Version(runtime)
                                   + " the library was built with — update the driver (" + text + ")";
                        r.ReasonCode = GpuProbeReason.DriverTooOld;
                    }
                    else
                    {
                        r.Reason = "CUDA runtime refused: " + text;
                        r.ReasonCode = GpuProbeReason.RuntimeError;
                    }

                    return r;
                }

                r.DeviceCount = count;
                r.DeviceName = Encoding.UTF8.GetString(nameBytes, 0, Math.Max(0, Array.IndexOf(nameBytes, (byte)0)));
                r.ComputeCapability = major * 10 + minor;
                if (count < 1)
                {
                    r.Reason = "no CUDA-capable NVIDIA GPU found";
                    r.ReasonCode = GpuProbeReason.NoDevice;
                    return r;
                }

                if (r.ComputeCapability < MinComputeCapability)
                {
                    r.Reason = r.DeviceName + " is compute capability " + Cc(r.ComputeCapability)
                               + ", the library needs " + Cc(MinComputeCapability) + " (RTX 30xx) or newer";
                    r.ReasonCode = GpuProbeReason.DeviceTooOld;
                    return r;
                }

                if (DriverTooOldForJit(major, minor, r.BuildInfo, driver, runtime))
                {
                    r.Reason = r.DeviceName + " runs the kernel through the driver's PTX JIT, which needs a driver not older"
                               + " than the CUDA runtime " + Version(runtime) + " the library was built with (driver "
                               + Version(driver) + ") — update the driver";
                    r.ReasonCode = GpuProbeReason.DriverTooOld;
                    return r;
                }

                r.Available = true;
                r.Reason = "";
                return r;
            }
            catch (Exception e)
            {
                // Любая неожиданность — отказ словами, а не падение формы при открытии.
                r.Available = false;
                r.Reason = e.GetType().Name + ": " + e.Message;
                r.ReasonCode = GpuProbeReason.RuntimeError;
                return r;
            }
        }

        /// <summary>
        /// ⛔ (`AMBER262`, 23.10.2026) Драйвер NVIDIA БЕЗ рантайма CUDA — первым делом пробы,
        /// до загрузки библиотеки. Тот же `nvcuda.dll`, что потом возьмёт рантайм (он грузит его
        /// `LoadLibraryExA(…, LOAD_LIBRARY_SEARCH_SYSTEM32)` — стенд 23.10.2026), и три вызова API
        /// драйвера, которым контекст не нужен: `cuDriverGetVersion`, `cuInit`, `cuDeviceGetCount`.
        ///
        /// Зачем: рантайм CUDA 13.4, слинкованный в поставочную DLL, на машине без драйвера
        /// падает нарушением доступа внутри `rm_probe` (12.8 отвечал там же кодом 35), и так же —
        /// когда заглушка `nvcuda.dll` есть, а сам драйвер не грузится. Драйвер в обоих случаях
        /// отвечает штатно: файла нет — `LoadLibraryEx` даёт NULL; не грузится — все три вызова
        /// дают 100 (`CUDA_ERROR_NO_DEVICE`), без сбоя.
        ///
        /// Отказы: нет `nvcuda.dll`, нет нужного вызова, драйвер отвечает 100 или 0 устройств —
        /// <see cref="GpuProbeReason.NoDevice"/>; драйвер поддерживает CUDA старше крупной версии
        /// рантайма (<see cref="LinkedCudaRuntime"/>: 13.5 → нужен драйвер с CUDA 13.0 и новее) —
        /// <see cref="GpuProbeReason.DriverTooOld"/>; иной код драйвера —
        /// <see cref="GpuProbeReason.RuntimeError"/>. `nvcudaPath` — для положительного контроля
        /// поддельным драйвером (<see cref="ProbeDriver"/>); null — `nvcuda.dll` из System32.
        /// </summary>
        static bool CheckDriver(GpuProbe r, string nvcudaPath, Action<string> step)
        {
            r.RuntimeVersion = LinkedCudaRuntime;
            if (step != null) step("nvcuda.dll");
            IntPtr nv = nvcudaPath == null
                ? LoadLibraryEx("nvcuda.dll", IntPtr.Zero, LOAD_LIBRARY_SEARCH_SYSTEM32)
                : LoadLibraryEx(nvcudaPath, IntPtr.Zero, LOAD_WITH_ALTERED_SEARCH_PATH);
            if (nv == IntPtr.Zero)
            {
                r.Reason = "no NVIDIA driver installed (nvcuda.dll is not loadable, Win32 error "
                           + Marshal.GetLastWin32Error().ToString(CultureInfo.InvariantCulture) + ")";
                r.ReasonCode = GpuProbeReason.NoDevice;
                return false;
            }

            IntPtr versionPtr = GetProcAddress(nv, "cuDriverGetVersion");
            IntPtr initPtr = GetProcAddress(nv, "cuInit");
            IntPtr countPtr = GetProcAddress(nv, "cuDeviceGetCount");
            if (versionPtr == IntPtr.Zero || initPtr == IntPtr.Zero || countPtr == IntPtr.Zero)
            {
                r.Reason = "the NVIDIA driver is broken: nvcuda.dll has no cuDriverGetVersion/cuInit/cuDeviceGetCount";
                r.ReasonCode = GpuProbeReason.NoDevice;
                return false;
            }

            if (step != null) step("cuDriverGetVersion");
            int driver;
            int code = ((CuOutIntFn)Marshal.GetDelegateForFunctionPointer(versionPtr, typeof(CuOutIntFn)))(out driver);
            if (code != 0 || driver <= 0)
            {
                return DriverRefused(r, "cuDriverGetVersion", code, driver);
            }

            r.DriverVersion = driver;
            int needed = LinkedCudaRuntime / 1000 * 1000;
            if (driver < needed)
            {
                r.Reason = "the NVIDIA driver supports CUDA " + Version(driver) + ", the library needs CUDA "
                           + Version(needed) + " or newer (linked runtime " + Version(LinkedCudaRuntime) + ") — update the driver";
                r.ReasonCode = GpuProbeReason.DriverTooOld;
                return false;
            }

            if (step != null) step("cuInit");
            code = ((CuInitFn)Marshal.GetDelegateForFunctionPointer(initPtr, typeof(CuInitFn)))(0);
            if (code != 0)
            {
                return DriverRefused(r, "cuInit", code, driver);
            }

            if (step != null) step("cuDeviceGetCount");
            int count;
            code = ((CuOutIntFn)Marshal.GetDelegateForFunctionPointer(countPtr, typeof(CuOutIntFn)))(out count);
            if (code != 0)
            {
                return DriverRefused(r, "cuDeviceGetCount", code, driver);
            }

            r.DeviceCount = count;
            if (count < 1)
            {
                r.Reason = "no CUDA-capable NVIDIA GPU found (the driver sees no device)";
                r.ReasonCode = GpuProbeReason.NoDevice;
                return false;
            }

            return true;
        }

        /// <summary>Отказ API драйвера: 100 (`CUDA_ERROR_NO_DEVICE`) и версия 0 — «устройства нет», иной код — словами.</summary>
        static bool DriverRefused(GpuProbe r, string call, int code, int driver)
        {
            if (code == 100 || (code == 0 && driver <= 0))
            {
                r.Reason = "no working NVIDIA driver or device (" + call + " returned "
                           + code.ToString(CultureInfo.InvariantCulture) + ")";
                r.ReasonCode = GpuProbeReason.NoDevice;
            }
            else
            {
                r.Reason = "the NVIDIA driver refused: " + call + " returned " + code.ToString(CultureInfo.InvariantCulture);
                r.ReasonCode = GpuProbeReason.RuntimeError;
            }

            return false;
        }

        /// <summary>
        /// Только предпроверка драйвера (<see cref="CheckDriver"/>) — для оснастки и положительного
        /// контроля поддельным `nvcuda.dll` по явному пути; null — драйвер из System32.
        /// </summary>
        public static GpuProbe ProbeDriver(string nvcudaPath)
        {
            var r = new GpuProbe { Path = nvcudaPath ?? "nvcuda.dll" };
            try
            {
                r.Available = CheckDriver(r, nvcudaPath, null);
            }
            catch (Exception e)
            {
                r.Available = false;
                r.Reason = e.GetType().Name + ": " + e.Message;
                r.ReasonCode = GpuProbeReason.RuntimeError;
            }

            return r;
        }

        /// <summary>Ключ командной строки приложения: «ответить на пробу GPU и выйти» (<see cref="ProbeChildMain"/>).</summary>
        public const string ProbeChildKey = "--gpu-probe";

        /// <summary>Сколько ждать ответа дочерней пробы, мс; дольше — отказ, ребёнок снимается.</summary>
        public const int ProbeChildTimeoutMs = 15000;

        /// <summary>
        /// ⛔ (`AMBER261`, 23.10.2026) <see cref="Probe"/> В ДОЧЕРНЕМ ПРОЦЕССЕ — так её зовёт
        /// окно матрицы. У стороннего пользователя кнопка «Матрица отклика...» роняла
        /// приложение молча: без окна ошибки и без строки в журнале. Так умирает процесс
        /// только от сбоя в нативном коде, а при открытии окна нативный код один — эта
        /// проба (`LoadLibrary` библиотеки, рантайм CUDA, драйвер NVIDIA). Нарушение
        /// доступа и переполнение стека .NET 4 не отдаёт ни в `catch` пробы, ни в
        /// `AppDomain.UnhandledException` журнала, поэтому ловить их в своём процессе
        /// нечем; ребёнок падает вместо приложения, и падение называется кодом.
        ///
        /// Ребёнок — само приложение (`Assembly.Location` этой сборки, а не входной: под
        /// пробой входная — проба) с ключом <see cref="ProbeChildKey"/>;
        /// `Program.Main` отвечает на него раньше всего прочего — без журнала, проверки
        /// второго экземпляра и окон. Ответ — строки «ключ=значение» в stdout
        /// (<see cref="WriteAnswer"/>). Ненулевой код выхода, молчание или таймаут —
        /// <see cref="GpuProbeReason.ProbeCrashed"/> / <see cref="GpuProbeReason.ProbeTimeout"/>.
        ///
        /// ⚠ Счёт на GPU (<see cref="RmGpu(string, long)"/>) по-прежнему идёт в процессе
        /// приложения (решение Amber 23.10.2026 вопросником, дословно: «Отдельный процесс
        /// (Рекомендую)» — о пробе); до него доходит лишь машина, где проба прошла.
        /// </summary>
        public static GpuProbe ProbeIsolated(string path)
        {
            var r = new GpuProbe { Path = path };
            try
            {
                string exe = typeof(RmGpu).Assembly.Location;
                var start = new ProcessStartInfo(exe, ProbeChildKey + " \"" + path + "\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    StandardOutputEncoding = new UTF8Encoding(false),
                    WorkingDirectory = System.IO.Path.GetDirectoryName(exe)
                };
                using (Process child = Process.Start(start))
                {
                    Task<string> answer = child.StandardOutput.ReadToEndAsync();
                    if (!child.WaitForExit(ProbeChildTimeoutMs))
                    {
                        try
                        {
                            child.Kill();
                        }
                        catch (Exception)
                        {
                            // Успел выйти сам — всё равно отказ: ответа в срок не было.
                        }

                        r.Reason = "the GPU check process did not answer in "
                                   + (ProbeChildTimeoutMs / 1000).ToString(CultureInfo.InvariantCulture) + " s";
                        r.ReasonCode = GpuProbeReason.ProbeTimeout;
                        return r;
                    }

                    child.WaitForExit();
                    string text = answer.Wait(ProbeChildTimeoutMs) ? answer.Result : "";
                    r.ChildExitCode = child.ExitCode;
                    if (child.ExitCode != 0)
                    {
                        string at = LastStep(text);
                        r.Reason = "the GPU check process crashed in the native code"
                                   + (at.Length > 0 ? " at " + at : "") + " (exit code " + ExitCodeText(child.ExitCode) + ")";
                        r.ReasonCode = GpuProbeReason.ProbeCrashed;
                        return r;
                    }

                    if (!ReadAnswer(text, r))
                    {
                        r.Reason = "the GPU check process gave no answer";
                        r.ReasonCode = GpuProbeReason.ProbeCrashed;
                        return r;
                    }

                    return r;
                }
            }
            catch (Exception e)
            {
                // Не запустился сам ребёнок — отказ словами, как у пробы в процессе.
                r.Available = false;
                r.Reason = "the GPU check process did not start: " + e.GetType().Name + ": " + e.Message;
                r.ReasonCode = GpuProbeReason.RuntimeError;
                return r;
            }
        }

        /// <summary>Код выхода так, как его пишет Windows: «0xC0000005» — нарушение доступа, «0xC00000FD» — переполнение стека.</summary>
        public static string ExitCodeText(int code)
        {
            return "0x" + unchecked((uint)code).ToString("X8", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Дочерняя сторона <see cref="ProbeIsolated"/>: проба в своём процессе, ответ в
        /// stdout, код 0. Окно отчёта Windows о сбое гасится (`SEM_NOGPFAULTERRORBOX`):
        /// пока оно висит, упавший ребёнок жив, и приложение ждало бы до таймаута.
        /// </summary>
        public static int ProbeChildMain(string path)
        {
            SetErrorMode(SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX | SEM_NOOPENFILEERRORBOX);
            using (var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)))
            {
                // Шаг уходит родителю ДО нативного вызова и сразу: после сбоя буфер не сбросится.
                GpuProbe r = Probe(path, s =>
                {
                    output.WriteLine("step=" + s);
                    output.Flush();
                });
                WriteAnswer(output, r);
            }

            return 0;
        }

        /// <summary>Последний шаг `step=…` ответа ребёнка; нет — пусто.</summary>
        static string LastStep(string text)
        {
            string at = "";
            foreach (string line in (text ?? "").Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string l = line.TrimEnd('\r');
                if (l.StartsWith("step=", StringComparison.Ordinal)) at = l.Substring(5);
            }

            return at;
        }

        static void WriteAnswer(TextWriter output, GpuProbe r)
        {
            output.WriteLine("available=" + (r.Available ? "1" : "0"));
            output.WriteLine("reasonCode=" + ((int)r.ReasonCode).ToString(CultureInfo.InvariantCulture));
            output.WriteLine("reason=" + Escape(r.Reason));
            output.WriteLine("buildInfo=" + Escape(r.BuildInfo));
            output.WriteLine("libraryPhysics=" + r.LibraryPhysics.ToString(CultureInfo.InvariantCulture));
            output.WriteLine("deviceCount=" + r.DeviceCount.ToString(CultureInfo.InvariantCulture));
            output.WriteLine("deviceName=" + Escape(r.DeviceName));
            output.WriteLine("computeCapability=" + r.ComputeCapability.ToString(CultureInfo.InvariantCulture));
            output.WriteLine("driverVersion=" + r.DriverVersion.ToString(CultureInfo.InvariantCulture));
            output.WriteLine("runtimeVersion=" + r.RuntimeVersion.ToString(CultureInfo.InvariantCulture));
            output.WriteLine("end=1");
        }

        /// <summary>Разбор <see cref="WriteAnswer"/>; без замыкающей строки `end=1` ответ не принимается.</summary>
        static bool ReadAnswer(string text, GpuProbe r)
        {
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string line in (text ?? "").Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string l = line.TrimEnd('\r');
                int eq = l.IndexOf('=');
                if (eq > 0) fields[l.Substring(0, eq)] = l.Substring(eq + 1);
            }

            if (!fields.ContainsKey("end")) return false;
            r.Available = Field(fields, "available") == 1;
            r.ReasonCode = (GpuProbeReason)Field(fields, "reasonCode");
            r.Reason = Unescape(fields, "reason");
            r.BuildInfo = Unescape(fields, "buildInfo");
            r.LibraryPhysics = Field(fields, "libraryPhysics");
            r.DeviceCount = Field(fields, "deviceCount");
            r.DeviceName = Unescape(fields, "deviceName");
            r.ComputeCapability = Field(fields, "computeCapability");
            r.DriverVersion = Field(fields, "driverVersion");
            r.RuntimeVersion = Field(fields, "runtimeVersion");
            return true;
        }

        static int Field(Dictionary<string, string> fields, string key)
        {
            string s;
            int v;
            return fields.TryGetValue(key, out s) && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : -1;
        }

        static string Escape(string s)
        {
            return (s ?? "").Replace("\\", "\\\\").Replace("\r", "\\r").Replace("\n", "\\n");
        }

        static string Unescape(Dictionary<string, string> fields, string key)
        {
            string s;
            if (!fields.TryGetValue(key, out s)) return "";
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '\\' && i + 1 < s.Length)
                {
                    char c = s[++i];
                    sb.Append(c == 'n' ? '\n' : c == 'r' ? '\r' : c);
                }
                else
                {
                    sb.Append(s[i]);
                }
            }

            return sb.ToString();
        }

        /// <summary>
        /// (`AMBER233`, П337, 18.10.2026) Нужен ли карте драйвер не старее рантайма сборки.
        /// Машинный код ядра собран под одну архитектуру (`arch=sm_86` паспорта), и его
        /// исполняют карты того же поколения не младше её (RTX 30xx 8.6, RTX 40xx 8.9). Карта
        /// другого поколения (RTX 50xx, 12.0) исполняет PTX через JIT драйвера, а JIT берёт
        /// PTX только тулкита не новее себя; драйвер старее рантайма отказывает тогда лишь
        /// при запуске ядра — галка выглядела бы годной, а счёт отказал бы на первом узле.
        /// Машинный код совместимость младших версий CUDA держит (драйвер 13.0 исполняет
        /// рантайм 13.4), поэтому для него драйвер с рантаймом не сверяется. Архитектуры в
        /// паспорте нет — считается, что машинный код не подходит (отказ строже, не мягче).
        /// </summary>
        public static bool DriverTooOldForJit(int ccMajor, int ccMinor, string buildInfo, int driverVersion, int runtimeVersion)
        {
            int arch = BuildInfoArch(buildInfo);
            bool nativeCode = arch > 0 && ccMajor == arch / 10 && ccMinor >= arch % 10;
            return !nativeCode && driverVersion < runtimeVersion;
        }

        /// <summary>Архитектура машинного кода из `arch=sm_NN;` строки `rm_build_info`; нет — −1.</summary>
        public static int BuildInfoArch(string info)
        {
            if (string.IsNullOrEmpty(info)) return -1;
            foreach (string part in info.Split(';'))
            {
                if (part.StartsWith("arch=sm_", StringComparison.Ordinal))
                {
                    int v;
                    return int.TryParse(part.Substring(8), NumberStyles.None, CultureInfo.InvariantCulture, out v) ? v : -1;
                }
            }

            return -1;
        }

        static string Cc(int cc)
        {
            return (cc / 10).ToString(CultureInfo.InvariantCulture) + "." + (cc % 10).ToString(CultureInfo.InvariantCulture);
        }

        static string Version(int v)
        {
            return (v / 1000).ToString(CultureInfo.InvariantCulture) + "." + ((v % 1000) / 10).ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>(`AMBER274`, физика 30, Н7) Поле `имя=значение;` строки `rm_build_info` текстом; нет — пусто.</summary>
        public static string BuildInfoText(string info, string key)
        {
            if (string.IsNullOrEmpty(info)) return "";
            foreach (string part in info.Split(';'))
            {
                int eq = part.IndexOf('=');
                if (eq > 0 && part.Substring(0, eq) == key)
                {
                    return part.Substring(eq + 1);
                }
            }

            return "";
        }

        /// <summary>
        /// (`AMBER274`, физика 30, Н7) Отпечаток списка настроек симулятора, которые шлёт ядру упаковщик
        /// (`GpuPack.Settings`, `gen_cfg.ps1`): открытые экземплярные поля примитивных видов, кроме
        /// счётчиков `Count*`/`Sum*`/`Last*`/`Weight*`, в порядке объявления, строкой «вид:имя;» (B, I, L,
        /// D) — FNV-1a 64, 16 шестнадцатеричных знаков. Ядро печатает тот же отпечаток своего `cfg.h`
        /// (`rm_build_info`, `cfg=`); сторож `tools/check_gpu_dll.py` сверяет его с деревом.
        /// </summary>
        public static string SettingsFingerprint()
        {
            var text = new StringBuilder();
            foreach (System.Reflection.FieldInfo f in typeof(EfficiencySimulator).GetFields(
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public))
            {
                if (!f.FieldType.IsPrimitive) continue;
                string n = f.Name;
                if (n.StartsWith("Count", StringComparison.Ordinal) || n.StartsWith("Sum", StringComparison.Ordinal)
                    || n.StartsWith("Last", StringComparison.Ordinal) || n.StartsWith("Weight", StringComparison.Ordinal))
                {
                    continue;
                }

                char kind = f.FieldType == typeof(bool) ? 'B' : f.FieldType == typeof(int) ? 'I'
                          : f.FieldType == typeof(long) ? 'L' : f.FieldType == typeof(double) ? 'D' : '?';
                text.Append(kind).Append(':').Append(n).Append(';');
            }

            ulong h = 14695981039346656037UL;
            foreach (char c in text.ToString())
            {
                h ^= (byte)c;
                h *= 1099511628211UL;
            }

            return h.ToString("x16", CultureInfo.InvariantCulture);
        }

        /// <summary>Поле `имя=значение;` из строки `rm_build_info`; нет поля или не число — −1.</summary>
        public static int BuildInfoInt(string info, string key)
        {
            if (string.IsNullOrEmpty(info)) return -1;
            foreach (string part in info.Split(';'))
            {
                int eq = part.IndexOf('=');
                if (eq > 0 && part.Substring(0, eq) == key)
                {
                    int v;
                    return int.TryParse(part.Substring(eq + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : -1;
                }
            }

            return -1;
        }

        static string Utf8(IntPtr p)
        {
            if (p == IntPtr.Zero) return "";
            var bytes = new List<byte>();
            for (int i = 0; ; i++)
            {
                byte b = Marshal.ReadByte(p, i);
                if (b == 0) break;
                bytes.Add(b);
            }

            return Encoding.UTF8.GetString(bytes.ToArray());
        }

        /// <summary>
        /// Снять контекст устройства (`rm_shutdown`): приложение считает матрицы много раз
        /// за жизнь процесса, и держать устройство между счётами незачем. Повторный вызов
        /// безвреден.
        /// </summary>
        public void Dispose()
        {
            lock (this.nativeGate)
            {
                if (this.disposed) return;
                this.disposed = true;
                this.ReleaseNative(true);
            }
        }

        void ReleaseNative(bool resetDevice)
        {
            try
            {
                this.dumpLog?.Dispose();
            }
            finally
            {
                this.dumpLog = null;
                try
                {
                    if (resetDevice)
                        this.shutdown();
                }
                finally
                {
                    if (this.module != IntPtr.Zero)
                    {
                        FreeLibrary(this.module);
                        this.module = IntPtr.Zero;
                    }

                    Interlocked.Exchange(ref contextInUse, 0);
                }
            }
        }

        bool disposed;

        void Alive()
        {
            if (this.disposed) throw new ObjectDisposedException("RmGpu");
        }

        string LastError()
        {
            return Utf8(this.lastError());
        }

        void Ok(int code, string what)
        {
            if (code != 0) throw new InvalidOperationException("GPU " + what + ": " + this.LastError());
        }

        public int Slots(int branch)
        {
            lock (this.nativeGate)
            {
                this.Alive();
                return this.slots(branch);
            }
        }

        /// <summary>
        /// Настройки и данные симулятора узла — на устройство. Настройки — каждый узел (у
        /// узлов разные допуски пика); данные — только когда `reuse` не задан или
        /// упаковки ещё нет: сцена у узлов одна, и пересобирать 1.4 МБ упаковки на
        /// каждый из 144 узлов значило бы тратить на упаковку больше, чем на счёт.
        /// </summary>
        public void Prepare(EfficiencySimulator sim, bool reuse = false)
        {
            lock (this.nativeGate)
            {
                this.Alive();
                var watch = Stopwatch.StartNew();
                foreach (KeyValuePair<string, double> kv in GpuPack.Settings(sim))
                {
                    this.Ok(this.cfgSet(kv.Key, kv.Value), "rm_cfg_set(" + kv.Key + ")");
                    if (this.dumpLog != null)
                    {
                        this.dumpLog.WriteLine("cfg " + kv.Key + " " + BitConverter.DoubleToInt64Bits(kv.Value)
                                               .ToString(System.Globalization.CultureInfo.InvariantCulture));
                    }
                }

                this.Ok(this.cfgCommit(), "rm_cfg_commit");
                if (this.dumpLog != null) this.dumpLog.WriteLine("commit");
                if (!reuse || this.lastBlob == null)
                {
                    byte[] blob = GpuPack.Pack(sim);
                    this.Ok(this.load(blob, blob.Length), "rm_load");
                    this.lastBlob = blob;
                    this.LastBlobBytes = blob.Length;
                    if (this.dumpLog != null)
                    {
                        string name = "blob" + (this.dumpBlobs++).ToString(System.Globalization.CultureInfo.InvariantCulture) + ".bin";
                        File.WriteAllBytes(System.IO.Path.Combine(this.dumpDir, name), blob);
                        this.dumpLog.WriteLine("load " + name);
                    }
                }
                else
                {
                    sim.EnsureBuilt();
                }

                this.PackSeconds += watch.Elapsed.TotalSeconds;
            }
        }

        /// <summary>
        /// Сверка ПРИНЯТОГО допущения «данные у узлов сцены одни»: упаковка этого
        /// симулятора обязана совпасть с загруженной байт в байт. Отказ — исключение.
        /// </summary>
        public void AssertSameBlob(EfficiencySimulator sim, string where)
        {
            byte[] blob = GpuPack.Pack(sim);
            bool same = this.lastBlob != null && blob.Length == this.lastBlob.Length;
            for (int i = 0; same && i < blob.Length; i++) same = blob[i] == this.lastBlob[i];
            if (!same)
            {
                throw new InvalidOperationException("GPU-путь: упаковка узла " + where
                    + " разошлась с упаковкой первого узла сцены — данные зависят от узла, повторное использование неверно");
            }
        }

        public void ForgetBlob() { this.lastBlob = null; }

        byte[] lastBlob;
        public int LastBlobBytes;
        public double PackSeconds, KernelSeconds;

        /// <summary>
        /// Историй в первой порции `RunChunked`; дальше порция подбирается по времени
        /// предыдущего запуска. `BQ_GPU_CHUNK=0` — без разбиения (сверка сумм), `=N` —
        /// порции ровно по N историй.
        /// </summary>
        public long ChunkHistories = 1L << 18;

        /// <summary>Цель длительности одного запуска, с; порог TDR Windows — 2 с на ядро.</summary>
        public const double ChunkTargetSeconds = 0.4;

        static readonly long ChunkFloor = 1L << 16, ChunkCeiling = 1L << 22;

        /// <summary>
        /// Ветвь узла порциями историй: тот же результат, что один `Run` на все `n` (Philox
        /// считает историю по `first + i`), но ни один запуск ядра не живёт дольше цели.
        /// Между порциями — отмена.
        /// </summary>
        public void RunChunked(int branch, double energyKev, double binKev, int bins, long n, long first,
                               uint key0, uint key1,
                               double[] hist, double[] hist2, double[] chan, double[] light, double[] scal,
                               CancellationToken cancellation)
        {
            string env = Environment.GetEnvironmentVariable("BQ_GPU_CHUNK");
            long fixedChunk = -1;
            if (!string.IsNullOrEmpty(env)
                && !long.TryParse(env, NumberStyles.Integer, CultureInfo.InvariantCulture, out fixedChunk))
            {
                throw new FormatException("BQ_GPU_CHUNK: ожидалось целое число историй "
                    + "(0 — без разбиения, отрицательное — автоматический выбор размера порции).");
            }

            if (fixedChunk == 0)
            {
                cancellation.ThrowIfCancellationRequested();
                this.Run(branch, energyKev, binKev, bins, n, first, 1, null, key0, key1, hist, hist2, chan, light, scal, null);
                return;
            }

            long chunk = fixedChunk > 0 ? fixedChunk : Math.Max(ChunkFloor, Math.Min(ChunkCeiling, this.ChunkHistories));
            long done = 0;
            while (done < n)
            {
                cancellation.ThrowIfCancellationRequested();
                long m = Math.Min(chunk, n - done);
                var watch = Stopwatch.StartNew();
                this.Run(branch, energyKev, binKev, bins, m, first + done, 1, null, key0, key1, hist, hist2, chan, light, scal, null);
                done += m;
                double seconds = watch.Elapsed.TotalSeconds;
                if (fixedChunk < 0 && seconds > 0.0)
                {
                    long next = (long)(m * ChunkTargetSeconds / seconds);
                    chunk = Math.Max(ChunkFloor, Math.Min(ChunkCeiling, next));
                    this.ChunkHistories = chunk;
                }
            }
        }

        public void Run(int branch, double energyKev, double binKev, int bins, long n, long first, int rngMode,
                        ulong[] states, uint key0, uint key1,
                        double[] hist, double[] hist2, double[] chan, double[] light, double[] scal,
                        GpuHistoryOut[] perHistory)
        {
            lock (this.nativeGate)
            {
                this.Alive();
                // `rm_run` ПРИБАВЛЯЕТ к массивам хоста; в запись идёт приращение этого вызова.
                double[] pre = this.dumpLog != null
                    ? new[] { SumOf(hist), SumOf(hist2), SumOf(chan), SumOf(light) } : null;
                double[] preScal = this.dumpLog != null ? (double[])scal.Clone() : null;
                var watch = Stopwatch.StartNew();
                this.Ok(this.run(branch, energyKev, binKev, bins, n, first, rngMode, states, key0, key1,
                                 hist, hist2, chan, light, scal, scal.Length, perHistory, this.Blocks, this.Threads),
                        "rm_run(ветвь " + branch + ")");
                this.KernelSeconds += watch.Elapsed.TotalSeconds;
                if (this.dumpLog != null && rngMode != 0 && perHistory == null)
                {
                    var ci = System.Globalization.CultureInfo.InvariantCulture;
                    // run <ветвь> <E бит> <бин бит> <бинов> <n> <first> <режим> <key0> <key1>
                    //     <длины hist hist2 chan light scal> <секунд ядра>; затем строка сумм.
                    this.dumpLog.WriteLine(string.Join(" ", "run", branch.ToString(ci),
                        BitConverter.DoubleToInt64Bits(energyKev).ToString(ci), BitConverter.DoubleToInt64Bits(binKev).ToString(ci),
                        bins.ToString(ci), n.ToString(ci), first.ToString(ci), rngMode.ToString(ci), key0.ToString(ci), key1.ToString(ci),
                        Len(hist), Len(hist2), Len(chan), Len(light), Len(scal),
                        watch.Elapsed.TotalSeconds.ToString("R", ci)));
                    var d = new List<string>
                    {
                        "sums",
                        (SumOf(hist) - pre[0]).ToString("R", ci), (SumOf(hist2) - pre[1]).ToString("R", ci),
                        (SumOf(chan) - pre[2]).ToString("R", ci), (SumOf(light) - pre[3]).ToString("R", ci)
                    };
                    for (int i = 0; i < scal.Length; i++) d.Add((scal[i] - preScal[i]).ToString("R", ci));
                    this.dumpLog.WriteLine(string.Join(" ", d));
                    this.dumpLog.Flush();
                }
            }
        }

        /// <summary>
        /// (`AMBER274`, Э1 + физика 28) Строка раздела электрона пробы на GPU (`rm_esrc`):
        /// <paramref name="n"/> историй частицы кинетической энергии <paramref name="te"/>
        /// порциями (как <see cref="RunChunked"/>; Philox считает историю по номеру), шкала —
        /// свет истории / <paramref name="lightPerKev"/> (≤ 0 — оставленная энергия). Возврат —
        /// доля на бин на испущенную частицу (как `ElectronSourceResponse`); скаляры E_* —
        /// суммы по историям. Старая DLL без `rm_esrc` — отказ словами.
        /// </summary>
        public double[] ElectronSourceRow(double te, bool positron, double binKev, double lightPerKev, long n,
                                          uint key0, uint key1, out double[] scal, CancellationToken cancellation)
        {
            lock (this.nativeGate)
            {
                this.Alive();
                if (n <= 0) throw new ArgumentOutOfRangeException(nameof(n));
                if (this.esrc == null)
                {
                    throw new InvalidOperationException("GPU-путь: в " + FileName + " нет rm_esrc (раздел электрона пробы) — "
                                                        + "пересобрать tools\\effmaker\\gpu\\build_gpu.cmd");
                }

                double top = (te + (positron ? 2.0 * 510.99895 : 0.0)) * 1.5;
                int length = (int)Math.Ceiling(top / binKev) + 2;
                double[] hist = new double[length];
                scal = new double[GpuSlots.E_SLOTS];
                long chunk = Math.Max(ChunkFloor, Math.Min(ChunkCeiling, this.EsrcChunk));
                long done = 0;
                while (done < n)
                {
                    cancellation.ThrowIfCancellationRequested();
                    long m = Math.Min(chunk, n - done);
                    var watch = Stopwatch.StartNew();
                    this.Ok(this.esrc(te, positron ? 1 : 0, binKev, lightPerKev, length, m, done, key0, key1,
                                      hist, scal, scal.Length, this.Threads), "rm_esrc");
                    done += m;
                    double seconds = watch.Elapsed.TotalSeconds;
                    this.KernelSeconds += seconds;
                    if (seconds > 0.0)
                    {
                        chunk = Math.Max(ChunkFloor, Math.Min(ChunkCeiling, (long)(m * ChunkTargetSeconds / seconds)));
                        this.EsrcChunk = chunk;
                    }
                }

                for (int b = 0; b < length; b++)
                {
                    hist[b] /= n;
                }

                return hist;
            }
        }

        /// <summary>(`AMBER274`) Порция историй `rm_esrc` — подбирается по времени предыдущей.</summary>
        public long EsrcChunk = 1L << 18;

        /// <summary>
        /// (`AMBER274` Ф8, полоса `f8cyl` 02.11.2026) Строка ветви на GPU (`rm_ebranch`) — зеркало
        /// <see cref="EfficiencySimulator.BranchEventResponse"/>: <paramref name="n"/> историй
        /// события ветви <paramref name="spec"/> порциями (Philox считает историю по номеру).
        /// Возврат — [0] весь занос, [1] занос каскада, доля на бин на распад ветвью. Скаляры E_* —
        /// со смыслом ядра строки ветви: E_SCORED — событий, E_ENTERED — бета вошла, E_QUEUED —
        /// квантов каскада, E_ANNIHILATIONS — засчитано каскадов, E_STOPPED_CAPSULE — бета в
        /// капсуле, E_SUM_DEPOSIT — упоров каскада. Старая DLL без `rm_ebranch` — отказ словами.
        /// </summary>
        public double[][] ElectronBranchRows(ElectronBranchSpec spec, double binKev, double lightPerKev, long n,
                                             uint key0, uint key1, out double[] scal, CancellationToken cancellation)
        {
            lock (this.nativeGate)
            {
                this.Alive();
                if (n <= 0) throw new ArgumentOutOfRangeException(nameof(n));
                if (this.ebranch == null)
                {
                    throw new InvalidOperationException("GPU-путь: в " + FileName + " нет rm_ebranch (строки ветвей, шов события) — "
                                                        + "пересобрать tools\\effmaker\\gpu\\build_gpu.cmd");
                }

                int length = EfficiencySimulator.BranchRowLength(spec, binKev);
                double[] hist = new double[length];
                double[] gamma = new double[length];
                scal = new double[GpuSlots.E_SLOTS];
                long chunk = Math.Max(ChunkFloor, Math.Min(ChunkCeiling, this.EsrcChunk));
                long done = 0;
                while (done < n)
                {
                    cancellation.ThrowIfCancellationRequested();
                    long m = Math.Min(chunk, n - done);
                    var watch = Stopwatch.StartNew();
                    this.Ok(this.ebranch(spec.EndpointKev, binKev, lightPerKev, length, m, done, key0, key1,
                                         spec.BetaT, spec.BetaCdf, spec.BetaT.Length,
                                         spec.LevelFirst, spec.LevelCount, spec.LevelCount.Length, spec.StartLevel,
                                         spec.TransitionCdf, spec.TransitionTo, spec.TransitionCount,
                                         spec.EmitCdf, spec.EmitKev,
                                         hist, gamma, scal, scal.Length, this.Threads), "rm_ebranch");
                    done += m;
                    double seconds = watch.Elapsed.TotalSeconds;
                    this.KernelSeconds += seconds;
                    if (seconds > 0.0)
                    {
                        chunk = Math.Max(ChunkFloor, Math.Min(ChunkCeiling, (long)(m * ChunkTargetSeconds / seconds)));
                        this.EsrcChunk = chunk;
                    }
                }

                for (int b = 0; b < length; b++)
                {
                    hist[b] /= n;
                    gamma[b] /= n;
                }

                return new[] { hist, gamma };
            }
        }

        static string Len(double[] a) { return a == null ? "-1" : a.Length.ToString(System.Globalization.CultureInfo.InvariantCulture); }

        static double SumOf(double[] a)
        {
            double s = 0.0;
            if (a != null) foreach (double v in a) s += v;
            return s;
        }

        string dumpDir;
        StreamWriter dumpLog;
        int dumpBlobs;
    }

    /// <summary>Почему GPU-путь недоступен (<see cref="RmGpu.Probe"/>); форма переводит код в подпись.</summary>
    public enum GpuProbeReason
    {
        None = 0,
        NoLibrary,
        LoadFailed,
        OldLibrary,
        PhysicsMismatch,
        NoDevice,
        DriverTooOld,
        DeviceTooOld,
        RuntimeError,
        /// <summary>(`AMBER261`) Дочерний процесс пробы упал (<see cref="RmGpu.ProbeIsolated"/>): сбой в драйвере или рантайме CUDA.</summary>
        ProbeCrashed,
        /// <summary>(`AMBER261`) Дочерний процесс пробы не ответил за <see cref="RmGpu.ProbeChildTimeoutMs"/>.</summary>
        ProbeTimeout
    }

    /// <summary>Ответ <see cref="RmGpu.Probe"/>: годен ли GPU-путь и, если нет, почему.</summary>
    public sealed class GpuProbe
    {
        public bool Available;
        public GpuProbeReason ReasonCode;
        /// <summary>Причина отказа по-английски, для журнала; пусто у годного.</summary>
        public string Reason = "";
        public string Path = "";
        public string BuildInfo = "";
        public int LibraryPhysics = -1;
        public int DeviceCount;
        public string DeviceName = "";
        /// <summary>Вычислительная способность картой числом: 8.6 → 86.</summary>
        public int ComputeCapability;
        public int DriverVersion, RuntimeVersion;
        /// <summary>Код выхода дочерней пробы (<see cref="RmGpu.ProbeIsolated"/>); у пробы в своём процессе 0.</summary>
        public int ChildExitCode;
    }

    /// <summary>Слоты накопителей — те же номера, что `tally.cuh`.</summary>
    public static class GpuSlots
    {
        public const int W_SUM = 0, W_SUM2 = 1, W_S0 = 2, W_S2 = 3, W_S4 = 4, W_S00 = 5, W_S22 = 6, W_S44 = 7,
            W_S02 = 8, W_S04 = 9, W_T0 = 10, W_T2 = 11, W_T4 = 12, W_T00 = 13, W_T22 = 14, W_T44 = 15, W_T02 = 16,
            W_T04 = 17, W_RESOLUTION = 18, W_LIGHT_BIN_SPLIT = 19, W_COUNT_LIGHT_BIN_SPLIT = 20,
            W_WEIGHT_LIGHT_BIN_SPLIT = 21, W_COUNT_PATH_LIMIT_CUT = 22, W_COUNT_CASCADE_OVERFLOW = 23,
            W_COUNT_ESCAPE_DROPPED = 24, W_SLOTS = 25;

        public const int A_OUTSIDE = 0, A_OUTSIDE2 = 1, A_OUTSIDE_LIGHT = 2, A_RESOLUTION = 3, A_SCORED = 4,
            A_COUNT_PEAK_BIN_DROPPED = 5, A_WEIGHT_PEAK_BIN_DROPPED = 6, A_COUNT_PEAK_BIN_DROPPED_SCATTERED = 7,
            A_COUNT_PEAK_OUT_OF_CONE = 8, A_COUNT_PATH_LIMIT_CUT = 9, A_COUNT_CASCADE_OVERFLOW = 10,
            A_COUNT_ESCAPE_DROPPED = 11, A_COUNT_PENDING_DROPPED = 12, A_SLOTS = 13;

        // (`AMBER274`) Раздел электрона пробы (`EsrcSlot`, tally.cuh).
        public const int E_SCORED = 0, E_ENTERED = 1, E_QUEUED = 2, E_ANNIHILATIONS = 3, E_STOPPED_CAPSULE = 4,
            E_SUM_DEPOSIT = 5, E_COUNT_PENDING_DROPPED = 6, E_COUNT_ESCAPE_DROPPED = 7, E_COUNT_LAYER_LEFT_SCENE = 8,
            E_SLOTS = 9;
    }

    /// <summary>Один узел матрицы на GPU — замена `ResponseByChannel`.</summary>
    public static class GpuNode
    {
        // = EfficiencySimulator.ResponseRowCount: каналы и за ними строка-подмножество (`AMBER311`).
        const int Channels = 8;

        /// <summary>
        /// Ключ Philox узла — из того же зерна, что у CPU (`MakeSimulator`: зерно + (узел + 1)·φ),
        /// смешанного SplitMix64: независимые узлы, воспроизводимо при любом раскрое запуска.
        /// </summary>
        public static void NodeKey(ResponseMatrixOptions options, EfficiencySimulator sim, int index,
                                   out uint key0, out uint key1)
        {
            NodeKey(options, sim, (long)index, out key0, out key1);
        }

        internal static void NodeKey(ResponseMatrixOptions options, EfficiencySimulator sim, long index,
                                     out uint key0, out uint key1)
        {
            int seed = options.Seed != 0 ? options.Seed : sim.Seed;
            ulong z = (ulong)seed + (ulong)(index + 1) * 0x9E3779B97F4A7C15UL + 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            z ^= z >> 31;
            key0 = (uint)z;
            key1 = (uint)(z >> 32);
        }

        public static double[][] ResponseByChannel(RmGpu gpu, EfficiencySimulator sim, double energyKev, double binKev,
                                                   uint key0, uint key1, out double relativeError, bool reuseBlob = false)
        {
            return ResponseByChannel(gpu, sim, energyKev, binKev, key0, key1, out relativeError, reuseBlob, CancellationToken.None);
        }

        public static double[][] ResponseByChannel(RmGpu gpu, EfficiencySimulator sim, double energyKev, double binKev,
                                                   uint key0, uint key1, out double relativeError, bool reuseBlob,
                                                   CancellationToken cancellation)
        {
            if (!(energyKev > 0.0) || !(binKev > 0.0)) throw new ArgumentOutOfRangeException("binKev");
            int bins = EfficiencySimulator.PeakBin(energyKev, binKev) + 1;
            var channels = new double[Channels][];
            for (int c = 0; c < Channels; c++) channels[c] = new double[bins];
            double[] histogram = new double[bins];
            sim.channelHistograms = channels;
            try
            {
                relativeError = Run(gpu, sim, energyKev, histogram, binKev, key0, key1, reuseBlob, cancellation);
            }
            finally
            {
                sim.channelHistograms = null;
            }

            // (`AMBER311`) Наружу — как у `EfficiencySimulator.ResponseByChannel`: только каналы.
            sim.LastBackscatterRow = channels[EfficiencySimulator.BackscatterRow];
            double[][] partition = new double[EfficiencySimulator.ResponseChannelCount][];
            Array.Copy(channels, partition, partition.Length);
            return partition;
        }

        /// <summary>Зеркало `EfficiencySimulator.Run` (:8605–8775) при `histogram != null`.</summary>
        static double Run(RmGpu gpu, EfficiencySimulator sim, double energyKev, double[] histogram, double binKev,
                          uint key0, uint key1, bool reuseBlob, CancellationToken cancellation)
        {
            gpu.Prepare(sim, reuseBlob);                        // зовёт EnsureBuilt
            MaterialDatabase.LightYieldCurve lightYield = sim.lightYield;
            double[] lightSum = lightYield != null ? new double[histogram.Length] : null;
            sim.lightSum = lightSum;
            sim.lightBinSplit = 0.0;
            sim.CountLightBinSplit = 0;
            sim.WeightLightBinSplit = 0.0;
            if (lightSum != null)
            {
                sim.LastPhotonLightScale = 0.0;
                sim.LastPhotonLightScaleSplit = 0.0;
            }

            int n = Math.Max(1000, sim.Histories);
            sim.resolutionWeighted = 0.0;
            sim.resolutionAnalog = 0.0;
            sim.LastResolutionPeakExtra = 0.0;
            double[][] channels = sim.channelHistograms;
            int bins = histogram.Length;

            // --- цикл 1: взвешенная ветвь -------------------------------------------
            double[] wHist = new double[bins], wChan = new double[bins * Channels], wLight = new double[bins];
            double[] wScal = new double[GpuSlots.W_SLOTS];
            gpu.RunChunked(0, energyKev, binKev, bins, n, 0, key0, key1, wHist, null, wChan, wLight, wScal, cancellation);
            for (int b = 0; b < bins; b++)
            {
                histogram[b] += wHist[b];
                if (lightSum != null) lightSum[b] += wLight[b];
                for (int c = 0; c < Channels; c++) channels[c][b] += wChan[c * bins + b];
            }

            double sum = wScal[GpuSlots.W_SUM], sum2 = wScal[GpuSlots.W_SUM2];
            sim.resolutionWeighted = wScal[GpuSlots.W_RESOLUTION];
            sim.lightBinSplit = wScal[GpuSlots.W_LIGHT_BIN_SPLIT];
            sim.CountLightBinSplit += (long)wScal[GpuSlots.W_COUNT_LIGHT_BIN_SPLIT];
            sim.WeightLightBinSplit += wScal[GpuSlots.W_WEIGHT_LIGHT_BIN_SPLIT];
            sim.CountPathLimitCut += (long)wScal[GpuSlots.W_COUNT_PATH_LIMIT_CUT];
            sim.CountCascadeOverflow += (long)wScal[GpuSlots.W_COUNT_CASCADE_OVERFLOW];
            sim.CountEscapeDropped += (long)wScal[GpuSlots.W_COUNT_ESCAPE_DROPPED];
            sim.LastAngularMoments = Angular(n, wScal);

            double mean = sum / n;
            double variance = Math.Max(0.0, sum2 / n - mean * mean);

            // --- цикл 2: аналоговая ветвь (AnalogContinuumRun, :10150–10312) ----------
            if (histogram.Length > 1 && sim.AnalogContinuum)
            {
                double[] hist = new double[bins], hist2 = new double[bins], aChan = new double[bins * Channels];
                double[] light = new double[bins];
                double[] aScal = new double[GpuSlots.A_SLOTS];
                // Счётчик Philox аналоговой ветви — со сдвигом 2^40: истории двух ветвей узла
                // берут НЕПЕРЕСЕКАЮЩИЕСЯ потоки (у CPU ветви тоже идут разными числами).
                gpu.RunChunked(1, energyKev, binKev, bins, n, 1L << 40, key0, key1, hist, hist2, aChan, light, aScal, cancellation);
                int peak = bins - 1;
                long scored = (long)aScal[GpuSlots.A_SCORED];
                sim.CountPeakBinDropped += (long)aScal[GpuSlots.A_COUNT_PEAK_BIN_DROPPED];
                sim.WeightPeakBinDropped += aScal[GpuSlots.A_WEIGHT_PEAK_BIN_DROPPED];
                sim.CountPeakBinDroppedScattered += (long)aScal[GpuSlots.A_COUNT_PEAK_BIN_DROPPED_SCATTERED];
                sim.CountPeakOutOfCone += (long)aScal[GpuSlots.A_COUNT_PEAK_OUT_OF_CONE];
                sim.WeightPeakOutOfCone += aScal[GpuSlots.A_OUTSIDE];
                sim.WeightPeakOutOfCone2 += aScal[GpuSlots.A_OUTSIDE2];
                sim.CountAnalogScored += scored;
                sim.CountPathLimitCut += (long)aScal[GpuSlots.A_COUNT_PATH_LIMIT_CUT];
                sim.CountCascadeOverflow += (long)aScal[GpuSlots.A_COUNT_CASCADE_OVERFLOW];
                sim.CountEscapeDropped += (long)aScal[GpuSlots.A_COUNT_ESCAPE_DROPPED];
                sim.CountPendingDropped += (long)aScal[GpuSlots.A_COUNT_PENDING_DROPPED];
                sim.resolutionAnalog = aScal[GpuSlots.A_RESOLUTION];

                sim.LastContinuumIntegralError = scored > 0 ? 100.0 / Math.Sqrt(scored) : 100.0;
                sim.LastContinuumRelativeError = sim.SmearedContinuumError(hist, hist2, peak, binKev, energyKev);
                for (int b = 0; b < peak; b++)
                {
                    histogram[b] = hist[b];
                    if (lightSum != null) lightSum[b] = light[b];
                    for (int c = 0; c < Channels; c++) channels[c][b] = aChan[c * bins + b];
                }

                // Потерянный класс — в пик (Run, :8715–8741).
                double outside = aScal[GpuSlots.A_OUTSIDE];
                if (outside > 0.0)
                {
                    double outMean = outside / n;
                    histogram[histogram.Length - 1] += outside;
                    double[] peakChannel = channels[(int)EfficiencySimulator.ResponseChannel.Peak];
                    peakChannel[peakChannel.Length - 1] += outside;
                    if (lightSum != null) lightSum[lightSum.Length - 1] += aScal[GpuSlots.A_OUTSIDE_LIGHT];
                    mean += outMean;
                    variance += Math.Max(0.0, aScal[GpuSlots.A_OUTSIDE2] / n - outMean * outMean);
                }
            }

            double relativeError = mean > 0.0 ? Math.Sqrt(variance / n) / mean * 100.0 : 0.0;
            bool analogBins = histogram.Length > 1 && sim.AnalogContinuum;
            double resW = sim.resolutionWeighted;
            double resA = sim.resolutionAnalog;
            sim.LastResolutionPeakExtra = (analogBins ? resA : resW) / n;
            sim.FinishRun(energyKev, histogram, binKev, n, mean);
            return relativeError;
        }

        static AngularMomentSums Angular(long n, double[] s)
        {
            var a = new AngularMomentSums();
            a.N = n;
            a.S0 = s[GpuSlots.W_S0]; a.S2 = s[GpuSlots.W_S2]; a.S4 = s[GpuSlots.W_S4];
            a.S00 = s[GpuSlots.W_S00]; a.S22 = s[GpuSlots.W_S22]; a.S44 = s[GpuSlots.W_S44];
            a.S02 = s[GpuSlots.W_S02]; a.S04 = s[GpuSlots.W_S04];
            a.T0 = s[GpuSlots.W_T0]; a.T2 = s[GpuSlots.W_T2]; a.T4 = s[GpuSlots.W_T4];
            a.T00 = s[GpuSlots.W_T00]; a.T22 = s[GpuSlots.W_T22]; a.T44 = s[GpuSlots.W_T44];
            a.T02 = s[GpuSlots.W_T02]; a.T04 = s[GpuSlots.W_T04];
            return a;
        }
    }

    /// <summary>
    /// Зеркало ПЛОСКОГО пути `ResponseMatrixBuilder.Build` (`--target=0`). Узлы — по одному
    /// на GPU, сверху вниз по энергии (как CPU); κ пар — `BuildJoint` приложения (internal) на ЦП.
    /// </summary>
    public static class GpuBuild
    {
        public static double LastGpuSeconds, LastJointSeconds;

        public static ResponseMatrix Build(RmGpu gpu, GeometryModel geometry, ResponseMatrixOptions options, TextWriter log)
        {
            return Build(gpu, geometry, options, null, CancellationToken.None, log);
        }

        /// <summary>
        /// Матрица на GPU с ходом и отменой — вход приложения (`AMBER219`). Ход считается
        /// узлами (<see cref="ResponseMatrixProgress.SettledNodes"/>): у плоского счёта
        /// проход у узла один, и полоса идёт только вперёд. Отмена — между порциями историй
        /// (<see cref="RmGpu.RunChunked"/>) и у κ пар на ЦП; наружу уходит
        /// <see cref="OperationCanceledException"/>, как у CPU-пути.
        /// </summary>
        public static ResponseMatrix Build(RmGpu gpu, GeometryModel geometry, ResponseMatrixOptions options,
                                           IProgress<ResponseMatrixProgress> progress, CancellationToken cancellation,
                                           TextWriter log)
        {
            if (gpu == null) throw new ArgumentNullException("gpu");
            if (geometry == null) throw new ArgumentNullException("geometry");
            if (options == null) options = new ResponseMatrixOptions();
            if (options.ContinuumErrorTarget > 0.0)
            {
                throw new NotSupportedException("GPU-путь считает только плоско (--target=0): адаптивный останов по шуму "
                    + "(ContinuumErrorTarget = " + options.ContinuumErrorTarget.ToString(CultureInfo.InvariantCulture)
                    + ") не перенесён");
            }

            // Те же отказы словами до счёта, что у `ResponseMatrixBuilder.Build` (`AMBER201`):
            // боковая постановка цилиндра и элемент вне таблиц ослабления.
            string facingError = geometry.FacingError;
            if (!string.IsNullOrEmpty(facingError)) throw new InvalidOperationException(facingError);
            string missingMaterial = geometry.MissingMaterialProblem();
            if (missingMaterial != null) throw new InvalidOperationException(missingMaterial);
            string unknownElement = geometry.UnknownElementProblem();
            if (unknownElement != null) throw new InvalidOperationException(unknownElement);

            // (П253) Сцена, которую порт не умеет, — отказ ДО счёта: прежде он приходил из
            // упаковки первого узла, когда κ пар на ЦП уже была запущена.
            string sceneProblem = GpuPack.SceneProblem(geometry, options);
            if (sceneProblem != null) throw new NotSupportedException(sceneProblem);

            double[] grid = options.BuildGrid(geometry);
            double[] continuumError = new double[grid.Length];
            float[][][] channelRows = new float[EfficiencySimulator.ResponseChannelCount][][];
            for (int c = 0; c < channelRows.Length; c++) channelRows[c] = new float[grid.Length][];
            float[][] backscatterRows = new float[grid.Length][];
            var watch = Stopwatch.StartNew();
            long[] nodeHistories = new long[grid.Length];
            double[] nodeSeconds = new double[grid.Length];
            AngularMomentSums[] nodeAngular = new AngularMomentSums[grid.Length];
            double[] nodeResolutionExtra = new double[grid.Length];
            int nominal = Math.Max(1, options.Histories);

            // κ пар (`BuildJoint`) от строк узлов не зависит — только от геометрии, настроек и
            // сетки, а пишет одни поля `Joint*`. Поэтому он идёт на ЦП ОДНОВРЕМЕННО с узлами
            // на GPU, во временную матрицу; поля переносятся после узлов. Потоков ЦП — на
            // один меньше обычного: один держит запуски GPU.
            int threads = options.Threads > 0 ? options.Threads : Math.Max(1, Environment.ProcessorCount - 2);
            // ⛔ (П253, 14.10.2026) У κ СВОЙ жетон, связанный с отменой счёта. Прежде κ шла
            // на жетоне отмены, и снимала её ТОЛЬКО отмена: отказ узла (устройство — TDR,
            // нехватка памяти, сцена, которую порт не умеет) уходил наружу, а κ на всех
            // ядрах ЦП продолжала считать в никуда и слать отчёты хода в окно, уже
            // сказавшее «не удалось». Теперь любой выход из счёта узлов снимает κ и ждёт её.
            var jointStop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            var parallel = new ParallelOptions { MaxDegreeOfParallelism = threads, CancellationToken = jointStop.Token };
            var jointMatrix = new ResponseMatrix();
            var jointWatch = Stopwatch.StartNew();
            double jointSeconds = 0.0;

            // (`AMBER220`, П246; решение Amber 07.10.2026, дословно: «Узлы + блоки κ,
            // план κ — предельный 96») Единица полосы — узел ИЛИ блок κ: узлы на
            // устройстве и κ на ЦП идут одновременно, и каждый досчитанный блок
            // двигает полосу так же, как узел. Счётчики узлов и κ — общие для
            // двух потоков отчёта; знаменатель κ — предел плана, чтобы добор не
            // пятил полосу (`A46`); последний отчёт ставит κ в предел.
            int jointUnits = ResponseMatrixBuilder.JointPlannedBlocks(geometry, options, grid.Length);
            int settledNodes = 0, jointDone = 0, jointNow = jointUnits > 0 ? ResponseMatrixBuilder.JointBlocks : 0;
            double lastEnergy = grid[grid.Length - 1];
            Action<bool> publish = (final) =>
            {
                if (progress == null) return;
                int settled = Volatile.Read(ref settledNodes);
                int jd = final ? jointUnits : Math.Min(jointUnits, Volatile.Read(ref jointDone));
                progress.Report(new ResponseMatrixProgress
                {
                    Done = settled,
                    Total = grid.Length,
                    DoneHistories = (long)settled * nominal,
                    TotalHistories = (long)grid.Length * nominal,
                    LastEnergyKev = Volatile.Read(ref lastEnergy),
                    StartedNodes = Math.Min(grid.Length, settled + 1),
                    SettledNodes = settled,
                    TotalNodes = grid.Length,
                    JointPlanned = jointUnits,
                    JointPlannedNow = Volatile.Read(ref jointNow),
                    JointDone = jd
                });
            };
            Action<int, int> jointReport = null;
            if (progress != null && jointUnits > 0)
            {
                jointReport = (d, now) =>
                {
                    Volatile.Write(ref jointDone, d);
                    Volatile.Write(ref jointNow, now);
                    publish(false);
                };
            }

            Task jointTask = Task.Run(() =>
            {
                ResponseMatrixBuilder.BuildJoint(geometry, options, jointMatrix, grid, parallel, jointReport);
                jointSeconds = jointWatch.Elapsed.TotalSeconds;
            }, jointStop.Token);

            Action<int, double> report = (settled, energy) =>
            {
                Volatile.Write(ref settledNodes, settled);
                Volatile.Write(ref lastEnergy, energy);
                publish(false);
            };

            // ⛔ (П271, 14.10.2026) Под одной защитой — всё до ожидания κ: узлы И то, что
            // идёт после них (отчёт хода, журнал, клеймо, нормировка, угловые моменты,
            // итоги, пик разрешения). Прежде отчёт хода после узлов, `ComputeStamp`,
            // `NormalizationOf` и `AngularAttenuation.FromMoments` стояли между двумя
            // защитами: бросок любого из них уходил наружу, а κ на ЦП продолжала считать (П270).
            ResponseMatrix matrix;
            try
            {
            for (int slot = 0; slot < grid.Length; slot++)
            {
                cancellation.ThrowIfCancellationRequested();
                int index = grid.Length - 1 - slot;
                long t0 = Stopwatch.GetTimestamp();
                double energyKev = grid[index];
                report(slot, energyKev);
                EfficiencySimulator sim = ResponseMatrixBuilder.MakeSimulator(geometry, options, index, energyKev);
                sim.Histories = Math.Max(1, nominal);
                double resolutionHalfWidth = ResponseMatrixBuilder.ResolutionHalfWidth(options, geometry, energyKev);
                sim.ResolutionPeakHalfWidthKev = resolutionHalfWidth;
                uint key0, key1;
                GpuNode.NodeKey(options, sim, index, out key0, out key1);
                double relativeError;
                if (slot == 0) gpu.ForgetBlob();
                double[][] histograms = GpuNode.ResponseByChannel(gpu, sim, energyKev, options.BinKev, key0, key1,
                                                                  out relativeError, true, cancellation);
                // Допущение «данные у узлов сцены одни» сверяется на последнем узле (самая
                // далёкая от первого энергия): разойдись упаковка — отказ, а не тихий счёт.
                if (slot == grid.Length - 1) gpu.AssertSameBlob(sim, energyKev.ToString("F3", CultureInfo.InvariantCulture) + " кэВ");
                continuumError[index] = sim.LastContinuumRelativeError;
                nodeResolutionExtra[index] = resolutionHalfWidth > 0.0 ? sim.LastResolutionPeakExtra : 0.0;
                nodeAngular[index] = sim.LastAngularMoments;
                nodeHistories[index] += sim.Histories;
                nodeSeconds[index] += (double)(Stopwatch.GetTimestamp() - t0) / Stopwatch.Frequency;
                Store(channelRows, index, histograms);
                backscatterRows[index] = ResponseMatrixBuilder.BackscatterRowOf(sim.LastBackscatterRow);
                if (log != null && (slot % 20 == 0 || slot == grid.Length - 1))
                {
                    log.WriteLine(string.Format(CultureInfo.InvariantCulture,
                                  "   GPU узел {0}/{1}: {2:F1} кэВ, {3:F2} с, упаковка {4} КБ",
                                  slot + 1, grid.Length, energyKev, nodeSeconds[index], gpu.LastBlobBytes / 1024));
                }
            }

            report(grid.Length, grid[0]);
            LastGpuSeconds = watch.Elapsed.TotalSeconds;
            if (log != null)
            {
                log.WriteLine(string.Format(CultureInfo.InvariantCulture,
                              "   GPU      : из них ядра {0:F1} с, упаковка и настройки {1:F1} с", gpu.KernelSeconds, gpu.PackSeconds));
            }

            gpu.KernelSeconds = 0.0;
            gpu.PackSeconds = 0.0;

            double worstContinuum = 0.0, sumInverse = 0.0, sumWeight = 0.0;
            foreach (double e in continuumError)
            {
                if (e > worstContinuum) worstContinuum = e;
                if (e > 0.0) { sumInverse += 1.0 / e; sumWeight += 1.0 / (e * e); }
            }

            long spentTotal = 0, capNode = 0;
            foreach (long h in nodeHistories) { spentTotal += h; if (h > capNode) capNode = h; }

            matrix = new ResponseMatrix
            {
                ContinuumRelativeError = worstContinuum,
                ContinuumWeightedError = sumWeight > 0.0 ? sumInverse / sumWeight : 0.0,
                HistoriesSpent = spentTotal,
                HistoriesWorstNode = capNode,
                NodeHistories = nodeHistories,
                NodeErrors = continuumError,
                NodeSeconds = nodeSeconds,
                Energies = grid,
                BinKev = options.BinKev,
                ChannelRows = channelRows,
                BackscatterRows = backscatterRows,
                Histories = options.Histories,
                Options = options.Clone(),
                Stamp = ResponseMatrix.ComputeStamp(geometry, options),
                Normalization = ResponseMatrix.NormalizationOf(geometry),
                CreatedUtc = DateTime.UtcNow,
                AngularQk = AngularAttenuation.FromMoments(grid, nodeAngular)
            };

            matrix.RebuildTotals();
            ResponseMatrixBuilder.FillResolutionPeak(geometry, matrix, nodeResolutionExtra);
            }
            catch
            {
                // Любой выход до ожидания κ — отмена, отказ устройства, отказ упаковки, отказ
                // сборки матрицы после узлов — снимает κ пар на ЦП и ждёт её: наружу не уходит
                // работающая задача, и после выхода построителя в окно не приходит ни одного
                // отчёта хода (П253, П271).
                StopJoint(jointStop, jointTask);
                throw;
            }

            try
            {
                jointTask.Wait();
            }
            catch (AggregateException e)
            {
                // `OperationCanceledException` κ пар — наружу той же природы, что у узлов.
                throw e.InnerException ?? e;
            }
            finally
            {
                jointStop.Dispose();
            }

            // (`AMBER220`) κ досчитана — полоса на 100 % ровно здесь, когда матрица собрана.
            publish(true);

            // Все поля `Joint*` временной матрицы — в итоговую (их и только их пишет BuildJoint,
            // ResponseMatrixBuilder.cs:575–603), в порядке объявления (ResponseMatrix.cs:850–887).
            // ⚠ Список поимённый: новое поле `Joint*`, которое начнёт писать `BuildJoint`, сюда
            // само не доедет — дописать его здесь в той же правке.
            matrix.JointEnergies = jointMatrix.JointEnergies;
            matrix.JointKappa = jointMatrix.JointKappa;
            matrix.JointKappaError = jointMatrix.JointKappaError;
            matrix.JointPoints = jointMatrix.JointPoints;
            matrix.JointMode = jointMatrix.JointMode;
            matrix.JointRawMedianNoise = jointMatrix.JointRawMedianNoise;
            matrix.JointRawMaxNoise = jointMatrix.JointRawMaxNoise;
            matrix.JointCellsCounted = jointMatrix.JointCellsCounted;
            matrix.JointSubstituted = jointMatrix.JointSubstituted;

            LastJointSeconds = jointSeconds;
            watch.Stop();
            matrix.BuildSeconds = watch.Elapsed.TotalSeconds;
            return matrix;
        }

        /// <summary>
        /// (`AMBER274`, Э1 + физика 28; решение Amber 29.10.2026 вопросником, дословно:
        /// «Портировать на GPU») РАЗДЕЛ ЭЛЕКТРОНА ПРОБЫ НА GPU — зеркало
        /// <see cref="ResponseMatrixBuilder.BuildElectronSection(GeometryModel, ResponseMatrix, double[], int, int, bool, int, CancellationToken, Action{string}, double[])"/>:
        /// те же отказы, та же сетка и строки линий конверсии на точной энергии, тот же якорь
        /// шкалы (свет пика 661.657 кэВ — на ЦП, 20 000 историй), те же настройки симулятора
        /// (<see cref="ResponseMatrixBuilder.MakeSimulator"/> с настройками матрицы); строка —
        /// ядро `ElectronSourceKernel` (`rm_esrc`) порциями историй, ключ Philox — от номера
        /// строки (узел 7001 + i, линия 8001 + j). Поток случайных чисел другой, чем у ЦП, —
        /// паритет статистикой (`BetaSectionProbeA274 --parity`). При пересечении обычных диапазонов
        /// номера раздела переносятся в отдельный диапазон, что отмечается в клейме. Движок — <c>gpu</c>.
        /// </summary>
        public static ResponseElectronSection BuildElectronSection(RmGpu gpu, GeometryModel geometry, ResponseMatrix matrix,
                                                                   double[] grid, int histories, int seed, bool positron,
                                                                   double[] lines, CancellationToken cancellation,
                                                                   Action<string> log)
        {
            return BuildElectronSection(gpu, geometry, matrix, grid, histories, seed, positron, lines, null, cancellation, log);
        }

        /// <summary>
        /// (`AMBER274` Ф8, полоса `f8cyl` 02.11.2026) То же со СТРОКАМИ ВЕТВЕЙ — шов события
        /// целиком (зеркало ЦП: те же ветви, `CleanBranches`, то же клеймо; ядро
        /// `ElectronBranchKernel` (`rm_ebranch`), ключ Philox — от номера строки 9001 + j).
        /// </summary>
        public static ResponseElectronSection BuildElectronSection(RmGpu gpu, GeometryModel geometry, ResponseMatrix matrix,
                                                                   double[] grid, int histories, int seed, bool positron,
                                                                   double[] lines, IList<ElectronBranchSpec> branches,
                                                                   CancellationToken cancellation, Action<string> log)
        {
            return BuildElectronSection(gpu, geometry, matrix, grid, histories, seed, positron, lines, branches, cancellation, log, null);
        }

        /// <summary>(`AMBER305`) То же с ходом по строкам раздела; <paramref name="progress"/> на числа не влияет.</summary>
        public static ResponseElectronSection BuildElectronSection(RmGpu gpu, GeometryModel geometry, ResponseMatrix matrix,
                                                                   double[] grid, int histories, int seed, bool positron,
                                                                   double[] lines, IList<ElectronBranchSpec> branches,
                                                                   CancellationToken cancellation, Action<string> log,
                                                                   IProgress<ResponseMatrixProgress> progress)
        {
            if (gpu == null) throw new ArgumentNullException("gpu");
            if (geometry == null || matrix == null || matrix.Options == null) throw new ArgumentNullException("matrix");
            if (!matrix.IsValidFor(geometry))
            {
                throw new InvalidOperationException("матрица не годна для сцены " + geometry.Name + ": клеймо фотонной части не сошлось");
            }

            if (geometry.Scene == GeometrySceneKind.Iso)
            {
                throw new InvalidOperationException("сцена изотропного поля " + geometry.Name
                                                    + ": раздела электрона пробы у неё нет (AMBER274 Ф5)");
            }

            ResponseMatrixOptions options = matrix.Options.Clone();
            string sceneProblem = GpuPack.SceneProblem(geometry, options);
            if (sceneProblem != null) throw new NotSupportedException(sceneProblem);
            if (grid == null || grid.Length < 2) grid = ResponseElectronSection.DefaultGrid();
            double bin = matrix.BinKev > 0.0 ? matrix.BinKev : options.BinKev;
            var watch = Stopwatch.StartNew();

            double lightPerKev = 0.0;
            if (options.LightNonproportionality)
            {
                EfficiencySimulator anchor = ResponseMatrixBuilder.MakeSimulator(geometry, options, 7000, 661.657);
                anchor.Histories = 20000;
                double anchorError;
                anchor.Response(661.657, bin, out anchorError);
                lightPerKev = anchor.LastPhotonLightScale;
            }

            int n = grid.Length;
            double[] lineEnergies = ResponseElectronSection.CleanLines(lines, grid);
            int nl = lineEnergies != null ? lineEnergies.Length : 0;
            List<ElectronBranchSpec> branchList = ResponseMatrixBuilder.CleanBranches(branches, log);
            int nb = branchList.Count;
            bool separateKeys = ElectronKeysOverlap(matrix.Energies?.Length ?? 0, n, positron, nl, nb);
            // Preserve the usual recipe. When the legacy ranges overlap, lay
            // out this section in order beyond the int range of photon keys.
            const long firstSectionKey = 1L << 32;
            Action<double> rowDone = ResponseMatrixBuilder.SectionRows(progress, n + nl + nb);
            var section = new ResponseElectronSection
            {
                Stamp = ResponseElectronSection.ComputeStamp(geometry, matrix.Stamp, grid, histories, seed, positron, bin, lineEnergies,
                                                             branchList, separateKeys),
                ForMatrixStamp = matrix.Stamp,
                BinKev = bin,
                Energies = (double[])grid.Clone(),
                Electron = new float[n][],
                Positron = positron ? new float[n][] : null,
                Histories = new long[n],
                EnteredElectron = new double[n],
                EnteredPositron = new double[n],
                NodeSeconds = new double[n],
                LightPerKev = lightPerKev,
                Capsule = ResponseElectronSection.CapsuleText(geometry),
                Engine = "gpu",
                CreatedUtc = DateTime.UtcNow,
                LineEnergies = lineEnergies,
                LineElectron = nl > 0 ? new float[nl][] : null,
                LineHistories = nl > 0 ? new long[nl] : null,
                LineEntered = nl > 0 ? new double[nl] : null,
            };

            // Ключ Philox строки — от зерна раздела (0 — зерно матрицы/симулятора) и номера строки.
            ResponseMatrixOptions keyOptions = options.Clone();
            if (seed != 0)
            {
                keyOptions.Seed = seed;
            }

            gpu.ForgetBlob();
            for (int k = 0; k < n + nl; k++)
            {
                cancellation.ThrowIfCancellationRequested();
                bool isLine = k >= n;
                double te = isLine ? lineEnergies[k - n] : grid[k];
                int index = isLine ? 8001 + (k - n) : 7001 + k;
                long t0 = Stopwatch.GetTimestamp();
                EfficiencySimulator sim = ResponseMatrixBuilder.MakeSimulator(geometry, options, index, te);
                int nHist = Math.Max(1000, histories);
                gpu.Prepare(sim, true);
                uint key0, key1;
                GpuNode.NodeKey(keyOptions, sim, separateKeys ? firstSectionKey + k : index, out key0, out key1);
                double[] scal;
                double[] e = gpu.ElectronSourceRow(te, false, bin, lightPerKev, nHist, key0, key1, out scal, cancellation);
                if (isLine)
                {
                    section.LineElectron[k - n] = ResponseElectronSection.Trim(e);
                    section.LineHistories[k - n] = nHist;
                    section.LineEntered[k - n] = scal[GpuSlots.E_ENTERED] / nHist;
                }
                else
                {
                    section.Electron[k] = ResponseElectronSection.Trim(e);
                    section.Histories[k] = nHist;
                    section.EnteredElectron[k] = scal[GpuSlots.E_ENTERED] / nHist;
                    if (positron)
                    {
                        long positronKey = separateKeys ? firstSectionKey + n + nl + k : index + 500;
                        GpuNode.NodeKey(keyOptions, sim, positronKey, out key0, out key1);
                        double[] ps;
                        double[] p = gpu.ElectronSourceRow(te, true, bin, lightPerKev, nHist, key0, key1, out ps, cancellation);
                        section.Positron[k] = ResponseElectronSection.Trim(p);
                        section.EnteredPositron[k] = ps[GpuSlots.E_ENTERED] / nHist;
                    }

                    section.NodeSeconds[k] = (double)(Stopwatch.GetTimestamp() - t0) / Stopwatch.Frequency;
                }

                rowDone(te);
                if (k == n + nl - 1) gpu.AssertSameBlob(sim, "раздел " + te.ToString("F3", CultureInfo.InvariantCulture) + " кэВ");
            }

            // (`AMBER274` Ф8, `f8cyl`) Строки ветвей — событие целиком; ключ — от номера 9001 + j.
            if (nb > 0)
            {
                ResponseMatrixBuilder.AllocateBranches(section, branchList);
                for (int j = 0; j < nb; j++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    ElectronBranchSpec spec = branchList[j];
                    int index = 9001 + j;
                    long t0 = Stopwatch.GetTimestamp();
                    EfficiencySimulator sim = ResponseMatrixBuilder.MakeSimulator(geometry, options, index, spec.EndpointKev);
                    int nHist = Math.Max(1000, histories);
                    gpu.Prepare(sim, true);
                    uint key0, key1;
                    long branchKey = separateKeys ? firstSectionKey + n + nl + (positron ? n : 0) + j : index;
                    GpuNode.NodeKey(keyOptions, sim, branchKey, out key0, out key1);
                    double[] scal;
                    double[][] rows = gpu.ElectronBranchRows(spec, bin, lightPerKev, nHist, key0, key1, out scal, cancellation);
                    section.BranchEvent[j] = ResponseElectronSection.Trim(rows[0]);
                    section.BranchGamma[j] = ResponseElectronSection.Trim(rows[1]);
                    section.BranchHistories[j] = nHist;
                    section.BranchEntered[j] = scal[GpuSlots.E_ENTERED] / nHist;
                    rowDone(spec.EndpointKev);
                    if (log != null)
                    {
                        log(string.Format(CultureInfo.InvariantCulture,
                            "  ветвь {0,3} {1} {2:F1} кэВ → уровень {3:F1} (GPU): бета вошла {4:F5}, квантов каскада {5:F3} на распад, " +
                            "событие {6:E3}, каскад {7:E3} на распад; упоров каскада {8}; {9:F1} с",
                            j, spec.Nuclide, spec.EndpointKev, spec.LevelKev, section.BranchEntered[j],
                            scal[GpuSlots.E_QUEUED] / nHist, ResponseMatrixBuilder.SumRow(section.BranchEvent[j]),
                            ResponseMatrixBuilder.SumRow(section.BranchGamma[j]), scal[GpuSlots.E_SUM_DEPOSIT],
                            (double)(Stopwatch.GetTimestamp() - t0) / Stopwatch.Frequency));
                    }

                    if (j == nb - 1) gpu.AssertSameBlob(sim, "строка ветви " + spec.Key);
                }
            }

            if (log != null)
            {
                log(string.Format(CultureInfo.InvariantCulture,
                    "  раздел на GPU: {0} узлов, {1} строк линий и {6} строк ветвей, {2} историй на строку, свет 662 на кэВ {3:F6}, капсула {4}, {5:F1} с",
                    n, nl, histories, lightPerKev, section.Capsule, watch.Elapsed.TotalSeconds, nb));
            }

            return section;
        }

        internal static bool ElectronKeysOverlap(int photonNodes, int nodes, bool positron, int lines, int branches)
        {
            return (nodes > 0 && photonNodes > 7001) || (positron && nodes > 500)
                || (lines > 0 && nodes > 1000) || (branches > 0 && (nodes > 2000 || lines > 1000));
        }

        /// <summary>
        /// (П253) Снять κ пар и дождаться её — при любом выходе из счёта, кроме удачного.
        /// Свой отказ κ здесь не нужен: наружу уходит причина, по которой вышли узлы.
        /// Ожидание короткое — замер κ опрашивает отмену на каждой точке
        /// (<see cref="EfficiencySimulator.JointPeakSums(double[], int, double[], int)"/>).
        /// </summary>
        static void StopJoint(CancellationTokenSource jointStop, Task jointTask)
        {
            jointStop.Cancel();
            try { jointTask.Wait(); } catch (AggregateException) { }
            jointStop.Dispose();
        }

        /// <summary>= `store` из `ResponseMatrixBuilder.Build` (:225–247).</summary>
        static void Store(float[][][] channelRows, int index, double[][] histograms)
        {
            for (int c = 0; c < histograms.Length; c++)
            {
                double[] histogram = histograms[c];
                bool any = false;
                for (int b = 0; b < histogram.Length && !any; b++) any = histogram[b] > 0.0;
                float[] row = new float[any ? histogram.Length : 0];
                for (int b = 0; b < row.Length; b++) row[b] = (float)histogram[b];
                channelRows[c][index] = row;
            }
        }
    }
}
