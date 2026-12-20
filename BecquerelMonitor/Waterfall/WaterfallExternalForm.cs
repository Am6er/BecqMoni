using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static BecquerelMonitor.WaterfallText;

namespace BecquerelMonitor
{
    internal sealed partial class DocWaterfall
    {
        WaterfallExternal.Result externalResult;
        internal void ClearExternal() { externalResult=null; }
        internal string ExternalSummary()
        {
            if(externalResult==null) return Get("ExternalNone");
            var r=externalResult;
            return Get("ExternalCoverage")+" "+r.Coverage.ToString("P1", System.Globalization.CultureInfo.InvariantCulture)+"; "+Get("ExternalTraining")+" r="+r.R.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)
                +"; "+Get("ExternalControl")+" r="+r.ControlR.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)+". "+Get("ExternalCaution");
        }
        internal void ShowExternal()
        {
            if(found==null || found.Blocks.Count<8) {MessageBox.Show(this,Get("ResearchInsufficient"));return;}
            var snapshot=found;
            using(var f=new WaterfallExternalForm(found,externalResult))
            {
                if(f.ShowDialog(this)==DialogResult.OK && !closed && found==snapshot) externalResult=f.Result;
            }
        }
    }

    internal sealed class WaterfallExternalForm : WaterfallAnalysisForm
    {
        readonly WaterfallSearch.Result input;
        readonly Label info=new Label { Dock=DockStyle.Bottom,Height=105,AutoEllipsis=true };
        readonly NumericUpDown window=new InvariantNumericUpDown { Minimum=1,Maximum=86400,Value=300,Width=85 };
        readonly Button open=new Button { Text=Get("ExternalOpen"),AutoSize=true };
        readonly Button apply=new Button { Text=Get("ExternalMatch"),AutoSize=true };
        readonly Button accept=new Button { Text=Get("ExternalAccept"),AutoSize=true,DialogResult=DialogResult.OK };
        readonly ComboBox view=new ComboBox { DropDownStyle=ComboBoxStyle.DropDownList,Width=170 };
        readonly ResearchPlot plot=new ResearchPlot { Dock=DockStyle.Fill };
        WaterfallExternal.Source source;
        bool busy;
        internal WaterfallExternal.Result Result {get;private set;}
        internal WaterfallExternalForm(WaterfallSearch.Result input,WaterfallExternal.Result previous)
        {
            this.input=input;Result=previous;source=previous?.Source;
            Text=Get("ExternalTitle");Width=950;Height=620;
            var top=new FlowLayoutPanel { Dock=DockStyle.Top,Height=42,WrapContents=false };
            top.Controls.AddRange(new Control[]{open,new Label {Text=Get("ExternalWindow"),AutoSize=true},window,apply,view,accept});
            Controls.Add(plot);Controls.Add(info);Controls.Add(top);
            view.Items.AddRange(new object[]{Get("ExternalScatter"),Get("ExternalDetector"),Get("ExternalValues")});
            view.SelectedIndex=0;
            if(previous!=null) window.Value=Math.Max(window.Minimum,Math.Min(window.Maximum,(decimal)previous.WindowSeconds));
            open.Click+=async(s,e)=>
            {
                using(var dialog=new OpenFileDialog {Filter="CSV (*.csv)|*.csv|All files (*.*)|*.*",CheckFileExists=true})
                {
                    if(dialog.ShowDialog(this)!=DialogResult.OK) return;
                    if(dialog.FileName.StartsWith(@"\\")) {info.Text=Get("ExternalLocal");return;}
                    busy=true;EnableButtons(false);
                    try { var path=dialog.FileName; var loaded=await Task.Run(()=>WaterfallExternal.Read(path)); source=loaded;Result=null; await Match(); }
                    catch(Exception ex){info.Text=Get("ExternalError")+" "+ex.Message;}
                    finally{busy=false;EnableButtons(true);}
                }
            };
            apply.Click+=async(s,e)=>
            {
                busy=true;EnableButtons(false);
                try {await Match();} catch(Exception ex){info.Text=Get("ExternalError")+" "+ex.Message;}
                finally{busy=false;EnableButtons(true);}
            };
            window.ValueChanged+=(s,e)=>{if(!busy){Result=null;accept.Enabled=false;Draw();}};
            view.SelectedIndexChanged+=(s,e)=>Draw();
            FormClosing+=(s,e)=>{if(busy) e.Cancel=true;};
            Draw();EnableButtons(true);
        }
        void EnableButtons(bool enabled)
        {open.Enabled=enabled;apply.Enabled=enabled&&source!=null;accept.Enabled=enabled&&Result!=null;window.Enabled=enabled;}
        async Task Match()
        {
            if(source==null)return;
            info.Text=Get("ExternalMatching");
            var src=source;double w=(double)window.Value;
            Result=await Task.Run(()=>WaterfallExternal.Match(src,input,w,CancellationToken.None));
            Draw();
        }
        void Draw()
        {
            if(Result==null){plot.X=null;plot.Y=null;plot.Invalidate();info.Text=Get("ExternalFormat");return;}
            var r=Result;var p=r.Pairs;
            plot.Parts=null;plot.Second=null;plot.Weight=null;plot.Residual=null;plot.Time=null;
            plot.Scatter=view.SelectedIndex==0;
            if(plot.Scatter){plot.X=p.Select(v=>v.External).ToArray();plot.Y=p.Select(v=>v.Detector).ToArray();}
            else
            {
                plot.Parts=p.Select(v=>v.Part).ToArray();
                plot.X=p.Select(v=>(v.Utc-p.First().Utc).TotalHours).ToArray();
                plot.Y=p.Select(v=>view.SelectedIndex==1?v.Detector:v.External).ToArray();
            }
            info.Text=r.Source.Name+" ["+r.Source.Units+"]  "+r.Source.Zone+"  "+r.Source.Location
                +"\n"+r.Source.Sensitivity+" | "+Get("ExternalResolution")+" "+r.Source.ResolutionSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)+" s | "+Get("ExternalClock")+" "+r.Source.ClockSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)+" s" +"\n"+Get("ExternalCoverage")+" "+r.Coverage.ToString("P1", System.Globalization.CultureInfo.InvariantCulture)+"; "+Get("ExternalMissing")+" "+r.Missing
                +"\n"+Get("ExternalTraining")+" r="+r.R.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)+"; "+Get("ExternalControl")+" r="+r.ControlR.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)
                +"\n"+Get(r.SolarTimingReady?"ExternalTimingReady":"ExternalTimingMissing")+" "+Get("ExternalCaution");
            plot.Invalidate();
        }
    }
}
