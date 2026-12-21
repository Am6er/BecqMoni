using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static BecquerelMonitor.WaterfallText;

namespace BecquerelMonitor
{
    internal sealed class WaterfallDriftPoint
    {
        public long First, Last;
        public DateTime Start, End;
        public double Energy, Channel = double.NaN, EnergyCenter = double.NaN, Error = double.NaN;
        public double Percent = double.NaN, Fwhm = double.NaN, AreaRate = double.NaN, Temperature = double.NaN;
        public double Skew=double.NaN, Residual=double.NaN, AreaError=double.NaN;
        public bool Rejected;
    }
    internal static class WaterfallDriftHistory
    {
        static bool Finite(double x) => !double.IsNaN(x) && !double.IsInfinity(x);
        public static WaterfallDriftPoint[] Read(IWaterfallReader reader, long[] first, long[] last,
            PolynomialEnergyCalibration scale, double energy, CancellationToken token)
        {
            var points = new List<WaterfallDriftPoint>();
            var bins = new int[reader.ChannelCount];
            var axis=scale==null ? null : Enumerable.Range(0,reader.ChannelCount).Select(i=>scale.ChannelToEnergy(i)).ToArray();
            for(int k=0;k<first.Length;k++)
            {
                token.ThrowIfCancellationRequested();
                var p=new WaterfallDriftPoint { First=first[k], Last=last[k], Energy=energy };
                points.Add(p);
                try
                {
                    bool Measure()
                    {
                        var slice=reader.Sum(p.First,p.Last,token);
                        p.Start=slice.Start; p.End=slice.End;
                        if(slice.Rows!=p.Last-p.First+1 || slice.Seconds<=0) return false;
                        AswfRow row;
                        if(reader.ReadRow(p.First,bins,out row)) p.Temperature=row.Temperature;
                        int n=slice.Counts.Length, a=0, b=n;
                        double f=scale==null ? Math.Max(6,0.02*n) : 0.07*Math.Sqrt(662*energy);
                        double Axis(int i)=>scale==null ? i : scale.ChannelToEnergy(i);
                        while(a<n && Axis(a)<energy-1.5*f) a++;
                        while(b>0 && Axis(b-1)>energy+1.5*f) b--;
                        if(b-a<12 || a==0 || b==n) return false;
                        int side=Math.Max(2,(b-a)/5);
                        double left=0,right=0,sum=0,m=0;
                        for(int i=0;i<side;i++) { left+=slice.Counts[a+i]; right+=slice.Counts[b-1-i]; }
                        left/=side; right/=side;
                        double FractionAt(int i)=>(i-a-0.5*(side-1))/(b-a-side);
                        double Baseline(int i)=>left+(right-left)*FractionAt(i);
                        for(int i=a+side;i<b-side;i++)
                        {
                            double net=slice.Counts[i]-Baseline(i);
                            sum+=net; m+=i*net;
                        }
                        if(sum<=0) return false;
                        double center=m/sum, variance=0, noise=0, totalNoise=0, skew=0;
                        double l=0,r=0,lc=0,rc=0;
                        if(!Finite(center) || center<a+side || center>=b-side) return false;
                        for(int i=a+side;i<b-side;i++)
                        {
                            double dx=i-center, u=FractionAt(i), net=slice.Counts[i]-Baseline(i);
                            variance+=net*dx*dx;
                            skew+=net*dx*dx*dx;
                            noise+=slice.Counts[i]*dx*dx;
                            totalNoise+=slice.Counts[i];
                            l+=1-u; r+=u; lc+=dx*(1-u); rc+=dx*u;
                        }
                        // Each side estimate is shared by all central bins.
                        noise+=(lc*lc*left+rc*rc*right)/side;
                        totalNoise+=(l*l*left+r*r*right)/side;
                        if(sum<5*Math.Sqrt(totalNoise) || variance<=0) return false;
                        double sigma=Math.Sqrt(variance/sum);
                        if(sigma<0.5 || 2.35482*sigma>0.6*(b-a)) return false;
                        double residual=0;
                        for(int i=a+side;i<b-side;i++)
                        {
                            double expected=Baseline(i)+sum*Math.Exp(-0.5*Math.Pow((i-center)/sigma,2))/(sigma*Math.Sqrt(2*Math.PI));
                            residual+=Math.Pow(slice.Counts[i]-expected,2)/Math.Max(1,expected);
                        }
                        p.Channel=center;
                        if(scale!=null) p.EnergyCenter=scale.ChannelToEnergy(center);
                        p.Percent=100*((scale==null ? center : p.EnergyCenter)-energy)/energy;
                        p.Error=Math.Sqrt(noise)/sum;
                        double half=axis==null ? double.NaN : WaterfallCalibrationStudy.HalfHeight(slice.Counts,axis,center,p.EnergyCenter);
                        p.Fwhm=Finite(half) && half>=2 ? half : 2.35482*sigma;
                        p.AreaRate=sum/slice.Seconds;
                        p.AreaError=Math.Sqrt(totalNoise)/slice.Seconds;
                        p.Skew=skew/(sum*sigma*sigma*sigma);
                        p.Residual=Math.Sqrt(residual/(b-a-2*side));
                        return true;
                    }
                    p.Rejected=!Measure();
                    // Increase exposure only into contiguous earlier windows. A gap
                    // or incompatible part is represented by a break in the arrays.
                    if(p.Rejected && k>0)
                    {
                        int prev=k;
                        while(prev>0 && k-prev<5 && last[prev-1]>=first[prev]) prev--;
                        if(first[prev]<p.First) { p.First=first[prev]; p.Rejected=!Measure(); }
                    }
                }
                catch(OperationCanceledException) { throw; }
                catch(System.IO.InvalidDataException) { p.Rejected=true; }
            }
            return points.ToArray();
        }
    }

