using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using static BecquerelMonitor.DriftPreview;

namespace BecquerelMonitor
{
    internal sealed class DriftPlot:Control
    {
        internal DriftRead.Sample Data;
        internal DriftPath Path;
        internal bool Log,Delta,Full;
        double lo,hi;
        Rectangle box;
        int cursor=-1,drag=-1;
        readonly Color blue=Color.FromArgb(20,100,180),orange=Color.FromArgb(206,73,17);
        internal DriftPlot(){
            Dock=DockStyle.Fill;DoubleBuffered=true;BackColor=Color.White;Cursor=Cursors.Cross;
        }
        internal void Zoom(double center,double width){
            if(Data==null)return;
            var e=Data.D.E;
            double left=DriftView.Low(e),right=DriftView.High(e);
            if(!Full && Data.D.P!=null){
                left=0;right=2800;
            }
            width=Math.Max(2,width);
            center=Math.Max(left,Math.Min(right,center));
            lo=Math.Max(left,center-width);hi=Math.Min(right,center+width);
            if(hi<=lo){lo=left;hi=right;}
            Invalidate();
        }
        double At(int x)=>lo+(hi-lo)*(x-box.Left)/Math.Max(1,box.Width);
        protected override void OnMouseWheel(MouseEventArgs e){
            if(Data==null||!box.Contains(e.Location))return;
            Zoom(At(e.X),Math.Max(2,(hi-lo)*(e.Delta>0?.32:.78)));
        }
        protected override void OnMouseDown(MouseEventArgs e){
            if(Data==null)return;
            if(e.Button==MouseButtons.Right){Zoom(0,double.MaxValue);return;}
            if(box.Contains(e.Location)){drag=e.X;Capture=true;}
        }
        protected override void OnMouseUp(MouseEventArgs e){
            if(drag<0)return;
            int x=drag;drag=-1;Capture=false;
            if(Math.Abs(x-e.X)>8)Zoom((At(x)+At(e.X))/2,Math.Abs(At(x)-At(e.X))/2);
            else Zoom(At(x),Math.Max(2,(hi-lo)/4));
        }
        protected override void OnMouseMove(MouseEventArgs e){
            cursor=box.Contains(e.Location)?e.X:-1;Invalidate();
        }
        protected override void OnMouseLeave(EventArgs e){cursor=-1;Invalidate();}
        protected override void OnPaint(PaintEventArgs e){
            var g=e.Graphics;
            if(Data==null||Width<220||Height<135)return;
            int margin=Math.Max(78,Font.Height*5);
            box=new Rectangle(margin,Font.Height*2,Width-margin-36,Height-6*Font.Height);
            if(box.Width<1||box.Height<20)return;
            if(hi<=lo)Zoom(0,double.MaxValue);
            var s=Data;var d=s.D;
            int w=box.Width;var before=new double[w+1];var after=new double[w+1];
            bool corrected=Path?.G!=null;
            // Integrate each native bin over the visible pixel footprint. No changes to counts.
            var axis=new double[w+2];var bounds=new double[w+2];
            for(int j=0;j<axis.Length;j++){
                bounds[j]=Math.Max(lo,Math.Min(hi,lo+(hi-lo)*(j-.5)/w));
                axis[j]=DriftView.Channel(d,bounds[j]);
            }
            var flags=new byte[w+1];
            void Sample(long[] counts,double scale,double[] dest){
                for(int j=0;j<=w;j++){
                    double a=axis[j]*scale+.5,b=axis[j+1]*scale+.5;
                    if(!(b>a)||!(bounds[j+1]>bounds[j])){
                        dest[j]=double.NaN;flags[j]=2;continue;
                    }
                    byte coverage=DriftView.Coverage(a,b,counts.Length);
                    if(dest==after){
                        coverage=(byte)(DriftView.CorrectedCoverage(a,b,Path.CoverageMin)|DriftView.CorrectedCoverage(a,b,Path.CoverageMax));
                        flags[j]|=coverage;
                    }
                    if(coverage!=1&&!(coverage==3&&!Delta&&dest==after&&b>8191&&a<8192)){dest[j]=double.NaN;continue;}
                    double mass=0;
                    for(int c=Math.Max(0,(int)a);c<b&&c<counts.Length;c++)
                        mass+=counts[c]*(Math.Min(c+1,b)-Math.Max(c,a));
                    dest[j]+=mass/(bounds[j+1]-bounds[j]);
                }
            }
            Sample(s.Sum,1,before);
            if(corrected)Sample(Path.Integrated,1,after);
            bool diff=Delta&&corrected;
            if(diff)for(int j=0;j<=w;j++)after[j]-=before[j];
            double top=0,small=double.PositiveInfinity;
            foreach(var array in new[]{before,after}) {
                if(diff&&array==before)continue;
                foreach(double v in array)if(!double.IsNaN(v)){
                    top=Math.Max(top,Math.Abs(v));if(v>0)small=Math.Min(small,v);
                }
            }
            bool log=Log&&!diff&&top>0;
            double high=log?Math.Log10(top)+.12:Math.Max(1,top*1.12);
            double low=diff?-high:log?Math.Log10(small)-.12:0;
            if(corrected)for(int j=0;j<=w;j++){
                if(flags[j]>1)g.DrawLine(flags[j]==2?Pens.LightGray:Pens.Tan,box.Left+j,box.Top,box.Left+j,box.Bottom);
            }
            Axes(g,low,high,log);
            void Draw(double[] a,Color color){
                using(var pen=new Pen(color,1.6f)){
                    Point? prev=null;
                    for(int j=0;j<=w;j++){
                        if(double.IsNaN(a[j])||log&&a[j]<=0){prev=null;continue;}
                        var p=new Point(box.Left+j,Y(log?Math.Log10(a[j]):a[j],low,high));
                        if(prev.HasValue)g.DrawLine(pen,prev.Value,p);else g.DrawLine(pen,p.X,p.Y,p.X+1,p.Y);
                        prev=p;
                    }
                }
            }
            if(!diff)Draw(before,blue);
            if(corrected)Draw(after,orange);
            if(corrected&&Path.Taper)DriftView.MarkTail(g,box,lo,hi,d.Energy(7167.5),Font);
            using(var ink=new SolidBrush(blue))g.DrawString(diff?T("Разность","Difference"):T("Исходная","Original"),Font,ink,box.Left,2);
            if(corrected&&!diff)using(var ink=new SolidBrush(orange))g.DrawString(T("После · просмотр","After · preview"),Font,ink,box.Left+115,2);
            string unit=d.P==null?T("Канал · имп.","Channel · counts"):T("Энергия, кэВ · имп./кэВ","Energy, keV · counts/keV");
            if(cursor>=box.Left&&cursor<=box.Right){
                int i=cursor-box.Left;
                unit+="     "+At(cursor).ToString("F2")+"    ";
                if(double.IsNaN(before[i]))unit+=T("Нет данных","No coverage");
                else if(corrected&&!diff&&axis[i+1]+.5>8191&&axis[i]+.5<8192)
                    unit+=T("Последний канал (возможное переполнение), имп. ","Last bin (possible overflow), counts ")+Path.Integrated[8191];
                else if(corrected&&flags[i]>1)unit+=flags[i]==2?T("Нет данных","No coverage"):T("Частичное покрытие","Partial coverage");
                else unit+=diff?"Δ = "+after[i].ToString("G5"):before[i].ToString("G5")+(corrected?"   →   "+after[i].ToString("G5"):"");
            }
            Footer(g,unit);
        }
        int Y(double v,double a,double b)=>box.Bottom-(int)Math.Round((v-a)/(b-a)*box.Height);
        void Axes(Graphics g,double a,double b,bool log){
            for(int k=0;k<=4;k++){
                int y=box.Bottom-box.Height*k/4;double t=a+(b-a)*k/4;
                g.DrawLine(Pens.Gainsboro,box.Left,y,box.Right,y);
                string label=(log?Math.Pow(10,t):t).ToString("G5");
                g.DrawString(label,Font,Brushes.Black,box.Left-5-g.MeasureString(label,Font).Width,y-Font.Height/2);
                int x=box.Left+box.Width*k/4;
                label=At(x).ToString("F1");
                g.DrawString(label,Font,Brushes.Black,x-g.MeasureString(label,Font).Width/2,box.Bottom+4);
            }
            g.DrawRectangle(Pens.SlateGray,box);
        }
        void Footer(Graphics g,string text){
            if(cursor>=box.Left&&cursor<=box.Right)g.DrawLine(Pens.Gray,cursor,box.Top,cursor,box.Bottom);
            if(drag>=0&&cursor>=0)using(var fill=new SolidBrush(Color.FromArgb(40,blue)))
                g.FillRectangle(fill,Math.Min(cursor,drag),box.Top,Math.Abs(cursor-drag),box.Height);
            g.DrawString(text,Font,Brushes.Black,box.Left,box.Bottom+Font.Height+9);
        }
        internal static double Position(long start,long end,long t)=>
            (double)(t-start)/Math.Max(1L,end-start);
    }
}
