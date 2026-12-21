using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static BecquerelMonitor.WaterfallText;

namespace BecquerelMonitor
{
    internal sealed partial class DocWaterfall
    {
        WaterfallResearch.Result researchResult;
        internal WaterfallResearch.Result ResearchResult => researchResult;
        internal void ClearResearch() { researchResult=null; }
        internal string ResearchSummary()
        {
            if(researchResult==null) return Get("ResearchInsufficient");
            return Get("ResearchCoverage")+" "+researchResult.Coverage.ToString("P1", System.Globalization.CultureInfo.InvariantCulture)+" | "+string.Join(" / ", researchResult.Models.GroupBy(m=>m.Method).Select(g=> {var best=g.OrderBy(m=>m.Error).First();return g.Key+" r="+best.Rank+" "+Get("ResearchError")+" "+best.Error.ToString("G4", System.Globalization.CultureInfo.InvariantCulture);}));
        }
        internal void ShowResearch()
        {
            if(found == null || found.Blocks.Count < 8)
            {
                MessageBox.Show(this, Get("ResearchInsufficient")); return;
            }
            var snapshot=found;
            using(var form=new WaterfallResearchForm(snapshot, researchResult))
            {
                form.ShowDialog(this);
                if(!closed && found==snapshot && form.Result!=null) researchResult=form.Result;
            }
        }
    }

