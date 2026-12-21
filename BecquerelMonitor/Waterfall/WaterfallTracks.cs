using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using static BecquerelMonitor.WaterfallText;

namespace BecquerelMonitor
{
    internal sealed partial class DocWaterfall
    {
        const int TrackLimit = 4;
        static readonly string[] BaseTracks = { "Band", "Total", "Temp", "Dose", "StudyDrift", "StudyWidth", "StudyPrediction" };
        static readonly string[] SensorTracks = { "DoseComp", "GpsTime", "HeightGps", "GroundSpeed", "Pressure", "Provider" };
        static readonly string[] DetailsTracks = { "RowStart", "Elapsed", "LegacyTime", "RowFlags", "SatChannels", "SatLost", "GridChannels" };
        readonly Button graphPicker = new Button { UseVisualStyleBackColor = true, AutoEllipsis = true,
            UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft, Height = 28 };
        readonly List<string> selectedTracks = new List<string>(TrackLimit);
        readonly Dictionary<string, string> trackUnits = new Dictionary<string, string>(StringComparer.Ordinal);

        void SetSensorAvailability(bool temperature, bool dose)
        {
            trackUnits.Clear();
            if (temperature) trackUnits.Add("Temp", "°C");
            if (dose) trackUnits.Add("Dose", Get("DoseUnit"));
            RestoreTracks();
        }

        // Retain fields discovered in earlier views of this file when zooming into a gap.
        void DiscoverTracks(WaterfallOverview data)
        {
            int before = trackUnits.Count;
            for (int i = 0; i < data.Measurements.Length; ++i)
            {
                if (!double.IsNaN(data.Temperature[i])) trackUnits["Temp"] = "°C";
                if (!double.IsNaN(data.Dose[i])) trackUnits["Dose"] = Get("DoseUnit");
                var samples = data.Measurements[i];
                if (samples == null) continue;
                foreach (var pair in samples) trackUnits[pair.Key] = pair.Value.Unit;
            }
            if (before == trackUnits.Count) return;
            int oldCount = selectedTracks.Count;
            RestoreTracks(keepSelection: true);
            if (oldCount != selectedTracks.Count) RequestColors();
        }

        bool CanPlot(string key) => key == "Band" || key == "Total" || key == "StudyDrift" ||
            key == "StudyWidth" || key == "StudyPrediction" || trackUnits.ContainsKey(key);

        void RestoreTracks(bool keepSelection = false)
        {
            var settings = SpectrogramSettings.Current;
            if (!keepSelection) selectedTracks.Clear();
            void Add(string key)
            {
                if (selectedTracks.Count < TrackLimit && !string.IsNullOrEmpty(key) &&
                    CanPlot(key) && !selectedTracks.Contains(key)) selectedTracks.Add(key);
            }
            if (settings.Band) Add("Band");
            if (settings.AllChannels) Add("Total");
            if (settings.Temperature) Add("Temp");
            if (settings.DoseRate) Add("Dose");
            if (settings.AdditionalGraphs != null)
                foreach (string key in settings.AdditionalGraphs) Add(key);
            UpdateTrackLabel();
        }

        void UpdateTrackLabel()
        {
            string names = string.Join("  ·  ", selectedTracks.Select(TrackLabel));
            graphPicker.Text = Format("GraphPicker", selectedTracks.Count, TrackLimit) + "   " + names;
            graphPicker.AccessibleName = graphPicker.Text;
        }

        void ToggleTrack(string key)
        {
            if (!selectedTracks.Remove(key))
            {
                if (!CanPlot(key) || selectedTracks.Count >= TrackLimit) return;
                selectedTracks.Add(key);
            }
            var settings = SpectrogramSettings.Current;
            settings.Band = selectedTracks.Contains("Band");
            settings.AllChannels = selectedTracks.Contains("Total");
            if (CanPlot("Temp")) settings.Temperature = selectedTracks.Contains("Temp");
            if (CanPlot("Dose")) settings.DoseRate = selectedTracks.Contains("Dose");
            // Keep preferences for fields absent from this file. Selected fields take priority.
            var missing = (settings.AdditionalGraphs ?? Array.Empty<string>())
                .Where(x => !string.IsNullOrEmpty(x) && !CanPlot(x));
            settings.AdditionalGraphs = selectedTracks.Where(x => !BaseTracks.Take(4).Contains(x))
                .Concat(missing).Distinct().Take(TrackLimit).ToArray();
            UpdateTrackLabel();
            RememberPreferences();
            RequestFrame();
        }

