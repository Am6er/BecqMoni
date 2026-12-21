using System;
using System.Linq;
using BecquerelMonitor;
namespace BecquerelMonitor {
internal class AswfSlice { public long[] Counts; public double Seconds; }
internal class PolynomialEnergyCalibration { public double ChannelToEnergy(double x) { return 3*x; } }
}
class CalibrationProbe {
static AswfSlice Spectrum(double offset,double gain,double blur=1) {
var a=new long[1024];
double[] energies={352,609,662,1120,1461,1764,2204,2615};
for(int i=0;i<a.Length;i++) {
double v=10;
foreach(double e in energies) {
double c=e/3, w=0.07*Math.Sqrt(662*e)/3/2.35482;
v+=800/blur*Math.Exp(-0.5*Math.Pow((i-offset-gain*c)/(gain*w*blur),2));
}
a[i]=(long)Math.Round(v);
}
return new AswfSlice { Counts=a,Seconds=120 };
}
static AswfSlice K(int center) {
var a=new long[1024];
for(int i=0;i<a.Length;i++) a[i]=10+(long)Math.Round(500*Math.Exp(-0.5*Math.Pow((i-center)/9.0,2)));
return new AswfSlice { Counts=a,Seconds=120 };
}
static int Main() {
System.Globalization.CultureInfo.CurrentCulture=System.Globalization.CultureInfo.InvariantCulture;
foreach(int center in new[]{482,487,492}) {
var r=WaterfallCalibrationStudy.Analyze(K(center),K(487),new PolynomialEnergyCalibration(),new[]{1461d});
var p=r.Peaks[0];
Console.WriteLine("K center "+p.SampleCenter+" error "+p.SampleError+" gain "+r.Gain);
if(!r.CanAlign || !r.SingleAnchor || Math.Abs(p.SampleCenter-center)>=0.1 || p.SampleError>=0.1) return 1;
}
var b=Spectrum(0,1); var s=Spectrum(2,1.008);
var multi=WaterfallCalibrationStudy.Analyze(s,b,new PolynomialEnergyCalibration());
Console.WriteLine("multi gain "+multi.Gain+" offset "+multi.Offset);
if(!multi.CanAlign || Math.Abs(multi.Gain-1.008)>0.01 || Math.Abs(multi.Offset-2)>2) return 2;
var scale=new PolynomialEnergyCalibration();
var stable=WaterfallCalibrationStudy.Analyze(b,b,scale);
if(!stable.CanAlign || double.IsNaN(stable.Gain) || double.IsNaN(stable.Offset) || Math.Abs(stable.Gain-1)>1e-8 || Math.Abs(stable.Offset)>1e-6) return 3;
var stronger=Spectrum(0,1);
for(int i=0;i<stronger.Counts.Length;i++) stronger.Counts[i]=2*stronger.Counts[i]-10;
var amplitude=WaterfallCalibrationStudy.Analyze(stronger,b,scale);
if(!amplitude.CanAlign || amplitude.Suspect || double.IsNaN(amplitude.Gain) || Math.Abs(amplitude.Gain-1)>0.001) return 7;
var mixed=Spectrum(0,1.08);
for(int i=0;i<1024;i++) mixed.Counts[i]=(mixed.Counts[i]+b.Counts[i])/2;
var m=WaterfallCalibrationStudy.Analyze(mixed,b,scale);
Console.WriteLine("mixed: gain="+m.MixtureGain+" fraction="+m.MixtureFraction+" D1="+m.ValidationDeviance+" D2="+m.MixtureDeviance);
if(m.CanAlign || !m.Suspect || !m.IsMixture) return 4;
var broad=WaterfallCalibrationStudy.Analyze(Spectrum(0,1,1.8),b,scale);
Console.WriteLine("broadened: suspect="+broad.Suspect+" mixture="+broad.IsMixture+" align="+broad.CanAlign);
foreach(var p in broad.Peaks) Console.WriteLine(p.Energy+" kept "+p.Accepted+" width "+p.SampleFwhm+" / "+p.BackgroundFwhm);
var potassium=broad.Peaks.Find(p=>p.Energy==1461);
if(double.IsNaN(potassium.SampleFwhm) || double.IsNaN(potassium.BackgroundFwhm) || broad.CanAlign || broad.IsMixture || !broad.Suspect || !potassium.Accepted ||
   Math.Abs(potassium.SampleFwhm-41.31)>3 || Math.Abs(potassium.BackgroundFwhm-22.95)>1 ||
   Math.Abs(potassium.SampleCenter-potassium.BackgroundCenter)>0.25) return 5;
for(int i=0;i<s.Counts.Length;i++) s.Counts[i]+=(long)(1500*Math.Exp(-0.5*Math.Pow((i-280)/7.0,2)));
var added=WaterfallCalibrationStudy.Analyze(s,b,scale);
Console.WriteLine("shift with extra line: gain="+added.Gain+" extra ch="+added.AddedLineChannel);
if(double.IsNaN(added.AddedLineChannel) || !double.IsNaN(added.AddedLineValidationDeviance) || Math.Abs(added.AddedLineChannel-280)>32) return 6;
var weak=WaterfallCalibrationStudy.Analyze(new AswfSlice {Counts=new long[1024],Seconds=1},b,scale);
if(weak.Suspect || weak.CanAlign || weak.IsMixture) return 8;
var quality=WaterfallCalibrationStudy.Analyze(K(487),K(487),scale,new[]{1461d});
if(!quality.CanAlign || !quality.SingleAnchor) return 9;
void CheckTime(string kind,AswfSlice[] blocks,WaterfallCalibrationStudy.Trend expected,bool blocked) {
    var r=WaterfallCalibrationStudy.Analyze(K(487),K(487),scale,new[]{1461d});
    for(int i=0;i<blocks.Length;i++) blocks[i].Counts[1023]=100000*i;
    WaterfallCalibrationStudy.CheckTime(r,blocks,null,scale);
    Console.WriteLine(kind+" pattern="+r.TimePattern+" span="+r.TimeSpanGain+" blocked="+r.Suspect);
    if(r.TimePattern!=expected || r.Suspect!=blocked || r.CanAlign==blocked || r.Timeline.Count!=blocks.Length ||
       r.Timeline.Last().EdgeRate!=100000*(blocks.Length-1)/120.0) throw new Exception(kind);
}
CheckTime("constant",Enumerable.Range(0,12).Select(i=>K(487)).ToArray(),WaterfallCalibrationStudy.Trend.Constant,false);
CheckTime("linear",Enumerable.Range(0,12).Select(i=>K(481+i)).ToArray(),WaterfallCalibrationStudy.Trend.Linear,true);
CheckTime("step",Enumerable.Range(0,12).Select(i=>K(i<6?480:494)).ToArray(),WaterfallCalibrationStudy.Trend.Step,true);
CheckTime("one row",new[]{K(487)},WaterfallCalibrationStudy.Trend.Insufficient,false);
WaterfallCalibrationStudy.CheckTime(quality,new[]{K(487)},new[]{K(480),K(494)},scale);
if(!quality.SidesDisagree || !quality.Suspect || quality.CanAlign) return 10;
var ramp=Spectrum(0,1);
var smooth=Enumerable.Range(0,65).Select(i=>Spectrum(0,1+i*0.08/64)).ToArray();
for(int i=0;i<1024;i++) ramp.Counts[i]=(long)Math.Round(smooth.Average(v=>(double)v.Counts[i]));
var drift=WaterfallCalibrationStudy.Analyze(ramp,b,scale);
Console.WriteLine("drift="+drift.Model+" D="+drift.DriftDeviance+" mix="+drift.MixtureDeviance);
if(!drift.Suspect || drift.IsMixture || drift.CanAlign || drift.Model!=WaterfallCalibrationStudy.ResponseModel.Continuous) return 11;
var shifted=Enumerable.Range(0,12).Select(i=>Spectrum(0,1.078)).ToArray();
foreach(var block in shifted)
    for(int i=0;i<1024;i++) block.Counts[i]+=(long)Math.Round(300*Math.Exp(-0.5*Math.Pow((i-525)/10.0,2)));
var sum=new AswfSlice{Seconds=shifted.Sum(v=>v.Seconds),
    Counts=Enumerable.Range(0,1024).Select(i=>shifted.Sum(v=>v.Counts[i])).ToArray()};
var moved=WaterfallCalibrationStudy.Analyze(sum,b,scale);
WaterfallCalibrationStudy.CheckTime(moved,shifted,new[]{b,b},scale);
Console.WriteLine("shifted K "+moved.TimeBlocks+" blocks off centre="+moved.OffCenter+" align="+moved.CanAlign);
if(!moved.OffCenter || moved.TimeBlocks!=12 || moved.TimePattern!=WaterfallCalibrationStudy.Trend.Constant ||
    moved.SidesDisagree || !moved.CanAlign || Math.Abs(moved.Gain-1.078)>0.005) return 12;
if(Math.Abs(WaterfallCalibrationStudy.JointScore(4,0,0.5)-8*Math.Log(3))>1e-10) return 13;
Console.WriteLine("PASS calibration controls");
return 0;
}
}
