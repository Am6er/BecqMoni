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
        readonly ComboBox filterHits = Options("AnalysisAny", "AnalysisCounts", "AnalysisShift");
        readonly ComboBox mapMode = Options("MapStandard", "MapDelta", "MapSdu", "MapRate", "MapRelative", "MapPearson", "MapPositive", "MapPoisson", "MapShape", "MapBackground", "MapCorrected", "MapRaw");
        readonly ComboBox plotMode = Options("AnalysisSample", "Overlay", "Subtract");
        readonly CheckBox includeBand = Check("AnalysisBand"), variability = Check("AnalysisVariability");
        readonly CheckBox alignReference = Check("AnalysisAlign");
        readonly Label searchSummary = Caption(), resultSummary = Caption(), reviewTitle = Caption(),
            reviewValue = Caption(), referenceInfo = Caption(), lineInfo = Caption(), pickInfo = Caption();
        readonly Button latestRow=ButtonFor("StudyLatest");
        readonly Button lineHistory = ButtonFor("AnalysisHistory");
        readonly Button findButton = ButtonFor("FindChanges"), newSearch = ButtonFor("AnalysisNew"),
            detail = ButtonFor("AnalysisReview"), openPair = ButtonFor("AnalysisOpen"),
            before = ButtonFor("AnalysisBefore"), both = ButtonFor("AnalysisBoth"), after = ButtonFor("AnalysisAfter"),
            nextHit = ButtonFor("AnalysisNext"), prevHit = ButtonFor("AnalysisPrev"), backHit = ButtonFor("AnalysisBack");
        readonly ProgressBar searchProgress = new ProgressBar { Height = 14, Visible = false };
        readonly NumericUpDown pickFirst = Number(), pickLast = Number();
        readonly ComboBox regimes = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        readonly Button goRegime = ButtonFor("AnalysisGoRegime");
        readonly ListBox hitList = new ListBox { Height = 245, IntegralHeight = false, HorizontalScrollbar = true };
        readonly ListView linesView = new ListView { View = System.Windows.Forms.View.Details, FullRowSelect = true,
            HideSelection = false, MultiSelect = false, Height = 165, HeaderStyle = ColumnHeaderStyle.Nonclickable };

        static Button AnalysisButton(string key, Action run)
        {
            var button = ButtonFor(key);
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
            foreach (Control child in parent.Controls)
            {
                if (string.IsNullOrEmpty(tips.GetToolTip(child)) || tips.GetToolTip(child).EndsWith("Tip", StringComparison.Ordinal))
                    Tip(child, "AnalysisPageTip");
                if (!(child is NumericUpDown)) AddAnalysisTips(child);
            }
        }

        void BuildAnalysis(TableLayoutPanel marks)
        {
            marksTable = marks;
            eventPage = (TabPage)marks.Parent;
            Line(marks, AnalysisButton("AnalysisFound", () => ShowJournal(false)));
            hitsTable = Section();
            hitsTable.Visible = false;
            eventPage.Controls.Add(hitsTable);
            Line(hitsTable, resultSummary);
            resultSummary.Text = Get("AnalysisIdle");
            Line(hitsTable, filterHits, AnalysisButton("AnalysisMarks", () => ShowJournal(false, true)));
            Line(hitsTable, hitList);
            Line(hitsTable, detail);
            Line(hitsTable, newSearch, AnalysisButton("AnalysisReturn", ReturnToSelection));
            Line(hitsTable, AnalysisButton("StudyWindows", ShowWindows), AnalysisButton("StudyFilter", FilterJournal));
            Line(hitsTable, LabelFor("StudyEstimate"));
            newSearch.Click += (s,e) => Tools.SelectedTab = analysisPage;
            detail.Click += (s,e) => ShowHit();
            hitList.SelectedIndexChanged += (s,e) =>
            {
                if (!updatingReview && hitList.SelectedItem is HitItem item)
                    PreviewHit(item.Hit, false);
            };
            hitList.DoubleClick += (s,e) => ShowHit();
            hitList.KeyDown += (s,e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; ShowHit(); }
                else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; ReturnToSelection(); }
            };
            filterHits.SelectedIndexChanged += (s,e) => { if (!updatingReview) FillHits(); };
            BuildReviewCard();
            var page = Page("Analysis");
            analysisPage = (TabPage)page.Parent;
            Line(page, scopeInfo);
            Line(page, LabelFor("AnalysisScope"), searchScope);
            Line(page, LabelFor("StudyWhat"), searchKind);
            Line(page, includeBand);
            Line(page, LabelFor("StudyMode"), studyModel);
            Line(page, AnalysisButton("StudyConfigure", ConfigureStudy));
            Line(page, findButton);
            Line(page, searchProgress);
            Line(page, searchSummary);
            Line(page, AnalysisButton("StudyReview", ShowAudit), AnalysisButton("StudyMethods", ShowResearch));
            Line(page, AnalysisButton("StudyExternal", ShowExternal), AnalysisButton("StudyReport", ExportStudy));
            Line(page, AnalysisButton("AnalysisFound", () => { ShowJournal(false); Tools.SelectedTab = eventPage; }),
                AnalysisButton("AnalysisStability", ShowStability));
            Line(page, LabelFor("AnalysisRegimes"));
            Line(page, regimes);
            Line(page, goRegime);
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
            Line(page, AnalysisButton("AnalysisManual", CompareSelection));
            Line(page, variability);
            Line(page, LabelFor("AnalysisVariabilityHint"));
            Line(page, LabelFor("StudyEstimate"));
            findButton.Click += (s,e) => FindChanges();
            variability.CheckedChanged += (s,e) =>
            {
                if (updatingReview) return;
                if (variability.Checked) spectrum.Checked = true;
                RequestFrame();
            };
            searchSummary.Text = resultSummary.Text = Get("AnalysisIdle");
            detail.Enabled = false;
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

        sealed class HitItem
        {
            internal Hit Hit;
            public override string ToString()
            {
                var h = Hit;
                string band = h.Low < 0 ? Get("AnalysisTotal") : Format("AnalysisChannels", h.Low, h.High);
                var start = h.Start.ToLocalTime();
                var end = h.End.ToLocalTime();
                string clock = (h.End - h.Start).TotalMinutes < 2 ? "HH:mm:ss" : "HH:mm";
                return start.ToString("dd.MM " + clock, Inv) + "–" +
                    end.ToString(start.Date == end.Date ? clock : "dd.MM " + clock, Inv) + "   " +
                    N(h.Exposure) + " s   " +
                    (h.Drift ? Get("AnalysisShift") : band) + "   " +
                    h.Observed.ToString("0", Inv) + " / " + h.Expected.ToString("0.##", Inv);
            }
        }

        void FillHits()
        {
            if (found == null) return;
            updatingReview = true;
            hitList.BeginUpdate();
            try
            {
                hitList.Items.Clear();
                foreach (var hit in found.Hits)
                    if ((filterHits.SelectedIndex == 0 || hit.Drift == (filterHits.SelectedIndex == 2)) && (hitFilter == null || hitFilter(hit)))
                        hitList.Items.Add(new HitItem { Hit = hit });
            }
            finally { hitList.EndUpdate(); updatingReview = false; }
            detail.Enabled = hitList.Items.Count > 0;
            if (detail.Enabled)
            {
                resultSummary.Text = StudySummary(found) + (hitFilter == null ? "" : Environment.NewLine + Format("StudyFiltered",hitList.Items.Count));
                hitList.SelectedIndex = 0;
            }
            else
            {
                StopComparison();
                resultSummary.Text = searchSummary.Text + Environment.NewLine +
                    Get(found.Hits.Count > 0 ? "AnalysisFiltered" : found.Valid == 0 ? "AnalysisIncomplete" : "AnalysisNone");
                RequestFrame();
            }
        }

        void BuildReviewCard()
        {
            card.Visible = false;
            eventPage.Controls.Add(card);
            var head = Section();
            var scroll = new Panel { AutoScroll = true, Dock = DockStyle.Fill };
            var body = Section();
            var footer = Actions(AnalysisButton("AnalysisReturn", ReturnToSelection),
                AnalysisButton("AnalysisDetails", ShowCalculations), openPair);
            footer.Dock = DockStyle.Bottom;
            card.Controls.Add(scroll);
            card.Controls.Add(head);
            card.Controls.Add(footer);
            scroll.Controls.Add(body);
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
            reviewValue.ForeColor = Color.MidnightBlue;
            reviewValue.BackColor = Color.AliceBlue;
            Line(head, reviewValue);
            Line(head, lineInfo);
            prevHit.Click += (s,e) => MoveHit(-1);
            nextHit.Click += (s,e) => MoveHit(1);
            backHit.Click += (s,e) => LeaveHit();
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
            Line(body, mapMode);
            Line(body, plotMode);
            Line(body, alignReference);
            Line(body, AnalysisButton("StudyScales", ShowCalibration), AnalysisButton("StudyHypotheses", ShowHypotheses));
            Line(body, AnalysisButton("StudySidesAction", CompareNeighbors), AnalysisButton("StudyNuclide", SelectCompanions));
            Line(body, AnalysisButton("StudySample", () => TransferStudy(1)), AnalysisButton("StudyNet", () => TransferStudy(2)));
            Line(body, AnalysisButton("StudyFsa", () => TransferStudy(3)), AnalysisButton("StudyReport", ExportStudy));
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
            Line(body, AnalysisButton("AnalysisPeaks", ShowPeaks), AnalysisButton("AnalysisStability", ShowStability));
            lineHistory.AutoSize = false;
            lineHistory.Height = lineHistory.Font.Height + 14;
            Line(body, LabelFor("AnalysisLines"), lineHistory);
            lineHistory.Click += (s,e) => ShowHistory();
            foreach (var key in new[] { "AnalysisEnergy", "AnalysisSample", "Background", "AnalysisPercent" })
                linesView.Columns.Add(Get(key), 73, HorizontalAlignment.Right);
            linesView.Resize += (s,e) =>
            {
                int w = Math.Max(55, (linesView.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 3) / 4);
                foreach (ColumnHeader column in linesView.Columns) column.Width = w;
            };
            linesView.SelectedIndexChanged += (s,e) =>
            {
                if (!updatingReview && linesView.SelectedIndices.Count != 0) FocusLine(linesView.SelectedIndices[0]);
            };
            Line(body, linesView);
            Line(body, AnalysisButton("AnalysisLibrary", AddLibraryLine), AnalysisButton("FitX", FitChannels));
            Line(body, LabelFor("AnalysisLineHint"));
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
            CancelPicking();
            marksTable.Visible = marks;
            hitsTable.Visible = !marks && !review;
            card.Visible = review;
            eventPage.AutoScroll = !review;
            if (review) card.BringToFront();
        }

        void MoveHit(int delta)
        {
            int index = hitList.SelectedIndex + delta;
            if (index < 0 || index >= hitList.Items.Count) return;
            hitList.SelectedIndex = index;
            FocusHit();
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
            Tools.SelectedTab = analysisPage;
            searchScope.SelectedIndex = 1;
            findButton.Focus();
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
                found != null && found.Hits.Any(h => h.First <= b && Math.Max(h.Last, h.EpisodeLast) >= a))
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
                reviewTitle.Text = Format("AnalysisRows", First + 1, Last + 1) +
                    (manualReview ? "" : "   ·   " + (hitList.SelectedIndex + 1).ToString(Inv) + " / " + hitList.Items.Count.ToString(Inv));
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
                lineInfo.Text = referenceInfo.Text = "";
                reviewValue.Text = issue ?? "";
                if (comparison == null) return;
                double x = analysisSample.Total / analysisSample.Seconds, y = analysisBackground.Total / analysisBackground.Seconds;
                reviewValue.Text = Format("AnalysisRates", x, y, x - y, y > 0 ? NumberText(100 * (x / y - 1)) + "%" : "—");
                referenceInfo.Text = Format("AnalysisBackground", RangeText(), analysisBackground.Seconds);
                if (comparison.Suspect)
                {
                    lineInfo.Text = Get("AnalysisMixed");
                    return;
                }
                lineInfo.Text = Get(comparison.Aligned ? "AnalysisCorrected" : "AnalysisUncorrected");
                foreach (var l in comparison.Lines)
                    linesView.Items.Add(new ListViewItem(new[] { NumberText(l.Energy), NumberText(l.SampleRate),
                        NumberText(l.BackgroundRate), NumberText(l.Percent) }));
                if (choice.Line >= 0 && choice.Line < linesView.Items.Count)
                {
                    linesView.Items[choice.Line].Selected = true;
                    ShowLineValue(comparison.Lines[choice.Line]);
                }
            }
            finally { updatingReview = false; }
        }

        void ShowLineValue(WaterfallComparison.Line line)
        {
            lineInfo.Text = Format("AnalysisDifference", line.Energy, line.Difference, line.Error) +
                (double.IsNaN(line.Percent) ? Get("AnalysisWeak") : NumberText(line.Percent) + "%");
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
