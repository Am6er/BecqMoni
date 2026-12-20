using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using static BecquerelMonitor.WaterfallText;

namespace BecquerelMonitor
{
    internal sealed partial class DocWaterfall
    {
        readonly ToolTip tips = new ToolTip { AutoPopDelay = 12000 };
        readonly ToolTip canvasTips = new ToolTip { Active = false, InitialDelay = 1200, AutoPopDelay = 5500 };
        string canvasTipKey;
        Keys hintKeys;

        static void SetItemTip(ToolStripItem item, string key)
        {
            item.AutoToolTip = false;
            item.AccessibleName = Get(key);
            item.ToolTipText = AppUi.WrapTip(item.AccessibleName);
        }

        void Tip(Control control, string key)
        {
            control.AccessibleDescription = Get(key);
            string text = AppUi.WrapTip(control.AccessibleDescription);
            tips.SetToolTip(control, text);
            if (control is NumericUpDown)
                foreach (Control part in control.Controls) tips.SetToolTip(part, text);
        }

        void SetupTips(Button clear, Button external, Button apply, Button all, Button zoom)
        {
            Tip(from, "FirstTip");
            Tip(to, "LastTip");
            Tip(create, "CreateTip");
            Tip(pin, "PinTip");
            Tip(clear, "ClearTip");
            Tip(external, "ExternalTip");
            Tip(preview, "PreviewTip");
            Tip(bgStatus, "BackgroundTip");
            Tip(qualityText, "QualityTip");

            Tip(tracks[0], "BandTip");
            Tip(tracks[1], "TotalTip");
            Tip(tracks[2], "TempTip");
            Tip(tracks[3], "DoseTip");
            foreach(var check in studyTracks) Tip(check,"StudyTrackTip");
            Tip(mapDisplay,"MapQuantityTip");
            Tip(mapWarning,"MapQuantityTip");
            Tip(common, "CommonTip");
            Tip(graphsFromZero, "GraphsFromZeroTip");
            Tip(bandStart, "BandStartTip");
            Tip(bandEnd, "BandEndTip");
            Tip(apply, "ApplyTip");
            Tip(all, "FullBandTip");
            Tip(lineSource, "LineSourceTip");
            Tip(lineSet, "LineSetTip");
            Tip(nuclideLine, "NuclideTip");
            Tip(lineWidth, "LineWidthTip");

            Tip(palette, "PaletteTip");
            Tip(paletteScale, "PaletteScaleTip");
            Tip(displayChannels, "DisplayChannelsTip");
            Tip(aggregate, "AggregateTip");
            Tip(gain, "GainTip");
            Tip(gamma, "GammaTip");
            Tip(gainSlider, "GainTip");
            Tip(gammaSlider, "GammaTip");
            Tip(smoothingValue, "SmoothTip");
            Tip(clip, "ClipTip");
            Tip(smoothing, "SmoothTip");
            Tip(hideLast, "HideLastTip");
            Tip(relative, "RelativeTip");
            Tip(showCanvasTips, "ShowCanvasTipsTip");
            Tip(resetDisplay, "ResetDisplayTip");
            Tip(eventInfo, "EventInfoTip");
            Tip(events, "EventHint");
            Tip(zoom, "FitRowsTip");
            Tip(status, "StatusTip");
            Tip(channelScroll, "ChannelScrollTip");
            Tip(timeScroll, "TimeScrollTip");
            channelScroll.AccessibleName = Get("ChannelScroll");
            timeScroll.AccessibleName = Get("TimeScroll");

            foreach (TabPage page in Tools.TabPages)
            {
                var table = page == eventPage ? marksTable : (TableLayoutPanel)page.Controls[0];
                foreach (Control child in table.Controls)
                    if (child is Label && child.Tag is string key) Tip(child, key);
                // Disabled controls send mouse messages to their parent.
                table.MouseMove += (s, e) =>
                {
                    var child = table.GetChildAtPoint(e.Location, GetChildAtPointSkip.Invisible);
                    string text = child != null && !child.Enabled ? tips.GetToolTip(child) : "";
                    if (tips.GetToolTip(table) != text) tips.SetToolTip(table, text);
                };
                table.MouseLeave += (s, e) => tips.SetToolTip(table, "");
            }

            canvas.AccessibleDescription = Get("MapTip");
            canvasTips.SetToolTip(canvas, AppUi.WrapTip(canvas.AccessibleDescription));
            canvas.MouseLeave += (s, e) => canvasTips.Active = false;
        }

