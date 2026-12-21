using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Threading;
using BecquerelMonitor;

sealed class SliceReader : IWaterfallReader, IDisposable
{
    readonly BinaryReader input;
    readonly long[] ticks;
    readonly double[] live;
    readonly long start;
    public long Count => ticks.Length;
    public int ChannelCount { get; private set; }
    public double[] Calibration { get; private set; }
    public SliceReader(string path)
    {
        input=new BinaryReader(File.OpenRead(path));
        int n=input.ReadInt32(); ChannelCount=input.ReadInt32();
        int degree=input.ReadInt32();
        Calibration=new double[degree];
        for(int i=0;i<degree;i++) Calibration[i]=input.ReadDouble();
        ticks=new long[n]; live=new double[n]; start=12+8L*degree;
        for(int i=0;i<n;i++)
        {
            ticks[i]=input.ReadInt64(); live[i]=input.ReadDouble();
            input.BaseStream.Seek(ChannelCount*4L,SeekOrigin.Current);
        }
    }
    public bool ReadRow(long i,int[] bins,out AswfRow row)
    {
        input.BaseStream.Position=start+i*(16+ChannelCount*4L)+16;
        for(int j=0;j<ChannelCount;j++) bins[j]=input.ReadInt32();
        row=new AswfRow { HasDate=true, UtcTicks=ticks[i], LiveSeconds=live[i],
            StartUtcTicks=ticks[i]-(long)(live[i]*TimeSpan.TicksPerSecond) };
        return true;
    }
    public void Dispose() => input.Dispose();
}

static class ArchiveValidationNumpy
{
    static void Main(string[] args)
    {
        foreach(string path in Directory.GetFiles(args[0],"slice*.bin"))
        using(var reader=new SliceReader(path))
        {
            var sw=Stopwatch.StartNew();
            var result=WaterfallSearch.Study(reader,0,reader.Count-1,-1,-1,
                CancellationToken.None,null,new WaterfallSearch.Settings { Extended=true, Threshold=6.5 });
            sw.Stop();
            Console.WriteLine("{0} rows={1} segments={2} hits={3} tests={4} ms={5}",
                Path.GetFileNameWithoutExtension(path),reader.Count,result.Segments,
                result.Hits.Count,result.Tests,sw.ElapsedMilliseconds);
            foreach(var band in result.Bands.Where(b=>b.Name=="2750-2900" || b.Name=="2750-3000"))
            {
                var bins=new int[reader.ChannelCount]; long total=0; AswfRow row;
                for(long i=0;i<reader.Count;i++)
                {
                    reader.ReadRow(i,bins,out row);
                    for(int j=band.Low;j<=band.High;j++) total+=bins[j];
                }
                Console.WriteLine(" band={0} channels={1}..{2} sliceCounts={3}",
                    band.Name,band.Low,band.High,total);
            }
            foreach(var h in result.Hits.OrderByDescending(x=>Math.Abs(x.Score)).Take(5))
                Console.WriteLine(" rows={0}..{1} channels={2}..{3} obs={4:F1} expected={5:F1} score={6:F2}",
                    h.First,h.Last,h.Low,h.High,h.Observed,h.Expected,h.Score);
        }
    }
}
