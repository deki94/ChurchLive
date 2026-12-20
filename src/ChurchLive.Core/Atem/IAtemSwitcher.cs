namespace ChurchLive.Core.Atem;

public sealed record AtemInput(long Id, string ShortName, string LongName, bool IsExternal);

/// <summary>
/// Hardware abstraction over an ATEM switcher. Implementations must be thread-safe: methods may be
/// called from any thread, and events may be raised on any thread.
/// </summary>
public interface IAtemSwitcher : IDisposable
{
    /// <summary>Connects or throws <see cref="AtemConnectException"/>.</summary>
    Task ConnectAsync(string address, CancellationToken ct);

    bool IsConnected { get; }
    string ProductName { get; }
    IReadOnlyList<AtemInput> Inputs { get; }
    long ProgramInput { get; }
    long PreviewInput { get; }
    bool InTransition { get; }

    Task SetProgramAsync(long inputId);
    Task SetPreviewAsync(long inputId);
    Task CutAsync();

    /// <summary>Mix transition (the ATEM "AUTO" button).</summary>
    Task AutoAsync();

    /// <summary>Sets the mix transition duration in frames.</summary>
    Task SetMixRateAsync(int frames);

    /// <summary>Program, preview or transition state changed.</summary>
    event Action? StateChanged;

    event Action? Disconnected;
}

public sealed class AtemConnectException(string message, Exception? inner = null) : Exception(message, inner);
