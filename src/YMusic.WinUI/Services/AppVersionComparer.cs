#nullable enable

using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace YMusic.WinUI.Services;

/// <summary>
/// Compares WinYandex release versions, supporting legacy 0.9.xx numbering,
/// SemVer pre-release tags (-alpha, -beta, -rc), and post-release hotfix tags
/// (-hotfix, -hotfix.2, -hotfix2, -fix, -hf, -patch).
/// </summary>
public static partial class AppVersionComparer
{
    private static readonly Regex StagePrefixRegex = new(
        @"^(?<stage>[a-zA-Z]+)(?:[.\-_]?(?<rest>.*))?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static bool IsNewerVersion(string latestStr, string currentStr)
    {
        if (string.IsNullOrWhiteSpace(latestStr)) return false;

        try
        {
            return Compare(latestStr, currentStr) > 0;
        }
        catch
        {
            return !string.Equals(latestStr.Trim(), currentStr?.Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }

    public static int Compare(string? leftStr, string? rightStr)
    {
        var left = Parse(leftStr ?? string.Empty);
        var right = Parse(rightStr ?? string.Empty);

        int coreCmp = left.Core.CompareTo(right.Core);
        if (coreCmp != 0) return coreCmp;

        int stageCmp = left.StageRank.CompareTo(right.StageRank);
        if (stageCmp != 0) return stageCmp;

        if (left.StageRank == 0) return 0;

        int maxLen = Math.Max(left.SuffixParts.Length, right.SuffixParts.Length);
        for (int i = 0; i < maxLen; i++)
        {
            var lp = i < left.SuffixParts.Length ? left.SuffixParts[i] : SuffixPart.DefaultOne;
            var rp = i < right.SuffixParts.Length ? right.SuffixParts[i] : SuffixPart.DefaultOne;

            int partCmp = lp.CompareTo(rp);
            if (partCmp != 0) return partCmp;
        }

        return 0;
    }

    private readonly record struct SuffixPart(bool IsNumeric, int Number, string Text) : IComparable<SuffixPart>
    {
        public static readonly SuffixPart DefaultOne = new(true, 1, "1");

        public int CompareTo(SuffixPart other)
        {
            if (IsNumeric && other.IsNumeric) return Number.CompareTo(other.Number);
            if (IsNumeric != other.IsNumeric) return IsNumeric ? 1 : -1;
            return string.Compare(Text, other.Text, StringComparison.OrdinalIgnoreCase);
        }
    }

    private readonly record struct ParsedVersion(Version Core, int StageRank, SuffixPart[] SuffixParts);

    private static ParsedVersion Parse(string ver)
    {
        string clean = ver.Trim().TrimStart('v', 'V');

        // Strip SemVer build metadata (+sha, etc.)
        int plusIdx = clean.IndexOf('+');
        if (plusIdx >= 0) clean = clean.Substring(0, plusIdx);

        string corePart = clean;
        string suffixPart = string.Empty;

        int dashIdx = clean.IndexOf('-');
        if (dashIdx > 0)
        {
            corePart = clean.Substring(0, dashIdx);
            suffixPart = clean.Substring(dashIdx + 1).Trim();
        }

        Version core = ParseCoreVersion(corePart);
        if (string.IsNullOrEmpty(suffixPart))
        {
            return new ParsedVersion(core, 0, Array.Empty<SuffixPart>());
        }

        (int stageRank, SuffixPart[] suffixParts) = ParseSuffix(suffixPart);
        return new ParsedVersion(core, stageRank, suffixParts);
    }

    private static Version ParseCoreVersion(string corePart)
    {
        var parts = corePart.Split('.');
        int major = parts.Length > 0 && int.TryParse(parts[0], out int maj) ? maj : 0;
        int minor = parts.Length > 1 && int.TryParse(parts[1], out int min) ? min : 0;
        int patch = 0;
        int sub = 0;

        if (parts.Length > 2 && int.TryParse(parts[2], out int p))
        {
            if (major == 0 && minor == 9 && p >= 50 && p <= 99)
            {
                patch = p / 10;
                sub = p % 10;
                if (parts.Length > 3 && int.TryParse(parts[3], out int s))
                {
                    sub = sub * 10 + s;
                }
            }
            else
            {
                patch = p;
                if (parts.Length > 3 && int.TryParse(parts[3], out int s))
                {
                    sub = s;
                }
            }
        }

        return new Version(major, minor, patch, sub);
    }

    private static (int StageRank, SuffixPart[] Parts) ParseSuffix(string suffix)
    {
        var match = StagePrefixRegex.Match(suffix);
        if (!match.Success)
        {
            return (-1, TokenizeSuffix(suffix, includeDefaultOne: false));
        }

        string stage = match.Groups["stage"].Value.ToLowerInvariant();
        string rest = match.Groups["rest"].Value;

        int rank = stage switch
        {
            "hotfix" or "hf" or "fix" or "patch" => 1,
            "rc" => -2,
            "beta" or "b" => -3,
            "alpha" or "a" => -4,
            _ => -1
        };

        if (rank == -1)
        {
            // Unknown pre-release identifier: keep full token list so different labels stay distinguishable.
            return (rank, TokenizeSuffix(suffix, includeDefaultOne: false));
        }

        return (rank, TokenizeSuffix(rest, includeDefaultOne: true));
    }

    private static SuffixPart[] TokenizeSuffix(string input, bool includeDefaultOne)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return includeDefaultOne ? new[] { SuffixPart.DefaultOne } : Array.Empty<SuffixPart>();
        }

        var rawTokens = input.Split(new[] { '.', '-', '_' }, StringSplitOptions.RemoveEmptyEntries);
        var list = new List<SuffixPart>(rawTokens.Length);
        foreach (string token in rawTokens)
        {
            if (int.TryParse(token, out int num))
            {
                list.Add(new SuffixPart(true, num, token));
            }
            else
            {
                list.Add(new SuffixPart(false, 0, token));
            }
        }

        if (list.Count == 0 && includeDefaultOne)
        {
            return new[] { SuffixPart.DefaultOne };
        }

        return list.ToArray();
    }
}
