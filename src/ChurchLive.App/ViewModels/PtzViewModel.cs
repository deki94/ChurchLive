using System.Collections.ObjectModel;
using System.Windows.Input;
using ChurchLive.Core.Ptz;
using ChurchLive.Shared;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ChurchLive.App.ViewModels;

/// <summary>A PTZ camera's dot in the top bar.</summary>
public sealed partial class PtzChipViewModel : ObservableObject
{
    public required int Number { get; init; }
    public required string Name { get; init; }
    public required ICommand SelectCommand { get; init; }
    [ObservableProperty] private bool _isTarget;
    [ObservableProperty] private Health _health = Health.Off;
    [ObservableProperty] private string _tooltip = "";
}

public sealed partial class PresetViewModel : ObservableObject
{
    public PresetViewModel(int number, PtzViewModel owner)
    {
        Number = number;
        RecallCommand = new RelayCommand(() => owner.Recall(this));
        StoreCommand = new RelayCommand(() => owner.Store(this));
        RenameCommand = new AsyncRelayCommand(() => owner.RenameAsync(this));
    }

    public int Number { get; }
    public ICommand RecallCommand { get; }
    public ICommand StoreCommand { get; }
    public ICommand RenameCommand { get; }
    public string StoreLabel => $"Save current position as preset {Number}";

    [ObservableProperty] private string _name = "";
    [ObservableProperty] private bool _isActive;
}

/// <summary>
/// PTZ panel: controls the PTZ camera that is on preview (the operator frames the next shot before cutting to it).
/// All camera calls are queued by the camera itself, so nothing here blocks the UI thread.
/// </summary>
public sealed partial class PtzViewModel : ObservableObject
{
    public const int PresetCount = 8;

    private readonly ChurchLiveConfig _config;
    private readonly PtzService _service;
    private readonly Action _saveConfig;
    private int _targetNumber;
    private int _lastPreview = -1;
    private bool _updatingZoom;
    private bool _zoomDragging;

    public PtzViewModel(ChurchLiveConfig config, PtzService service, Action saveConfig)
    {
        _config = config;
        _service = service;
        _saveConfig = saveConfig;
        for (var i = 1; i <= PresetCount; i++) Presets.Add(new PresetViewModel(i, this));
        RebuildChips();
    }

    /// <summary>Asks the operator for a new preset name; set by the view. Returns null on cancel.</summary>
    public Func<string, Task<string?>>? AskPresetName { get; set; }

    public ObservableCollection<PresetViewModel> Presets { get; } = [];
    public ObservableCollection<PtzChipViewModel> Chips { get; } = [];

    [ObservableProperty] private string _targetLabel = "";
    [ObservableProperty] private bool _hasTarget;
    [ObservableProperty] private string _targetStatus = "";
    [ObservableProperty] private Health _targetHealth = Health.Off;

    /// <summary>Joystick: -1..1 each, 0 = centre. Two-way bound to the joystick control.</summary>
    [ObservableProperty] private double _pan;
    [ObservableProperty] private double _tilt;

    /// <summary>Maximum joystick speed, 1..10.</summary>
    [ObservableProperty] private double _speed = 5;

    /// <summary>Zoom position in percent (0 = wide, 100 = tele).</summary>
    [ObservableProperty] private double _zoomPercent;

    private IPtzCamera? Target => _targetNumber > 0 ? _service.Get(_targetNumber) : null;

    partial void OnPanChanged(double value) => SendMove();
    partial void OnTiltChanged(double value) => SendMove();

    private void SendMove()
    {
        var scale = Math.Clamp(Speed, 1, 10) / 10.0;
        if (Pan == 0 && Tilt == 0) Target?.Stop();
        else Target?.Move(Pan * scale, Tilt * scale);
    }

    partial void OnZoomPercentChanged(double value)
    {
        if (_updatingZoom) return;
        Target?.ZoomTo(value / 100.0);
    }

    /// <summary>The view reports slider dragging, so camera position updates do not fight the operator's hand.</summary>
    public void SetZoomDragging(bool dragging) => _zoomDragging = dragging;

    /// <summary>
    /// Called on every ATEM refresh with the camera on preview. Retargets only when preview actually changes, so a
    /// camera picked by hand stays selected until the operator previews another camera.
    /// </summary>
    public void FollowPreview(int cameraNumber)
    {
        if (cameraNumber == _lastPreview)
        {
            Refresh();
            return;
        }

        _lastPreview = cameraNumber;
        if (cameraNumber > 0 && _service.Get(cameraNumber) is not null) SetTarget(cameraNumber);
        else Refresh();
    }

