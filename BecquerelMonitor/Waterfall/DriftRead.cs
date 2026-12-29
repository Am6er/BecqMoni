using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using ArchiveReader = Aswf.AswfReader;
using ArchiveRow = Aswf.Spectrum;

namespace BecquerelMonitor
{
    internal sealed class DriftArchiveException : Exception
    {
        internal readonly string Code, TemporaryPath;

        internal DriftArchiveException(string code, string detail = null, Exception cause = null,
            string temporaryPath = null) : base(detail ?? code, cause)
        {
            Code = code;
            TemporaryPath = temporaryPath;
        }
    }

    internal static partial class DriftRead
    {
        sealed class Progress
        {
            readonly Action<string, int> report;
            internal readonly CancellationToken Token;
            string lastStage;
            int lastPercent;

            internal Progress(Action<string, int> report, CancellationToken token)
            {
                this.report = report;
                Token = token;
            }

            internal void Update(string stage, long position, long total)
            {
                Token.ThrowIfCancellationRequested();
                int percent = (int)(100.0 * position / Math.Max(1, total));
                if (lastStage == stage && percent <= lastPercent) return;
                lastStage = stage;
                lastPercent = percent;
                report?.Invoke(stage, percent);
                Token.ThrowIfCancellationRequested();
            }
        }

        static string LocalPath(string path)
        {
            string full = Path.GetFullPath(path);
            if (full.StartsWith(@"\\", StringComparison.Ordinal) || full.IndexOf(':', 2) >= 0 ||
                new DriveInfo(Path.GetPathRoot(full)).DriveType == DriveType.Network)
                throw new DriftArchiveException("LocalOnly");
            return full;
        }

        static FileStream LockSource(string path)
        {
            if (WaterfallRecording.IsWriting(path)) throw new DriftArchiveException("Active");
            try
            {
                return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536);
            }
            catch (IOException ex) when ((ex.HResult & 65535) == 32)
            {
                throw new DriftArchiveException("Active", ex.Message, ex);
            }
        }

        static byte[] Hash(FileStream file, Progress progress)
        {
            using (var sha = SHA256.Create())
            {
                long size = file.Length;
                var block = new byte[256 * 1024];
                file.Position = 0;
                progress.Update("Hash", 0, size);
                int n;
                while ((n = file.Read(block, 0, block.Length)) > 0)
                {
                    sha.TransformBlock(block, 0, n, block, 0);
                    progress.Update("Hash", file.Position, size);
                }
                if (file.Position != size) throw new DriftArchiveException("Changed");
                sha.TransformFinalBlock(block, 0, 0);
                file.Position = 0;
                return sha.Hash;
            }
        }

        static ArchiveReader Open(FileStream file, Progress progress)
        {
            progress.Token.ThrowIfCancellationRequested();
            file.Position = 16;
            int flags = file.ReadByte();
            file.Position = 0;
            return new ArchiveReader(file, flags >= 0 && (flags & 2) != 0,
                checkCancellation: progress.Token.ThrowIfCancellationRequested);
        }

        static double[] Axis(ArchiveReader file)
        {
            if (!file.IsComplete || file.IncompleteTailBytes != 0 || file.HasAmbiguousTail)
                throw new DriftArchiveException("Incomplete");
            // Bound identity tracking, time vectors and the export plan. The
            // indexed SDK writer has the same hard limit (Aswf.cs, Append).
            if (file.RowCount == 0 || file.RowCount > 200000)
                throw new DriftArchiveException("RowLimit");
            var cal = file.PrimaryCalibration;
            if (cal==null || cal.Length < 2 || file.Channels < 4) throw new DriftArchiveException("Calibration");
            var axis = new double[file.Channels];
            for (int i = 0; i < axis.Length; i++)
            {
                double e = 0;
                for (int j = cal.Length - 1; j >= 0; j--) e = e * i + cal[j];
                if (double.IsNaN(e) || double.IsInfinity(e) || i > 0 &&
                    (e <= axis[i - 1] || double.IsInfinity(e - axis[i - 1])))
                    throw new DriftArchiveException("Calibration");
                axis[i] = e;
            }
            return axis;
        }