        enum Gesture { Rows, Band, Time, Horizontal, Pan, Menu }

        // These are gestures on the map. Keep each chord and caption together,
        // even when a docked panel leaves room for only a few of them.
        void DrawGestureHints(Graphics g, Rectangle map)
        {
            var area = new Rectangle(map.Left, 0, map.Width, map.Top - ScalePixels(3));
            if (area.Width <= 0 || !g.IsVisible(area)) return;
            var state = g.Save();
            g.SetClip(area, CombineMode.Intersect);
            const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
                TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.PreserveGraphicsClipping;
            int gap = ScalePixels(8);
            using (var font = new Font("Segoe UI", ScalePixels(15), FontStyle.Regular, GraphicsUnit.Pixel))
            using (var divider = new Pen(Grid))
            {
                int Measure(string text) => TextRenderer.MeasureText(g, text, font, Size.Empty, flags).Width;
                var hints = new (Gesture action, string key, string text, bool active, int width)[6];
                int n = 0, used = 0;
                void Add(Gesture action, string text, Keys modifier = Keys.None)
                {
                    bool active = (hintKeys & modifier) != 0;
                    string key = modifier == Keys.Control ? "Ctrl" : modifier == Keys.Shift ? "Shift" : null;
                    int iconWidth = ScalePixels(action == Gesture.Menu ? 25 : 43);
                    if (key != null) iconWidth += Measure(key) + ScalePixels(30);
                    int width = Measure(text) + iconWidth;
                    int available = active && hintKeys == (Keys.Control | Keys.Shift) ? area.Width / 2 - gap : area.Width;
                    if (width > available)
                    {
                        text = "";
                        width = iconWidth;
                    }
                    hints[n++] = (action, key, text, active, width);
                    used += width;
                }
                bool compact = area.Width < ScalePixels(820);
                Add(Gesture.Rows, Get(compact ? "GestureInterval" : "GestureRows"));
                Add(Gesture.Band, Get(compact ? "Band" : "GestureBand"), Keys.Shift);
                Add(Gesture.Time, Get("GestureTime"));
                Add(Gesture.Horizontal, Get(kev.Checked ? "GestureEnergy" : "GestureChannels"), Keys.Control);
                Add(Gesture.Pan, Get("GesturePan"));
                Add(Gesture.Menu, Get("GestureMenu"));

                // Drop the lowest priority shortcuts first. Keep the others in
                // their usual order so the full strip stays still on key-down.
                for (int i = n - 1; i >= 0 && n > 1 && used + 2 * gap * (n - 1) > area.Width; i--)
                {
                    if (hints[i].active && i > 0) continue;
                    used -= hints[i].width;
                    Array.Copy(hints, i + 1, hints, i, n - i - 1);
                    n--;
                }
                // When even the two key-and-mouse icons cannot fit side by side,
                // preserve the keyboard shortcut instead of drawing half an icon.
                if (used + 2 * gap * (n - 1) > area.Width)
                {
                    if (hintKeys != Keys.None)
                        TextRenderer.DrawText(g, hintKeys == Keys.Shift ? "Shift" :
                            hintKeys == Keys.Control ? "Ctrl" : "Ctrl + Shift", font, area, Color.Gold,
                            flags | TextFormatFlags.HorizontalCenter);
                    g.Restore(state);
                    return;
                }
                int space = area.Width - used;
                int x = area.Left + (n == 1 ? space / 2 : 0);
                for (int i = 0; i < n; i++)
                {
                    var hint = hints[i];
                    int right = Math.Min(area.Right, x + hint.width);
                    Color accent = hint.active ? Color.Gold : Color.FromArgb(111, 218, 253);
                    if (hint.key != null)
                    {
                        var cap = new Rectangle(x, (area.Height - font.Height) / 2 - 1,
                            Measure(hint.key) + ScalePixels(10), font.Height + 2);
                        if (hint.active) g.FillRectangle(Brushes.Gold, cap);
                        else g.DrawRectangle(Pens.LightSteelBlue, cap);
                        TextRenderer.DrawText(g, hint.key, font, cap, hint.active ? canvas.BackColor : Ink,
                            flags | TextFormatFlags.HorizontalCenter);
                        TextRenderer.DrawText(g, "+", font, new Rectangle(cap.Right, 0, ScalePixels(20), area.Height),
                            accent, flags | TextFormatFlags.HorizontalCenter);
                        x = cap.Right + ScalePixels(20);
                    }
                    DrawGestureIcon(g, hint.action, x, area.Height / 2, accent);
                    x += ScalePixels(hint.action == Gesture.Menu ? 25 : 43);
                    if (right > x)
                        TextRenderer.DrawText(g, hint.text, font, new Rectangle(x, 0, right - x, area.Height),
                            hint.active ? accent : Ink, flags | TextFormatFlags.EndEllipsis);
                    if (i == n - 1) break;
                    int next = right + space * (i + 1) / (n - 1) - space * i / (n - 1);
                    int mid = (right + next) / 2;
                    g.DrawLine(divider, mid, gap, mid, area.Height - gap);
                    x = next;
                }
            }
            g.Restore(state);
        }

