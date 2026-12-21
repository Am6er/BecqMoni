using System;
using System.IO;
using System.Reflection;
using System.Globalization;
using System.Linq;

// Compile with the .NET Framework csc.exe. Run: runner exe pairs.bin output.csv sampleSeconds backgroundSeconds
static class ScaleAuditRunner
{
    const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    static object Get(object x, string name)
    {
        if (x == null) return null;
        var f = x.GetType().GetField(name, F);
        return f == null ? null : f.GetValue(x);
    }
    static string Value(object x, string name) { return Convert.ToString(Get(x, name), CultureInfo.InvariantCulture); }
    static void Main(string[] args)
    {
        bool raw = args.Contains("--raw"), lines = args.Contains("--lines");
        args = args.Where(a=>a!="--raw" && a!="--lines").ToArray();
        if (args.Length != 5 && args.Length != 6) throw new ArgumentException("assembly pairs.bin output.csv sampleSeconds backgroundSeconds [comma-separated coefficients]");
        var asm = Assembly.LoadFrom(Path.GetFullPath(args[0]));
        var slice = asm.GetType("BecquerelMonitor.AswfSlice", true);
        var scaleType = asm.GetType("BecquerelMonitor.PolynomialEnergyCalibration", true);
        var scale = Activator.CreateInstance(scaleType);
        var coefficients = (args.Length == 6 ? args[5] :
            "3.65433919686524,0.410925651361521,4.48813599969944E-05,-1.27668057645201E-08,1.20234609621895E-12")
            .Split(',').Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray();
        scaleType.GetProperty("PolynomialOrder").SetValue(scale, coefficients.Length - 1);
        scaleType.GetProperty("Coefficients").SetValue(scale, coefficients);
        var build = asm.GetType("BecquerelMonitor.WaterfallComparison", true).GetMethod("Build", F);
        double st = double.Parse(args[3], CultureInfo.InvariantCulture), bt = double.Parse(args[4], CultureInfo.InvariantCulture);
        using (var r = new BinaryReader(File.OpenRead(args[1])))
        using (var w = new StreamWriter(args[2]))
        {
            w.WriteLine("pair,mask,IsMixture,Suspect,Aligned,CanAlign,State,Model,EdgeSensitive,SingleGain,MixtureGain,MixtureFraction,Direction,AlignmentRefused,StudyRefused,OverflowLike,SearchDrift,WidthChange,AmbiguousShape,Gain,SingleOffset,Broadening,ValidationDeviance,MixtureDeviance,DriftDeviance,MixtureBase,DriftFrom,DriftTo,PeakValidationDeviance,CenterMismatch,SingleAnchor");
            int pair = 0;
            while (r.BaseStream.Position < r.BaseStream.Length)
            {
                var a = new long[8192]; var b = new long[8192];
                for (int i=0;i<a.Length;i++) a[i]=r.ReadInt64();
                for (int i=0;i<b.Length;i++) b[i]=r.ReadInt64();
                foreach (string mask in new[] {"none","both","sample"})
                {
                    var aa=(long[])a.Clone(); var bb=(long[])b.Clone();
                    if(mask!="none") aa[8191]=0;
                    if(mask=="both") bb[8191]=0;
                    object s=Activator.CreateInstance(slice, true), t=Activator.CreateInstance(slice, true);
                    slice.GetField("Counts",F).SetValue(s,aa); slice.GetField("Seconds",F).SetValue(s,st);
                    slice.GetField("Counts",F).SetValue(t,bb); slice.GetField("Seconds",F).SetValue(t,bt);
                    var result=build.Invoke(null,new object[]{s,t,scale,!raw,false,0d,null});
                    if(lines && mask=="none")
                    {
                        Console.WriteLine("pair="+pair+" aligned="+Value(result,"Aligned")+" cps="+
                            (aa.Sum()/st).ToString("F5",CultureInfo.InvariantCulture)+" / "+
                            (bb.Sum()/bt).ToString("F5",CultureInfo.InvariantCulture));
                        foreach(var line in (System.Collections.IEnumerable)Get(result,"Lines"))
                            Console.WriteLine(Value(line,"Energy")+" "+Value(line,"Difference")+" "+Value(line,"Error"));
                    }
                    var study=Get(result,"Study");
                    double gain = double.NaN;
                    if (Get(study,"IsMixture") is bool && (bool)Get(study,"IsMixture"))
                    {
                        double second, fraction, first;
                        double.TryParse(Value(study,"MixtureGain"), NumberStyles.Float, CultureInfo.InvariantCulture, out second);
                        double.TryParse(Value(study,"MixtureFraction"), NumberStyles.Float, CultureInfo.InvariantCulture, out fraction);
                        if (!double.TryParse(Value(study,"MixtureBase"), NumberStyles.Float, CultureInfo.InvariantCulture, out first)) first=1;
                        gain = Math.Abs(second-1) * fraction >= Math.Abs(first-1) * (1-fraction) ? second : first;
                    }
                    else
                        double.TryParse(Value(study,"Gain"), NumberStyles.Float, CultureInfo.InvariantCulture, out gain);
                    string direction = double.IsNaN(gain) || gain <= 0 ? "unknown" : gain > 1 ? "up" : gain < 1 ? "down" : "same";
                    string state = Value(study,"State");
                    string refused = state == "" ? "" : (state != "Stable" && state != "Compensable").ToString();
                    w.WriteLine(string.Join(",",new[]{pair.ToString(),mask,Value(study,"IsMixture"),Value(result,"Suspect"),
                        Value(result,"Aligned"),Value(result,"CanAlign"),Value(study,"State"),Value(study,"Model"),Value(study,"EdgeSensitive"),
                        Value(study,"SingleGain"),Value(study,"MixtureGain"),Value(study,"MixtureFraction"),direction,
                        ((bool)Get(result,"CanAlign") == false).ToString(),refused,Value(study,"OverflowLike"),
                        Value(study,"SearchDrift"),Value(study,"WidthChange"),Value(study,"AmbiguousShape"),
                        Value(study,"Gain"),Value(study,"SingleOffset"),Value(study,"Broadening"),
                        Value(study,"ValidationDeviance"),Value(study,"MixtureDeviance"),Value(study,"DriftDeviance"),
                        Value(study,"MixtureBase"),Value(study,"DriftFrom"),Value(study,"DriftTo"),
                        Value(study,"PeakValidationDeviance"),Value(study,"CenterMismatch"),Value(study,"SingleAnchor")}));
                }
                pair++;
            }
        }
    }
}
