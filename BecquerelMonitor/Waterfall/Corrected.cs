using System;
using System.IO;
using System.Linq;
using System.Threading;
namespace Aswf {
 public sealed partial class AswfWriter {
  internal static AswfWriter Corrected(string file,AswfReader src){
   var fields=Json.RawMembers(src.MetadataJson);
   fields.Add("bm_drift","\"bm_drift\":\"continuous gain v3; gain below 1: tapered expansion above input channel 7167; bin 8191 unchanged\"");
   string json="{"+string.Join(",",fields.Values)+"}";
   return new AswfWriter(file,src.Channels,json,src.Baseline,src.Mask!=0,src.BaselineF64,
    src.Mask>=3?Math.Max(4,src.Minor):src.Minor,src.Mask>=3,appendOnly:src.Mask==31,major:src.Major);
  }
 }
}
namespace BecquerelMonitor {
 internal static partial class DriftRead {
  // Edge coordinates run from 0 to 8192. Keep the last edge fixed when
  // expanding, tapering the shift continuously over the last eighth.
  static double Edge(int edge,double gain){
   if(edge==0)return 0;
   const int join=7168;
   if(gain>=1 || edge<=join)return (edge-.5)/gain+.5;
   double atJoin=(join-.5)/gain+.5;
   return 8191-(8191-edge)*((8191-atJoin)/(8191-join));
  }
  internal static uint[] ShiftCounts(uint[] row,double gain,int index){
   if(gain==1)return row;
   if(!(gain>=.969&&gain<=1.121)||row.Length!=8192)throw new DriftArchiveException("Numeric");
   var result=new uint[row.Length];
   uint seed=unchecked((uint)(index+1)*2654435761u);
   // The terminal bin may hold overflow. Never redistribute it.
   result[8191]=row[8191];
   for(int c=0;c<8191;c++){
    uint n=row[c];if(n==0)continue;
    double start=Edge(c,gain),stop=Edge(c+1,gain);
    int left=(int)Math.Floor(start),right=(int)Math.Ceiling(stop)-1;
    if(left<0||right>=8191||!(stop>start))throw new DriftArchiveException("Numeric");
    seed^=seed<<13;seed^=seed>>17;seed^=seed<<5;
    double offset=seed/4294967296.0;uint used=0;
    for(int j=left;j<=right;j++){
     uint next=j==right?n:(uint)Math.Floor(n*((j+1-start)/(stop-start))+offset);
     checked{result[j]+=next-used;}used=next;
    }
   }
   return result;
  }
  internal static void Export(string input,string output,Record d,double[] scale,CancellationToken token,Action<string,int> notify){
   if(!string.Equals(Path.GetExtension(output),".aswf",StringComparison.OrdinalIgnoreCase)||File.Exists(output))
    throw new IOException(DriftPreview.T("Укажите новое имя файла ASWF.","Choose a new ASWF file name."));
   output=LocalPath(output);string tmp=output+"."+Guid.NewGuid().ToString("N")+".partial";
   try{
    using(var original=Acquire(input))
    using(var src=Open(original,new Progress(null,token))){
     if(src.Metadata.ContainsKey("bm_drift")||src.RowCount!=(ulong)d.Count||scale.Length!=d.Count)throw new DriftArchiveException("Changed");
     using(var w=Aswf.AswfWriter.Corrected(tmp,src)){
      int i=0;
      foreach(var row in StrictRows(src)){
       token.ThrowIfCancellationRequested();
       if(i%500==0)notify?.Invoke("ASWF",i*70/d.Count);
       row.Counts=ShiftCounts(row.Counts,scale[i],i);
       w.Write(row);i++;
      }
      if(i!=d.Count)throw new DriftArchiveException("Changed");
      w.Complete();
     }
    }
    using(var source=Acquire(input))
    using(var reference=Open(source,new Progress(null,token)))
    using(var expected=StrictRows(reference).GetEnumerator())
    using(var check=Acquire(tmp))
    using(var f=Open(check,new Progress(null,token))){
     if(!f.IsComplete||!f.Metadata.ContainsKey("bm_drift")||f.RowCount!=(ulong)d.Count)throw new InvalidDataException();
     int i=0;
     var raw=new uint[d.Channels];
     foreach(var row in StrictRows(f)){
      token.ThrowIfCancellationRequested();
      if(i%500==0)notify?.Invoke("VerifyCopy",70+i*29/d.Count);
      if(i>=d.Count||!expected.MoveNext())throw new InvalidDataException();
      var original=expected.Current;
      if(original.Session!=row.Session||original.Sequence!=row.Sequence||original.Grid!=row.Grid||
         !original.Calibration.SequenceEqual(row.Calibration)||
         original.EndTicks!=row.EndTicks||original.DurationUs!=row.DurationUs||
         original.Fields.Count!=row.Fields.Count||original.Fields.Any(entry=>
          !row.Fields.TryGetValue(entry.Key,out var value)||!entry.Value.SequenceEqual(value)))
          throw new InvalidDataException();
      Array.Clear(raw,0,raw.Length);
      d.Expand(i,raw);
      if(!row.Counts.SequenceEqual(ShiftCounts(raw,scale[i],i)))throw new InvalidDataException();
      long count=0;foreach(uint n in row.Counts)count+=n;
      if(count!=d.Total[i]||row.EndTicks!=d.End[i]||row.DurationUs!=(ulong)d.Us[i])throw new InvalidDataException();
      i++;
     }
     if(i!=d.Count||expected.MoveNext())throw new InvalidDataException();
    }
    notify?.Invoke("VerifyCopy",99);
    token.ThrowIfCancellationRequested();notify?.Invoke("Commit",99);
    token.ThrowIfCancellationRequested();File.Move(tmp,output);
   }catch(OperationCanceledException ex){
    if(!File.Exists(tmp))throw;
    throw new DriftArchiveException("Partial",cause:ex,temporaryPath:tmp);
   }
   catch(DriftArchiveException ex){
    if(!File.Exists(tmp))throw;
    throw new DriftArchiveException(ex.Code,ex.Message,ex,tmp);
   }
   catch(Exception ex){throw new IOException(ex.Message+(File.Exists(tmp)?" ["+tmp+"]":""),ex);}
  }
 }
}