        void DrawGestureIcon(Graphics g, Gesture action, int x, int center, Color accent)
        {
            var state = g.Save();
            g.TranslateTransform(x, center);
            float scale = canvas.DeviceDpi / 96f;
            g.ScaleTransform(scale, scale);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var outline = new Pen(Ink, 1.4f))
            using (var mark = new Pen(accent, 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var fill = new SolidBrush(accent))
            using (var mouse = new GraphicsPath())
            {
                mouse.AddArc(1, -11, 14, 14, 180, 180);
                mouse.AddArc(1, -3, 14, 14, 0, 180);
                mouse.CloseFigure();
                g.DrawPath(outline, mouse);
                g.DrawLine(outline, 1, -1, 15, -1);
                if (action == Gesture.Rows || action == Gesture.Band || action == Gesture.Menu)
                {
                    int left = action == Gesture.Menu ? 9 : 2;
                    var clip = g.Save();
                    g.SetClip(mouse, CombineMode.Intersect);
                    g.FillRectangle(fill, left, -10, 5, 8);
                    g.Restore(clip);
                }
                else
                {
                    g.FillRectangle(fill, 6, -9, 4, 7);
                    g.DrawLine(Pens.MidnightBlue, 6, -6, 9, -6);
                }
                void Arrow()
                {
                    g.DrawLine(mark, -7, 0, 7, 0);
                    for (int dir = -1; dir <= 1; dir += 2)
                    {
                        g.DrawLine(mark, 7 * dir, 0, 4 * dir, -3);
                        g.DrawLine(mark, 7 * dir, 0, 4 * dir, 3);
                    }
                }
                g.TranslateTransform(27, 0);
                if (action == Gesture.Rows || action == Gesture.Time) g.RotateTransform(90);
                if (action != Gesture.Menu) Arrow();
                if (action == Gesture.Pan) { g.RotateTransform(90); Arrow(); }
            }
            g.Restore(state);
        }

        internal void ShowModifiers(Keys keys)
        {
            if (closed) return;
            keys &= Keys.Control | Keys.Shift;
            if (keys == hintKeys) return;
            hintKeys = keys;
            if (drag == Drag.None && frame != null && pointer.HasValue)
            {
                var map = MapBounds();
                SetHotEdge((keys & Keys.Shift) != 0 ? Edge.None : EdgeAt(pointer.Value, map), map);
            }
            canvasTips.Active = false;
            var header = MapBounds();
            canvas.Invalidate(new Rectangle(header.Left, 0, header.Width, header.Top - ScalePixels(3)));
        }

        void UpdateCanvasTip(Point point, Rectangle map)
        {
            // A menu or another window can receive the corresponding key-up.
            ShowModifiers(ModifierKeys);
            if (!showCanvasTips.Checked || drag != Drag.None || hintKeys != Keys.None || canvas.ContextMenuStrip.Visible) return;
            string key = cursorInfo.Visible && cursorInfo.Bounds.Contains(point) ? "CursorTip" :
                OnTimeEdge ? "EdgeTip" : OnBandEdge ? "BandEdgeTip" :
                point.Y > map.Bottom ? "PlotTip" : point.X >= map.Right ? "TrackTip" : "MapTip";
            string tip = key == "MapTip" && map.Contains(point) ? MapHint(point, map) : Get(key);
            if (tip != canvasTipKey)
            {
                canvasTipKey = tip;
                canvasTips.SetToolTip(canvas, AppUi.WrapTip(tip));
            }
            if (!canvasTips.Active) canvasTips.Active = true;
        }
    }
}
