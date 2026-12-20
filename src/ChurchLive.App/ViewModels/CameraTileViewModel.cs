using CommunityToolkit.Mvvm.ComponentModel;

namespace ChurchLive.App.ViewModels;

public sealed partial class CameraTileViewModel(int number, long atemInputId, string name) : ObservableObject
{
    public int Number { get; } = number;
    public long AtemInputId { get; } = atemInputId;

    /// <summary>Operator-facing name from the config (e.g. "Kamera 1").</summary>
    public string Name { get; } = name;

    /// <summary>Second line: the ATEM input's long name (e.g. "Kazateľnica").</summary>
    [ObservableProperty] private string _subtitle = "";

    [ObservableProperty] private bool _isProgram;
    [ObservableProperty] private bool _isPreview;
}
