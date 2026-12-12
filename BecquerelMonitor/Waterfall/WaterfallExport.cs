using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static BecquerelMonitor.WaterfallText;

namespace BecquerelMonitor
{
    internal sealed partial class DocWaterfall
    {
        CancellationTokenSource exporting;
        internal bool CanExportRcspg => !closed && exporting == null && stamp != null && count > 0;

        static string RcspgPlatform(bool android) => android ? "Android" : "iOS";
        internal static string RcspgTitle(bool android) => Format("ExportRc", RcspgPlatform(android));

        internal async void ExportRcspg(bool android)
        {
            if (!CanExportRcspg) return;
            using (var dialog = new SaveFileDialog
            {
                Title = RcspgTitle(android), DefaultExt = "rcspg",
                Filter = Format("RcFilter", RcspgPlatform(android), android ? "TSV" : "JSON"),
                FileName = Path.GetFileNameWithoutExtension(SourcePath) + "-" + RcspgPlatform(android) + ".rcspg",
                RestoreDirectory = true
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK || !CanExportRcspg) return;
                await ExportRcspgAsync(dialog.FileName, android);
            }
        }

        internal async Task ExportRcspgAsync(string destination, bool android)
        {
            if (!CanExportRcspg) return;
            var version = stamp;
            long rows = count;
            var job = exporting = new CancellationTokenSource();
            var token = job.Token;
            UpdateBarState();
            try
            {
                if (!string.Equals(Path.GetExtension(destination), ".rcspg", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(Path.GetFullPath(destination), Path.GetFullPath(version.Source), StringComparison.OrdinalIgnoreCase))
                    throw new IOException(Get("RcDestination"));
                status.Text = Format("RcProgress", 0, rows);
                var progress = new Progress<long>(n =>
                {
                    if (!closed && exporting == job && !token.IsCancellationRequested)
                        status.Text = Format("RcProgress", n, rows);
                });
                using (var source = await Task.Run(() => version.Open(), token))
                {
                    token.ThrowIfCancellationRequested();
                    var writer = new RcspgWriter(source, android);
                    if (writer.ApproximationError.HasValue &&
                        !AppUi.AskYesNo(this, Format("RcApproximation", writer.ApproximationError.Value),
                            RcspgTitle(android), MessageBoxIcon.Warning, true))
                    {
                        status.Text = Get("Cancelled");
                        return;
                    }
                    await Task.Run(() =>
                    {
                        if (source.Count < rows || (source is AswfReader file && file.Checkpoints(rows) != version.Checkpoints))
                            throw new IOException(Get("Replaced"));
                        writer.Save(source, rows, destination, token, progress);
                    }, token);
                }
                if (!closed) status.Text = Format("RcDone", rows, destination);
            }
            catch (OperationCanceledException) { if (!closed) status.Text = Get("Cancelled"); }
            catch (Exception ex)
            {
                if (!closed)
                {
                    status.Text = Format("RcFailed", ex.GetBaseException().Message);
                    AppUi.Report(status.Text, RcspgTitle(android), MessageBoxIcon.Error);
                }
            }
            finally
            {
                exporting = null;
                job.Dispose();
                if (!closed) UpdateBarState();
            }
        }
    }
}
