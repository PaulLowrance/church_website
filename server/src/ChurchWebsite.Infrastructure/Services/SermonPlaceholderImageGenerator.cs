using System.Text;
using ChurchWebsite.Core.Entities;
using ChurchWebsite.Core.Interfaces;
using Microsoft.Extensions.Configuration;

namespace ChurchWebsite.Infrastructure.Services;

public class SermonPlaceholderImageGenerator : ISermonPlaceholderImageGenerator
{
    private readonly IFileStorageService _fileStorage;
    private readonly string _churchName;

    private const string PlaceholderFilePrefix = "sermon-placeholder-";
    private const int SvgWidth = 1024;
    private const int SvgHeight = 1024;

    // Text is centered at x=512; the inner decorative border sits at x=48/976.
    // Capping lines at 850px leaves ~37px of clearance on each side even when
    // the estimated widths under-shoot what a browser actually renders.
    private const double TextMaxWidth = 850;

    private const int TitleFontSize = 48;
    private const int TitleMaxLines = 3;
    private const int TitleLineHeight = 58;
    private const int TitleStartY = 460;

    private const int SpeakerFontSize = 28;
    private const int SpeakerY = 650;
    private const int SpeakerStackedLineHeight = 36;

    private const int ChurchFontSize = 20;
    private const int ChurchLetterSpacing = 2;
    private const int ChurchY = 820;
    private const int ChurchLineHeight = 34;
    private const int ChurchMaxLines = 2;

    // The SVG renders client-side with Georgia (or a fallback serif), so widths
    // are estimated from per-character advance tables and padded with a safety
    // factor. Wrapping by character count alone let long titles run into the
    // border design (glyph widths vary too much: "www" vs "iii").
    private const double WidthSafetyFactor = 1.06;

    // Approximate advance widths (fraction of em) for Georgia Bold, used for
    // the title. Also used (conservatively — bold is wider than regular) for
    // the church-name line.
    private static readonly Dictionary<char, double> GeorgiaBoldWidths = new()
    {
        { 'a', 0.56 }, { 'b', 0.59 }, { 'c', 0.52 }, { 'd', 0.59 }, { 'e', 0.55 },
        { 'f', 0.37 }, { 'g', 0.57 }, { 'h', 0.60 }, { 'i', 0.30 }, { 'j', 0.34 },
        { 'k', 0.58 }, { 'l', 0.30 }, { 'm', 0.88 }, { 'n', 0.60 }, { 'o', 0.58 },
        { 'p', 0.59 }, { 'q', 0.59 }, { 'r', 0.45 }, { 's', 0.49 }, { 't', 0.40 },
        { 'u', 0.60 }, { 'v', 0.54 }, { 'w', 0.78 }, { 'x', 0.57 }, { 'y', 0.54 },
        { 'z', 0.50 },
        { 'A', 0.73 }, { 'B', 0.70 }, { 'C', 0.71 }, { 'D', 0.76 }, { 'E', 0.68 },
        { 'F', 0.64 }, { 'G', 0.77 }, { 'H', 0.78 }, { 'I', 0.42 }, { 'J', 0.48 },
        { 'K', 0.73 }, { 'L', 0.64 }, { 'M', 0.90 }, { 'N', 0.78 }, { 'O', 0.79 },
        { 'P', 0.66 }, { 'Q', 0.79 }, { 'R', 0.72 }, { 'S', 0.63 }, { 'T', 0.68 },
        { 'U', 0.77 }, { 'V', 0.74 }, { 'W', 1.03 }, { 'X', 0.74 }, { 'Y', 0.70 },
        { 'Z', 0.65 },
        { '0', 0.58 }, { '1', 0.47 }, { '2', 0.55 }, { '3', 0.54 }, { '4', 0.58 },
        { '5', 0.55 }, { '6', 0.56 }, { '7', 0.54 }, { '8', 0.57 }, { '9', 0.56 },
        { ' ', 0.27 }, { '.', 0.28 }, { ',', 0.28 }, { ':', 0.31 }, { ';', 0.31 },
        { '\'', 0.25 }, { '"', 0.44 }, { '-', 0.39 }, { '\u2013', 0.55 }, { '\u2014', 0.85 },
        { '?', 0.56 }, { '!', 0.34 }, { '&', 0.74 }, { '(', 0.39 }, { ')', 0.39 },
        { '%', 0.85 }, { '\u2026', 1.00 },
    };
    private const double GeorgiaBoldDefaultWidth = 0.60;