    internal sealed class WaterfallResearchForm : WaterfallAnalysisForm
    {
        readonly ComboBox kind=new ComboBox { DropDownStyle=ComboBoxStyle.DropDownList,Width=235 };
        readonly ComboBox item=new ComboBox { DropDownStyle=ComboBoxStyle.DropDownList,Width=250 };
        readonly ComboBox component=new ComboBox { DropDownStyle=ComboBoxStyle.DropDownList,Width=95 };
        readonly ResearchPlot plot=new ResearchPlot { Dock=DockStyle.Fill };
        readonly Label info=new Label { Dock=DockStyle.Bottom,Height=75,AutoEllipsis=true };
        readonly Label status=new Label { Dock=DockStyle.Bottom,Height=26,AutoEllipsis=true };
        readonly ProgressBar bar=new ProgressBar { Width=110 };
        readonly Button cancel=new Button { Text=Get("ResearchCancel") };
        readonly CancellationTokenSource stop=new CancellationTokenSource();
        WaterfallResearch.Result result;
        internal WaterfallResearch.Result Result { get; private set; }
        bool updating, running;
        internal WaterfallResearchForm(WaterfallSearch.Result input, WaterfallResearch.Result cached)
        {
            Text=Get("ResearchTitle"); Width=980; Height=650;
            var top=new FlowLayoutPanel { Dock=DockStyle.Top,Height=42,WrapContents=false };
            top.Controls.AddRange(new Control[]{kind,item,component,bar,cancel});
            Controls.Add(plot); Controls.Add(status); Controls.Add(info); Controls.Add(top);
            kind.Enabled=item.Enabled=false;
            component.Visible=false;
            status.Text=Get("ResearchPreparing");
            kind.SelectedIndexChanged+=(s,e)=>Populate();
            item.SelectedIndexChanged+=(s,e)=>SelectPlot();
            component.SelectedIndexChanged+=(s,e)=>SelectPlot();
            cancel.Click+=(s,e)=>CancelRun();
            FormClosing+=(s,e)=>{ if(running){e.Cancel=true;CancelRun();} };
            Disposed+=(s,e)=>stop.Dispose();
            Shown+=async (s,e)=>
            {
                if(IsDisposed) return;
                running=true;
                var token=stop.Token;
                try
                {
                    IProgress<int> progress=new Progress<int>(v=>
                    {
                        if(!running || token.IsCancellationRequested || IsDisposed) return;
                        bar.Value=v;
                        if(v>=50) status.Text=Format("ResearchFitting",v);
                    });
                    result=cached ?? await Task.Run(()=>WaterfallResearch.AnalyzeSeries(input,token,progress.Report),token);
                    token.ThrowIfCancellationRequested();
                    kind.Items.AddRange(new object[]{Get("ResearchSeries"),Get("ResearchCorrelation"),Get("ResearchPeriod")});
                    kind.Enabled=item.Enabled=true;
                    kind.SelectedIndex=0;
                    if(cached==null)
                    {
                        // Only the UI thread publishes completed models. The worker never
                        // changes series, correlations or periods while the user browses.
                        var models=await Task.Run(()=>WaterfallResearch.FitModels(input,token,progress.Report),token);
                        token.ThrowIfCancellationRequested();
                        result.Models=models;
                    }
                    kind.Items.Add(Get("ResearchModels"));
                    Result=result;
                    bar.Value=100;
                    status.Text=Get("ResearchReady");
                }
                catch(OperationCanceledException) when(token.IsCancellationRequested) { }
                catch(Exception ex){ status.Text=ex.Message; }
                finally
                {
                    running=false;
                    if(!IsDisposed)
                    {
                        cancel.Enabled=false;
                        if(token.IsCancellationRequested) Close();
                    }
                }
            };
        }
        void CancelRun()
        {
            cancel.Enabled=false;
            status.Text=Get("ResearchCancelling");
            stop.Cancel();
        }
        static string SeriesName(string name)
        {
            if(name=="Total") return Get("ResearchTotal");
            if(name=="Temperature") return Get("ResearchTemperature");
            if(name=="K-40 center") return Get("ResearchCenter");
            if(name=="K-40 FWHM") return Get("ResearchFwhm");
            if(name.EndsWith(" excluded")) return name.Substring(0,name.Length-9)+" "+Get("ResearchExcluded");
            return name;
        }
        void Populate()
        {
            if(result==null) return;
            component.Visible=kind.SelectedIndex==3;
            updating=true; item.Items.Clear(); component.Items.Clear();
            switch(kind.SelectedIndex)
            {
                case 0: foreach(var x in result.Series) item.Items.Add(SeriesName(x.Name)); break;
                case 1:
                    foreach(var x in result.Correlations.OrderByDescending(c=>Math.Abs(c.R)).Take(200))
                        item.Items.Add(new Entry(x, SeriesName(result.Series[x.X].Name)+" / "+SeriesName(result.Series[x.Y].Name)+" ["+x.Lag+"] r="+x.R.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)));
                    break;
                case 2: for(int i=0;i<4;i++) item.Items.Add(SeriesName(result.Series[i].Name)); break;
                case 3: foreach(var x in result.Models) item.Items.Add(new Entry(x,x.Method+" r="+x.Rank+" #"+x.Seed+"  "+x.Error.ToString("G3", System.Globalization.CultureInfo.InvariantCulture)+(x.Method=="NMF" ? "  s="+x.Stability.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) : ""))); break;
            }
            if(item.Items.Count>0) item.SelectedIndex=0;
            updating=false; SelectPlot();
        }
        sealed class Entry
        {
            internal object Value; readonly string label;
            internal Entry(object v,string l){Value=v;label=l;}
            public override string ToString(){return label;}
        }
        void SelectPlot()
        {
            if(updating || result==null || item.SelectedIndex<0) return;
            int k=item.SelectedIndex;
            plot.X=null;plot.Y=null;plot.Parts=null;plot.Second=null;
            string detail=Get("ResearchCoverage")+" "+result.Coverage.ToString("P1", System.Globalization.CultureInfo.InvariantCulture);
            if(kind.SelectedIndex==0)
            {
                plot.X=result.Hours;plot.Y=result.Series[k].Values;plot.Parts=result.Parts;
                detail+="  |  "+SeriesName(result.Series[k].Name);
            }
            else if(kind.SelectedIndex==1)
            {
                var c=(WaterfallResearch.Correlation)((Entry)item.SelectedItem).Value;
                int lag=c.Lag;
                var pairs=Enumerable.Range(0,result.Hours.Length).Where(i=>i+lag>=0 && i+lag<result.Hours.Length && result.Parts[i]==result.Parts[i+lag]
                    && !double.IsNaN(result.Series[c.X].Values[i]) && !double.IsNaN(result.Series[c.Y].Values[i+lag])).ToArray();
                plot.X=pairs.Select(i=>result.Series[c.X].Values[i]).ToArray();
                plot.Y=pairs.Select(i=>result.Series[c.Y].Values[i+lag]).ToArray();
                plot.Scatter=true;
                detail+="  |  r="+c.R.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)+"  "+Get("ResearchDetrended")+" r="+c.Detrended.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)+"  n="+c.N+"  |  "+Get("ResearchLag")+" "+c.Lag;
            }
            else if(kind.SelectedIndex==2)
            {
                var periods=result.Periods.Where(p=>p.Series==k).ToArray();
                plot.X=periods.Select(p=>p.Hours).ToArray();
                plot.Y=periods.Select(p=>p.Power).ToArray();
                plot.Second=periods.Select(p=>p.ValidationPower).ToArray();
                var best=periods.Where(p=>!double.IsNaN(p.Power)).OrderByDescending(p=>p.Power).FirstOrDefault();
                if(best!=null) detail+="  |  "+Format("ResearchPeriodSummary",best.Hours,best.Cycles,best.ValidationPower);
            }
            else if(kind.SelectedIndex==3)
            {
                var m=(WaterfallResearch.Model)((Entry)item.SelectedItem).Value;
                if(component.Items.Count!=m.Rank)
                {
                    updating=true;component.Items.Clear();
                    for(int i=0;i<m.Rank;i++) component.Items.Add(i+1);
                    component.SelectedIndex=component.Items.Count>0 ? 0 : -1;updating=false;
                }
                if(m.Components.Count==0) { plot.Weight=null; plot.Residual=null; plot.Time=null; plot.Invalidate(); info.Text=detail+" | "+m.Method+" r=0"; return; }
                var c=m.Components[Math.Max(0,component.SelectedIndex)];
                int view=Math.Min(2,Math.Max(0,component.SelectedIndex));
                // Component selector chooses the factor, and a separate plot view chooses its quantity.
                plot.X=Enumerable.Range(0,c.Shape.Length).Select(i=>(double)i).ToArray();plot.Y=c.Shape;
                detail+="  |  "+Get("ResearchError")+" "+m.Error.ToString("G4", System.Globalization.CultureInfo.InvariantCulture)+"  |  "+Get("ResearchShape");
                plot.Weight=c.Weight;plot.Residual=c.Residual;plot.Time=result.Hours;plot.TimeParts=result.Parts;
            }
            if(kind.SelectedIndex!=1) plot.Scatter=false;
            if(kind.SelectedIndex!=3){plot.Weight=null;plot.Residual=null;plot.Time=null;plot.TimeParts=null;}
            info.Text=detail+"\n"+Get("ResearchCaution");plot.Invalidate();
        }
    }

    internal sealed class ResearchPlot : Control
    {
        internal double[] X,Y,Second,Weight,Residual,Time;
        internal int[] Parts,TimeParts;
        internal bool Scatter;
        internal ResearchPlot(){DoubleBuffered=true;BackColor=Color.White;ResizeRedraw=true;}
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g=e.Graphics;
            var area=Rectangle.Inflate(ClientRectangle,-45,-25);
            if(area.Width<10 || area.Height<10 || X==null || Y==null) return;
            void Draw(Rectangle a,double[] xs,double[] ys,double[] second,int[] parts,bool scatter)
            {
                if(xs==null||ys==null||xs.Length==0) return;
                bool finite(double v){return !double.IsNaN(v)&&!double.IsInfinity(v);}
                var ids=Enumerable.Range(0,Math.Min(xs.Length,ys.Length)).Where(i=>finite(xs[i])&&finite(ys[i])).ToArray();
                if(ids.Length==0) return;
                double xl=ids.Min(i=>xs[i]),xh=ids.Max(i=>xs[i]),yl=ids.Min(i=>ys[i]),yh=ids.Max(i=>ys[i]);
                if(second!=null) foreach(double v in second) if(finite(v)){yl=Math.Min(yl,v);yh=Math.Max(yh,v);}
                if(xh==xl) xh=xl+1;if(yh==yl) yh=yl+1;
                PointF Pt(int i,double y){return new PointF(a.Left+(float)((xs[i]-xl)/(xh-xl)*a.Width),a.Bottom-(float)((y-yl)/(yh-yl)*a.Height));}
                g.DrawRectangle(Pens.LightGray,a);
                g.DrawString(yl.ToString("G3", System.Globalization.CultureInfo.InvariantCulture),Font,Brushes.Gray,a.Left-40,a.Bottom-12);
                g.DrawString(yh.ToString("G3", System.Globalization.CultureInfo.InvariantCulture),Font,Brushes.Gray,a.Left-40,a.Top);
                g.DrawString(xl.ToString("G4", System.Globalization.CultureInfo.InvariantCulture),Font,Brushes.Gray,a.Left,a.Bottom+2);
                g.DrawString(xh.ToString("G4", System.Globalization.CultureInfo.InvariantCulture),Font,Brushes.Gray,a.Right-42,a.Bottom+2);
                void Line(double[] values,Pen pen,bool dots)
                {
                    PointF prev=PointF.Empty;int last=-2;
                    foreach(int i in ids)
                    {
                        if(i>=values.Length||!finite(values[i])){last=-2;continue;}
                        var p=Pt(i,values[i]);
                        if(dots) g.FillEllipse(pen.Brush,p.X-2,p.Y-2,4,4);
                        else if(last==i-1 && (parts==null||parts[i]==parts[last])) g.DrawLine(pen,prev,p);
                        prev=p;last=i;
                    }
                }
                using(var p=new Pen(Color.RoyalBlue)) Line(ys,p,scatter);
                if(second!=null) using(var p=new Pen(Color.DarkOrange)) Line(second,p,false);
            }
            if(Weight!=null && Time!=null)
            {
                int h=area.Height/3;
                Draw(new Rectangle(area.Left,area.Top,area.Width,h-12),X,Y,null,null,false);
                Draw(new Rectangle(area.Left,area.Top+h,area.Width,h-12),Time,Weight,null,TimeParts,false);
                Draw(new Rectangle(area.Left,area.Top+2*h,area.Width,h-12),Time,Residual,null,TimeParts,false);
            }
            else Draw(area,X,Y,Second,Parts,Scatter);
        }
    }
}
