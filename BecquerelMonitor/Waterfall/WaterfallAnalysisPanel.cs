using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static BecquerelMonitor.WaterfallText;
using Hit = BecquerelMonitor.WaterfallSearch.Hit;

namespace BecquerelMonitor
{
    internal sealed partial class DocWaterfall
    {
        TabPage analysisPage, eventPage;
        TableLayoutPanel marksTable, hitsTable, referenceTable;
        readonly Panel card = new Panel { Dock = DockStyle.Fill };
        readonly ComboBox searchScope = Options("AnalysisWhole", "AnalysisSelection");
        readonly ComboBox filterHits = Options("AnalysisAny", "AnalysisCounts", "AnalysisShift", "SpectrumShift");
        readonly ComboBox mapMode = Options("MapStandard", "MapDelta", "MapSdu", "MapRate", "MapRelative", "MapPearson", "MapPositive", "MapPoisson", "MapShape", "MapBackground", "MapCorrected", "MapRaw");
        readonly ComboBox plotMode = Options("AnalysisSample", "Overlay", "Subtract");
        readonly CheckBox includeBand = Check("AnalysisBand"), variability = Check("AnalysisVariability");
        readonly CheckBox alignReference = Check("AnalysisAlign");
        readonly Label searchSummary = Caption(), resultSummary = Caption(), reviewTitle = Caption(),
            reviewValue = Caption(), referenceInfo = Caption(), lineInfo = Caption(), pickInfo = Caption();
        readonly Button latestRow=ButtonFor("StudyLatest");
        readonly Button lineHistory = ButtonFor("AnalysisHistory");
        readonly Button findButton = ButtonFor("FindChanges"), newSearch = ButtonFor("AnalysisNew"),
            peakDetail = ButtonFor("ShiftOpenPeak"), detail = ButtonFor("AnalysisReview"), openPair = ButtonFor("AnalysisOpen"),
            before = ButtonFor("AnalysisBefore"), both = ButtonFor("AnalysisBoth"), after = ButtonFor("AnalysisAfter"),
            nextHit = ButtonFor("AnalysisNext"), prevHit = ButtonFor("AnalysisPrev"), backHit = ButtonFor("AnalysisBack");
        readonly ProgressBar searchProgress = new ProgressBar { Height = 14, Visible = false };
        readonly NumericUpDown pickFirst = Number(), pickLast = Number();
        readonly ComboBox regimes = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        readonly Button goRegime = ButtonFor("AnalysisGoRegime");
        readonly ListBox hitList = new ListBox { Height = 245, IntegralHeight = false, HorizontalScrollbar = false };
        readonly ListView linesView = new ListView { View = System.Windows.Forms.View.Details, FullRowSelect = true,
            HideSelection = false, MultiSelect = false, Height = 165, HeaderStyle = ColumnHeaderStyle.Nonclickable };

        static Button AnalysisButton(string key, Action run)
        {
            var button = ButtonFor(key);
            button.Name = key;
            button.AutoSize = false;
            button.Height = button.Font.Height + 14;
            button.Click += (s, e) => run();
            return button;
        }

