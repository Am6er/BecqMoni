using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using static BecquerelMonitor.DriftPreview;

namespace BecquerelMonitor
{
    // All four views share a viewport in energy and elapsed time. Only display pixels are averaged.
    internal sealed class DriftView
    {
        internal DriftRead.Sample S;
        internal DriftPath P;
        internal bool Full;
        internal double X0,X1,Y0,Y1;
        internal event Action Changed;
        internal bool Average;
        internal void SetAverage(bool value){Average=value;Changed?.Invoke();}
        internal double Fraction(long ticks)=>DriftPlot.Position(Ticks(0),Ticks(1),ticks);
        internal void Focus(int a,int b){
            double l=Fraction(S.D.Begin[a]),r=Fraction(S.D.End[b-1]);
            double width=Energy(1)-Energy(0);
            if(S.D.P==null||width<=0||Energy(1)<1461){Zoom(.5,(l+r)/2,1,(r-l)*2);return;}
            Zoom((1461-Energy(0))/width,(l+r)/2,550/width,Math.Max(.003,(r-l)*2.5));
        }
        internal DriftView Snapshot()=>new DriftView{Full=Full,S=S,P=P,X0=X0,X1=X1,Y0=Y0,Y1=Y1};
        internal void Bind(DriftRead.Sample s,DriftPath p){
            bool reset=S!=s;S=s;P=p;
            if(reset)Reset();else Changed?.Invoke();
        }
        internal void Reset(){X0=Y0=0;X1=Y1=1;Changed?.Invoke();}
        internal void Zoom(double x,double y,double w,double h){
            w=Math.Min(1,Math.Max(.003,w));h=Math.Min(1,Math.Max(.003,h));
            X0=Math.Max(0,Math.Min(1-w,x-w/2));X1=X0+w;
            Y0=Math.Max(0,Math.Min(1-h,y-h/2));Y1=Y0+h;
            Changed?.Invoke();
        }
        // Extend terminal centres by half the local channel pitch. No polynomial extrapolation.
        internal static double Low(double[] e)=>e[0]-.5*(e[1]-e[0]);
        internal static double High(double[] e)=>e.Last()+.5*(e.Last()-e[e.Length-2]);
        internal double Energy(double f){
            double lo=Low(S.D.E),hi=High(S.D.E);
            if(!Full && S.D.P!=null){
                lo=0;hi=2800;
            }
            return f==1?hi:lo+f*(hi-lo);
        }
        internal long Ticks(double f){
            long a=S.D.Begin[S.L],b=S.D.End[S.R-1];
            return f==0?a:f==1?b:a+(long)Math.Round(f*(b-a));
        }
        internal static string Clock(long t){
            try{return DateTimeOffset.FromUnixTimeSeconds(0).AddTicks(t).ToLocalTime().ToString("HH:mm:ss");}
            catch(ArgumentException){return "—";}
        }
        // Inverse of the original scale, before multiplication by the per-row gain.
        internal static double Channel(DriftRead.Record d,double energy){


            if(energy<=d.E[0])return (energy-d.E[0])/(d.E[1]-d.E[0]);
            if(energy>=d.E.Last())return d.Channels-1+(energy-d.E.Last())/(d.E.Last()-d.E[d.Channels-2]);
            if(d.P==null)return energy;
            int i=Math.Min(d.Channels-1,Math.Max(1,d.Index(energy)));
            double a=i-1,b=i;
            for(int k=0;k<30;k++){
                double m=(a+b)/2;if(d.Energy(m)<energy)a=m;else b=m;
            }
            return (a+b)/2;
        }
        static readonly Color[] colors={Color.FromArgb(7,21,46),Color.FromArgb(17,70,105),
            Color.FromArgb(36,161,160),Color.FromArgb(142,225,147),Color.FromArgb(255,222,98),Color.FromArgb(245,109,45)};
        static int ColorAt(double rate){
            double u=Math.Min(5,Math.Log(1+rate*760)*.855);
            int i=Math.Min(4,(int)u);double t=u-i;
            var a=colors[i];var b=colors[i+1];
            return Color.FromArgb((int)(a.R+(b.R-a.R)*t),(int)(a.G+(b.G-a.G)*t),(int)(a.B+(b.B-a.B)*t)).ToArgb();
        }
        // Union of statuses across rows contributing to a pixel: 1 valid, 2 absent, 3 partial.
        internal static double EndEdge(double gain)=>gain>1?8190.5/gain+.5:8192;
        internal static byte Coverage(double a,double b,double channels)=>
            a>=channels||b<=0?(byte)2:a< -1e-9||b>channels+1e-9?(byte)3:(byte)1;
        internal static byte CorrectedCoverage(double a,double b,double limit){
            if(limit<8191&&b>8191&&a<8192)return (byte)(a>=8191&&b<=8192?1:3);
            // The stored integer bin cannot resolve sub-bin exposure.
            if(b>Math.Floor(limit)&&a<Math.Ceiling(limit))return 3;
            return Coverage(a,b,limit);
        }
        // Measure the union of real-time intervals, independently of live exposure.
        internal static double[] TimeCoverage(long[] starts,long[] ends,long[] live,int first,int stop,long top,long bottom,int height){
            var covered=new double[height];
            long until=top;
            double scale=height/Math.Max(1d,bottom-top);
            foreach(int i in Enumerable.Range(first,stop-first).OrderBy(k=>starts[k])){
                if(live[i]<=0||starts[i]==long.MinValue)continue;
                long l=Math.Max(until,starts[i]),r=Math.Min(bottom,ends[i]);
                if(r<=l)continue;
                double a=(l-top)*scale,b=(r-top)*scale;
                for(int y=(int)a;y<height&&y<b;y++)
                    covered[y]+=Math.Min(y+1,b)-Math.Max(y,a);
                until=r;
            }
            return covered;
        }
        internal static int Pixel(byte energy,double time,double exposure,double counts,int x,int y){
            if(exposure<=0||time<=0)return Color.LightGray.ToArgb();
            // The time-status margin is independent of energy calibration.
            if(time<1-1e-9&&x<3)return Color.Tan.ToArgb();
            if((energy&1)==0)return Color.LightGray.ToArgb();
            if(energy==3)return Color.Tan.ToArgb();
            return ColorAt(counts/exposure);
        }
        internal static void MarkTail(Graphics g,Rectangle box,double left,double right,double start,Font font){
            if(right<=start||right<=left)return;
            int x=box.Left+(int)Math.Max(0,box.Width*(start-left)/(right-left));
            int width=box.Right-x;
            if(width<=0)return;
            using(var brush=new SolidBrush(Color.FromArgb(25,Color.DarkOrange)))
                g.FillRectangle(brush,x,box.Top,width,box.Height);
            g.FillRectangle(Brushes.DarkOrange,x,box.Top,width,3);
            string warning=T("Ограниченная коррекция","Limited correction");
            var size=g.MeasureString(warning,font);
            float at=Math.Max(box.Left,box.Right-size.Width-3);
            g.FillRectangle(Brushes.LemonChiffon,at,box.Top+3,size.Width,size.Height);
            g.DrawString(warning,font,Brushes.Black,at,box.Top+3);
        }
        internal Bitmap Raster(bool after,int w,int h,CancellationToken token){
            var s=S;var d=s.D;
            var pixels=new int[w*h];var sum=new double[pixels.Length];var weights=new double[h];
            var axis=new double[w+1];
            for(int x=0;x<=w;x++)axis[x]=Channel(d,Energy(X0+(X1-X0)*x/w));
            long top=Ticks(Y0),bottom=Ticks(Y1);
            double span=Math.Max(1,bottom-top);
            var time=TimeCoverage(d.Begin,d.End,d.Us,s.L,s.R,top,bottom,h);
            // Pre-compute pixel weights for the common native grid once per view.
            var start=new int[d.Channels];var end=new int[d.Channels];
            var left=new double[w];var right=new double[w];var factor=new double[w];
            for(int x=0;x<w;x++){
                left[x]=axis[x]+.5;right[x]=axis[x+1]+.5;
                factor[x]=1/Math.Max(1e-12,right[x]-left[x]);
            }
            int next=0;
            for(int c=0;c<d.Channels;c++){
                while(next<w&&right[next]<=c)next++;
                start[c]=next;
                int e=next;while(e<w&&left[e]<c+1)e++;
                end[c]=e;
            }
            var row=new double[w];var state=new byte[w];var flags=new byte[pixels.Length];
            var full=new bool[h];var raw=new uint[d.Channels];
            for(int r=0;r<s.N;r++){
                if((r&63)==0)token.ThrowIfCancellationRequested();
                int i=s.L+r;
                if(d.End[i]==long.MinValue||d.Begin[i]==long.MinValue||d.Us[i]==0)continue;
                double y0=(double)(d.Begin[i]-top)*h/span,y1=(double)(d.End[i]-top)*h/span;
                if(y1<=0||y0>=h||y1<=y0)continue;
                double gain=after?P.G[r]:1;
                if(gain==1){
                    var entries=d.Rows[i];
                    for(int y=Math.Max(0,(int)y0);y<h&&y<y1;y++){
                        double part=(Math.Min(y+1,y1)-Math.Max(y,y0))/(y1-y0);
                        full[y]=true;weights[y]+=part*d.Us[i]/1e6;
                        for(int j=0;j<entries.Length;j++){
                            int c=(int)(entries[j]>>16);uint n=entries[j]&65535;
                            if(n==65535)n=entries[++j];
                            for(int x=start[c];x<end[c];x++)
                                sum[y*w+x]+=part*n*(Math.Min(right[x],c+1)-Math.Max(left[x],c))*factor[x];
                        }
                    }
                    continue;
                }
                Array.Clear(raw,0,raw.Length);d.Expand(i,raw);
                var counts=DriftRead.ShiftCounts(raw,gain,i);
                double limit=EndEdge(gain);
                for(int x=0;x<w;x++){
                    double a=left[x],b=right[x];
                    state[x]=CorrectedCoverage(a,b,limit);
                    double v=0;
                    for(int c=Math.Max(0,(int)a);c<b&&c<counts.Length;c++)
                        v+=counts[c]*(Math.Min(b,c+1)-Math.Max(a,c));
                    row[x]=v/Math.Max(1e-12,b-a);
                }
                for(int y=Math.Max(0,(int)y0);y<h&&y<y1;y++){
                    double f=(Math.Min(y+1,y1)-Math.Max(y,y0))/(y1-y0);
                    weights[y]+=f*d.Us[i]/1e6;
                    for(int x=0;x<w;x++){sum[y*w+x]+=row[x]*f;flags[y*w+x]|=state[x];}
                }
            }
            for(int y=0;y<h;y++)for(int x=0;x<w;x++){
                int p=y*w+x;if(full[y])flags[p]|=Coverage(left[x],right[x],d.Channels);
                pixels[p]=Pixel(flags[p],time[y],weights[y],sum[p],x,y);
            }
            var map=new Bitmap(w,h,PixelFormat.Format32bppArgb);
            try{
                var bits=map.LockBits(new Rectangle(0,0,w,h),ImageLockMode.WriteOnly,map.PixelFormat);
                try{Marshal.Copy(pixels,0,bits.Scan0,pixels.Length);}finally{map.UnlockBits(bits);}
                return map;
            }catch{map.Dispose();throw;}
        }
    }
    internal sealed class DriftMap:Control
    {
        readonly DriftView v;
        readonly bool after;
        Bitmap cache;
        CancellationTokenSource rendering;
        string error;
        internal bool Ready=>cache!=null;
        async void RenderMap(){
            var job=rendering=new CancellationTokenSource();
            var snap=v.Snapshot();int w=Math.Min(1500,box.Width),h=Math.Min(1100,box.Height);
            if(v.Average){
                // Aggregate display bins only. Both panels use the same physical viewport.
                w=Math.Min(w,Math.Max(56,(int)Math.Round((snap.Energy(snap.X1)-snap.Energy(snap.X0))/6)));
                h=Math.Min(h,Math.Max(50,(int)Math.Round((snap.Ticks(snap.Y1)-snap.Ticks(snap.Y0))/6e8)));
            }
            try{
                await Task.Delay(45,job.Token);
                var bmp=await Task.Run(()=>snap.Raster(after,w,h,job.Token),job.Token);
                if(job!=rendering||IsDisposed){bmp.Dispose();return;}
                cache=bmp;
            }catch(OperationCanceledException){}
            catch(Exception ex){if(job==rendering)error=ex.Message;}
            finally{job.Dispose();if(job==rendering){rendering=null;if(!IsDisposed)Invalidate();}}
        }
        Point? first;
        Rectangle box,selection;
        internal DriftMap(DriftView view,bool corrected){
            v=view;after=corrected;v.Changed+=Clear;
            DoubleBuffered=true;Dock=DockStyle.Fill;BackColor=Color.White;Cursor=Cursors.Cross;
            AccessibleName=after?T("После коррекции","Corrected"):T("Исходная","Original");
        }
        void Clear(){rendering?.Cancel();rendering=null;error=null;cache?.Dispose();cache=null;selection=Rectangle.Empty;first=null;Invalidate();}
        protected override void Dispose(bool disposing){if(disposing){v.Changed-=Clear;rendering?.Cancel();rendering=null;cache?.Dispose();}base.Dispose(disposing);}
        protected override void OnResize(EventArgs e){base.OnResize(e);Clear();}
        double X(int x)=>v.X0+(v.X1-v.X0)*(x-box.Left)/box.Width;
        double Y(int y)=>v.Y0+(v.Y1-v.Y0)*(y-box.Top)/box.Height;
        protected override void OnMouseDown(MouseEventArgs e){
            Focus();if(e.Button==MouseButtons.Right){v.Reset();return;}
            if(box.Contains(e.Location)){first=e.Location;Capture=true;}
        }
        protected override void OnMouseMove(MouseEventArgs e){
            if(first==null)return;
            var a=first.Value;
            selection=Rectangle.Intersect(box,Rectangle.FromLTRB(Math.Min(a.X,e.X),Math.Min(a.Y,e.Y),Math.Max(a.X,e.X),Math.Max(a.Y,e.Y)));
            Invalidate();
        }
        protected override void OnMouseUp(MouseEventArgs e){
            if(first==null)return;
            first=null;Capture=false;var r=selection;selection=Rectangle.Empty;Invalidate();
            if(r.Width>6&&r.Height>6)v.Zoom(X(r.Left+r.Width/2),Y(r.Top+r.Height/2),X(r.Right)-X(r.Left),Y(r.Bottom)-Y(r.Top));
        }
        protected override void OnMouseWheel(MouseEventArgs e){
            if(!box.Contains(e.Location))return;
            double f=e.Delta>0?.65:1/.65;
            v.Zoom(X(e.X),Y(e.Y),(v.X1-v.X0)*f,(v.Y1-v.Y0)*f);
        }
        static string DateLabel(long ticks){
            try{return DateTimeOffset.FromUnixTimeSeconds(0).AddTicks(ticks).ToLocalTime().ToString("dd.MM.yy");}
            catch(ArgumentException){return "—";}
        }
        protected override void OnPaint(PaintEventArgs e){
            var g=e.Graphics;
            if(v.S==null||after&&v.P?.G==null){
                g.DrawString(v.S==null?T("Спектрограмма","Spectrogram"):
                    T("Нет подтверждённой поправки.","No confirmed correction."),Font,Brushes.DimGray,8,12);return;
            }
            int m=TextRenderer.MeasureText("00:00:00",Font).Width+18;
            box=new Rectangle(m,Font.Height*2,Width-m-28,Height-Font.Height*5);
            if(box.Width<40||box.Height<40)return;
            if(cache==null){
                if(rendering==null&&error==null)RenderMap();
                g.DrawString(error??T("Строим карту…","Rendering…"),Font,Brushes.SlateGray,box.Left,box.Top);
                return;
            }
            g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode=System.Drawing.Drawing2D.PixelOffsetMode.Half;
            g.DrawImage(cache,box);
            if(after&&v.P.Taper)
                DriftView.MarkTail(g,box,v.Energy(v.X0),v.Energy(v.X1),v.S.D.Energy(7167.5),Font);
            g.DrawString(AccessibleName+"   ·   "+DateLabel(v.Ticks(v.Y0)),Font,Brushes.MidnightBlue,box.Left,2);
            for(int k=0;k<=4;k++){
                int y=box.Top+box.Height*k/4;
                long t=v.Ticks(Y(y));
                if(v.Ticks(v.Y1)-v.Ticks(v.Y0)>=TimeSpan.TicksPerDay)
                    g.DrawString(DateLabel(t).Substring(0,Math.Min(5,DateLabel(t).Length)),Font,Brushes.SlateGray,2,y-Font.Height-1-(k==4?Font.Height/2:0));
                g.DrawString(DriftView.Clock(t),Font,Brushes.Black,2,y-(k==4?Font.Height/2:0));
            }
            int n=Math.Max(1,Math.Min(8,box.Width/74));
            for(int k=0;k<=n;k++){
                int x=box.Left+box.Width*k/n;string label=v.Energy(X(x)).ToString("0.#");
                g.DrawString(label,Font,Brushes.Black,Math.Max(box.Left-3,x-g.MeasureString(label,Font).Width/2),box.Bottom+2);
            }
            g.DrawString(v.S.D.P==null?T("Канал","Channel"):T("Энергия, кэВ","Energy, keV"),Font,Brushes.Black,box.Left,box.Bottom+Font.Height+4);
            if(!selection.IsEmpty)g.DrawRectangle(Pens.White,selection);
        }
    }
}
