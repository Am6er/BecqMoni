namespace BecquerelMonitor
{
    // XML defaults also apply when an older BecquerelMonitor.xml has no
    // Spectrogram element. Keep file-specific choices out of this object.
    public sealed class SpectrogramSettings : ExtensibleConfigSection
    {
        public bool ShowCountRate { get; set; } = true;
        public bool UseEnergy { get; set; } = true;
        public bool Follow { get; set; } = true;
        public bool ShowSpectrum { get; set; } = true;
        public bool ShowGraphs { get; set; } = true;

        string intensityScale = "LOG";
        public string IntensityScale
        {
            get => intensityScale;
            set => intensityScale = value == "LIN" || value == "POW" ? value : "LOG";
        }

        public bool Band { get; set; } = true;
        public bool AllChannels { get; set; } = true;
        public bool Temperature { get; set; }
        public string[] AdditionalGraphs { get; set; }
        public bool DoseRate { get; set; }
        public bool SharedScale { get; set; }
        public bool GraphsFromZero { get; set; }

        public int Palette { get; set; }
        // Zero follows the native channel count of each document.
        public int DisplayChannels { get; set; }
        public int Aggregation { get; set; }
        public decimal Gain { get; set; } = 1m;
        public decimal Gamma { get; set; } = 1m;
        public decimal LimitCps { get; set; }
        public int Smoothing { get; set; }
        public bool HideLastChannel { get; set; }
        public bool RelativeTime { get; set; }
        public bool ShowCanvasToolTips { get; set; } = true;

        int intervalSeconds = 60;
        public int IntervalSeconds
        {
            get => intervalSeconds;
            set => intervalSeconds = value >= 1 && value <= ushort.MaxValue ? value : 60;
        }

        SpectrogramSearchSettings search = new SpectrogramSearchSettings();
        public SpectrogramSearchSettings Search
        {
            get => search;
            set
            {
                search = value ?? new SpectrogramSearchSettings();
                search.Normalize();
            }
        }

        internal static SpectrogramSettings Current => GlobalConfigManager.GetInstance().GlobalConfig.Spectrogram;
    }

    // Persist only the choices shared by documents. The selection, seed rows,
    // ROI, calibration and results belong to a single recording.
    public sealed class SpectrogramSearchSettings : ExtensibleConfigSection
    {
        public int Model { get; set; }
        public bool ByCriteria { get; set; } = true;
        public decimal ConfidencePercent { get; set; } = 95m;
        public int DetectionPercent { get; set; } = 90;
        public decimal FalseEpisodesPerHour { get; set; } = 0.040m;
        public decimal ArchiveThreshold { get; set; } = 5m;
        public decimal GatedThreshold { get; set; } = 5.5m;
        public decimal OtherThreshold { get; set; } = 5m;
        public int BlockSeconds { get; set; } = 60;
        public int Warmup { get; set; } = 60;
        public int Restart { get; set; } = 30;
        public decimal FastHours { get; set; } = 1m;
        public decimal SlowHours { get; set; } = 20m;
        public bool Extended { get; set; }
        public bool SingleChannels { get; set; }

        // Separate one-sided 95% limits rounded outwards on the tuning set.
        // See tests/waterfall/search-criteria-validation.md for the experiment.
        // Never fit a threshold to the event rate of the record under review.
        internal static decimal? Recommend(int model, int percent, decimal perHour)
        {
            if (model != 0 && model != 4) return null;
            foreach (var p in Calibration)
                if (p.Model == model && p.LowerPercent >= percent && p.UpperRate <= perHour)
                    return p.Threshold;
            return null;
        }

        static readonly (int Model, decimal Threshold, decimal LowerPercent, decimal UpperRate)[] Calibration =
        {
            (0, 4.5m, 93.83m, 0.045589m), (0, 5m, 93.83m, 0.004935m),
            (0, 5.5m, 93.83m, 0.001978m), (0, 6m, 93.83m, 0.001978m), (0, 6.5m, 93.83m, 0.001249m),
            (4, 4.5m, 81.28m, 0.085888m), (4, 5m, 88.50m, 0.021601m),
            (4, 5.5m, 93.83m, 0.007510m), (4, 6m, 95.34m, 0.003389m), (4, 6.5m, 97.04m, 0.002141m)
        };

        internal decimal ThresholdFor(int model) =>
            model == 0 ? ArchiveThreshold : model == 4 ? GatedThreshold : OtherThreshold;

        internal SpectrogramSearchSettings Copy() => (SpectrogramSearchSettings)MemberwiseClone();

        internal void Normalize()
        {
            if (Model < 0 || Model > 5) Model = 0;
            if (DetectionPercent < 1 || DetectionPercent > 100) DetectionPercent = 90;
            decimal Valid(decimal x, decimal min, decimal max, decimal fallback, int places = 1) =>
                x < min || x > max ? fallback : decimal.Round(x, places, System.MidpointRounding.AwayFromZero);
            FalseEpisodesPerHour = Valid(FalseEpisodesPerHour, 0.001m, 100m, 0.040m, 3);
            ConfidencePercent = Valid(ConfidencePercent, 0.1m, 99.9m, 95m);
            ArchiveThreshold = Valid(ArchiveThreshold, 2, 20, 5);
            GatedThreshold = Valid(GatedThreshold, 2, 20, 5.5m);
            OtherThreshold = Valid(OtherThreshold, 2, 20, 5);
            if (ByCriteria)
            {
                var archive = Recommend(0, DetectionPercent, FalseEpisodesPerHour);
                var gated = Recommend(4, DetectionPercent, FalseEpisodesPerHour);
                if (archive.HasValue && gated.HasValue)
                {
                    ArchiveThreshold = archive.Value;
                    GatedThreshold = gated.Value;
                }
                else ByCriteria = false;
            }
            if (BlockSeconds < 60 || BlockSeconds > 86400) BlockSeconds = 60;
            if (Warmup < 1 || Warmup > 10000) Warmup = 60;
            if (Restart < 1 || Restart > 10000) Restart = 30;
            FastHours = Valid(FastHours, 0.1m, 720, 1);
            SlowHours = Valid(SlowHours, 0.1m, 720, 20);
        }
    }
}