    internal sealed partial class DocWaterfall
    {
        void ShowDriftDialog()
        {
            if(stamp==null || found==null || found.Anchors.Count==0)
            { MessageBox.Show(this,Get("AnalysisNoAnchor"),Get("AnalysisStability")); return; }
            var search=found;
            var version=stamp;
            var windows=found.Anchors.ToArray();
            var first=windows.Select(x=>x.First).ToArray();
            var last=windows.Select(x=>x.Last).ToArray();
            var scale=calibration;
            object writer=WaterfallRecording.WriterSession(version.Source);
            using(var dialog=new WaterfallAnalysisForm { Text=Get("AnalysisStability"), ClientSize=new Size(850,480), StartPosition=FormStartPosition.CenterParent })
            using(var cancel=new CancellationTokenSource())
            {
                var bar=new FlowLayoutPanel { Dock=DockStyle.Top, Height=42 };
                var energy=new ComboBox { Width=110, DropDownStyle=ComboBoxStyle.DropDown };
                energy.Items.AddRange(new object[]{352,609,662,1120,1461,1764,2204,2615});
                energy.Text=scale==null ? ((bandLow+bandHigh)/2).ToString(Inv) : "1461";
                if(scale==null) { energy.Items.Clear(); energy.Text=((bandLow+bandHigh)/2).ToString(Inv); }
                var run=new Button { Text=Get("DriftCalculate"), AutoSize=true };
                var quick=new Button { Text=Get("DriftQuick"), AutoSize=true };
                var grid=new DataGridView { RowTemplate=new AnalysisRow(), Dock=DockStyle.Fill, ReadOnly=true, AllowUserToAddRows=false,
                    SelectionMode=DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.DisplayedCells };
                foreach(string key in new[]{"DriftRows","DriftTime","DriftChannel","DriftEnergy","DriftPercent","DriftError","DriftFwhm","DriftArea","DriftTemperature","DriftStatus","DriftAreaError","DriftSkew","DriftResidual"})
                    grid.Columns.Add(AnalysisColumn(key,Get(key)));
                var status=new Label { Text=Get(scale==null ? "DriftRawHint":"StudyDriftHint"), Dock=DockStyle.Bottom, AutoSize=false, Height=25 };
                bar.Controls.Add(new Label { Text=Get(scale==null ? "DriftChannel" : "AnalysisKeV"),AutoSize=true });
                bar.Controls.Add(energy); bar.Controls.Add(run); bar.Controls.Add(quick);
                var scope = LabelFor("FlowDriftInfo");
                scope.Dock = DockStyle.Top;
                dialog.Controls.Add(grid); dialog.Controls.Add(status); dialog.Controls.Add(scope); dialog.Controls.Add(bar);
                WaterfallDriftPoint[] points=null;
                quick.Enabled=scale!=null;
                quick.Click+=(s,e)=>ShowQuickStability();
                run.Click+=async (s,e)=>
                {
                    double en;
                    if(!double.TryParse(energy.Text,System.Globalization.NumberStyles.Float,Inv,out en) || !(en>0) || double.IsInfinity(en)) return;
                    run.Enabled=false;
                    try
                    {
                        var token=cancel.Token;
                        var data=await Task.Run(()=>
                        {
                            using(var file=version.OpenForExport(token))
                            {
                                var result=WaterfallDriftHistory.Read(file,first,last,scale,en,token);
                                ValidateSource(version,writer);
                                return result;
                            }
                        },token);
                        if(token.IsCancellationRequested || dialog.IsDisposed || found!=search) return;
                        driftResult=data;
                        points=data; grid.Rows.Clear();
                        foreach(var p in data)
                            grid.Rows.Add((p.First+1)+"–"+(p.Last+1),p.End.ToString("dd.MM HH:mm:ss",Inv),
                                NumberText(p.Channel),NumberText(p.EnergyCenter),NumberText(p.Percent),NumberText(p.Error),
                                NumberText(p.Fwhm),NumberText(p.AreaRate),NumberText(p.Temperature),p.Rejected?Get("DriftRejected"):"",N(p.AreaError),N(p.Skew),N(p.Residual));
                    }
                    catch(Exception ex) { if(!cancel.IsCancellationRequested && !dialog.IsDisposed) status.Text=ex.Message; }
                    finally { if(!dialog.IsDisposed) run.Enabled=true; }
                };
                grid.CellDoubleClick+=(s,e)=>
                {
                    if(points==null || e.RowIndex<0 || e.RowIndex>=points.Length) return;
                    dialog.Tag=points[e.RowIndex]; dialog.Close();
                };
                dialog.FormClosing+=(s,e)=>cancel.Cancel();
                dialog.Shown+=(s,e)=> { if (scale!=null && first.Length<=1000) run.PerformClick(); };
                dialog.ShowDialog(this);
                if(!closed && found==search && dialog.Tag is WaterfallDriftPoint selected)
                {
                    if(savedReview!=null) ReturnToSelection();
                    SelectRows(selected.First,selected.Last); FitRows();
                }
            }
        }
        void ShowQuickStability()
        {
            if (found == null || !found.Anchors.Any(a => !double.IsNaN(a.Center)))
            {
                MessageBox.Show(this, Get("AnalysisNoAnchor"), Get("AnalysisStability"));
                return;
            }
            var anchors = found.Anchors.ToArray();
            using (var dialog = new WaterfallAnalysisForm { Text = Get("AnalysisStability"), ClientSize = new Size(670, 380),
                StartPosition = FormStartPosition.CenterParent, MinimumSize = new Size(420, 230) })
            {
                var plot = new Canvas { Dock = DockStyle.Fill, BackColor = canvas.BackColor };
                var info = Caption();
                info.Dock = DockStyle.Bottom;
                info.Text = Get("AnalysisStabilityHint");
                dialog.Controls.Add(plot);
                dialog.Controls.Add(info);
                int At(int x) => Math.Max(0, Math.Min(anchors.Length - 1, (int)((x - 70L) * anchors.Length / Math.Max(1, plot.Width - 85))));
                plot.MouseMove += (s,e) =>
                {
                    var p = anchors[At(e.X)];
                    info.Text = Format("AnalysisRows", p.First + 1, p.Last + 1) + "   K-40   " + NumberText(p.Center) + "   FWHM " + NumberText(p.Fwhm);
                };
                plot.MouseClick += (s,e) => { if (e.X >= 70) { dialog.Tag = At(e.X); dialog.Close(); } };
                plot.Paint += (s,e) =>
                {
                    for (int row = 0; row < 2; row++)
                    {
                        double[] values = anchors.Select(a => row == 0 ? a.Center : a.Fwhm).ToArray();
                        var valid = values.Where(x => !double.IsNaN(x)).ToArray();
                        if (valid.Length == 0) continue;
                        double min = valid.Min(), max = valid.Max();
                        int y = row * plot.Height / 2, h = plot.Height / 2 - 3 * LineHeight;
                        TextAt(e.Graphics, (row == 0 ? "K-40" : "FWHM") + "   " + Get("AnalysisStabilityHint"), Ink, 8, y + 4, plot.Width - 10);
                        y += 2 * LineHeight;
                        TextAt(e.Graphics, NumberText(max), Ink, 5, y, 60);
                        TextAt(e.Graphics, NumberText(min), Ink, 5, y + h - LineHeight, 60);
                        for (int i = 0; i < values.Length; i++)
                            if (!double.IsNaN(values[i]))
                                e.Graphics.FillRectangle(row == 0 ? Brushes.Gold : Brushes.Cyan,
                                    70 + (float)((i + 0.5) * (plot.Width - 85) / values.Length),
                                    y + (float)((max - values[i]) * h / Math.Max(0.001, max - min)), 3, 3);
                    }
                };
                dialog.ShowDialog(this);
                if (dialog.Tag is int index && found != null && found.Anchors.Contains(anchors[index]))
                {
                    var p = anchors[index];
                    if (savedReview != null) ReturnToSelection();
                    SelectRows(p.First, p.Last);
                    FitRows();
                }
            }
        }


    }
}
