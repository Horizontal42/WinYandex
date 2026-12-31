using YMusic.WinUI.Services;

internal static class LibraryChecks
{
    public static void Run(Action<bool, string> check)
    {
        check(!LibraryRules.MatchesPosition(7, 8, 1, "B", ["X", "A", "B"]), "Reject a changed playlist revision");
        check(!LibraryRules.MatchesPosition(7, 7, 1, "B", ["A", "", "B"]), "Do not remove an unresolved position");
        check(LibraryRules.MatchesPosition(7, 7, 2, "B", ["B", "", "B"]), "Resolve an exact duplicate occurrence");
        check(!LibraryRules.MatchesPosition(7, 7, 3, "B", ["B"]), "Reject an invalid playlist index");
        check(!LibraryRules.MatchesPosition(0, 0, 0, "A", ["A"]), "Do not guess a missing revision");
        check(!LibraryRules.MatchesPosition(7, 7, 0, "B", ["X", "B"]), "Reject the wrong track even at the same revision");

        check(LibraryRules.MatchesRecording("Ветер!", "Артист, Гость", 180000, "ветер", "АРТИСТ", 181200),
            "Allow punctuation and small duration differences");
        check(!LibraryRules.MatchesRecording("A", "Artist", 180000, "B", "Artist", 180000), "Reject a different song");
        check(!LibraryRules.MatchesRecording("A", "Artist", 180000, "A", "Other", 180000), "Reject a cover by another artist");
        check(!LibraryRules.MatchesRecording("A", "Artist", 180000, "A", "Artist", 210000), "Reject a different duration");
        check(!LibraryRules.MatchesRecording("A", "Artist", 0, "A", "Artist", 0), "Reject missing duration");
        check(!LibraryRules.MatchesRecording("Song", "Artist", 180000, "Song (Live)", "Artist", 180000), "Do not match a live version by substring");

        check(LibraryRules.CountConfirmed(["A", "A", "B:10"], ["A", "B", "X"], 3) == 2, "Count actual copies after a partial import");
        check(LibraryRules.CountConfirmed(["A", "A", "B"], ["B", "A", "A", "A"], 4) == 3, "Do not overcount server duplicates");
        check(LibraryRules.CountConfirmed(["A", "B"], [], 0) == 0, "An empty playlist confirms no tracks");
        check(LibraryRules.CountConfirmed(["A"], null, 0) == null, "A failed verification has no confirmed count");
        check(LibraryRules.CountConfirmed(["A", "B"], ["A"], 2) == null, "An incomplete response has no confirmed count");
        check(LibraryRules.CountConfirmed(["A", "B"], ["A", ""], 2) == null, "Unknown IDs cannot confirm a transfer");
    }
}
