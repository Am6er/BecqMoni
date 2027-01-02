namespace BecquerelMonitor
{
    internal sealed class DriftPath
    {
        internal bool Taper;
        internal double[] SD,G;
        internal double CoverageMin,CoverageMax;
        internal long[] Integrated;
    }
}
