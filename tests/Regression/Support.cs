using YMusic.WinUI.Models;
using YMusic.WinUI.Services.Interfaces;

// Headless replacements for WinUI types. All callbacks execute on the test thread.
namespace Windows.UI.Text { public struct FontWeight { } }
namespace Microsoft.UI.Text
{
    public static class FontWeights
    {
        public static Windows.UI.Text.FontWeight ExtraBold => default;
        public static Windows.UI.Text.FontWeight SemiBold => default;
    }
}

namespace Microsoft.UI.Dispatching
{
    public sealed class DispatcherQueue
    {
        public bool HasThreadAccess => true;
        public bool TryEnqueue(Action callback) { callback(); return true; }
        public static DispatcherQueue GetForCurrentThread() => new();
    }
}

namespace YMusic.WinUI
{
    internal static class App
    {
        internal static IServiceProvider? Services => null;
        internal static ILocalizationService Loc => new Localization();
        internal static Microsoft.UI.Dispatching.DispatcherQueue MainDispatcherQueue { get; } = new();
    }

    internal sealed class Localization : ILocalizationService
    {
        public string CurrentLanguage { get; set; } = "ru";
        public string this[string key] => key;
        public string GetString(string key) => key;
        public string GetString(string key, params object[] args) => key;
        public event EventHandler<string>? LanguageChanged { add { } remove { } }
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
    }
}

namespace YMusic.WinUI.Services.Interfaces
{
    internal sealed class DummySync : ITrackPlaybackCoordinator
    {
        public void Register(IEnumerable<Track> tracks) { }
        public void Unregister(IEnumerable<Track> tracks) { }
        public void Sync(IEnumerable<Track>? tracks = null) { }
    }

    internal sealed class MemoryAccount : ICredentialStorageService
    {
        public string? Marker;
        public string? UserId;
        public string? GetToken() => Marker;
        public bool HasToken() => Marker != null;
        public string? GetUserId() => HasToken() ? UserId ?? "42" : null;
        public void RemoveToken() { Marker = null; UserId = null; }
        public void SaveToken(string value, string? userId = null) { Marker = value; UserId = userId; }
        public void SaveUserId(string userId) => UserId = userId;
    }
}
