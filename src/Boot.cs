using SimLinkIO;
using Sims3.SimIFace;

[assembly: Tunable]

namespace Fox.SimLinkIOBoot
{
    // Publish the shared buffer while scripts load, so SimLinkIO.asi connects before a save
    // is opened. This assembly shows nothing. Callers read ModIO.IsConnected or
    // Bridge.Ping(out detail) and report problems themselves.
    public static class Boot
    {
        [Tunable] public static bool kInstantiator = false;

        static Boot()
        {
            Bridge.Ping();
        }
    }
}