        void ShowGraphMenu()
        {
            var menu = BuildGraphMenu();
            menu.Closed += (s, e) => menu.Dispose();
            menu.Show(graphPicker, new Point(0, graphPicker.Height));
        }

        ContextMenuStrip BuildGraphMenu()
        {
            var menu = new ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = true };
            void RefreshItems()
            {
                foreach (var item in menu.Items.OfType<ToolStripMenuItem>())
                {
                    var key = (string)item.Tag;
                    item.Checked = selectedTracks.Contains(key);
                    item.Enabled = item.Checked || (selectedTracks.Count < TrackLimit && CanPlot(key));
                }
            }
            void Group(IEnumerable<string> keys)
            {
                bool split = menu.Items.Count != 0;
                foreach (var key in keys)
                {
                    if (split) menu.Items.Add(new ToolStripSeparator());
                    split = false;
                    string unit = TrackUnit(key);
                    string label = TrackLabel(key) + (string.IsNullOrEmpty(unit) ? "" : "  (" + unit + ")");
                    var item = new ToolStripMenuItem(label.Replace("&", "&&")) { Tag = key };
                    int k = Array.IndexOf(BaseTracks, key);
                    if (k >= 0) item.ToolTipText = Get(k < 4 ? key + "Tip" : "StudyTrackTip");
                    else if (key == "Provider") item.ToolTipText = Get("GraphProviderTip");
                    item.Click += (sender, args) => { ToggleTrack(key); RefreshItems(); };
                    menu.Items.Add(item);
                }
            }
            Group(BaseTracks.Take(4));
            Group(SensorTracks);
            Group(BaseTracks.Skip(4));
            Group(DetailsTracks);
            Group(trackUnits.Keys.Where(x => x.StartsWith("coef:", StringComparison.Ordinal) ||
                x.StartsWith("sensor:", StringComparison.Ordinal)).OrderBy(x => x, StringComparer.Ordinal));
            RefreshItems();
            menu.Closing += (s, e) => { if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked) e.Cancel = true; };
            return menu;
        }

        static string TrackLabel(string key)
        {
            if (key.StartsWith("sensor:", StringComparison.Ordinal)) return key.Substring(7);
            if (key.StartsWith("coef:", StringComparison.Ordinal)) return Format("GraphCoefficient", key.Substring(5));
            return Get(Array.IndexOf(BaseTracks, key) >= 0 ? key : "Graph" + key);
        }

        string TrackUnit(string key)
        {
            switch (key)
            {
                case "Band": case "Total": case "StudyPrediction": return Get("Cps");
                case "Temp": return "°C";
                case "Dose": case "DoseComp": return Get("DoseUnit");
                case "StudyDrift": return "%";
                case "StudyWidth": case "GridChannels": case "SatChannels": return Get("GraphChannelsUnit");
                case "GpsTime": case "RowStart": case "LegacyTime": return "UTC";
                case "Elapsed": return Get("GraphSeconds");
                case "HeightGps": return Get("GraphMetres");
                case "GroundSpeed": return Get("GraphSpeedUnit");
                case "Pressure": return Get("GraphPressureUnit");
                case "Provider": return Get("GraphProviderUnit");
                default: return trackUnits.TryGetValue(key, out string unit) ? unit : null;
            }
        }

        double[] TrackValues(WaterfallOverview data, string key, int index)
        {
            switch (index)
            {
                case 0: return data.Band;
                case 1: return data.Rate;
                case 2: return data.Temperature;
                case 3: return data.Dose;
                case 4: case 5: case 6: return BlockTrack(index);
            }
            var result = new double[data.Measurements.Length];
            for (int i = 0; i < result.Length; i++)
            {
                var samples = data.Measurements[i];
                result[i] = samples != null && samples.TryGetValue(key, out var sample) ? sample.Value : double.NaN;
            }
            return result;
        }

        static string TrackRange(string key, double min, double max)
        {
            string Label(double n)
            {
                if (key == "GpsTime" || key == "LegacyTime" || key == "RowStart")
                {
                    if (n >= -62135596800d && n < 253402300800d)
                        return DateTimeOffset.FromUnixTimeSeconds((long)Math.Floor(n)).ToString(
                            Math.Floor(min / 86400) == Math.Floor(max / 86400) ? "HH:mm:ss" : "yyyy-MM-dd HH:mm:ss", Inv);
                }
                return n.ToString("G4", Inv);
            }
            return Label(min) + (min == max ? "" : " – " + Label(max));
        }
    }
}
