using ChurchLive.Core.Atem;

namespace ChurchLive.App;

/// <summary>Chooses the ATEM implementation available on this platform.</summary>
internal static class AtemSupport
{
    public static bool HardwareAvailable =>
#if WINDOWS
        ChurchLive.Atem.AtemSwitcherFactory.HardwareSupportAvailable;
#else
        false; // macOS: ATEM SDK implementation to be added
#endif

    public static IAtemSwitcher Create(bool useSimulator)
    {
#if WINDOWS
        return ChurchLive.Atem.AtemSwitcherFactory.Create(useSimulator);
#else
        return new SimulatedAtemSwitcher();
#endif
    }
}
