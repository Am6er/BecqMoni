using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static BecquerelMonitor.WaterfallText;

namespace BecquerelMonitor
{
    internal sealed partial class DocWaterfall
    {
        const int TrackLimit = 4;
        static readonly string[] BaseTracks = { "Band", "Total", "Temp", "Dose", "StudyDrift", "StudyWidth", "StudyPrediction" };
        static readonly string[][] TrackGroups =
        {
            new[] { "Band", "Total" },
            new[] { "Dose", "DoseComp" },
            new[] { "Temp", "Pressure", "HeightGps", "GroundSpeed" },
            BaseTracks.Skip(4).ToArray()
        };
        static readonly HashSet<string> MenuTracks = new HashSet<string>(TrackGroups.SelectMany(group => group));
        readonly Button graphPicker = new Button { UseVisualStyleBackColor = true, AutoEllipsis = true,
            UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft, Height = 28 };
        readonly List<string> selectedTracks = new List<string>(TrackLimit);
        readonly HashSet<string> availableTracks = new HashSet<string>();

        void SetSensorAvailability(bool temperature, bool dose)
        {
            availableTracks.Clear();
            if (temperature) availableTracks.Add("Temp");
            if (dose) availableTracks.Add("Dose");
            RestoreTracks();
        }

        // Retain fields discovered in earlier views of this file when zooming into a gap.
        void DiscoverTracks(WaterfallOverview data)
        {
            int before = availableTracks.Count;
            for (int i = 0; i < data.Measurements.Length; ++i)
            {
                if (!double.IsNaN(data.Temperature[i])) availableTracks.Add("Temp");
                if (!double.IsNaN(data.Dose[i])) availableTracks.Add("Dose");
                var samples = data.Measurements[i];
                if (samples == null) continue;
                foreach (string key in samples.Keys)
                    if (MenuTracks.Contains(key)) availableTracks.Add(key);
            }
            if (before == availableTracks.Count) return;
            int oldCount = selectedTracks.Count;
            RestoreTracks(keepSelection: true);
            if (oldCount != selectedTracks.Count) RequestColors();
        }

        bool CanPlot(string key) => key == "Band" || key == "Total" || key == "StudyDrift" ||
            key == "StudyWidth" || key == "StudyPrediction" || availableTracks.Contains(key);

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
                .Where(x => MenuTracks.Contains(x) && !CanPlot(x));
            settings.AdditionalGraphs = selectedTracks.Where(x => !BaseTracks.Take(4).Contains(x))
                .Concat(missing).Distinct().Take(TrackLimit).ToArray();
            UpdateTrackLabel();
            RememberPreferences();
            RequestFrame();
        }

        void ShowGraphMenu()
        {
            var menu = BuildGraphMenu();
            menu.Closed += DisposeMenuAfterClose;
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
                    item.Click += (sender, args) => { ToggleTrack(key); RefreshItems(); };
                    menu.Items.Add(item);
                }
            }
            foreach (var group in TrackGroups) Group(group);
            RefreshItems();
            menu.Closing += (s, e) => { if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked) e.Cancel = true; };
            return menu;
        }

        static string TrackLabel(string key) => Get(Array.IndexOf(BaseTracks, key) >= 0 ? key : "Graph" + key);

        static string TrackUnit(string key)
        {
            switch (key)
            {
                case "Band": case "Total": case "StudyPrediction": return Get("Cps");
                case "Temp": return "°C";
                case "Dose": case "DoseComp": return Get("DoseUnit");
                case "StudyDrift": return "%";
                case "StudyWidth": return Get("GraphChannelsUnit");
                case "HeightGps": return Get("GraphMetres");
                case "GroundSpeed": return Get("GraphSpeedUnit");
                case "Pressure": return Get("GraphPressureUnit");
                default: throw new ArgumentOutOfRangeException(nameof(key));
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

        static string TrackRange(double min, double max) =>
            min.ToString("G4", Inv) + (min == max ? "" : " – " + max.ToString("G4", Inv));
    }
}
