#nullable enable

using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Windows.ApplicationModel.DataTransfer;

namespace YMusic.WinUI.ViewModels;

public sealed partial class PlayerBarViewModel
{
    public string SpeedText => $"{App.Loc["Audio_SpeedText"]} · {PlaybackRateLabel}";
    public string PresetNameText => App.Loc["Audio_PresetNameText"];
    public string SavePresetText => App.Loc["Audio_SavePresetText"];
    public string DeletePresetText => App.Loc["Audio_DeletePresetText"];
    public string PresetErrorText => App.Loc["Audio_PresetErrorText"];
    public string SmallerLyricsText => App.Loc["Audio_SmallerLyricsText"];
    public string LargerLyricsText => App.Loc["Audio_LargerLyricsText"];
    public string CopyLyricsText => App.Loc["Audio_CopyLyricsText"];
    public string LyricsCopiedText => App.Loc["Audio_LyricsCopiedText"];
    public string LyricsCopyErrorText => App.Loc["Audio_LyricsCopyErrorText"];

    public bool IsPreviousTrackTransition { get; private set; }
    private string PlaybackRateLabel => _audioPlayer.PlaybackRate.ToString("0.0#", CultureInfo.InvariantCulture) + "×";

    [RelayCommand]
    private void SetPlaybackRate(string rate)
    {
        if (double.TryParse(rate, CultureInfo.InvariantCulture, out var value)) _audioPlayer.PlaybackRate = value;
    }

    public bool CanDeletePreset => _equalizer.IsUserPreset(CurrentEqualizerPresetName);

    [ObservableProperty]
    private string _presetName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PresetValidationText))]
    private bool _invalidPresetName;

    public string PresetValidationText => InvalidPresetName ? PresetErrorText : string.Empty;

    partial void OnPresetNameChanged(string value) => InvalidPresetName = false;

    [RelayCommand]
    private void SavePreset()
    {
        InvalidPresetName = !_equalizer.SaveCustomPreset(PresetName);
        if (!InvalidPresetName) PresetName = string.Empty;
    }

    [RelayCommand]
    private void DeletePreset() => _equalizer.DeleteCustomPreset(CurrentEqualizerPresetName);

    public double LyricsFontSize => 26 * _settingsService.LyricsFontScale;
    public double LyricsLineHeight => 40 * _settingsService.LyricsFontScale;
    public bool CanShrinkLyrics => _settingsService.LyricsFontScale > 0.8;
    public bool CanGrowLyrics => _settingsService.LyricsFontScale < 1.4;

    [RelayCommand]
    private void ResizeLyrics(string direction)
    {
        _settingsService.LyricsFontScale += direction == "+" ? 0.1 : -0.1;
        OnPropertyChanged(nameof(LyricsFontSize));
        OnPropertyChanged(nameof(LyricsLineHeight));
        OnPropertyChanged(nameof(CanShrinkLyrics));
        OnPropertyChanged(nameof(CanGrowLyrics));
    }

    [RelayCommand]
    private void CopyLyrics()
    {
        if (!HasLyrics) return;
        try
        {
            var data = new DataPackage();
            data.SetText(string.Join(Environment.NewLine, Lyrics.Select(line => line.Text)));
            Clipboard.SetContent(data);
            ShowToast(LyricsCopiedText);
        }
        catch (Exception) { ShowToast(LyricsCopyErrorText); }
    }
}
