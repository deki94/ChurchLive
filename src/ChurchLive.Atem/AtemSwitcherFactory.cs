using ChurchLive.Core.Atem;

namespace ChurchLive.Atem;

public static class AtemSwitcherFactory
{
    /// <summary>True when this build includes the Blackmagic SDK interop (lib\Interop.BMDSwitcherAPI.dll was present).</summary>
    public static bool HardwareSupportAvailable =>
#if ATEM_SDK
        true;
#else
        false;
#endif

    public static IAtemSwitcher Create(bool useSimulator)
    {
#if ATEM_SDK
        if (!useSimulator) return new BmdAtemSwitcher();
#endif
        return new SimulatedAtemSwitcher();
    }
}