        static IEnumerable<ArchiveRow> StrictRows(ArchiveReader file)
        {
            var meta = file.Metadata;
            AswfV7Reader.ValidateMetadata(file, meta, out var history);
            // VerifyLive checks segment continuity itself. ReadAll validates
            // indexed identities but not their order within a segment.
            var segment = file.Mask < 3 && Equals(meta["kind"], "segment")
                ? new Aswf.LiveIdentities() : null;
            var rows = file.Mask < 3 ? file.ReadAll() :
                file.VerifyLive(new Aswf.LiveIdentities(), new Aswf.SensorUnits(), 0, new uint[file.Channels]);
            foreach (var row in rows)
            {
                segment?.Add(row, true);
                // Apply the same imported history and clock checks as the
                // document reader, both on input and on the completed copy.
                AswfV7Reader.Decode(row, history);
                yield return row;
            }
        }

        static bool Usable(ArchiveRow row)
        {
            if (row.EndTicks == long.MinValue || row.DurationUs == 0) return false;
            if (row.Fields.TryGetValue(4, out var flags) || row.Fields.TryGetValue(0x800a, out flags))
            {
                if ((BitConverter.ToUInt16(flags, 0) & 0x9045) != 0 || flags.Length == 10 ||
                    BitConverter.ToUInt16(flags, 2) != 0 || BitConverter.ToUInt32(flags, 4) != 0)
                    return false;
            }
            return true;
        }

        static bool Continuous(ArchiveRow previous, ArchiveRow row)
        {
            if (row.Session != previous.Session || row.Sequence != unchecked(previous.Sequence + 1) ||
                row.EndTicks <= previous.EndTicks) return false;
            // Explicit boundaries are exact. Only inferred starts may have
            // one-second quantisation of the recorded end timestamps.
            if (row.Fields.TryGetValue(5, out var start))
                return BitConverter.ToInt64(start, 0) == previous.EndTicks;
            decimal elapsed = row.Fields.TryGetValue(7, out var real)
                ? BitConverter.ToUInt64(real, 0) : row.DurationUs;
            decimal gap = (decimal)row.EndTicks - previous.EndTicks - 10m * elapsed;
            return Math.Abs(gap) <= TimeSpan.TicksPerSecond;
        }

        internal static long StartTicks(long end,ulong elapsed) {
            decimal t=(decimal)end-10m*elapsed;
            return t<long.MinValue?long.MinValue:(long)t;
        }
        internal sealed class Record
        {
            internal double[] E,P;
            internal byte[] Digest;
            internal long[] End,Begin,Us,Total;
            internal uint[][] Rows;
            // Each entry stores the channel in the upper 16 bits. 65535 escapes a full uint.
            internal static uint[] Pack(uint[] counts,List<uint> tmp,out long total){
                tmp.Clear();total=0;
                for(int c=0;c<counts.Length;c++){
                    uint n=counts[c]; if(n==0)continue;
                    total+=n;
                    tmp.Add(((uint)c<<16)|Math.Min(n,65535u));
                    if(n>=65535)tmp.Add(n);
                }
                return tmp.ToArray();
            }
            internal void Expand(int i,uint[] raw,long[] sum=null){
                var row=Rows[i];
                for(int j=0;j<row.Length;j++){
                    int c=(int)(row[j]>>16);uint n=row[j]&65535;
                    if(n==65535)n=row[++j];
                    if(raw!=null)raw[c]=n;
                    if(sum!=null)sum[c]+=n;
                }
            }
            internal bool[] Valid,Cut;
            internal int Count => End.Length;
            internal int Channels => E.Length;
            internal string Time(int i,bool start=false)
            {
                try {
                    long t=start?Begin[i]:End[i];
                    return DateTimeOffset.FromUnixTimeSeconds(0).AddTicks(t).ToLocalTime().ToString("dd.MM.yy HH:mm:ss",CultureInfo.InvariantCulture);
                } catch(ArgumentException){return "—";} catch(OverflowException){return "—";}
            }
            internal double Energy(double c)
            {
                double x=0;
                for(int i=P.Length-1;i>=0;i--) x=x*c+P[i];
                return x;
            }
            internal int Index(double e)
            {
                int i=Array.BinarySearch(E,e);
                return i<0?~i:i;
            }
            internal IEnumerable<int[]> Sections()
            {
                for(int i=0;i<Count;) {
                    if(!Valid[i]) {i++;continue;}
                    int l=i++;
                    while(i<Count && Valid[i]&&!Cut[i]) i++;
                    yield return new[]{l,i};
                }
            }
        }

