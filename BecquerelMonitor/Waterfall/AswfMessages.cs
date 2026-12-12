using System.Resources;

namespace BecquerelMonitor
{
    internal static class AswfMessages
    {
        static readonly ResourceManager Resources = new ResourceManager(
            "BecquerelMonitor.Waterfall.AswfMessages", typeof(AswfMessages).Assembly);

        internal static string Get(string key) => Resources.GetString(key) ?? key;
    }
}
