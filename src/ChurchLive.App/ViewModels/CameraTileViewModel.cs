using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ChurchLive.App.ViewModels;

public sealed partial class CameraTileViewModel : ObservableObject
{
    public CameraTileViewModel(int number, long atemInputId, string name, Func<CameraTileViewModel, Task> select)
    {
        Number = number;
        AtemInputId = atemInputId;
        Name = name;
        SelectCommand = new AsyncRelayCommand(() => select(this));
    }

    public int Number { get; }
    public long AtemInputId { get; }

    /// <summary>Operator-facing name from the config (e.g. "Kamera 1").</summary>
    public string Name { get; }

    public string ShortcutHint => $"Klávesa {Number}";

    public ICommand SelectCommand { get; }

    /// <summary>Second line: the ATEM input's long name (e.g. "Kazateľnica").</summary>
    [ObservableProperty] private string _subtitle = "";

    [ObservableProperty] private bool _isProgram;
    [ObservableProperty] private bool _isPreview;
}

public sealed partial class TransitionOptionViewModel : ObservableObject
{
    public TransitionOptionViewModel(double seconds, Action<double> select)
    {
        Seconds = seconds;
        Label = seconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "s";
        SelectCommand = new RelayCommand(() => select(seconds));
    }

    public double Seconds { get; }
    public string Label { get; }
    public ICommand SelectCommand { get; }

    [ObservableProperty] private bool _isActive;
}
