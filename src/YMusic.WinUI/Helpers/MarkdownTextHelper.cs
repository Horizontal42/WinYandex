#nullable enable

using System;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.UI.Text;

namespace YMusic.WinUI.Helpers;

/// <summary>
/// Renders lightweight Markdown (headings, bullets, numbered lists, blockquotes,
/// bold, italic, strikethrough, inline code, and http/https links) into a RichTextBlock.
/// </summary>
public static class MarkdownTextHelper
{
    private const int MaxInlineDepth = 4;
    private static readonly FontFamily MonoFont = new("Consolas, Cascadia Mono, Courier New");
    private static readonly Regex HeadingRegex = new(@"^(#{1,4})\s+(.+?)\s*$", RegexOptions.Compiled);
    private static readonly Regex BulletRegex = new(@"^(\s*)[*\-•]\s+(.+)$", RegexOptions.Compiled);
    private static readonly Regex NumberedRegex = new(@"^(\s*)(\d+\.)\s+(.+)$", RegexOptions.Compiled);
    private static readonly Regex RuleRegex = new(@"^\s*(?:[-*_]\s*){3,}$", RegexOptions.Compiled);

    public static readonly DependencyProperty MarkdownProperty =
        DependencyProperty.RegisterAttached(
            "Markdown",
            typeof(string),
            typeof(MarkdownTextHelper),
            new PropertyMetadata(string.Empty, OnMarkdownChanged));

    public static string GetMarkdown(DependencyObject obj) =>
        (string)obj.GetValue(MarkdownProperty);

    public static void SetMarkdown(DependencyObject obj, string value) =>
        obj.SetValue(MarkdownProperty, value);