        internal static FileStream Acquire(string path) => LockSource(LocalPath(path));
        internal static void Check(FileStream held,Record d,Action<CancellationToken> check,CancellationToken token)
        {
            if(!Hash(held,new Progress(null,token)).SequenceEqual(d.Digest))
                throw new DriftArchiveException("Changed");
            check?.Invoke(token);
        }

        internal static Record Inspect(string path,FileStream held,Action<CancellationToken> check,
            Action<string,int> notify,CancellationToken token)
        {
            var progress=new Progress(notify,token);
            var d=new Record{Digest=Hash(held,progress)};
            check?.Invoke(token);
            using(var input=Acquire(path))
            using(var f=Open(input,progress))
            {
                if(f.Metadata.ContainsKey("bm_drift"))throw new DriftArchiveException("AlreadyCorrected");
                if(f.Channels>32768)throw new DriftArchiveException("ChannelLimit");
                try { d.E=Axis(f); d.P=f.PrimaryCalibration.Select(v=>(double)v).ToArray(); }
                catch(DriftArchiveException ex) when(ex.Code=="Calibration") {
                    d.E=Enumerable.Range(0,(int)f.Channels).Select(ch=>(double)ch).ToArray();
                }
                int n=(int)f.RowCount;
                d.Begin=new long[n];d.End=new long[n];d.Us=new long[n];d.Valid=new bool[n];d.Cut=new bool[n];d.Total=new long[n];
                d.Rows=new uint[n][];
                var tmp=new List<uint>();long words=0;
                ArchiveRow prev=null;int i=0;
                foreach(var row in StrictRows(f)) {
                    progress.Update("Read",i,n);
                    if(row.Counts.Length!=d.E.Length||d.P!=null&&!row.Calibration.SequenceEqual(d.P))
                        throw new DriftArchiveException("MixedGrid");
                    d.End[i]=row.EndTicks;
                    d.Begin[i]=row.Fields.TryGetValue(5,out var explicitStart)
                        ? BitConverter.ToInt64(explicitStart,0)
                        : StartTicks(row.EndTicks,row.Fields.TryGetValue(7,out var real)?BitConverter.ToUInt64(real,0):row.DurationUs);
                    d.Us[i]=checked((long)row.DurationUs);
                    d.Valid[i]=Usable(row) && (prev==null || row.Session!=prev.Session || row.EndTicks>prev.EndTicks);
                    d.Cut[i]=i==0 || !d.Valid[i-1] || !d.Valid[i] || !Continuous(prev,row);
                    d.Rows[i]=Record.Pack(row.Counts,tmp,out d.Total[i]);
                    words+=d.Rows[i].Length;
                    if(words>200000000L)throw new DriftArchiveException("Memory");prev=row;i++;
                }
                if(i!=n)throw new DriftArchiveException("Changed");
            }
            return d;
        }

        internal sealed class Sample
        {
            internal Record D;
            internal int L,R;
            internal long[] Sum;
            internal long Exposure;
            internal int N=>R-L;
        }
    }
}