    // Advance widths for Helvetica/Arial Regular, used for the speaker/date line.
    private static readonly Dictionary<char, double> SansWidths = new()
    {
        { 'a', 0.556 }, { 'b', 0.556 }, { 'c', 0.500 }, { 'd', 0.556 }, { 'e', 0.556 },
        { 'f', 0.278 }, { 'g', 0.556 }, { 'h', 0.556 }, { 'i', 0.222 }, { 'j', 0.222 },
        { 'k', 0.500 }, { 'l', 0.222 }, { 'm', 0.833 }, { 'n', 0.556 }, { 'o', 0.556 },
        { 'p', 0.556 }, { 'q', 0.556 }, { 'r', 0.333 }, { 's', 0.500 }, { 't', 0.278 },
        { 'u', 0.556 }, { 'v', 0.500 }, { 'w', 0.722 }, { 'x', 0.500 }, { 'y', 0.500 },
        { 'z', 0.500 },
        { 'A', 0.667 }, { 'B', 0.667 }, { 'C', 0.722 }, { 'D', 0.722 }, { 'E', 0.667 },
        { 'F', 0.611 }, { 'G', 0.778 }, { 'H', 0.722 }, { 'I', 0.278 }, { 'J', 0.500 },
        { 'K', 0.667 }, { 'L', 0.556 }, { 'M', 0.833 }, { 'N', 0.722 }, { 'O', 0.778 },
        { 'P', 0.667 }, { 'Q', 0.778 }, { 'R', 0.722 }, { 'S', 0.667 }, { 'T', 0.611 },
        { 'U', 0.722 }, { 'V', 0.667 }, { 'W', 0.944 }, { 'X', 0.667 }, { 'Y', 0.667 },
        { 'Z', 0.611 },
        { '0', 0.556 }, { '1', 0.556 }, { '2', 0.556 }, { '3', 0.556 }, { '4', 0.556 },
        { '5', 0.556 }, { '6', 0.556 }, { '7', 0.556 }, { '8', 0.556 }, { '9', 0.556 },
        { ' ', 0.278 }, { '.', 0.278 }, { ',', 0.278 }, { ':', 0.278 }, { ';', 0.278 },
        { '\'', 0.191 }, { '"', 0.355 }, { '-', 0.333 }, { '?', 0.556 }, { '!', 0.278 },
        { '&', 0.667 }, { '(', 0.333 }, { ')', 0.333 }, { '\u2022', 0.354 }, { '\u2026', 1.00 },
    };
    private const double SansDefaultWidth = 0.55;

    private readonly record struct FontSpec(
        double Size,
        IReadOnlyDictionary<char, double> Widths,
        double DefaultWidth,
        double ExtraPerChar = 0);

    private static readonly FontSpec TitleFont = new(TitleFontSize, GeorgiaBoldWidths, GeorgiaBoldDefaultWidth);
    private static readonly FontSpec SpeakerFont = new(SpeakerFontSize, SansWidths, SansDefaultWidth);
    private static readonly FontSpec ChurchFont = new(ChurchFontSize, GeorgiaBoldWidths, GeorgiaBoldDefaultWidth, ChurchLetterSpacing);

    public SermonPlaceholderImageGenerator(IFileStorageService fileStorage, IConfiguration configuration)
    {
        _fileStorage = fileStorage;
        _churchName = configuration["Site:ChurchName"] ?? "Brentwood Hills Primitive Baptist Church";
    }

