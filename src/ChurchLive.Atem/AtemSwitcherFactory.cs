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
        if (!useSimulator)
        {
            // Pick the SDK wrapper that matches the installed ATEM Software Control before any SDK type loads.
            AtemInterop.Prepare();
            return CreateHardware();
        }
#endif
        return new SimulatedAtemSwitcher();
    }

#if ATEM_SDK
    // Separate, non-inlined method: the JIT resolves the SDK types only when this runs, after Prepare().
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static IAtemSwitcher CreateHardware() => new BmdAtemSwitcher();
#endif
}
