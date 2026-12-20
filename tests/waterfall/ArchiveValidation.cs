using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Diagnostics;

// Compile with the .NET Framework C# compiler. The application assembly is loaded
// at runtime so this exercises the actual reader and search in the supplied build.
static class ArchiveValidation
{
    const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic |
        BindingFlags.Instance | BindingFlags.Static;
    static object Field(object o, string name) { return o.GetType().GetField(name,F).GetValue(o); }
    static int Main(string[] args)
    {
        System.Globalization.CultureInfo.CurrentCulture=System.Globalization.CultureInfo.InvariantCulture;
        int failures=0;
        var asm=Assembly.LoadFrom(Path.GetFullPath(args[0]));
        var readerType=asm.GetType("BecquerelMonitor.AswfReader",true);
        var iface=asm.GetType("BecquerelMonitor.IWaterfallReader",true);
        var read=iface.GetMethod("ReadRow");
        var search=asm.GetType("BecquerelMonitor.WaterfallSearch",true);
        var settings=search.GetNestedType("Settings",F);
        var study=search.GetMethod("Study",F);
        foreach(string path in Directory.GetFiles(args[1],"*.aswf"))
        {
            try
            {
                using(var reader=(IDisposable)Activator.CreateInstance(readerType,F,null,new object[]{path},null))
                {
                    long count=(long)iface.GetProperty("Count").GetValue(reader,null);
                    int channels=(int)iface.GetProperty("ChannelCount").GetValue(reader,null);
                    int[] bins=new int[channels];
                    Func<long,DateTime> time = i => {
                        object[] a={i,bins,null};
                        if(!(bool)read.Invoke(reader,a)) return DateTime.MinValue;
                        var row=a[2];
                        long ticks=(long)Field(row,"UtcTicks");
                        if(ticks>0) return new DateTime(ticks,DateTimeKind.Utc);
                        return DateTimeOffset.FromUnixTimeSeconds((long)Field(row,"Timestamp")).UtcDateTime;
                    };
                    DateTime first=time(0), last=time(count-1);
                    Console.WriteLine("inventory rows={0} channels={1} UTC={2:yyyy-MM-dd HH:mm}..{3:yyyy-MM-dd HH:mm}",
                        count,channels,first,last);
                    // Short windows probe the effect of restricted archive context.
                    DateTime[] targets={new DateTime(2026,8,16,1,33,0,DateTimeKind.Utc),
                        new DateTime(2026,8,22,1,1,0,DateTimeKind.Utc),
                        new DateTime(2026,8,22,18,11,0,DateTimeKind.Utc),
                        new DateTime(2026,8,25,12,41,0,DateTimeKind.Utc),
                        new DateTime(2026,9,29,11,31,0,DateTimeKind.Utc),
                        new DateTime(2026,10,30,16,5,0,DateTimeKind.Utc),
                        new DateTime(2026,12,10,8,52,0,DateTimeKind.Utc)};
                    var full=study.Invoke(null,new object[]{reader,0L,count-1,-1,-1,CancellationToken.None,null,Activator.CreateInstance(settings,true)});
                    Console.WriteLine("full valid={0} skipped={1} hits={2}",Field(full,"Valid"),Field(full,"Skipped"),
                        ((System.Collections.ICollection)Field(full,"Hits")).Count);
                    if(count==654 || count==1000)
                    {
                        foreach(var region in (System.Collections.IEnumerable)Field(full,"Regimes"))
                        {
                            long left=(long)Field(region,"First"), right=(long)Field(region,"Last");
                            double ts=0,temp=0;
                            foreach(var block in (System.Collections.IEnumerable)Field(full,"Blocks"))
                            {
                                if((long)Field(block,"First")<left || (long)Field(block,"Last")>right) continue;
                                double t=(double)Field(block,"Temperature"),s=(double)Field(block,"Seconds");
                                if(!double.IsNaN(t)){ ts+=s;temp+=t*s; }
                            }
                            Console.WriteLine(" regime {0}..{1} UTC end={2:MM-dd HH:mm:ss} cps={3:F3} temperature={4:F3}",
                                left+1,right+1,time(right),Field(region,"Rate"),temp/ts);
                        }
                    }
                    foreach(var target in targets)
                    {
                        if(target<first || target>=last) continue;
                        Func<DateTime,long> Lower = t => {
                            long a=0,b=count;
                            while(a<b) { long m=a+(b-a)/2; if(time(m)<t) a=m+1; else b=m; }
                            return a;
                        };
                        long lo=Lower(target.AddMinutes(-30)), hi=Lower(target.AddMinutes(90))-1;
                        if(hi<=lo) continue;
                        if(target.Day==25 && target.Month==8 || target.Month==12)
                        {
                            long index=Lower(target.AddMinutes(5));
                            var sum=iface.GetMethod("Sum");
                            var scale=asm.GetType("BecquerelMonitor.DocWaterfall").GetMethod("Scale",F,null,new[]{typeof(double[]),typeof(int)},null).Invoke(null,
                                new object[]{iface.GetProperty("Calibration").GetValue(reader,null),channels});
                            var sample=sum.Invoke(reader,new object[]{index,index,CancellationToken.None});
                            foreach(int shift in new[]{-1,1})
                            {
                                long l=shift<0?index-3:index+1, h=shift<0?index-1:index+3;
                                if(l<0 || h>=count) continue;
                                var bg=sum.Invoke(reader,new object[]{l,h,CancellationToken.None});
                                var studyClass=asm.GetType("BecquerelMonitor.WaterfallCalibrationStudy");
                                var fit=studyClass.GetMethod("Analyze",F).Invoke(null,new object[]{sample,bg,scale,null});
                                Console.WriteLine(" control {0:MM-dd HH:mm:ss} side={1} dev={2:F2} mix={3:F2} gain={4:F3} p={5:F2} suspect={6} mixed={7}",
                                    time(index),shift,Field(fit,"ValidationDeviance"),Field(fit,"MixtureDeviance"),Field(fit,"MixtureGain"),
                                    Field(fit,"MixtureFraction"),Field(fit,"Suspect"),Field(fit,"IsMixture"));
                                if(target.Month!=12) continue;
                                long[] x=(long[])Field(sample,"Counts"),y=(long[])Field(bg,"Counts");
                                double ratio=(double)Field(sample,"Seconds")/(double)Field(bg,"Seconds");
                                // The application split is 2/3 of the recorded spectrum.
                                // Hold out BOTH control bands here, including the K-40 region.
                                double error=double.PositiveInfinity, fraction=0, gain=1;
                                double[] transformed=null;
                                for(int step=-12;step<=12;step++)
                                {
                                    var g=1.0+step*0.01;
                                    var z=(double[])studyClass.GetMethod("Transform",F).Invoke(null,new object[]{y,0d,g});
                                    for(int m=1;m<=9;m++)
                                    {
                                        double p=m*0.1, dev=0;
                                        for(int start=64;start<2784;start+=32)
                                        {
                                            double u=0,v=0;
                                            for(int j=start;j<start+32;j++) {u+=x[j];v+=ratio*((1-p)*y[j]+p*z[j]);}
                                            v=Math.Max(1e-9,v);
                                            dev+=2*(v-u+(u>0?u*Math.Log(u/v):0));
                                        }
                                        if(dev<error) {error=dev;fraction=p;gain=g;transformed=z;}
                                    }
                                }
                                Console.WriteLine(" fit 64..2783 gain={0:F3} p={1:F2}",gain,fraction);
                                foreach(int low in new[]{3264,5696})
                                {
                                    double total=0,raw=0,mix=0;
                                    for(int ch=low;ch<(low==3264?3488:6176);ch++)
                                    {
                                        total+=x[ch]; raw+=y[ch]*ratio;
                                        mix+=(y[ch]*(1-fraction)+transformed[ch]*fraction)*ratio;
                                    }
                                    if(total!=(low==3264?561:83) || Math.Abs(mix-total)>=Math.Abs(raw-total))
                                        throw new Exception("Hold-out prediction failed");
                                    Console.WriteLine(" ch={0} observed={1} raw={2:F2} mixed={3:F2}",low,total,raw,mix);
                                }
                            }
                        }
                        var cfg=Activator.CreateInstance(settings,true);
                        settings.GetField("Extended",F).SetValue(cfg,true);
                        settings.GetField("Threshold",F).SetValue(cfg,6.5);
                        var sw=Stopwatch.StartNew();
                        var result=study.Invoke(null,new object[]{reader,lo,hi,-1,-1,CancellationToken.None,null,cfg});
                        sw.Stop();
                        var hits=(System.Collections.ICollection)Field(result,"Hits");
                        Console.WriteLine("study targetUTC={0:MM-dd HH:mm} rows={1} hits={2} elapsedMs={3}",
                            target,hi-lo+1,hits.Count,sw.ElapsedMilliseconds);
                        foreach(object hit in hits)
                        {
                            DateTime start=(DateTime)Field(hit,"Start");
                            if(Math.Abs((start-target).TotalMinutes)<=20)
                                Console.WriteLine(" nearby UTC={0:MM-dd HH:mm:ss} score={1:F2}",start,Field(hit,"Score"));
                        }
                    }
                }
            }
            catch(Exception e) { failures++; Console.WriteLine("reader failure {0}",e.GetBaseException().Message); }
        }
        return failures==0 ? 0 : 1;
    }
}