    private static void OnMarkdownChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not RichTextBlock rtb)
        {
            return;
        }

        // Subscribe idempotently with a static handler (no closure leaks).
        rtb.ActualThemeChanged -= OnActualThemeChanged;
        rtb.ActualThemeChanged += OnActualThemeChanged;

        RenderMarkdown(rtb, e.NewValue as string);
    }

    private static void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        if (sender is RichTextBlock rtb)
        {
            RenderMarkdown(rtb, GetMarkdown(rtb));
        }
    }

    private static void RenderMarkdown(RichTextBlock rtb, string? markdown)
    {
        rtb.Blocks.Clear();
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return;
        }

        Brush? primaryBrush = ResolveBrush(rtb, "TextFillColorPrimaryBrush");
        string[] lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        bool isFirstBlock = true;

        foreach (string rawLine in lines)
        {
            string trimmed = rawLine.Trim();
            if (trimmed.Length == 0 || RuleRegex.IsMatch(trimmed))
            {
                continue;
            }

            var headingMatch = HeadingRegex.Match(trimmed);
            if (headingMatch.Success)
            {
                int level = headingMatch.Groups[1].Value.Length;
                var p = new Paragraph
                {
                    FontWeight = FontWeights.SemiBold,
                    FontSize = level <= 2 ? 13.5 : 12.5,
                    Margin = new Thickness(0, isFirstBlock ? 0 : 8, 0, 3)
                };
                if (primaryBrush != null)
                {
                    p.Foreground = primaryBrush;
                }

                AppendInlines(p.Inlines, headingMatch.Groups[2].Value, primaryBrush);
                rtb.Blocks.Add(p);
                isFirstBlock = false;
                continue;
            }

            var bulletMatch = BulletRegex.Match(rawLine);
            if (bulletMatch.Success)
            {
                int indentSpaces = bulletMatch.Groups[1].Value.Replace("\t", "  ").Length;
                bool isNested = indentSpaces >= 2;
                var p = new Paragraph
                {
                    Margin = new Thickness(isNested ? 22 : 10, 0, 0, 4)
                };
                p.Inlines.Add(new Run { Text = isNested ? "◦ " : "• " });
                AppendInlines(p.Inlines, bulletMatch.Groups[2].Value.Trim(), primaryBrush);
                rtb.Blocks.Add(p);
                isFirstBlock = false;
                continue;
            }

            var numberedMatch = NumberedRegex.Match(rawLine);
            if (numberedMatch.Success)
            {
                var p = new Paragraph
                {
                    Margin = new Thickness(10, 0, 0, 4)
                };
                var prefixRun = new Run
                {
                    Text = numberedMatch.Groups[2].Value + " ",
                    FontWeight = FontWeights.SemiBold
                };
                if (primaryBrush != null)
                {
                    prefixRun.Foreground = primaryBrush;
                }
                p.Inlines.Add(prefixRun);
                AppendInlines(p.Inlines, numberedMatch.Groups[3].Value.Trim(), primaryBrush);
                rtb.Blocks.Add(p);
                isFirstBlock = false;
                continue;
            }

            if (trimmed.StartsWith("> ", StringComparison.Ordinal) || trimmed == ">")
            {
                string quoteText = trimmed.Length > 2 ? trimmed[2..].Trim() : string.Empty;
                if (quoteText.Length > 0)
                {
                    var p = new Paragraph
                    {
                        Margin = new Thickness(10, 2, 0, 4),
                        FontStyle = FontStyle.Italic
                    };
                    AppendInlines(p.Inlines, quoteText, primaryBrush);
                    rtb.Blocks.Add(p);
                    isFirstBlock = false;
                }
                continue;
            }

            var normal = new Paragraph
            {
                Margin = new Thickness(0, 0, 0, 4)
            };
            AppendInlines(normal.Inlines, trimmed, primaryBrush);
            rtb.Blocks.Add(normal);
            isFirstBlock = false;
        }
    }

    private static void AppendInlines(InlineCollection target, string text, Brush? primaryBrush, int depth = 0)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        if (depth > MaxInlineDepth)
        {
            target.Add(new Run { Text = text });
            return;
        }

        var buffer = new StringBuilder();
        int i = 0;

        void FlushBuffer()
        {
            if (buffer.Length > 0)
            {
                target.Add(new Run { Text = buffer.ToString() });
                buffer.Clear();
            }
        }

        while (i < text.Length)
        {
            char c = text[i];

            // Backslash escape for common Markdown punctuation.
            if (c == '\\' && i + 1 < text.Length && IsEscapable(text[i + 1]))
            {
                buffer.Append(text[i + 1]);
                i += 2;
                continue;
            }

            // Inline code: `...`
            if (c == '`')
            {
                int close = text.IndexOf('`', i + 1);
                if (close > i + 1)
                {
                    FlushBuffer();
                    var codeRun = new Run
                    {
                        Text = text.Substring(i + 1, close - i - 1),
                        FontFamily = MonoFont,
                        FontSize = 11.5
                    };
                    if (primaryBrush != null)
                    {
                        codeRun.Foreground = primaryBrush;
                    }
                    target.Add(codeRun);
                    i = close + 1;
                    continue;
                }
            }

            // Links: [label](url)
            if (c == '[')
            {
                int closeBracket = text.IndexOf(']', i + 1);
                if (closeBracket > i + 1 && closeBracket + 1 < text.Length && text[closeBracket + 1] == '(')
                {
                    int closeParen = text.IndexOf(')', closeBracket + 2);
                    if (closeParen > closeBracket + 2)
                    {
                        string label = text.Substring(i + 1, closeBracket - i - 1);
                        string url = text.Substring(closeBracket + 2, closeParen - closeBracket - 2).Trim();
                        FlushBuffer();
                        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                        {
                            var link = new Hyperlink { NavigateUri = uri };
                            link.Inlines.Add(new Run { Text = label });
                            target.Add(link);
                        }
                        else
                        {
                            target.Add(new Run { Text = label });
                        }
                        i = closeParen + 1;
                        continue;
                    }
                }
            }

            // Bold: **...** or __...__
            if ((c == '*' || c == '_') && i + 1 < text.Length && text[i + 1] == c)
            {
                string marker = c == '*' ? "**" : "__";
                int close = FindClosingDouble(text, i + 2, marker, c == '_');
                if (close > i + 2 && (c != '_' || IsWordBoundaryBefore(text, i)))
                {
                    FlushBuffer();
                    var span = new Span { FontWeight = FontWeights.SemiBold };
                    if (primaryBrush != null)
                    {
                        span.Foreground = primaryBrush;
                    }
                    AppendInlines(span.Inlines, text.Substring(i + 2, close - i - 2), primaryBrush, depth + 1);
                    target.Add(span);
                    i = close + 2;
                    continue;
                }
            }

            // Strikethrough: ~~...~~
            if (c == '~' && i + 1 < text.Length && text[i + 1] == '~')
            {
                int close = text.IndexOf("~~", i + 2, StringComparison.Ordinal);
                if (close > i + 2)
                {
                    FlushBuffer();
                    var span = new Span { TextDecorations = TextDecorations.Strikethrough };
                    AppendInlines(span.Inlines, text.Substring(i + 2, close - i - 2), primaryBrush, depth + 1);
                    target.Add(span);
                    i = close + 2;
                    continue;
                }
            }

            // Italic: *...* or _..._ (underscore guarded against intra-word identifiers like SC_DRAGMOVE).
            if (c == '*' || (c == '_' && IsWordBoundaryBefore(text, i)))
            {
                int close = FindClosingSingle(text, i + 1, c);
                if (close > i + 1 && !char.IsWhiteSpace(text[i + 1]) && !char.IsWhiteSpace(text[close - 1]))
                {
                    FlushBuffer();
                    var italic = new Italic();
                    AppendInlines(italic.Inlines, text.Substring(i + 1, close - i - 1), primaryBrush, depth + 1);
                    target.Add(italic);
                    i = close + 1;
                    continue;
                }
            }

            buffer.Append(c);
            i++;
        }

        FlushBuffer();
    }

    private static bool IsEscapable(char ch) =>
        ch is '\\' or '*' or '_' or '`' or '[' or ']' or '~';

    private static bool IsWordBoundaryBefore(string text, int index) =>
        index == 0 || !char.IsLetterOrDigit(text[index - 1]);

    private static bool IsWordBoundaryAfter(string text, int index) =>
        index >= text.Length || !char.IsLetterOrDigit(text[index]);

    private static int FindClosingDouble(string text, int startIndex, string marker, bool requireBoundary)
    {
        int pos = startIndex;
        while (pos < text.Length)
        {
            int idx = text.IndexOf(marker, pos, StringComparison.Ordinal);
            if (idx < 0)
            {
                return -1;
            }
            if (!requireBoundary || IsWordBoundaryAfter(text, idx + 2))
            {
                return idx;
            }
            pos = idx + 1;
        }
        return -1;
    }

    private static int FindClosingSingle(string text, int startIndex, char marker)
    {
        for (int idx = startIndex; idx < text.Length; idx++)
        {
            if (text[idx] == '\\' && idx + 1 < text.Length)
            {
                idx++;
                continue;
            }
            if (text[idx] == marker)
            {
                if (marker == '_' && !IsWordBoundaryAfter(text, idx + 1))
                {
                    continue;
                }
                return idx;
            }
        }
        return -1;
    }

    private static Brush? ResolveBrush(FrameworkElement element, string key)
    {
        if (element.Resources.TryGetValue(key, out var local) && local is Brush localBrush)
        {
            return localBrush;
        }
        if (Application.Current?.Resources.TryGetValue(key, out var app) == true && app is Brush appBrush)
        {
            return appBrush;
        }
        return null;
    }
}
