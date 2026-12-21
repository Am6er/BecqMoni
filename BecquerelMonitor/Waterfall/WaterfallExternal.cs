using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace BecquerelMonitor
{
    internal static class WaterfallExternal
    {
        internal sealed class Row { public DateTime Utc; public double Value; }
        internal sealed class Source
        {
            public string Name, Units, Zone, Location, Sensitivity;
            public double ResolutionSeconds, ClockSeconds;
            public List<Row> Rows=new List<Row>();
        }
        internal sealed class Pair
        {
            public DateTime Utc;
            public double Detector, External;
            public bool Control; public int Part;
        }
        internal sealed class Result
        {
            public Source Source;
            public List<Pair> Pairs=new List<Pair>();
            public int Missing;
            public double R=double.NaN, ControlR=double.NaN, Coverage, WindowSeconds;
            public bool SolarTimingReady;
        }
        static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
        // CSV uses semicolon separators, ISO 8601 timestamps with explicit offset,
        // and invariant decimal points. Metadata lines start with #key=value.
        internal static Source Read(string path)
        {
            var meta=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            var src=new Source();
            bool header=false;
            foreach(string raw in File.ReadLines(path))
            {
                string line=raw.Trim();
                if(line.Length==0) continue;
                if(line.StartsWith("#"))
                {
                    int eq=line.IndexOf('=');
                    if(eq>1) meta[line.Substring(1,eq-1).Trim()]=line.Substring(eq+1).Trim();
                    continue;
                }
                if(!header)
                {
                    if(!line.Equals("utc;value",StringComparison.OrdinalIgnoreCase)) throw new FormatException("Expected utc;value");
                    header=true; continue;
                }
                var fields=line.Split(';');
                if(fields.Length!=2 || !Regex.IsMatch(fields[0],@"(?:Z|[+-]\d{2}:\d{2})$",RegexOptions.IgnoreCase)
                    || !DateTimeOffset.TryParse(fields[0],Inv,DateTimeStyles.None,out var date)
                    || !double.TryParse(fields[1],NumberStyles.Float,Inv,out var value) || double.IsNaN(value)||double.IsInfinity(value))
                    throw new FormatException("Invalid UTC timestamp or value");
                if(src.Rows.Count>=1000000) throw new FormatException("Too many rows");
                src.Rows.Add(new Row { Utc=date.UtcDateTime,Value=value });
            }
            string Get(string key) { return meta.TryGetValue(key,out var v) ? v : ""; }
            double Number(string key)
            {
                if(!double.TryParse(Get(key),NumberStyles.Float,Inv,out var v)||double.IsInfinity(v)||double.IsNaN(v)||v<0)
                    throw new FormatException("Invalid metadata: "+key);
                return v;
            }
            src.Name=Get("source");src.Units=Get("units");src.Zone=Get("timezone");
            src.Location=Get("location");src.Sensitivity=Get("sensitivity");
            src.ResolutionSeconds=Number("resolution_seconds");src.ClockSeconds=Number("clock_uncertainty_seconds");
            if(!header||src.Rows.Count<2||src.Name==""||src.Units==""||src.Zone==""||src.ResolutionSeconds<=0)
                throw new FormatException("Missing metadata or observations");
            src.Rows=src.Rows.OrderBy(x=>x.Utc).ToList();
            for(int i=1;i<src.Rows.Count;i++) if(src.Rows[i].Utc==src.Rows[i-1].Utc) throw new FormatException("Duplicate timestamp");
            return src;
        }
        static double Corr(IEnumerable<Pair> pairs)
        {
            var p=pairs.ToArray();
            if(p.Length<4) return double.NaN;
            double x=p.Average(v=>v.Detector), y=p.Average(v=>v.External);
            double a=0,b=0,c=0;
            foreach(var v in p){double dx=v.Detector-x,dy=v.External-y;a+=dx*dx;b+=dy*dy;c+=dx*dy;}
            return a*b>0 ? Math.Max(-1,Math.Min(1,c/Math.Sqrt(a*b))) : double.NaN;
        }
        internal static Result Match(Source src,WaterfallSearch.Result input,double windowSeconds,CancellationToken token)
        {
            if(src==null||input==null||windowSeconds<0||double.IsNaN(windowSeconds)||double.IsInfinity(windowSeconds))
                throw new ArgumentException();
            var r=new Result {Source=src,WindowSeconds=windowSeconds};
            int split=input.Blocks.Count*2/3, part=0; int previousPart=int.MinValue;
            for(int i=0;i<input.Blocks.Count;i++)
            {
                var block=input.Blocks[i];
                if(block.Part!=previousPart) {part++;previousPart=block.Part;}
                token.ThrowIfCancellationRequested();
                var t=block.Start.AddTicks((block.End-block.Start).Ticks/2);
                int lo=0,hi=src.Rows.Count;
                while(lo<hi){int m=lo+(hi-lo)/2;if(src.Rows[m].Utc<t)lo=m+1;else hi=m;}
                int k=lo;
                if(k==src.Rows.Count || k>0 && (t-src.Rows[k-1].Utc).Duration() <= (src.Rows[k].Utc-t).Duration()) k--;
                if(k<0 || block.Seconds<=0 || (src.Rows[k].Utc-t).Duration().TotalSeconds>windowSeconds)
                {r.Missing++;part++;continue;}
                r.Pairs.Add(new Pair {Utc=t,Detector=block.Counts[input.Groups]/block.Seconds,External=src.Rows[k].Value,
                    Control=i>=split,Part=part*2+(i>=split?1:0)});
            }
            r.Coverage=input.Blocks.Count>0 ? (double)r.Pairs.Count/input.Blocks.Count : 0;
            r.R=Corr(r.Pairs.Where(p=>!p.Control));r.ControlR=Corr(r.Pairs.Where(p=>p.Control));
            // Timing is only one prerequisite. Location and sensitivity must be documented.
            r.SolarTimingReady=src.ClockSeconds<=windowSeconds && src.ResolutionSeconds<=2*windowSeconds
                && !string.IsNullOrWhiteSpace(src.Location) && !string.IsNullOrWhiteSpace(src.Sensitivity)
                && r.Pairs.Any(p=>p.Control) && r.Pairs.Any(p=>!p.Control);
            return r;
        }
    }
}