    public void SetTarget(int cameraNumber)
    {
        var camera = cameraNumber > 0 ? _service.Get(cameraNumber) : null;
        var newTarget = camera is null ? 0 : cameraNumber;
        if (newTarget != _targetNumber)
        {
            // Never leave the previous camera moving when the target switches mid-move.
            Target?.Stop();
            _targetNumber = newTarget;
            Pan = 0;
            Tilt = 0;
            foreach (var p in Presets) p.IsActive = false;
        }

        Refresh();
    }

    internal void Recall(PresetViewModel preset)
    {
        if (Target is not { } camera) return;
        camera.RecallPreset(preset.Number);
        foreach (var p in Presets) p.IsActive = p == preset;
    }

    internal void Store(PresetViewModel preset)
    {
        if (Target is not { } camera) return;
        camera.StorePreset(preset.Number);
        foreach (var p in Presets) p.IsActive = p == preset;
        TargetStatus = $"Saved preset {preset.Number}";
    }

    internal async Task RenameAsync(PresetViewModel preset)
    {
        if (_targetNumber == 0 || AskPresetName is null) return;
        var name = await AskPresetName(preset.Name);
        if (name is null) return;
        var cam = _config.Cameras[_targetNumber - 1];
        if (string.IsNullOrWhiteSpace(name)) cam.PresetNames.Remove(preset.Number);
        else cam.PresetNames[preset.Number] = name.Trim();
        preset.Name = name.Trim();
        _saveConfig();
    }

    public void RebuildChips()
    {
        Chips.Clear();
        for (var i = 0; i < _config.Cameras.Count && i < 4; i++)
        {
            if (_config.Cameras[i].PtzAddress.Trim().Length == 0) continue;
            var number = i + 1;
            Chips.Add(new PtzChipViewModel { Number = number, Name = _config.Cameras[i].Name, SelectCommand = new RelayCommand(() => SetTarget(number)) });
        }

        // Something sensible to control before the ATEM reports a preview (or without an ATEM at all).
        if (_service.Get(_targetNumber) is null) SetTarget(Chips.FirstOrDefault()?.Number ?? 0);
    }

    /// <summary>Updates health, zoom and labels from the service. UI thread only.</summary>
    public void Refresh()
    {
        foreach (var chip in Chips)
        {
            var camera = _service.Get(chip.Number);
            chip.Health = ToHealth(camera?.Health);
            chip.IsTarget = chip.Number == _targetNumber;
            chip.Tooltip = $"{_config.Cameras[chip.Number - 1].Name} – {camera?.Address}: {Describe(camera?.Health)}";
        }

        var target = Target;
        HasTarget = target is not null;
        if (target is null)
        {
            TargetLabel = "No PTZ camera on preview";
            TargetHealth = Health.Off;
            TargetStatus = "";
            foreach (var p in Presets) p.Name = "";
            return;
        }

        var cam = _config.Cameras[_targetNumber - 1];
        TargetLabel = cam.Name;
        TargetHealth = ToHealth(target.Health);
        if (target.Health != PtzHealth.Online) TargetStatus = Describe(target.Health);
        else if (TargetStatus.StartsWith("Camera", StringComparison.Ordinal) || TargetStatus == Describe(PtzHealth.Unknown)) TargetStatus = "";
        foreach (var p in Presets) p.Name = cam.PresetNames.GetValueOrDefault(p.Number, "");

        if (!_zoomDragging && target.ZoomPosition is { } zoom)
        {
            _updatingZoom = true;
            ZoomPercent = Math.Round(zoom * 100);
            _updatingZoom = false;
        }
    }

    private static Health ToHealth(PtzHealth? health) => health switch
    {
        PtzHealth.Online => Health.Ok,
        PtzHealth.Standby => Health.Warning,
        PtzHealth.Offline => Health.Error,
        PtzHealth.Unknown => Health.Warning,
        _ => Health.Off,
    };

    private static string Describe(PtzHealth? health) => health switch
    {
        PtzHealth.Online => "online",
        PtzHealth.Standby => "Camera in standby (power it on with the remote or web page)",
        PtzHealth.Offline => "Camera not reachable (check network and power)",
        PtzHealth.Unknown => "Connecting…",
        _ => "not configured",
    };
}
