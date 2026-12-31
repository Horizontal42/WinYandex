#nullable enable

using System.Collections.ObjectModel;
using System.Text.Json;
using YMusic.WinUI.Models;
using YMusic.WinUI.Services.Interfaces;

namespace YMusic.WinUI.Services.Implementations;

public sealed class EqualizerService : IEqualizerService, IDisposable
{
    private readonly List<EqualizerBand> _bands = new();
    private readonly List<double> _customGains = new() { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
    private bool _isEnabled;
    private bool _isUpdatingBands;
    private string _currentPresetName = "Flat";
    private readonly string _settingsFilePath;
    private readonly object _saveLock = new();
    private bool _disposed;
    private System.Threading.Timer? _saveTimer;
    private static readonly JsonSerializerOptions SaveJsonOptions = new() { WriteIndented = true };

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled != value)
            {
                _isEnabled = value;
                EqualizerChanged?.Invoke(this, EventArgs.Empty);
                SaveSettings();
            }
        }
    }

    public IReadOnlyList<EqualizerBand> Bands => _bands;
    private readonly ObservableCollection<string> _presetNames = new();
    public ReadOnlyObservableCollection<string> PresetNames { get; }
    public IReadOnlyList<EqualizerPreset> Presets { get; private set; } = DefaultEqualizerPresets.Presets;

    public bool IsUserPreset(string name) =>
        Presets.Skip(DefaultEqualizerPresets.Presets.Count).Any(p => SameName(p.Name, name));

    private static bool SameName(string left, string right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private bool CanAddPreset(string name) => !string.IsNullOrWhiteSpace(name) &&
        name.Length <= 48 && !Presets.Any(p => SameName(p.Name, name));

    public bool SaveCustomPreset(string name)
    {
        name = name.Trim();
        if (!CanAddPreset(name)) return false;
        var preset = new EqualizerPreset(name, _bands.Select(b => b.Gain).ToArray());
        Presets = Presets.Append(preset).ToArray();
        _presetNames.Add(name);
        _currentPresetName = name;
        EqualizerChanged?.Invoke(this, EventArgs.Empty);
        SaveSettings();
        return true;
    }

    public bool DeleteCustomPreset(string name)
    {
        if (!IsUserPreset(name)) return false;
        var preset = Presets.First(p => SameName(p.Name, name));
        Presets = Presets.Where(p => p != preset).ToArray();
        if (SameName(_currentPresetName, name))
        {
            // Keep the audible curve even when its saved name is removed.
            for (int i = 0; i < _bands.Count; i++) _customGains[i] = _bands[i].Gain;
            _currentPresetName = "Custom";
        }
        _presetNames.Remove(preset.Name);
        EqualizerChanged?.Invoke(this, EventArgs.Empty);
        SaveSettings();
        return true;
    }

    public string CurrentPresetName => _currentPresetName;

    public event EventHandler? EqualizerChanged;

    public EqualizerService()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string dir = Path.Combine(appData, "YMusic");
        Directory.CreateDirectory(dir);
        _settingsFilePath = Path.Combine(dir, "equalizer_settings.json");

        // Initialize 10 standard bands
        for (int i = 0; i < DefaultEqualizerPresets.Standard10Bands.Count; i++)
        {
            var def = DefaultEqualizerPresets.Standard10Bands[i];
            var band = new EqualizerBand
            {
                Index = i,
                Label = def.Label,
                Frequency = def.Freq,
                Gain = 0.0
            };
            band.PropertyChanged += (_, e) =>
            {
                if (_isUpdatingBands) return;

                if (e.PropertyName == nameof(EqualizerBand.Gain))
                {
                    if (band.Index >= 0 && band.Index < _customGains.Count)
                    {
                        _customGains[band.Index] = band.Gain;
                    }

                    if (!_isEnabled)
                    {
                        _isEnabled = true;
                    }

                    CheckIfPresetMatches();
                    EqualizerChanged?.Invoke(this, EventArgs.Empty);
                    SaveSettings();
                }
            };
            _bands.Add(band);
        }

        LoadSettings();
        foreach (var preset in Presets) _presetNames.Add(preset.Name);
        PresetNames = new ReadOnlyObservableCollection<string>(_presetNames);
    }

    public void ApplyPreset(string presetName)
    {
        if (string.Equals(presetName, "Custom", StringComparison.OrdinalIgnoreCase))
        {
            _currentPresetName = "Custom";
            _isUpdatingBands = true;
            try
            {
                for (int i = 0; i < _bands.Count && i < _customGains.Count; i++)
                {
                    _bands[i].Gain = _customGains[i];
                }
            }
            finally
            {
                _isUpdatingBands = false;
            }

            EqualizerChanged?.Invoke(this, EventArgs.Empty);
            SaveSettings();
            return;
        }

        var preset = Presets.FirstOrDefault(p => string.Equals(p.Name, presetName, StringComparison.OrdinalIgnoreCase));
        if (preset == null) return;

        _currentPresetName = preset.Name;

        _isUpdatingBands = true;
        try
        {
            for (int i = 0; i < _bands.Count && i < preset.Gains.Count; i++)
            {
                _bands[i].Gain = preset.Gains[i];
            }
        }
        finally
        {
            _isUpdatingBands = false;
        }

        EqualizerChanged?.Invoke(this, EventArgs.Empty);
        SaveSettings();
    }

    public void SetBandGain(int index, double gainDb)
    {
        if (index >= 0 && index < _bands.Count)
        {
            _bands[index].Gain = Math.Clamp(gainDb, -12.0, 12.0);
        }
    }

    public void ResetToFlat()
    {
        ApplyPreset("Flat");
    }

    private void CheckIfPresetMatches()
    {
        foreach (var preset in Presets)
        {
            if (preset.Name == "Custom") continue;

            bool matches = true;
            for (int i = 0; i < _bands.Count && i < preset.Gains.Count; i++)
            {
                if (Math.Abs(_bands[i].Gain - preset.Gains[i]) > 0.05)
                {
                    matches = false;
                    break;
                }
            }

            if (matches)
            {
                _currentPresetName = preset.Name;
                return;
            }
        }

        _currentPresetName = "Custom";
    }

    private void SaveSettings()
    {
        lock (_saveLock)
        {
            if (_disposed) return;
            if (_saveTimer == null)
            {
                _saveTimer = new System.Threading.Timer(_ => FlushSaveSettings(), null, 300, Timeout.Infinite);
            }
            else
            {
                _saveTimer.Change(300, Timeout.Infinite);
            }
        }
    }

    private readonly object _writeLock = new();

    private void FlushSaveSettings()
    {
        lock (_writeLock) WriteSettings();
    }

    private void WriteSettings()
    {
        try
        {
            EqualizerSaveData data;
            lock (_saveLock)
            {
                data = new EqualizerSaveData
                {
                    IsEnabled = _isEnabled,
                    PresetName = _currentPresetName,
                    UserPresets = Presets.Skip(DefaultEqualizerPresets.Presets.Count).ToList(),
                    Gains = _bands.Select(b => double.IsFinite(b.Gain) ? Math.Clamp(b.Gain, -12.0, 12.0) : 0.0).ToList(),
                    CustomGains = _customGains.Select(g => double.IsFinite(g) ? Math.Clamp(g, -12.0, 12.0) : 0.0).ToList()
                };
            }
            string json = JsonSerializer.Serialize(data, SaveJsonOptions);
            string tmpPath = _settingsFilePath + ".tmp";
            File.WriteAllText(tmpPath, json);
            File.Move(tmpPath, _settingsFilePath, overwrite: true);
        }
        catch
        {
            // Silently ignore storage IO errors
        }
    }

    private void LoadSettings()
    {
        try
        {
            if (!File.Exists(_settingsFilePath)) return;

            string json = File.ReadAllText(_settingsFilePath);
            var data = JsonSerializer.Deserialize<EqualizerSaveData>(json);
            if (data == null) return;

            _isEnabled = data.IsEnabled;
            foreach (var preset in data.UserPresets ?? [])
            {
                if (preset?.Gains?.Count != _bands.Count || !CanAddPreset(preset.Name)) continue;
                var gains = preset.Gains.Select(g => double.IsFinite(g) ? Math.Clamp(g, -12, 12) : 0).ToArray();
                Presets = Presets.Append(new EqualizerPreset(preset.Name, gains)).ToArray();
            }
            _currentPresetName = Presets.FirstOrDefault(p => p.Name == data.PresetName)?.Name ?? "Flat";

            if (data.CustomGains != null && data.CustomGains.Count == _bands.Count)
            {
                for (int i = 0; i < _bands.Count; i++)
                {
                    double g = data.CustomGains[i];
                    _customGains[i] = double.IsFinite(g) ? Math.Clamp(g, -12.0, 12.0) : 0.0;
                }
            }

            if (data.Gains != null && data.Gains.Count == _bands.Count)
            {
                _isUpdatingBands = true;
                try
                {
                    for (int i = 0; i < _bands.Count; i++)
                    {
                        double raw = data.Gains[i];
                        double safeGain = double.IsFinite(raw) ? Math.Clamp(raw, -12.0, 12.0) : 0.0;
                        _bands[i].Gain = safeGain;
                        if (data.CustomGains == null)
                        {
                            _customGains[i] = safeGain;
                        }
                    }
                }
                finally
                {
                    _isUpdatingBands = false;
                }
            }
            else
            {
                ApplyPreset(_currentPresetName);
            }
        }
        catch
        {
            // Fallback to default
        }
    }

    private sealed class EqualizerSaveData
    {
        public bool IsEnabled { get; set; }
        public string? PresetName { get; set; }
        public List<double>? Gains { get; set; }
        public List<EqualizerPreset>? UserPresets { get; set; }
        public List<double>? CustomGains { get; set; }
    }

    public void Dispose()
    {
        lock (_saveLock)
        {
            if (_disposed) return;
            _disposed = true;
            _saveTimer?.Dispose();
            _saveTimer = null;
        }
        FlushSaveSettings();
    }
}