        static TableLayoutPanel Section(int columns = 2)
        {
            var table = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = columns };
            for (int i = 0; i < columns; i++) table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / columns));
            return table;
        }

        static TableLayoutPanel Actions(params Control[] controls)
        {
            var table = Section(controls.Length);
            table.RowCount = 1;
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            for (int i = 0; i < controls.Length; i++)
            {
                if (controls[i] is Button button)
                {
                    button.AutoSize = false;
                    button.Height = button.Font.Height + 14;
                }
                controls[i].Dock = DockStyle.Fill;
                table.Controls.Add(controls[i], i, 0);
            }
            return table;
        }

        void AddAnalysisTips(Control parent)
        {
            // Nested fields now receive disabled-control mouse messages here.
            if (parent is TableLayoutPanel && parent.Parent is TableLayoutPanel)
            {
                parent.MouseMove += (s, e) =>
                {
                    var target = parent.GetChildAtPoint(e.Location, GetChildAtPointSkip.Invisible);
                    string text = target != null && !target.Enabled ? tips.GetToolTip(target) : "";
                    if (tips.GetToolTip(parent) != text) tips.SetToolTip(parent, text);
                };
                parent.MouseLeave += (s, e) => tips.SetToolTip(parent, "");
            }
            foreach (Control child in parent.Controls)
            {
                if (child is Label && child.Tag is string key) Tip(child, key);
                if (string.IsNullOrEmpty(tips.GetToolTip(child)) || tips.GetToolTip(child).EndsWith("Tip", StringComparison.Ordinal))
                    Tip(child, "AnalysisPageTip");
                if (!(child is NumericUpDown)) AddAnalysisTips(child);
            }
        }

        bool chooseInitialJournal = true;
        Button additionalFilters, supportingWindows, returnSelection;

        void UpdateJournalActions()
        {
            // Keep filters available when they hide every matching event.
            filterHits.Enabled = additionalFilters.Enabled = found != null && found.EventCount > 0;
            var selected = hitList.SelectedItem as HitItem;
            detail.Enabled = supportingWindows.Enabled = selected != null;
            peakDetail.Enabled = selected?.Hit.ShiftSource != null;
            returnSelection.Enabled = savedReview != null;
        }

        void JournalSwitch(TableLayoutPanel parent, bool marks)
        {
            Button Mode(string key, bool showMarks)
            {
                var button = AnalysisButton(key, () =>
                {
                    if (marks != showMarks) ShowJournal(false, showMarks);
                });
                if (marks == showMarks)
                {
                    button.FlatStyle = FlatStyle.Flat;
                    button.UseVisualStyleBackColor = false;
                    button.BackColor = button.FlatAppearance.MouseDownBackColor =
                        button.FlatAppearance.MouseOverBackColor = SystemColors.Highlight;
                    button.ForeColor = SystemColors.HighlightText;
                    button.FlatAppearance.BorderColor = SystemColors.Highlight;
                }
                return button;
            }
            ToolPair(parent, Mode("DockFound", false), Mode("DockMarks", true));
        }

        void StartSearch()
        {
            expandSearch();
            Tools.SelectedTab = analysisPage;
            findButton.Focus();
        }

        void OpenDriftCorrection()
        {
            using (var dialog = CreateDriftPreview())
            {
                if (dialog == null) MessageBox.Show(this, Get("GainInput"), Get("DriftCorrection"));
                else dialog.ShowDialog(this);
            }
        }

        DriftPreview CreateDriftPreview()
        {
            var source = stamp;
            bool Current()
            {
                var data = Acquisition?.ActiveResultData;
                return !closed && !Saving && verifying == null && indexing == null &&
                    source != null && stamp == source && source.Source == SourcePath &&
                    source.V7 && source.Imported == null && !source.Incomplete &&
                    source.Rows > 0 && source.Rows <= 200000 && source.Grid?.Id == 0 &&
                    !source.SnapshotLost && !RecordingNow &&
                    data?.MeasurementController.Waterfall.Busy != true &&
                    data?.ResultDataStatus.NeedsDeviceStop != true;
            }

            if (!Current()) return null;
            var dialog = new DriftPreview(source.Source, Current, First, Last, source.Rows);
            // Called off the UI thread with the archive locked for reading.
            dialog.ValidateSnapshot = token =>
            {
                if (!source.Same(SourceStamp.Read(source.Source)) || !source.Unchanged)
                    throw new DriftArchiveException("Changed");
                using (var reader = source.OpenForExport(token))
                    if (reader.Count != source.Rows)
                        throw new DriftArchiveException("Changed");
            };
            return dialog;
        }

        void BuildAnalysis(TableLayoutPanel marks)
        {
            marksTable = marks;
            eventPage = (TabPage)marks.Parent;
            hitsTable = Section();
            marksTable.Visible = false;
            eventPage.Controls.Add(hitsTable);
            SetUpJournal();
            var journal = ToolGroup(hitsTable, "DockJournal", out expandJournal);
            JournalSwitch(journal, false);
            ToolPair(journal, LabelFor("DockFilter"), filterHits, true);
            additionalFilters = AnalysisButton("StudyFilter", FilterJournal);
            ToolRow(journal, additionalFilters);
            ToolRow(journal, resultSummary);
            resultSummary.Text = Get("AnalysisIdle");
            ToolRow(journal, hitList);
            var selected = ToolGroup(hitsTable, "DockEvent", out expandSelected);
            hitPreview.BorderStyle = BorderStyle.FixedSingle;
            hitPreview.Padding = new Padding(5);
            ToolRow(selected, hitPreview);
            supportingWindows = AnalysisButton("StudyWindows", ShowWindows);
            returnSelection = AnalysisButton("AnalysisReturn", ReturnToSelection);
            ToolPair(selected, detail, supportingWindows);
            ToolPair(selected, peakDetail, returnSelection);
            ToolRow(selected, newSearch);
            UpdateJournalActions();
            peakDetail.Click += (s,e) =>
            {
                if (!(hitList.SelectedItem is HitItem item) || item.Hit.ShiftSource == null) return;
                PreviewPeak(item.Hit);
                ShowJournal(true);
                FocusHit();
                backHit.Focus();
            };
            newSearch.Text = Get("DockNew");
            newSearch.Click += (s,e) => StartSearch();
            detail.Click += (s,e) => ShowHit();
            hitList.SelectedIndexChanged += (s,e) =>
            {
                UpdateJournalActions();
                if (!updatingReview && hitList.SelectedItem is HitItem item)
                {
                    DescribeSelection(item.Hit);
                    PreviewHit(item.Hit, false);
                }
            };
            hitList.DoubleClick += (s,e) => ShowHit();
            hitList.KeyDown += (s,e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; ShowHit(); }
                else if (e.KeyCode == Keys.Escape && returnSelection.Enabled) { e.SuppressKeyPress = true; ReturnToSelection(); }
            };
            filterHits.SelectedIndexChanged += (s,e) => { if (!updatingReview) FillHits(); };
            BuildReviewCard();
            var page = Page("Analysis");
            analysisPage = (TabPage)page.Parent;
            var search = ToolGroup(page, "DockSearch", out expandSearch);
            findButton.BackColor = Color.LightBlue;
            findButton.UseVisualStyleBackColor = false;
            // Keep Cancel and the progress bar accessible until the search
            // restores the idle caption, even when switching between tabs.
            var searchToggle = page.Controls["DockSearch"];
            findButton.TextChanged += (s,e) =>
            {
                bool running = findButton.Text == Get("CancelAnalysis");
                if (running) expandSearch();
                searchToggle.Enabled = !running;
            };
            ToolRow(search, findButton);
            ToolRow(search, searchProgress);
            ToolPair(search, LabelFor("DockScope"), searchScope, true);
            ToolPair(search, LabelFor("StudyWhat"), searchKind, true);
            ToolPair(search, LabelFor("StudyMode"), studyModel, true);
            ToolRow(search, includeBand);
            ToolRow(search, AnalysisButton("DockSettings", ConfigureStudy));
            ToolRow(search, scopeInfo);

            var results = ToolGroup(page, "DockResults");
            searchSummary.BorderStyle = BorderStyle.FixedSingle;
            searchSummary.Padding = new Padding(5);
            ToolRow(results, searchSummary);
            searchSummary.TextChanged += (s,e) => searchSummary.Visible = searchSummary.Text.Length != 0;
            searchSummary.Visible = false;
            var links = Section();
            ToolPair(links, AnalysisButton("DockJournal", () => { ShowJournal(false); Tools.SelectedTab = eventPage; }),
                AnalysisButton("DockStability", ShowStability));
            ToolRow(results, links);
            ToolRow(results, AnalysisButton("DriftCorrection", OpenDriftCorrection));
            ToolRow(results, AnalysisButton("AnalysisManual", CompareSelection));

            var segments = ToolGroup(page, "DockSegments");
            var navigation = Section();
            ToolRow(navigation, regimes);
            ToolRow(navigation, goRegime);
            ToolRow(segments, navigation);
            ToolRow(segments, variability);
            ToolRow(segments, LabelFor("AnalysisVariabilityHint"));

            // The search owns archiveTools.Visible. Keep this container outside
            // collapsible bodies so toggling a section cannot hide other actions.
            archiveTools.Visible = links.Visible = navigation.Visible = false;
            ToolRow(page, archiveTools);
            var more = ToolGroup(archiveTools, "DockMore", out _, false);
            ToolPair(more, AnalysisButton("StudyReview", ShowAudit), AnalysisButton("StudyMethods", ShowResearch));
            ToolPair(more, AnalysisButton("StudyExternal", ShowExternal), AnalysisButton("StudyReport", ExportStudy));
            void SyncArchive(object sender, EventArgs e)
            {
                if (analysisPage.Visible) links.Visible = navigation.Visible = archiveTools.Visible;
            }
            archiveTools.VisibleChanged += SyncArchive;
            analysisPage.VisibleChanged += SyncArchive;
            goRegime.Enabled = regimes.Enabled = false;
            goRegime.Click += (s,e) =>
            {
                if (found == null || regimes.SelectedIndex < 0) return;
                var part = found.Regimes[regimes.SelectedIndex];
                SaveReview();
                SelectRows(part.First, part.Last);
                FitRows();
                searchScope.SelectedIndex = 1;
            };
            findButton.Click += (s,e) => FindChanges();
            variability.CheckedChanged += (s,e) =>
            {
                if (updatingReview) return;
                if (variability.Checked) spectrum.Checked = true;
                RequestFrame();
            };
            searchSummary.Text = "";
            resultSummary.Text = Get("AnalysisIdle");
            void Stale(object s, EventArgs e)
            {
                ShowScope();
                if (found != null) searchSummary.Text = Get("PreviousAnalysis");
            }
            includeBand.CheckedChanged += Stale;
            searchKind.SelectedIndexChanged += Stale;
            studyModel.SelectedIndexChanged += Stale;
            LoadSearchPreferences();
            SearchPreferencesChanged += LoadSearchPreferences;
            studyModel.SelectionChangeCommitted += (sender, e) =>
            {
                int model = studyModel.SelectedIndex;
                if (model == 0 && RecordingNow)
                {
                    studyModel.SelectedIndex = 4;
                    return;
                }
                if (model < 0 || model == SearchDefaults.Model) return;
                var next = SearchDefaults.Copy();
                next.Model = model;
                SaveSearchPreferences(next);
            };
            searchScope.SelectedIndexChanged += Stale;
            Tools.SelectedIndexChanged += (s,e) =>
            {
                if (Tools.SelectedTab == analysisPage) ShowScope();
                if (Tools.SelectedTab != eventPage && pickingReference) CancelPicking();
            };
        }

        void FillHits()
        {
            if (found == null) return;
            updatingReview = true;
            hitList.BeginUpdate();
            try
            {
                ShiftOption(filterHits,found.Settings.Model==0);
                hitList.Items.Clear();
                foreach (var hit in found.Hits.Concat(found.Rises).Concat(found.Shifts).OrderBy(h => h.First))
                    if ((filterHits.SelectedIndex == 0 || filterHits.SelectedIndex == 1 && !hit.Drift && !hit.ShiftOnly ||
                        filterHits.SelectedIndex == 2 && hit.Drift || filterHits.SelectedIndex == 3 && hit.SpectrumShift) &&
                        (hitFilter == null || hitFilter(hit)))
                        hitList.Items.Add(DescribeHit(hit));
            }
            finally { hitList.EndUpdate(); updatingReview = false; }
            hitPreview.Text = "";
            UpdateJournalActions();
            if (hitList.Items.Count > 0)
            {
                resultSummary.Text = Format("FlowFound",hitList.Items.Count,found.EventCount) + " · " + ModelName(found.Settings.Model);
                if (found.Settings.Model == 0 && (found.Overview?.Limited == true || found.Overview?.Available == false))
                    resultSummary.Text += Environment.NewLine + ArchiveWindowNote(found, null);
                if(found.Settings.Model!=0) resultSummary.Text+=Environment.NewLine+Get("ShiftUnavailable");
                else if(!found.ShiftCompared) resultSummary.Text+=Environment.NewLine+Get("ShiftNoComparison");
                if (found.Limited) resultSummary.Text += Environment.NewLine + Get("StudyPartial");
                if (found.InitialUnstable) resultSummary.Text += Environment.NewLine + Get("StudyUnstable");
                hitList.SelectedIndex = 0;
            }
            else
            {
                StopComparison();
                string summary = searchSummary.Text;
                if (found.Settings.Model == 0 && !summary.Contains(Get("StudyArchiveWindow")))
                    summary += Environment.NewLine + ArchiveWindowNote(found, null);
                if(found.Settings.Model!=0 && !summary.Contains(Get("ShiftUnavailable")))
                    summary+=Environment.NewLine+Get("ShiftUnavailable");
                resultSummary.Text = summary + Environment.NewLine +
                    Get(found.EventCount > 0 ? "AnalysisFiltered" : found.Valid == 0 ? "AnalysisIncomplete" : "AnalysisNone");
                RequestFrame();
            }
        }

        readonly Panel riseDetails = new Panel { AutoScroll = true, Dock = DockStyle.Fill, Visible = false };
        readonly WaterfallCpsChart riseChart = new WaterfallCpsChart { Height = 162 };
        readonly Label riseRows = Caption(), riseStep = Caption(), windowDetails = Caption(), brief = Caption();
        readonly Button detailsToggle = ButtonFor("ReviewExpand");
        readonly Label[] values = { Caption(), Caption(), Caption() };
        readonly Label[] riseValues = { Caption(), Caption(), Caption() };

        TableLayoutPanel Metrics(Label[] labels, string reference)
        {
            var group = Section(3);
            group.BackColor = SystemColors.Window;
            group.Padding = new Padding(6, 8, 6, 8);
            string[] keys = { "ReviewDelta", "AnalysisSample", reference };
            for (int i = 0; i < keys.Length; i++)
            {
                var title = LabelFor(keys[i]);
                title.TextAlign = ContentAlignment.MiddleCenter;
                title.Dock = DockStyle.Fill;
                title.Margin = new Padding(1);
                group.Controls.Add(title, i, 0);
                var value = labels[i];
                value.Font = new Font(Font.FontFamily, Font.Size * 1.35f, FontStyle.Bold);
                value.TextAlign = ContentAlignment.MiddleCenter;
                value.Dock = DockStyle.Fill;
                if (i == 0 && !SystemInformation.HighContrast) value.ForeColor = Color.FromArgb(0, 93, 114);
                group.Controls.Add(value, i, 1);
            }
            return group;
        }

        static void ShowRates(Label[] labels, double sample, double reference)
        {
            labels[0].Text = RateChange(sample, reference);
            labels[1].Text = sample.ToString(sample >= 1 ? "F2" : "G4", Inv);
            labels[2].Text = reference.ToString(reference >= 1 ? "F2" : "G4", Inv);
        }

        void ExpandReview(bool expand)
        {
            windowDetails.Visible = expand && windowDetails.Text.Length > 0;
            reviewValue.Visible = findingSummary.Visible = expand;
            detailsToggle.Text = Get(expand ? "ReviewCollapse" : "ReviewExpand");
        }

        void BuildReviewCard()
        {
            card.Visible = false;
            eventPage.Controls.Add(card);
            var head = Section();
            var footer = Actions(showEvidence, saveEvent);
            showEvidence.Click += (s,e) => ShowHypotheses();
            footer.Dock = DockStyle.Bottom;
            reviewTitle.Font = new Font(Font, FontStyle.Bold);
            var trend = Section();
            trend.Padding = new Padding(6);
            riseDetails.Controls.Add(trend);
            Line(trend, riseStep);
            Line(trend, Metrics(riseValues, "ReviewPrior"));
            Line(trend, riseChart);
            Line(trend, riseRows);
            Line(trend, LabelFor("CpsRiseHint"));
            card.Controls.Add(riseDetails);
            card.Controls.Add(reviewPages);
            card.Controls.Add(head);
            card.Controls.Add(footer);
            Line(head, Actions(backHit, prevHit, nextHit));
            Line(head, reviewTitle);
            Line(head, latestRow);
            latestRow.Visible=false;
            latestRow.Click+=(s,e)=>
            {
                ReturnToSelection();
                follow.Checked=true;
                if(count>0) SelectRows(count-1,count-1,false);
            };
            prevHit.Click += (s,e) => MoveHit(-1);
            nextHit.Click += (s,e) => MoveHit(1);
            backHit.Click += (s,e) => LeaveHit();
            saveEvent.Click += (s,e) => ExportStudy();
            saveEvent.BackColor = Color.LightBlue;
            saveEvent.UseVisualStyleBackColor = false;

            TableLayoutPanel ReviewPage(string key)
            {
                var tab = new TabPage(Get(key)) { AutoScroll = true, Padding = new Padding(3), BackColor = SystemColors.Control };
                var table = Section();
                tab.Controls.Add(table);
                reviewPages.TabPages.Add(tab);
                return table;
            }

            var result = ReviewPage("FlowResult");
            var body = ReviewPage("FlowReference");
            var extra = ReviewPage("FlowMore");
            Line(result, brief);
            Line(result, Metrics(values, "ReviewExpected"));
            Line(result, detailsToggle);
            foreach (Label label in new[] { windowDetails, reviewValue, findingSummary })
            {
                label.BackColor = SystemColors.Window;
                label.Padding = new Padding(7);
                Line(result, label);
            }
            detailsToggle.Click += (s,e) => ExpandReview(!reviewValue.Visible);
            ExpandReview(false);
            Line(result, concludeBand);
            concludeBand.Click += (s,e) => ConcludeBand();
            Line(result, referenceSummary);
            Line(result, correctionSummary);
            Line(result, openScale);
            openScale.Click += (s,e) => reviewPages.SelectedIndex = 1;
            Line(result, lineTitle);
            Line(result, linesView);
            Line(result, lineInfo);
            Line(result, LabelFor("FlowPlot"), plotMode);
            Line(result, reviewNuclide, lineHistory);
            reviewNuclide.Click += (s,e) => SelectCompanions();
            Line(result, libraryHint);

            Line(body, samplePeriod);
            Line(body, LabelFor("FlowBackground"));
            Line(body, Actions(before, both, after));
            Line(body, referenceInfo);
            Line(body, AnalysisButton("AnalysisPick", PickReference), AnalysisButton("AnalysisFit", FitComparison));
            referenceTable = Section();
            Line(referenceTable, pickInfo);
            Line(referenceTable, pickFirst, pickLast);
            Line(referenceTable, AnalysisButton("AnalysisApply", ApplyReference), AnalysisButton("AnalysisAbort", CancelPicking));
            referenceTable.Visible = false;
            Line(body, referenceTable);
            before.Click += (s,e) => ChangeReference(0);
            both.Click += (s,e) => ChangeReference(1);
            after.Click += (s,e) => ChangeReference(2);
            Line(body, AnalysisButton("StudySidesAction", CompareNeighbors));
            Line(body, alignReference);
            Line(body, correctionDetails);
            Line(body, scaleLine);
            Line(body, AnalysisButton("StudyScales", ShowCalibration), AnalysisButton("AnalysisStability", ShowStability));
            Line(body, AnalysisButton("DriftCorrection", OpenDriftCorrection));
            Line(body, AnalysisButton("FlowControlPeaks", ShowPeaks));

            Line(extra, LabelFor("FlowMap"), mapMode);
            Line(extra, AnalysisButton("AnalysisLibrary", AddLibraryLine), AnalysisButton("FitX", FitChannels));
            Line(extra, LabelFor("AnalysisLineHint"));
            Line(extra, AnalysisButton("AnalysisDetails", ShowCalculations), openPair);
            Line(extra, LabelFor("FlowTransfer"));
            Line(extra, AnalysisButton("StudySample", () => TransferStudy(1)), AnalysisButton("StudyNet", () => TransferStudy(2)));
            Line(extra, AnalysisButton("StudyFsa", () => TransferStudy(3)), AnalysisButton("AnalysisReturn", ReturnToSelection));
            reviewPages.SelectedIndexChanged += (s,e) =>
            {
                if (reviewPages.SelectedIndex != 1 && pickingReference) CancelPicking();
            };
            mapDisplay.SelectedIndexChanged += (s,e) =>
            {
                if (updatingReview || choice == null) return;
                choice.Layer = mapDisplay.SelectedIndex;
                updatingReview = true;
                mapMode.SelectedIndex = choice.Layer;
                updatingReview = false;
            };
            mapMode.SelectedIndexChanged += (s,e) =>
            {
                if (updatingReview || choice == null) return;
                choice.Layer = mapMode.SelectedIndex;
                mapDisplay.SelectedIndex = choice.Layer;
                if (variability.Checked) variability.Checked = false;
                else RequestFrame();
            };
            plotMode.SelectedIndexChanged += (s,e) =>
            {
                if (updatingReview || choice == null) return;
                choice.Plot = plotMode.SelectedIndex;
                spectrum.Checked = true;
                if (variability.Checked) variability.Checked = false;
                canvas.Invalidate();
            };
            alignReference.CheckedChanged += (s,e) =>
            {
                if (updatingReview || choice == null) return;
                choice.Align = alignReference.Checked;
                SetReference();
            };
            lineHistory.Click += (s,e) => ShowHistory();
            foreach (var key in new[] { "AnalysisEnergy", "FlowName", "AnalysisSample", "Background", "AnalysisPercent" })
                linesView.Columns.Add(Get(key), 60, key == "FlowName" ? HorizontalAlignment.Left : HorizontalAlignment.Right);
            linesView.ShowItemToolTips = true;
            linesView.Resize += (s,e) =>
            {
                int w = Math.Max(225, linesView.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 3);
                int normal = w / 5;
                int small = w / 6;
                int referenceWidth = Math.Max(normal, Math.Min(w * 27 / 100,
                    TextRenderer.MeasureText(linesView.Columns[3].Text, linesView.Font).Width + 18));
                int[] widths = { small, w - normal - referenceWidth - 2*small, normal, referenceWidth, small };
                for (int i=0; i<widths.Length; i++) linesView.Columns[i].Width = widths[i];
            };
            linesView.SelectedIndexChanged += (s,e) =>
            {
                if (!updatingReview && linesView.SelectedIndices.Count != 0) FocusLine(linesView.SelectedIndices[0]);
            };
            openPair.Click += (s,e) => SetReference(true);
            void AttachEscape(Control parent)
            {
                parent.KeyDown += (s,e) =>
                {
                    if (e.KeyCode != Keys.Escape || parent is ComboBox box && box.DroppedDown) return;
                    e.SuppressKeyPress = true;
                    LeaveHit();
                };
                foreach (Control child in parent.Controls) AttachEscape(child);
            }
            AttachEscape(card);
        }

        void ShowJournal(bool review, bool marks = false)
        {
            chooseInitialJournal = false;
            UpdateJournalActions();
            CancelPicking();
            if (marks) expandMarks();
            else if (!review) { expandJournal(); expandSelected(); }
            marksTable.Visible = marks;
            hitsTable.Visible = !marks && !review;
            card.Visible = review;
            eventPage.AutoScroll = !review;
            if (review)
            {
                reviewPages.SelectedIndex = 0;
                card.BringToFront();
            }
        }

        void MoveHit(int delta)
        {
            int index = hitList.SelectedIndex + delta;
            if (index < 0 || index >= hitList.Items.Count) return;
            reviewPages.SelectedIndex = 0;
            hitList.SelectedIndex = index;
            FocusHit();
        }

        void PreviewPeak(Hit episode)
        {
            // Reopen the measured pair, even after the user tried a custom background.
            var peak = episode.ShiftSource;
            choices.Remove(peak);
            PreviewHit(peak, false);
        }

        void ShowHit()
        {
            if (!(hitList.SelectedItem is HitItem item)) return;
            if (activeHit != item.Hit) PreviewHit(item.Hit, false);
            ShowJournal(true);
            FocusHit();
            backHit.Focus();
        }

        void LeaveHit()
        {
            if (pickingReference) { CancelPicking(); return; }
            if (manualReview) { ReturnToSelection(); return; }
            ShowJournal(false);
            allTime.Checked = true;
            top = 0; bottom = count - 1;
            left = 0; right = channels;
            Navigate();
            hitList.Focus();
        }

        void AnalyzeSelection()
        {
            searchScope.SelectedIndex = 1;
            StartSearch();
        }

        void DragReference(long row)
        {
            pickFirst.Value = Math.Min(anchorRow, row) + 1;
            pickLast.Value = Math.Max(anchorRow, row) + 1;
            canvas.Invalidate();
        }

        void PickReference()
        {
            if (activeHit == null) return;
            pickingReference = true;
            referenceTable.Visible = true;
            pickFirst.Maximum = pickLast.Maximum = count;
            pickFirst.Value = (analysisRanges?.FirstOrDefault()?.First ?? First) + 1;
            pickLast.Value = (analysisRanges?.FirstOrDefault()?.Last ?? Last) + 1;
            pickInfo.Text = Get("AnalysisPickHint");
            pickFirst.Focus();
        }

        void CancelPicking()
        {
            pickingReference = false;
            referenceTable.Visible = false;
            canvas.Invalidate();
        }

        void ApplyReference()
        {
            long a = (long)pickFirst.Value - 1, b = (long)pickLast.Value - 1;
            if (a > b || a <= Last && b >= First || RecordingNow && b >= First ||
                found?.Busy(a,b) == true)
            {
                pickInfo.Text = Get("AnalysisBusyRange");
                return;
            }
            choice.Custom = new Interval(a, b);
            ChangeReference(3);
        }

        void ChangeReference(int index)
        {
            CancelPicking();
            choice.Reference = index;
            SetReference();
        }

        void FitComparison()
        {
            if (analysisRanges == null) return;
            allTime.Checked = false;
            top = Math.Min(First, analysisRanges.Min(r => r.First));
            bottom = Math.Max(Last, analysisRanges.Max(r => r.Last));
            Navigate();
        }

        string RangeText() => string.Join(" + ", analysisRanges.Select(r => r.ToString()));

        static string NumberText(double value) => double.IsNaN(value) ? "—" : value.ToString("G4", Inv);

        void UpdateReview(string issue)
        {
            if (activeHit == null) return;
            updatingReview = true;
            try
            {
                var h = activeHit;
                latestRow.Visible=RecordingNow;
                backHit.Text = Get(manualReview ? "AnalysisBackManual" : "AnalysisBack");
                prevHit.Enabled = !manualReview && hitList.SelectedIndex > 0;
                nextHit.Enabled = !manualReview && hitList.SelectedIndex + 1 < hitList.Items.Count;
                reviewTitle.Text = (manualReview ? Format("AnalysisRows", First + 1, Last + 1) : EventTime(h)) +
                    (manualReview ? "" : "   ·   " + (hitList.SelectedIndex + 1).ToString(Inv) + " / " + hitList.Items.Count.ToString(Inv));
                if (!manualReview) reviewTitle.Text += "   ·   " + ExposureText(h.Exposure);
                bool rise = h.StepHours > 0;
                reviewPages.Visible = !rise;
                riseDetails.Visible = rise;
                showEvidence.Parent.Visible = !rise;
                if (rise)
                {
                    riseStep.Text = Format("ReviewRise", h.StepHours) + (h.SpectrumShift ? " · " + ShiftText(h) : "");
                    ShowRates(riseValues, h.Observed/h.Exposure, h.ReferenceCounts/h.ReferenceSeconds);
                    riseChart.Bind(found, h);
                    riseRows.Text = Format("CpsRiseRows", RowSpan(h.First,h.Last), RowSpan(h.SearchLeft,h.First-1), h.Restarts);
                    return;
                }
                windowDetails.Text = manualReview || h.ShiftOnly ? "" : ArchiveWindowDetails(found, h);
                detailsToggle.Visible = comparison != null;
                values[0].Parent.Visible = !manualReview && h.Exposure > 0;
                if (!manualReview && h.Exposure > 0)
                {
                    if(h.Shape && !(h.ReferenceSeconds>0))
                    {
                        values[0].Text=values[2].Text="—";
                        values[1].Text=N(h.Observed/h.Exposure);
                    }
                    else ShowRates(values, h.Observed/h.Exposure,
                        h.Shape ? h.ReferenceCounts/h.ReferenceSeconds : h.Expected/h.Exposure);
                }
                brief.Text = manualReview ? "" : h.ShiftOnly ? ShiftText(h) :
                    h.Shape ? EventBand(h)+" · "+Get("Cps")+Environment.NewLine+ShapeChanges(h) :
                    DescribeHit(h).Subject + "   ·   " + Get("Cps");
                if(!manualReview && h.Shape && h.SpectrumShift) brief.Text+=Environment.NewLine+ShiftText(h);
                if (!manualReview && h.ShiftOnly)
                {
                    values[0].Text=DescribeHit(h).Change;
                    values[1].Text+=" "+Get("Cps");
                    values[2].Text+=" "+Get("Cps");
                    brief.Text+=Environment.NewLine+Get("ShiftRateChange")+" · "+RateChange(h.Observed,h.Expected);
                }
                if (!manualReview && !h.ShiftOnly && h.Model == 0 && !h.Shape && found?.Settings != null &&
                    h.LocalP > 0 && h.LocalP <= 1 && found.Tests > 0)
                    brief.Text += "   ·   " + Format("ReviewAdjusted",
                        Math.Min(1, h.LocalP * found.Tests).ToString("G3", Inv));
                if (!manualReview && h.ShiftSource != null && h.ShiftEnvelope == null)
                    brief.Text += Environment.NewLine + Format("ShiftEventRows",RowSpan(h.First,h.Last));
                brief.Visible = !manualReview;
                ExpandReview(manualReview || comparison == null);
                before.Enabled = h.BeforeFirst >= 0;
                after.Enabled = h.AfterFirst >= 0 && !RecordingNow;
                both.Enabled = before.Enabled && after.Enabled;
                var buttons = new[] { before, both, after };
                for (int i = 0; i < buttons.Length; i++)
                    buttons[i].BackColor = choice.Reference == i ? Color.LightBlue : SystemColors.Control;
                mapMode.SelectedIndex = choice.Layer;
                mapDisplay.SelectedIndex = choice.Layer;
                plotMode.SelectedIndex = choice.Plot;
                mapMode.Enabled = plotMode.Enabled = comparison != null;
                alignReference.Enabled = comparison?.CanAlign == true;
                alignReference.Checked = comparison?.Aligned == true;
                openPair.Enabled = false;
                lineHistory.Enabled = comparison != null && !comparison.Suspect && comparison.Lines.Count > 0;
                linesView.Items.Clear();
                lineInfo.Text = referenceInfo.Text = referenceSummary.Text = findingSummary.Text = "";
                correctionSummary.Text = correctionDetails.Text = scaleLine.Text = "";
                bool hasLines = comparison != null && !comparison.Suspect && comparison.Lines.Count > 0;
                lineTitle.Visible = libraryHint.Visible = linesView.Visible = lineHistory.Visible = hasLines;
                reviewNuclide.Visible = comparison != null && !comparison.Suspect && calibration != null;
                openScale.Visible = comparison?.CanAlign == false || comparison == null && issue != Get("Reading");
                samplePeriod.Text = Format("AnalysisRows",First+1,Last+1);
                showEvidence.Enabled = saveEvent.Enabled = comparison != null;
                reviewNuclide.Enabled = comparison != null && calibration != null && !comparison.Suspect;
                concludeBand.Visible = manualReview && comparison!=null;
                reviewValue.Text = issue ?? "";
                if (comparison == null)
                {
                    if (shiftReference != null)
                    {
                        reviewValue.Text = Get("ShiftPreview");
                        findingSummary.Text = Get("ShiftCaution");
                        referenceSummary.Text = referenceInfo.Text = Format("ShiftOverlay",RangeText());
                        return;
                    }
                    referenceInfo.Text = issue;
                    if (issue != Get("Reading")) findingSummary.Text = Get("FlowNeedReference");
                    return;
                }
                reviewValue.Text = EventResult(h);
                referenceSummary.Text = referenceInfo.Text = Format("AnalysisBackground", RangeText(), analysisBackground.Seconds);
                correctionSummary.Text = ScaleState(comparison);
                correctionDetails.Text = correctionSummary.Text +
                    Environment.NewLine + ScaleReason(comparison) +
                    (comparison.Aligned ? Environment.NewLine + TransformLabel(comparison) : "") +
                    Environment.NewLine + Get("FlowTransfer");
                var library = eventLibrary;
                var names = LibraryLabels(comparison, library);
                findingSummary.Text = Conclusion();
                libraryHint.Text=Get(comparison.CanInterpret ? "FlowLibraryHint" : "ScaleTempRaw");
                if (comparison.Suspect || comparison.Lines.Count == 0) return;
                lineInfo.Text = Get("FlowPick");
                for (int i=0; i<comparison.Lines.Count; i++)
                {
                    var l = comparison.Lines[i];
                    var item = new ListViewItem(new[] { NumberText(l.Energy),
                        string.IsNullOrEmpty(names[i]) ? "—" : names[i], NumberText(l.SampleRate),
                        NumberText(l.BackgroundRate), NumberText(l.Percent) });
                    item.ToolTipText = LineLabel(l,names[i]) + " " + Get("AnalysisKeV") +
                        WindowNote(WindowStatus(comparison,l,library));
                    if (choice.Companions.Contains(l.Energy) && !SystemInformation.HighContrast)
                        item.BackColor = Color.LightCyan;
                    linesView.Items.Add(item);
                }
                if (choice.Line >= 0 && choice.Line < linesView.Items.Count)
                {
                    linesView.Items[choice.Line].Selected = true;
                    linesView.EnsureVisible(choice.Line);
                    ShowLineValue(comparison.Lines[choice.Line]);
                }
                else if (choice.Companions.Length > 0)
                {
                    var indices = choice.Companions.Select(en => comparison.Lines.FindIndex(l => l.Energy == en))
                        .Where(i => i >= 0).ToArray();
                    lineInfo.Text = indices.Length == 0 ? Format("FlowUnavailable", choice.Candidate) :
                        Format("FlowAdded", choice.Candidate, indices.Length, choice.Companions.Length);
                    if (indices.Length > 0) linesView.TopItem = linesView.Items[indices[0]];
                }
            }
            finally { updatingReview = false; }
        }

        void ShowLineValue(WaterfallComparison.Line line)
        {
            string name = linesView.Items[choice.Line].SubItems[1].Text;
            scaleLine.Text = lineInfo.Text = (name == "—" ? "" : name + " · ") +
                Format("AnalysisDifference", line.Energy, line.Difference, line.Error) +
                (!comparison.CanInterpret ? Get("ScaleTempRaw") :
                    double.IsNaN(line.Percent) ? Get("AnalysisWeak") : NumberText(line.Percent) + "%") +
                Environment.NewLine + WindowNote(WindowStatus(comparison,line,eventLibrary));
        }

        void FocusLine(int index)
        {
            if (comparison == null || comparison.Suspect || index < 0 || index >= comparison.Lines.Count) return;
            choice.Line = index;
            var l = comparison.Lines[index];
            ShowLineValue(l);
            choice.Plot = 2;
            plotMode.SelectedIndex = 2;
            int margin = l.C - l.B;
            left = Math.Max(0, l.A - margin); right = Math.Min(channels, l.D + margin);
            SetBand(l.B, l.C, false);
            Navigate();
        }
    }
}
