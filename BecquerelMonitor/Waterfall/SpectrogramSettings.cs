namespace BecquerelMonitor
{
    // XML defaults also apply when an older BecquerelMonitor.xml has no
    // Spectrogram element. Keep file-specific choices out of this object.
    public sealed class SpectrogramSettings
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
        public bool Temperature { get; set; } = true;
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

        internal static SpectrogramSettings Current => GlobalConfigManager.GetInstance().GlobalConfig.Spectrogram;
    }
}
