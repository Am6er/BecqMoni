using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using BecquerelMonitor.Properties;
using static BecquerelMonitor.WaterfallText;

namespace BecquerelMonitor
{
    internal sealed partial class DocWaterfall
    {
        readonly NumericUpDown from = Number(), to = Number();
        readonly ComboBox lineSource = Options("Presets", "Library");
        readonly ComboBox lineSet = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, DisplayMember = "Name" };
        readonly ComboBox nuclideLine = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FormattingEnabled = true };
        readonly NumericUpDown lineWidth = Adjust(40, 0.01m, 100000, 2);
        readonly Label setCaption = LabelFor("LineSet");
        bool updatingLines;
        readonly TextBox bandStart = new TextBox(), bandEnd = new TextBox();
        readonly Label bgStatus = Caption(), qualityText = Caption(), eventInfo = Caption();
        readonly Button selectAllRows = ButtonFor("SelectAllRows");
        readonly Button create = ButtonFor("Create"), pin = ButtonFor("Pin");
        readonly Button resetDisplay = ButtonFor("ResetDisplay");
        readonly ComboBox preview = Options("Overlay", "Subtract", "NoPreview");
        readonly ComboBox aggregate = Options("Maximum", "Mean"), palette = Options("Ocean", "Heat", "Gray");
        readonly Label mapWarning = Caption();
        readonly ComboBox mapDisplay = Options("MapStandard", "MapDelta", "MapSdu", "MapRate", "MapRelative", "MapPearson", "MapPositive", "MapPoisson", "MapShape", "MapBackground", "MapCorrected", "MapRaw");
        readonly ComboBox displayChannels = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        readonly Canvas paletteScale = new Canvas { TabStop = false, Margin = new Padding(3, 0, 3, 2) };
        readonly CheckBox common = Check("Common"), graphsFromZero = Check("GraphsFromZero");
        readonly CheckBox relative = Check("Relative"), hideLast = Check("HideLast");
        readonly CheckBox showCanvasTips = Check("ShowCanvasTips");
        readonly NumericUpDown gain = Adjust(1, 0.1m, 100), gamma = Adjust(1, 0.1m, 5);
        readonly NumericUpDown clip = Adjust(0, 0, 10000000, 3);
        readonly TrackBar gainSlider = Slider("Gain", 0, 300, 100, 10);
        readonly TrackBar gammaSlider = Slider("Gamma", 1, 50, 0, 5);
        readonly TrackBar smoothing = Slider("Smooth", 0, 5, 1, 1);
        readonly Label smoothingValue = Caption();
        readonly ListBox events = new ListBox { Height = 190, IntegralHeight = false, HorizontalScrollbar = true };
        readonly ToolStripButton follow = Toggle("Follow", true), kev = Toggle("keV", false);
        readonly ToolStripButton spectrum = Toggle("Spectrum", true), graphs = Toggle("Graphs", true);
        readonly ToolStripButton refresh = new ToolStripButton(Get("Refresh"), Resources.RefreshBG);
        readonly ToolStripDropDownButton scale = new ToolStripDropDownButton("LOG");
        readonly ToolStripButton gridMenu = new ToolStripButton { Available = false };
        readonly ToolStripButton cps = Toggle("Cps", true);
        readonly ToolStripLabel horizontalAxis = new ToolStripLabel();
        readonly ToolStripButton zoomXIn = new ToolStripButton("+"), zoomXOut = new ToolStripButton("−");
        readonly ToolStripButton zoomTimeIn = new ToolStripButton("+"), zoomTimeOut = new ToolStripButton("−");
        readonly ToolStripButton fitBand = new ToolStripButton(Get("Band"), Resources.ZoominSelection);
        readonly ToolStripButton fitChannels = new ToolStripButton(Get("FitX"), Resources.fit2);
        readonly ToolStripButton fitSelection = new ToolStripButton(Get("Select"), Resources.fit1);
        readonly ToolStripButton allTime = Toggle("All", true), stop = new ToolStripButton(Get("Stop"));

        static Label Caption() => new Label { AutoSize = true, Margin = new Padding(3, 6, 3, 4) };
        static Button ButtonFor(string key) => new Button { AutoSize = true, Text = Get(key), UseVisualStyleBackColor = true };
        static CheckBox Check(string key, bool value = false) => new CheckBox { AutoSize = true, Checked = value, Text = Get(key) };
        static NumericUpDown Number() => new InvariantNumericUpDown { Minimum = 1, Maximum = long.MaxValue, ThousandsSeparator = false };
        static NumericUpDown Adjust(decimal value, decimal min, decimal max, int decimals = 1) =>
            new InvariantNumericUpDown { DecimalPlaces = decimals, Minimum = min, Maximum = max, Value = value,
                Increment = decimals == 0 ? 1m : decimals == 1 ? 0.1m : 0.001m };
        static TrackBar Slider(string key, int min, int max, int tick, int page) =>
            new TrackBar
            {
                Minimum = min, Maximum = max, LargeChange = page, AccessibleName = Get(key),
                AutoSize = false, Height = tick == 0 ? 23 : 30, Margin = new Padding(0, 0, 0, 3),
                TickStyle = tick == 0 ? TickStyle.None : TickStyle.BottomRight, TickFrequency = Math.Max(1, tick)
            };

        // The numeric field remains authoritative. Never round a typed value
        // through the nearest logarithmic slider position.
        static void LinkSlider(TrackBar slider, NumericUpDown field, Func<int, decimal> decode,
            Func<decimal, int> encode)
        {
            bool updating = false;
            slider.Value = encode(field.Value);
            slider.ValueChanged += (s, e) =>
            {
                if (updating) return;
                updating = true;
                try { field.Value = decode(slider.Value); }
                finally { updating = false; }
            };
            field.ValueChanged += (s, e) =>
            {
                if (updating) return;
                updating = true;
                try { slider.Value = encode(field.Value); }
                finally { updating = false; }
            };
        }

        static ToolStripButton Toggle(string key, bool value) =>
            new ToolStripButton(Get(key)) { CheckOnClick = true, Checked = value };
        static ComboBox Options(params string[] labels)
        {
            var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            box.Items.AddRange(labels.Select(Get).ToArray());
            box.SelectedIndex = 0;
            return box;
        }

        TableLayoutPanel Page(string name)
        {
            var page = new TabPage(Get(name)) { ToolTipText = Get(name + "PageTip"), AutoScroll = true, BackColor = SystemColors.Control, Padding = new Padding(6, 0, 6, 6) };
            var table = new TableLayoutPanel { ColumnCount = 2, Dock = DockStyle.Top, AutoSize = true };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            page.Controls.Add(table);
            Tools.TabPages.Add(page);
            return table;
        }

        static void Line(TableLayoutPanel page, Control a, Control b = null)
        {
            int row = page.RowCount++;
            page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            a.Dock = DockStyle.Fill;
            page.Controls.Add(a, 0, row);
            if (b == null) page.SetColumnSpan(a, 2);
            else { b.Dock = DockStyle.Fill; page.Controls.Add(b, 1, row); }
        }

        readonly Label selectionSize = Caption();
        Action expandSearch, expandJournal, expandMarks, expandSelected;

        // A top-docked control keeps its own height. Filling an auto-sized row
        // vertically can feed a previous layout's height back into the next one.
        static void ToolRow(TableLayoutPanel table, Control control)
        {
            int row = table.RowCount++;
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.SetColumnSpan(control, 2);
            PrepareTool(control);
            table.Controls.Add(control, 0, row);
        }

        static void PrepareTool(Control control)
        {
            control.Dock = DockStyle.Top;
            if (control is TableLayoutPanel) control.Margin = Padding.Empty;
            if (control is Label || control is CheckBox)
            {
                // An inner auto-sized table can measure wrapped captions with
                // unlimited width. Publish the real height to its parent row.
                control.AutoSize = false;
                void FitCaption(object sender, EventArgs e)
                {
                    if (control is CheckBox box)
                    {
                        // CheckBox.GetPreferredSize returns a single line even
                        // when the native renderer has to wrap beside the glyph.
                        int glyphAndGap = (23 * box.DeviceDpi + 48) / 96;
                        int width = Math.Max(1, box.ClientSize.Width - box.Padding.Horizontal - glyphAndGap);
                        var size = TextRenderer.MeasureText(box.Text, box.Font, new Size(width, int.MaxValue),
                            TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                        box.Height = Math.Max(box.Font.Height, size.Height) + box.Padding.Vertical + 5;
                    }
                    else control.Height = control.GetPreferredSize(new Size(Math.Max(1, control.Width), 0)).Height;
                }
                control.SizeChanged += FitCaption;
                control.FontChanged += FitCaption;
                control.TextChanged += FitCaption;
                FitCaption(null, EventArgs.Empty);
            }
            if (!(control is Button button)) return;
            button.AutoSize = false;
            button.AutoEllipsis = false;
            void Measure(object sender, EventArgs e)
            {
                int width = Math.Max(40, button.Width - 12);
                int textHeight = TextRenderer.MeasureText(button.Text, button.Font, new Size(width, int.MaxValue),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
                button.Height = Math.Max(button.Font.Height, textHeight) + 12;
            }
            button.SizeChanged += Measure;
            button.TextChanged += Measure;
            button.FontChanged += Measure;
            Measure(null, EventArgs.Empty);
        }

        // Break at the dock width, independent of the tab's vertical scrollbar.
        void ToolPair(TableLayoutPanel parent, Control left, Control right, bool field = false, int stackAt = 360)
        {
            var pair = Section();
            if (field)
            {
                pair.ColumnStyles[0].Width = 40;
                pair.ColumnStyles[1].Width = 60;
            }
            pair.RowCount = 2;
            pair.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            pair.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            PrepareTool(left);
            PrepareTool(right);
            pair.Controls.Add(left, 0, 0);
            pair.Controls.Add(right, 1, 0);
            bool stacked = false;
            void Reflow(object sender, EventArgs e)
            {
                bool narrow = Tools.ClientSize.Width <= ScalePixels(stackAt);
                if (narrow == stacked) return;
                stacked = narrow;
                pair.SuspendLayout();
                pair.SetCellPosition(right, new TableLayoutPanelCellPosition(narrow ? 0 : 1, narrow ? 1 : 0));
                pair.SetColumnSpan(left, narrow ? 2 : 1);
                pair.SetColumnSpan(right, narrow ? 2 : 1);
                pair.ResumeLayout(true);
            }
            Tools.ClientSizeChanged += Reflow;
            Reflow(null, EventArgs.Empty);
            ToolRow(parent, pair);
        }

        static TableLayoutPanel LabeledValue(string key, Control input)
        {
            var field = Section();
            var label = LabelFor(key);
            label.Margin = new Padding(3, 2, 3, 0);
            input.AccessibleName = label.Text;
            ToolRow(field, label);
            ToolRow(field, input);
            return field;
        }

        static TableLayoutPanel ToolGroup(TableLayoutPanel parent, string key, out Action expand, bool open = true)
        {
            var body = Section();
            var toggle = new Button
            {
                Name = key, FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font(parent.Font, FontStyle.Bold), AccessibleName = Get(key),
                Margin = new Padding(0, 2, 0, 1), UseVisualStyleBackColor = false
            };
            toggle.FlatAppearance.BorderSize = 0;
            void Display()
            {
                toggle.Text = (open ? "▼  " : "▶  ") + toggle.AccessibleName;
                body.Visible = open;
            }
            toggle.Click += (s, e) => { open = !open; Display(); };
            Display();
            ToolRow(parent, toggle);
            ToolRow(parent, body);
            ToolRow(parent, new Panel { Height = 1, BackColor = SystemColors.ControlLight, Margin = new Padding(3, 4, 3, 0) });
            expand = () => { if (!open) { open = true; Display(); } };
            return body;
        }

        static TableLayoutPanel ToolGroup(TableLayoutPanel parent, string key) => ToolGroup(parent, key, out _);

        static Label LabelFor(string key)
        {
            var label = Caption();
            label.Text = Get(key);
            label.Tag = key == "EventHint" || key == "DisplayNote" ? key : key + "Tip";
            return label;
        }

        bool restoring;

        void SetDisplayChannels(int preferred)
        {
            if (displayChannels.Items.Count == 0 || (int)displayChannels.Items[0] != channels)
            {
                displayChannels.Items.Clear();
                displayChannels.Items.Add(channels);
                int step = channels == 1024 ? 512 : 1024;
                for (int n = (channels - 1) / step * step; n > 0; n -= step)
                    displayChannels.Items.Add(n);
                displayChannels.Enabled = displayChannels.Items.Count > 1;
            }
            displayChannels.SelectedIndex = Math.Max(0, displayChannels.Items.IndexOf(preferred));
        }

        void ApplyDisplay(SpectrogramSettings settings)
        {
            SetDisplayChannels(settings.DisplayChannels);
            palette.SelectedIndex = settings.Palette >= 0 && settings.Palette < palette.Items.Count ? settings.Palette : 0;
            aggregate.SelectedIndex = settings.Aggregation >= 0 && settings.Aggregation < aggregate.Items.Count ? settings.Aggregation : 0;
            gain.Value = Math.Max(gain.Minimum, Math.Min(gain.Maximum, settings.Gain));
            gamma.Value = Math.Max(gamma.Minimum, Math.Min(gamma.Maximum, settings.Gamma));
            clip.Value = Math.Max(clip.Minimum, Math.Min(clip.Maximum, settings.LimitCps));
            smoothing.Value = Math.Max(smoothing.Minimum, Math.Min(smoothing.Maximum, settings.Smoothing));
            relative.Checked = settings.RelativeTime;
            showCanvasTips.Checked = settings.ShowCanvasToolTips;
        }

        void ApplyPreferences()
        {
            restoring = true;
            try
            {
                var settings = SpectrogramSettings.Current;
                RestoreTracks();
                common.Checked = settings.SharedScale;
                graphsFromZero.Checked = settings.GraphsFromZero;
                ApplyDisplay(settings);
            }
            finally { restoring = false; }
        }

        void RememberPreferences(bool resetLastChannel = false)
        {
            var settings = SpectrogramSettings.Current;
            settings.SharedScale = common.Checked;
            settings.GraphsFromZero = graphsFromZero.Checked;
            settings.Palette = palette.SelectedIndex;
            settings.Aggregation = aggregate.SelectedIndex;
            settings.Gain = gain.Value;
            settings.Gamma = gamma.Value;
            settings.LimitCps = clip.Value;
            settings.Smoothing = smoothing.Value;
            settings.RelativeTime = relative.Checked;
            settings.ShowCanvasToolTips = showCanvasTips.Checked;

            // Update existing tabs without retaining them in the global config.
            // Hidden tabs render on activation, visible split views refresh now.
            if (DockPanel == null) return;
            foreach (var other in DockPanel.Documents.OfType<DocWaterfall>())
            {
                if (other == this || other.closed) continue;
                bool timeChanged = other.relative.Checked != settings.RelativeTime;
                other.ApplyPreferences();
                if (other.Visible && timeChanged) other.UpdateEvents();
                if (resetLastChannel && other.hideLast.Checked)
                    other.hideLast.Checked = false; // CheckedChanged requests a new frame.
                else if (other.Visible) other.RequestColors();
            }
        }

        void GraphShortcuts(TableLayoutPanel parent)
        {
            // The tool strip and graph menu remain the only owners of state.
            void AddTrack(string key)
            {
                var box = Check("Dock" + key);
                box.Name = "Dock" + key;
                box.AutoCheck = false;
                void Sync()
                {
                    box.Checked = selectedTracks.Contains(key);
                    box.Enabled = box.Checked || (selectedTracks.Count < TrackLimit && CanPlot(key));
                }
                box.Click += (s, e) => ToggleTrack(key);
                graphPicker.TextChanged += (s, e) => Sync();
                Sync();
                Tip(box, key + "Tip");
                ToolRow(parent, box);
            }
            AddTrack("Total");
            AddTrack("Band");
            var sumPlot = Check("DockSpectrum", spectrum.Checked);
            sumPlot.Name = "DockSpectrum";
            sumPlot.AutoCheck = false;
            sumPlot.Click += (s, e) => spectrum.PerformClick();
            spectrum.CheckedChanged += (s, e) => sumPlot.Checked = spectrum.Checked;
            Tip(sumPlot, "SpectrumTip");
            ToolRow(parent, sumPlot);
        }

        void BuildTools()
        {
            ApplyPreferences();
            // Last-channel visibility belongs to this tab. Only an explicit
            // display reset shows the last channel in all open documents.
            hideLast.Checked = true;
            Tools.ShowToolTips = Tools.Multiline = true;
            var page = Page("Select");
            var range = ToolGroup(page, "DockRange");
            ToolPair(range, LabeledValue("First", from), LabeledValue("Last", to), stackAt: 249);
            ToolRow(range, selectionSize);
            ToolPair(range, selectAllRows, create, stackAt: 249);
            var background = ToolGroup(page, "Background");
            var clear = ButtonFor("Clear");
            var external = ButtonFor("External");
            ToolPair(background, pin, clear, stackAt: 249);
            ToolPair(background, external, preview, stackAt: 249);
            ToolRow(background, bgStatus);
            ToolRow(background, qualityText);
            var compare = ToolGroup(page, "DockCompare");
            ToolRow(compare, AnalysisButton("AnalysisManual", CompareSelection));
            ToolRow(compare, AnalysisButton("AnalysisSelected", AnalyzeSelection));
            from.ValueChanged += (s, e) => { if (!syncing) SelectRows((long)from.Value - 1, Math.Max(Last, (long)from.Value - 1)); };
            to.ValueChanged += (s, e) => { if (!syncing) SelectRows(Math.Min(First, (long)to.Value - 1), (long)to.Value - 1); };
            selectAllRows.Click += (s, e) => SelectRows(0, count - 1);
            create.Click += (s, e) => ExportSelection();
            pin.Click += (s, e) => PinBackground();
            clear.Click += (s, e) => ClearBackground();
            external.Click += (s, e) => ReadBackground(false);
            preview.SelectedIndexChanged += (s, e) => { RefreshTools(); canvas.Invalidate(); };

            page = Page("Graphs");
            EventHandler displayChanged = (s, e) =>
            {
                if (restoring) return;
                RememberPreferences();
                RequestFrame();
            };
            var plots = ToolGroup(page, "DockGraphs");
            GraphShortcuts(plots);
            ToolRow(plots, graphPicker);
            graphPicker.Click += (s, e) => ShowGraphMenu();
            ToolPair(plots, common, graphsFromZero);
            EventHandler scaleChanged = (s, e) =>
            {
                if (restoring) return;
                RememberPreferences();
                canvas.Invalidate();
            };
            common.CheckedChanged += scaleChanged;
            graphsFromZero.CheckedChanged += scaleChanged;
            var band = ToolGroup(page, "DockBandRange");
            ToolPair(band, LabeledValue("DockFrom", bandStart), LabeledValue("DockTo", bandEnd));
            var apply = ButtonFor("Apply");
            var all = ButtonFor("FullBand");
            ToolPair(band, apply, all);
            apply.Click += (s, e) => ApplyBand();
            all.Click += (s, e) => SetBand(0, channels);
            var lines = ToolGroup(page, "DockLines");
            ToolPair(lines, LabelFor("DockSource"), lineSource, true);
            ToolPair(lines, setCaption, lineSet, true);
            ToolPair(lines, LabelFor("DockLine"), nuclideLine, true);
            ToolPair(lines, LabelFor("LineWidth"), lineWidth, true);
            lineSource.Enabled = lineSet.Enabled = nuclideLine.Enabled = lineWidth.Enabled = false;
            lineWidth.Increment = 1;
            nuclideLine.Format += (s, e) =>
            {
                if (e.ListItem is NuclideDefinition line)
                    e.Value = line.Name + "    " + line.Energy.ToString("0.######", Inv) + " " + Get("keV");
            };
            lineSource.SelectedIndexChanged += (s, e) => RefreshLines(false);
            lineSet.SelectedIndexChanged += (s, e) => { if (!updatingLines) RefreshLines(false); };
            // The library editor is modeless. Re-read the shared lists when the user returns.
            lineSource.DropDown += (s, e) => RefreshLines(true);
            lineSet.DropDown += (s, e) => RefreshLines(true);
            nuclideLine.DropDown += (s, e) => RefreshLines(true);
            nuclideLine.SelectedIndexChanged += (s, e) => CenterOnLine();
            lineWidth.ValueChanged += (s, e) => CenterOnLine();

            page = Page("Display");
            var map = ToolGroup(page, "DockMap");
            ToolPair(map, LabelFor("MapQuantity"), mapDisplay, true);
            ToolRow(map, mapWarning);
            mapWarning.Visible=false;
            ToolPair(map, LabelFor("Palette"), palette, true);
            paletteScale.Height = 2 * paletteScale.Font.Height;
            paletteScale.FontChanged += (s, e) => paletteScale.Height = 2 * paletteScale.Font.Height;
            paletteScale.Paint += PaintPaletteScale;
            ToolRow(map, paletteScale);
            UpdatePaletteScale();
            ToolPair(map, LabelFor("DisplayChannels"), displayChannels, true);
            ToolPair(map, LabelFor("Aggregate"), aggregate, true);
            var contrast = ToolGroup(page, "DockContrast");
            ToolPair(contrast, LabelFor("Gain"), gain, true);
            ToolRow(contrast, gainSlider);
            ToolPair(contrast, LabelFor("Gamma"), gamma, true);
            ToolRow(contrast, gammaSlider);
            ToolPair(contrast, LabelFor("Clip"), clip, true);
            smoothingValue.Text = smoothing.Value.ToString(Inv);
            ToolPair(contrast, LabelFor("Smooth"), smoothingValue, true);
            ToolRow(contrast, smoothing);
            LinkSlider(gainSlider, gain,
                p => Math.Round((decimal)Math.Pow(10, (p - 100) / 100.0), 1),
                x => 100 + (int)Math.Round(100 * Math.Log10((double)x)));
            LinkSlider(gammaSlider, gamma, p => p / 10m, x => (int)Math.Round(x * 10));
            ToolRow(contrast, resetDisplay);
            var display = ToolGroup(page, "Display");
            ToolRow(display, showCanvasTips);
            ToolRow(display, relative);
            ToolRow(display, hideLast);
            ToolRow(display, LabelFor("DisplayNote"));

            // Restore the tab as a single operation, without intermediate map requests.
            EventHandler colorsChanged = (s, e) =>
            {
                if (restoring) return;
                RememberPreferences();
                RequestColors();
            };
            mapDisplay.SelectedIndexChanged += (s,e) => { if (!restoring) { if (variability.Checked) variability.Checked=false; RequestFrame(); } };
            palette.SelectedIndexChanged += colorsChanged;
            palette.SelectedIndexChanged += (s, e) => { if (frame == null) UpdatePaletteScale(); };
            displayChannels.SelectedIndexChanged += (s, e) =>
            {
                if (restoring) return;
                // A fallback on a smaller grid must not overwrite the saved choice.
                SpectrogramSettings.Current.DisplayChannels = displayChannels.SelectedIndex > 0
                    ? (int)displayChannels.SelectedItem : 0;
                displayChanged(s, e);
            };
            aggregate.SelectedIndexChanged += displayChanged;
            foreach (var control in new[] { gain, gamma, clip })
                control.ValueChanged += colorsChanged;
            smoothing.ValueChanged += (s, e) =>
            {
                smoothingValue.Text = smoothing.Value.ToString(Inv);
                colorsChanged(s, e);
            };
            hideLast.CheckedChanged += (s, e) => { if (!restoring) RequestFrame(); };
            relative.CheckedChanged += (s, e) =>
            {
                if (restoring) return;
                RememberPreferences();
                UpdateEvents();
                UpdateCursorInfo(MapBounds());
                canvas.Invalidate();
            };
            showCanvasTips.CheckedChanged += (s, e) =>
            {
                if (!showCanvasTips.Checked) canvasTips.Active = false;
                if (!restoring) RememberPreferences();
            };
            resetDisplay.Click += (s, e) =>
            {
                restoring = true;
                try
                {
                    SpectrogramSettings.Current.DisplayChannels = 0;
                    SpectrogramSettings.Current.HideLastChannel = false;
                    hideLast.Checked = false;
                    ApplyDisplay(new SpectrogramSettings());
                    // Several slider positions round to 1.0 at the low end.
                    gainSlider.Value = 100;
                }
                finally { restoring = false; }
                RememberPreferences(resetLastChannel: true);
                UpdateEvents();
                RequestFrame();
            };

            page = Page("Events");
            var marks = ToolGroup(page, "DockJournal", out expandMarks);
            JournalSwitch(marks, true);
            ToolRow(marks, eventInfo);
            ToolRow(marks, events);
            var selected = ToolGroup(page, "DockEvent");
            ToolRow(selected, LabelFor("EventHint"));
            events.SelectedIndexChanged += (s, e) =>
            {
                var item = events.SelectedItem as EventItem;
                if (item != null) SelectRows(item.Start, item.End);
            };
            var zoom = ButtonFor("FitRows");
            zoom.Click += (s, e) => FitRows();
            ToolRow(selected, zoom);
            ToolRow(selected, AnalysisButton("DockNew", StartSearch));
            BuildAnalysis(page);
            SetupTips(clear, external, apply, all, zoom);
            foreach (TabPage tab in Tools.TabPages)
                AddAnalysisTips(tab);
            RefreshTools();
        }

        void UpdateOtherToolbars(Action<DocWaterfall> apply)
        {
            if (DockPanel == null) return;
            foreach (var other in DockPanel.Documents.OfType<DocWaterfall>())
                if (other != this && !other.closed) apply(other);
        }

        // Only explicit clicks change preferences. Scrolling pauses Follow locally,
        // and choosing a nuclide line can temporarily switch a single tab to keV.
        void ShareToggle(Func<DocWaterfall, ToolStripButton> button, Action<SpectrogramSettings, bool> save)
        {
            var item = button(this);
            item.Click += (s, e) =>
            {
                bool value = item.Checked;
                save(SpectrogramSettings.Current, value);
                UpdateOtherToolbars(other =>
                {
                    if (item == kev && other.calibration == null) return;
                    if (item == follow && IsImported(other.SourcePath)) return;
                    button(other).Checked = value;
                });
            };
        }

        static readonly string[] IntensityModes = { "LIN", "LOG", "POW" };

        void ChooseIntensityScale(string mode)
        {
            SpectrogramSettings.Current.IntensityScale = mode;
            SetIntensityScale(mode);
            UpdateOtherToolbars(other => other.SetIntensityScale(mode));
        }

        void SetIntensityScale(string mode)
        {
            if (scale.Text == mode) return;
            scale.Text = mode;
            RequestColors();
        }

        void BuildBar()
        {
            var settings = SpectrogramSettings.Current;
            bar.ShowItemToolTips = true;
            AddTool(cps, "Cps");
            cps.CheckedChanged += (s, e) => { cps.Text = Get(cps.Checked ? "Cps" : "Counts"); canvas.Invalidate(); };
            cps.Checked = settings.ShowCountRate;
            scale.Text = settings.IntensityScale;
            foreach (string mode in IntensityModes)
                SetItemTip(scale.DropDownItems.Add(mode, null, (s, e) => ChooseIntensityScale(mode)), mode + "Tip");
            scale.DropDown.ShowItemToolTips = true;
            AddTool(scale, "Scale");
            AddTool(kev, "Units");
            AddTool(gridMenu, "Grid", ShowGrids);
            kev.Enabled = false;
            kev.CheckedChanged += (s, e) => { UpdateAxisCaption(); UpdateBandFields(); UpdateCursorInfo(MapBounds()); canvas.Invalidate(); };

            bar.Items.Add(new ToolStripSeparator());
            AddTool(horizontalAxis, "Horizontal");
            AddTool(zoomXOut, "ZoomXOut", () => ZoomX(2, 0.5));
            AddTool(zoomXIn, "ZoomXIn", () => ZoomX(0.5, 0.5));
            AddTool(fitBand, "BandZoom", FitBand);
            AddTool(fitChannels, "FitX", FitChannels);
            UpdateAxisCaption();

            bar.Items.Add(new ToolStripSeparator());
            AddTool(new ToolStripLabel(Get("TimeAxis")), "TimeAxis");
            AddTool(zoomTimeOut, "ZoomTimeOut", () => ZoomTime(2, 0.5));
            AddTool(zoomTimeIn, "ZoomTimeIn", () => ZoomTime(0.5, 0.5));
            AddTool(fitSelection, "FitRows", FitRows);
            AddTool(allTime, "All", FitTime);
            AddTool(follow, "Follow");
            follow.Enabled = !IsImported(SourcePath);
            follow.Checked = follow.Enabled && settings.Follow;
            follow.CheckedChanged += (s, e) =>
            {
                if (!follow.Checked || count == 0) return;
                top = Math.Max(0, count - 1 - (bottom - top)); bottom = count - 1; RequestFrame();
            };

            bar.Items.Add(new ToolStripSeparator());
            AddTool(spectrum, "Spectrum");
            AddTool(graphs, "Graphs");
            spectrum.Checked = settings.ShowSpectrum;
            graphs.Checked = settings.ShowGraphs;
            ShareToggle(d => d.cps, (p, value) => p.ShowCountRate = value);
            ShareToggle(d => d.kev, (p, value) => p.UseEnergy = value);
            ShareToggle(d => d.follow, (p, value) => p.Follow = value);
            ShareToggle(d => d.spectrum, (p, value) => p.ShowSpectrum = value);
            ShareToggle(d => d.graphs, (p, value) => p.ShowGraphs = value);
            spectrum.CheckedChanged += (s, e) => RequestFrame();
            graphs.CheckedChanged += (s, e) => RequestFrame();
            bar.Items.Add(new ToolStripSeparator());
            AddTool(new ToolStripButton(Get("Screenshot"), Resources.screenshot)
                { DisplayStyle = ToolStripItemDisplayStyle.Image }, "Screenshot", () => SaveView(false));
            refresh.DisplayStyle = ToolStripItemDisplayStyle.Image;
            AddTool(refresh, "Refresh", () => ReadBackground(true));
            AddTool(stop, "Stop", () =>
            {
                verifying?.Cancel();
                exporting?.Cancel();
                indexing?.Cancel();
                render?.Cancel();
                sum?.Cancel();
                status.Text = Get("Cancelled");
                if (Selection == null) SelectionChanged?.Invoke();
            });
            bar.SizeChanged += (s, e) => FitBarCaptions();
            FitBarCaptions();
            UpdateBarState();
        }

        void AddTool(ToolStripItem item, string name, Action click = null)
        {
            item.Name = name;
            SetItemTip(item, name + "Tip");
            if (click != null) item.Click += (s, e) => click();
            bar.Items.Add(item);
        }

        static void DisposeMenuAfterClose(object sender, ToolStripDropDownClosedEventArgs e)
        {
            // WinForms still needs the window handle after Closed to restore
            // the drop-down owner. Dispose this one-shot menu on the next UI turn.
            var menu = (ContextMenuStrip)sender;
            menu.BeginInvoke(new Action(menu.Dispose));
        }

        async void ShowGrids()
        {
            if (indexing != null || reading || stamp == null || !stamp.V7) return;
            var source = stamp;
            using (var job = indexing = new System.Threading.CancellationTokenSource())
            {
                var token = job.Token;
                UpdateBarState();
                status.Text = Get("Reading");
                try
                {
                    var grids = await System.Threading.Tasks.Task.Run(() =>
                    {
                        using (var file = (AswfV7Reader)source.Open(token)) return file.Grids(token);
                    }, token);
                    if (closed || token.IsCancellationRequested || stamp != source) return;
                    var menu = new ContextMenuStrip();
                    menu.Closed += DisposeMenuAfterClose;
                    foreach (var grid in grids)
                    {
                        var scaleText = string.Join(", ", grid.Calibration.Select(x => x.ToString("R", CultureInfo.InvariantCulture)));
                        var item = new ToolStripMenuItem(Format("GridOption", grid.Id, grid.Channels, scaleText));
                        item.Click += (s, e) => SelectGrid(source, grid);
                        menu.Items.Add(item);
                    }
                    if (menu.Items.Count > 0) menu.Show(bar, gridMenu.Bounds.Left, gridMenu.Bounds.Bottom);
                    else menu.Dispose();
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { if (!closed) ShowError(ex); }
                finally
                {
                    indexing = null;
                    if (!closed && status.Text == Get("Reading")) status.Text = readyStatus ?? "";
                    UpdateBarState();
                }
            }
        }

        void SelectGrid(SourceStamp source, AswfV7Reader.Grid grid)
        {
            if (closed || stamp != source || reading) return;
            selectedGrid = grid;
            render?.Cancel();
            sum?.Cancel();
            CheckSource();
        }

        void UpdateAxisCaption()
        {
            horizontalAxis.Text = Get(kev.Checked ? "EnergyAxis" : "ChannelAxis");
            zoomXIn.AccessibleName = zoomXIn.ToolTipText = Format("ZoomXInTip", horizontalAxis.Text);
            zoomXOut.AccessibleName = zoomXOut.ToolTipText = Format("ZoomXOutTip", horizontalAxis.Text);
        }

        void FitBarCaptions()
        {
            // Keep the axis names and both zoom pairs visible before dropping secondary actions into overflow.
            bool compact = bar.Width < 64 * bar.Font.Height;
            var style = compact ? ToolStripItemDisplayStyle.Image : ToolStripItemDisplayStyle.ImageAndText;
            fitBand.DisplayStyle = fitChannels.DisplayStyle = fitSelection.DisplayStyle = style;
            stop.Text = Get(compact ? "StopShort" : "Stop");
            allTime.Text = Get(compact ? "AllShort" : "All");
        }

        void UpdateBarState()
        {
            if (closed) return;
            bool ready = count > 0;
            int end = Math.Min(ChannelLimit, right);
            SyncScroll(channelScroll, ready ? ChannelLimit : 0, left, end - left);
            SyncScroll(timeScroll, count, top, bottom - top + 1);
            PositionScrollBars();
            UpdateCursorInfo(MapBounds());
            zoomXIn.Enabled = ready && end - left > 1;
            zoomXOut.Enabled = fitChannels.Enabled = ready && (left != 0 || end < ChannelLimit);
            fitBand.Enabled = ready && bandLow < ChannelLimit &&
                (left != bandLow || end != Math.Min(ChannelLimit, bandHigh));
            zoomTimeIn.Enabled = ready && top < bottom;
            allTime.Enabled = ready;
            zoomTimeOut.Enabled = ready && (top != 0 || bottom < count - 1);
            fitSelection.Enabled = ready && (top != First || bottom != Last);
            stop.Enabled = verifying != null || exporting != null || indexing != null || render != null || sum != null;
        }

        void RefreshTools()
        {
            if (closed) return;
            UpdateBarState();
            ShowScope();
            syncing = true;
            try
            {
                selectionSize.Text = Format("DockSize", count == 0 ? 0 : Last - First + 1, count);
                from.Maximum = to.Maximum = Math.Max(1, count);
                from.Value = Math.Min(from.Maximum, First + 1);
                to.Value = Math.Min(to.Maximum, Last + 1);
                from.Enabled = to.Enabled = selectAllRows.Enabled = count > 0;
            }
            finally { syncing = false; }
            var data = Selection;
            SelectionChanged?.Invoke();
            pin.Enabled = data != null;
            create.Enabled = creatingSpectrum == null && data != null && !Overlap && calibration != null;
            refresh.Enabled = BackgroundPath != null;
            preview.Enabled = Background != null;
            bgStatus.Text = Background == null ? "" : BackgroundName + Environment.NewLine +
                (Overlap ? Get("Overlap") : Get(preview.SelectedIndex == 1 ? "Signed" : "Normalized"));
            bgStatus.ForeColor = Overlap ? Color.Firebrick : Color.SaddleBrown;
            string warnings = Warnings();
            qualityText.Text = error ?? (count == 0 ? "" : warnings.Length == 0 ? Get("Good") : warnings);
            qualityText.ForeColor = error != null || warnings.Length > 0 ? Color.Firebrick : Color.DarkGreen;
        }

        void RefreshLines(bool keepLine)
        {
            if (updatingLines) return;
            updatingLines = true;
            try
            {
                var manager = NuclideDefinitionManager.GetInstance();
                var selectedSet = lineSet.SelectedItem as NuclideSet;
                var selectedLine = keepLine ? nuclideLine.SelectedItem as NuclideDefinition : null;
                bool presets = lineSource.SelectedIndex == 0;
                lineSet.Visible = setCaption.Visible = presets;
                lineSet.Items.Clear();
                foreach (var set in manager.NuclideSets)
                {
                    if (set == null) continue;
                    int index = lineSet.Items.Add(set);
                    if (set.Id == selectedSet?.Id) lineSet.SelectedIndex = index;
                }
                if (lineSet.SelectedIndex < 0 && lineSet.Items.Count > 0) lineSet.SelectedIndex = 0;
                var current = lineSet.SelectedItem as NuclideSet;
                nuclideLine.Items.Clear();
                if (calibration != null)
                {
                    double low = calibration.ChannelToEnergy(0), high = calibration.ChannelToEnergy(channels - 1);
                    var lines = manager.NuclideDefinitions.Where(n => n != null && n.Visible && n.Energy > 0 &&
                        n.Energy >= low && n.Energy <= high &&
                        (!presets || (current != null && n.Sets != null && n.Sets.Contains(current.Id))));
                    foreach (var line in lines.OrderBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(n => n.Energy))
                        nuclideLine.Items.Add(line);
                }
                bool available = nuclideLine.Items.Count > 0;
                nuclideLine.Items.Insert(0, Get(available ? "PickLine" : "NoLines"));
                nuclideLine.SelectedIndex = selectedLine == null ? 0 : Math.Max(0, nuclideLine.Items.IndexOf(selectedLine));
                lineSource.Enabled = calibration != null;
                lineSet.Enabled = lineSource.Enabled && lineSet.Items.Count > 0;
                nuclideLine.Enabled = lineWidth.Enabled = available;
            }
            finally { updatingLines = false; }
        }

        void CenterOnLine()
        {
            if (updatingLines || calibration == null || !(nuclideLine.SelectedItem is NuclideDefinition line)) return;
            double half = (double)lineWidth.Value / 2;
            kev.Checked = true;
            if (!TrySetBand(line.Energy - half, line.Energy + half, true))
            {
                nuclideLine.SelectedIndex = 0;
                status.Text = Get("EmptyBand");
            }
        }

        void ApplyBand()
        {
            double a, b;
            if (double.TryParse(bandStart.Text, NumberStyles.Float, Inv, out a) &&
                double.TryParse(bandEnd.Text, NumberStyles.Float, Inv, out b) && TrySetBand(a, b, false)) return;
            status.Text = Get("BadBand");
        }

        bool TrySetBand(double a, double b, bool fromLine)
        {
            if (!(a < b) || double.IsInfinity(a) || double.IsInfinity(b)) return false;
            int lo = LowerBound(a), hi = LowerBound(b);
            if (lo >= hi) return false;
            SetBand(lo, hi, fromLine: fromLine);
            bandStart.Text = a.ToString("G15", Inv);
            bandEnd.Text = b.ToString("G15", Inv);
            return true;
        }

        double Axis(int channel) => kev.Checked && calibration != null ? calibration.ChannelToEnergy(channel) : channel;

        int LowerBound(double value)
        {
            int a = 0, b = channels;
            while (a < b)
            {
                int mid = (a + b) / 2;
                if (Axis(mid) < value) a = mid + 1;
                else b = mid;
            }
            return a;
        }

        void UpdateBandFields()
        {
            // Downward rounding preserves the same lower_bound on a subsequent Apply.
            bandStart.Text = (Math.Floor(Axis(bandLow) * 1000000) / 1000000).ToString("0.######", Inv);
            bandEnd.Text = (Math.Floor(Axis(bandHigh) * 1000000) / 1000000).ToString("0.######", Inv);
            kev.Text = Get(kev.Checked ? "keV" : "Ch");
        }

        void SetBand(int a, int b, bool reload = true, bool fromLine = false)
        {
            if (!fromLine && nuclideLine.SelectedIndex > 0) nuclideLine.SelectedIndex = 0;
            bandLow = a; bandHigh = b;
            UpdateBandFields();
            if (reload) RequestFrame();
        }

        sealed class EventItem
        {
            internal string Label;
            internal long Start, End;
            public override string ToString() => Label;
        }

        void UpdateEvents()
        {
            events.BeginUpdate();
            try
            {
                events.Items.Clear();
                if (frame == null) { eventInfo.Text = ""; return; }
                for (int i = 0, end; i < frame.Height; i = end)
                {
                    end = frame.EventEnd(i);
                    string code = frame.Data.Events[i];
                    if (code == null && i != 0) continue;
                    long a = frame.Row(i), b = frame.Row(end) - 1;
                    if (i > 0 && code == "WaterfallEventGap") a = frame.Row(i - 1);
                    string rows = (a + 1).ToString(Inv);
                    if (end > i + 1) rows += "–" + (b + 1).ToString(Inv);
                    string time = code == "WaterfallEventClock" ? "" : TimeLabel(i) + "   ";
                    events.Items.Add(new EventItem { Start = a, End = b,
                        Label = rows + "   " + time + Get(code ?? "Start") });
                }
                eventInfo.Text = Format("EventInfo", count, events.Items.Count);
                if (chooseInitialJournal && found == null && events.Items.Count > 0)
                    ShowJournal(false, true);
            }
            finally { events.EndUpdate(); }
        }

        internal bool CanExportGraphs => !closed && frame != null;
        internal void ExportGraphs() => SaveView(true);

        void SaveView(bool csv)
        {
            if (frame == null) return;
            using (var dialog = new SaveFileDialog { Filter = csv ? "CSV|*.csv" : "PNG|*.png",
                FileName = Path.GetFileNameWithoutExtension(SourcePath), RestoreDirectory = true })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK || frame == null) return;
                try
                {
                    string extension = csv ? ".csv" : ".png";
                    if (!string.Equals(Path.GetExtension(dialog.FileName), extension, StringComparison.OrdinalIgnoreCase))
                        throw new IOException(Format("ViewDestination", extension));
                    if (csv)
                    {
                        using (var writer = new StreamWriter(dialog.FileName))
                        {
                            writer.WriteLine("first_row,last_row,end_unix,band_cps,total_cps,temperature_C,dose_uSv_h,band_first_channel,band_end_exclusive,sampled");
                            var data = frame.Data;
                            for (int i = 0; i < frame.Height; i++)
                                writer.WriteLine(string.Format(Inv, "{0},{1},{2},{3:R},{4:R},{5:R},{6:R},{7},{8},{9}",
                                    frame.Row(i) + 1, frame.Row(i + 1), data.Times[i], data.Band[i], data.Rate[i],
                                    data.Temperature[i], data.Dose[i], frame.View.BandLow, frame.View.BandHigh, data.Sampled));
                        }
                    }
                    else using (var image = new Bitmap(canvas.Width, canvas.Height))
                    {
                        canvas.DrawToBitmap(image, canvas.ClientRectangle);
                        image.Save(dialog.FileName, System.Drawing.Imaging.ImageFormat.Png);
                    }
                }
                catch (Exception ex) { ShowError(ex); }
            }
        }
    }
}
