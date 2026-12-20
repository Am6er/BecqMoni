using System;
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
Console.WriteLine("PASS calibration controls");
return 0;
}
}
