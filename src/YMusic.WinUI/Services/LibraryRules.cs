#nullable enable

using System.Text;
using System.Text.RegularExpressions;

namespace YMusic.WinUI.Services;

internal static class LibraryRules
{
    internal static bool MatchesPosition(int expectedRevision, int revision, int index,
        string expectedId, IReadOnlyList<string> trackIds)
        => expectedRevision > 0 && expectedRevision == revision &&
           index >= 0 && index < trackIds.Count && !string.IsNullOrWhiteSpace(expectedId) &&
           string.Equals(trackIds[index], expectedId, StringComparison.Ordinal);

    internal static bool MatchesRecording(string title, string artists, long duration,
        string candidateTitle, string candidateArtist, long candidateDuration)
    {
        if (duration <= 0 || candidateDuration <= 0 || Math.Abs(duration - candidateDuration) > 3000)
            return false;

        string normalizedTitle = Normalize(title);
        string normalizedArtist = Normalize(candidateArtist);
        return normalizedTitle.Length > 0 && normalizedTitle == Normalize(candidateTitle) &&
               normalizedArtist.Length > 0 &&
               (normalizedArtist == Normalize(artists) || normalizedArtist == Normalize(artists.Split(',')[0]));
    }

    private static string Normalize(string value) =>
        Regex.Replace(value.Normalize(NormalizationForm.FormKC).ToLowerInvariant(), @"[^\p{L}\p{M}\p{N}]", "");

    // Count occurrences, not just unique IDs. One returned entry cannot confirm two inserts.
    internal static int? CountConfirmed(IEnumerable<string> requestedIds, IEnumerable<string>? actualIds, int expectedCount)
    {
        if (actualIds == null || expectedCount < 0) return null;
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var id in requestedIds)
        {
            var key = id.Split(':')[0];
            if (key.Length > 0) counts[key] = counts.GetValueOrDefault(key) + 1;
        }
        int confirmed = 0, received = 0;
        foreach (var id in actualIds)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            received++;
            var key = id.Split(':')[0];
            if (counts.GetValueOrDefault(key) <= 0) continue;
            counts[key]--;
            confirmed++;
        }
        return received < expectedCount ? null : confirmed;
    }
}