    public async Task<string> GenerateAsync(PodcastEpisode episode, CancellationToken ct = default)
    {
        var existingPlaceholder = episode.CoverImagePath;
        if (IsPlaceholderImage(existingPlaceholder))
        {
            await _fileStorage.DeleteImageFileAsync(existingPlaceholder!, ct);
        }

        var dateText = episode.PublishedAt.ToString("MMMM d, yyyy");
        var speakerText = FormatSpeaker(episode);
        var titleLines = WrapText(episode.Title, TitleFont, TextMaxWidth, TitleMaxLines);

        var svg = BuildSvg(titleLines, speakerText, dateText);
        var fileName = $"{PlaceholderFilePrefix}{episode.Id:N}.svg";

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(svg));
        return await _fileStorage.SaveImageFileAsync(stream, fileName, ct);
    }

    public bool IsPlaceholderImage(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return false;
        }

        var fileName = Path.GetFileName(filePath);
        return fileName.StartsWith(PlaceholderFilePrefix, StringComparison.OrdinalIgnoreCase)
            && fileName.EndsWith(".svg", StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatSpeaker(PodcastEpisode episode)
    {
        if (!string.IsNullOrWhiteSpace(episode.SpeakerTitle))
        {
            return $"{episode.SpeakerTitle} {episode.SpeakerName}";
        }

        return episode.SpeakerName;
    }

    private string BuildSvg(IReadOnlyList<string> titleLines, string speaker, string date)
    {
        var titleY = TitleStartY - ((titleLines.Count - 1) * TitleLineHeight / 2);
        var titleGroup = new StringBuilder();
        for (var i = 0; i < titleLines.Count; i++)
        {
            var y = titleY + (i * TitleLineHeight);
            titleGroup.AppendLine($"""    <tspan x="512" y="{y}">{EscapeXml(titleLines[i])}</tspan>""");
        }

        // Speaker • date renders on one line when it fits; otherwise the speaker
        // and date stack so neither runs into the border.
        var speakerDate = $"{speaker}  \u2022  {date}";
        var speakerGroup = new StringBuilder();
        if (MeasureWidth(speakerDate, SpeakerFont) <= TextMaxWidth)
        {
            speakerGroup.AppendLine(
                $"""    <text x="512" y="{SpeakerY}" font-family="'Helvetica Neue', Arial, sans-serif" font-size="{SpeakerFontSize}" fill="#b08a7c" text-anchor="middle">{EscapeXml(speakerDate)}</text>""");
        }
        else
        {
            var speakerLineY = SpeakerY - (SpeakerStackedLineHeight / 2);
            var dateLineY = speakerLineY + SpeakerStackedLineHeight;
            speakerGroup.AppendLine(
                $"""    <text x="512" y="{speakerLineY}" font-family="'Helvetica Neue', Arial, sans-serif" font-size="{SpeakerFontSize}" fill="#b08a7c" text-anchor="middle">{EscapeXml(FitToWidth(speaker, SpeakerFont, TextMaxWidth))}</text>""");
            speakerGroup.AppendLine(
                $"""    <text x="512" y="{dateLineY}" font-family="'Helvetica Neue', Arial, sans-serif" font-size="{SpeakerFontSize}" fill="#b08a7c" text-anchor="middle">{EscapeXml(date)}</text>""");
        }

        // The church name is configurable per deployment, so wrap it too.
        var churchLines = WrapText(_churchName.ToUpperInvariant(), ChurchFont, TextMaxWidth, ChurchMaxLines);
        var churchStartY = ChurchY - ((churchLines.Count - 1) * ChurchLineHeight / 2);
        var churchGroup = new StringBuilder();
        for (var i = 0; i < churchLines.Count; i++)
        {
            var y = churchStartY + (i * ChurchLineHeight);
            churchGroup.AppendLine($"""    <tspan x="512" y="{y}">{EscapeXml(churchLines[i])}</tspan>""");
        }

        return $"""
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {SvgWidth} {SvgHeight}" width="{SvgWidth}" height="{SvgHeight}">
              <rect width="{SvgWidth}" height="{SvgHeight}" fill="#fbf8f3"/>
              <rect x="32" y="32" width="960" height="960" fill="none" stroke="#6f2e2a" stroke-width="8" opacity="0.3"/>
              <rect x="48" y="48" width="928" height="928" fill="none" stroke="#6f2e2a" stroke-width="2" opacity="0.2"/>

              <g transform="translate(362, 150)">
                <path d="M 20,180 Q 150,150 280,180 L 280,210 Q 150,180 20,210 Z" fill="#b08a7c" opacity="0.85"/>
                <path d="M 150,162 L 150,200" stroke="#fbf8f3" stroke-width="3" fill="none"/>
                <path d="M 30,140 Q 80,95 130,140 C 140,160 20,160 30,140 Z" fill="#b08a7c"/>
                <path d="M 55,128 Q 65,118 75,132" stroke="#fbf8f3" stroke-width="3" fill="none"/>
                <path d="M 85,122 Q 95,112 105,128" stroke="#fbf8f3" stroke-width="3" fill="none"/>
                <path d="M 160,40 L 240,40 C 240,90 215,110 200,110 C 185,110 160,90 160,40 Z" fill="#6f2e2a"/>
                <ellipse cx="200" cy="40" rx="40" ry="8" fill="#b08a7c"/>
                <rect x="195" y="110" width="10" height="40" fill="#6f2e2a"/>
                <circle cx="200" cy="128" r="9" fill="#6f2e2a"/>
                <path d="M 170,162 L 230,162 L 220,150 L 180,150 Z" fill="#6f2e2a"/>
              </g>

              <text font-family="Georgia, serif" font-size="{TitleFontSize}" font-weight="bold" fill="#6f2e2a" text-anchor="middle">
            {titleGroup.ToString().TrimEnd()}
              </text>

            {speakerGroup.ToString().TrimEnd()}

              <text x="512" font-family="Georgia, serif" font-size="{ChurchFontSize}" letter-spacing="{ChurchLetterSpacing}" fill="#1c1a17" text-anchor="middle">
            {churchGroup.ToString().TrimEnd()}
              </text>
            </svg>
            """;
    }

    private static double MeasureWidth(string text, FontSpec font)
    {
        var glyphEm = 0.0;
        foreach (var ch in text)
        {
            glyphEm += font.Widths.TryGetValue(ch, out var w) ? w : font.DefaultWidth;
        }

        return (glyphEm * font.Size * WidthSafetyFactor) + (text.Length * font.ExtraPerChar);
    }

    private static string FitToWidth(string text, FontSpec font, double maxWidth)
    {
        if (MeasureWidth(text, font) <= maxWidth)
        {
            return text;
        }

        var trimmed = text.TrimEnd();
        while (trimmed.Length > 0 && MeasureWidth(trimmed + "\u2026", font) > maxWidth)
        {
            trimmed = trimmed[..^1].TrimEnd();
        }

        return trimmed.Length > 0 ? trimmed + "\u2026" : "\u2026";
    }

    private static List<string> WrapText(string text, FontSpec font, double maxWidth, int maxLines)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var lines = new List<string>();
        var currentLine = new StringBuilder();
        var truncated = false;

        foreach (var word in words)
        {
            if (currentLine.Length > 0)
            {
                var candidate = currentLine.ToString() + " " + word;
                if (MeasureWidth(candidate, font) > maxWidth)
                {
                    lines.Add(currentLine.ToString());
                    currentLine.Clear();

                    if (lines.Count >= maxLines)
                    {
                        truncated = true;
                        break;
                    }
                }
            }

            if (currentLine.Length > 0)
            {
                currentLine.Append(' ');
            }

            currentLine.Append(word);
        }

        if (currentLine.Length > 0)
        {
            if (lines.Count < maxLines)
            {
                lines.Add(currentLine.ToString());
            }
            else
            {
                truncated = true;
            }
        }

        if (truncated && lines.Count > 0)
        {
            lines[^1] = FitToWidth(lines[^1] + "\u2026", font, maxWidth);
        }

        if (lines.Count == 0)
        {
            lines.Add(FitToWidth(text, font, maxWidth));
        }

        // Safety net: a single word wider than the limit (rare) gets ellipsized
        // instead of colliding with the border.
        for (var i = 0; i < lines.Count; i++)
        {
            lines[i] = FitToWidth(lines[i], font, maxWidth);
        }

        return lines;
    }

    private static string EscapeXml(string input)
    {
        return input
            .Replace("&", "&amp;")
            .Replace("<", "&lt;")
            .Replace(">", "&gt;")
            .Replace("\"", "&quot;")
            .Replace("'", "&apos;");
    }
}
