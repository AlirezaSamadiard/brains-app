using System.Text;
using System.Text.RegularExpressions;

namespace BB.Jobs;

/// <summary>
/// The text of a PDF page in true reading order (Mac: PageText). A PDF stores where
/// each letter is drawn, not how it reads: right-to-left lines come out reversed
/// around their math, and exponents lose their size. This rebuilds each line from
/// the letters' positions, puts mixed persian and math back in order, and marks
/// small letters (exponents, subscripts) as {2}.
/// </summary>
public static class PageText
{
    /// <summary>One letter as drawn. Top and Bottom grow downward the page.</summary>
    public sealed record Letter(string Text, double Left, double Right, double Top, double Bottom, bool IsSmall);

    public static string Read(UglyToad.PdfPig.Content.Page page)
    {
        var letters = page.Letters.Where(letter => letter.Value.Length > 0 && !letter.Value.Contains('\n')).ToList();
        if (letters.Count == 0) { return page.Text; }
        var sizes = letters.Where(letter => letter.Value.Trim().Length > 0).Select(letter => letter.PointSize).OrderBy(size => size).ToList();
        var typicalSize = sizes.Count > 0 ? sizes[sizes.Count / 2] : 0;
        var height = page.Height;
        return Assemble(letters.Select(letter =>
        {
            var box = letter.GlyphRectangle;
            var lineHeight = Math.Max(box.Height, letter.PointSize * 0.7);
            // PDF coordinates grow upward; a letter's band runs from its baseline up.
            var bottom = height - letter.StartBaseLine.Y;
            return new Letter(letter.Value, box.Left, Math.Max(box.Right, box.Left + 0.1), bottom - lineHeight, bottom,
                typicalSize > 0 && letter.PointSize < typicalSize * 0.85);
        }).ToList());
    }

    private static bool IsArabic(string text) => text.Any(c => c is >= '؀' and <= 'ۿ' or >= 'ﭐ' and <= '﻿' or >= 'ݐ' and <= 'ݿ');

    /// <summary>Takes the direction of what's around it: spaces and ordinary punctuation.</summary>
    private static bool IsNeutral(string text) => text.All(c => " \t.,:;!?،؛؟\"'«»".Contains(c));

    public static string Assemble(List<Letter> letters)
    {
        var heights = letters.Select(letter => letter.Bottom - letter.Top).OrderBy(value => value).ToList();
        var typical = heights[heights.Count / 2];
        var lines = new List<(double Top, double Bottom, List<Letter> Letters)>();
        foreach (var letter in letters.OrderBy(letter => letter.Top + letter.Bottom))
        {
            var index = lines.FindLastIndex(line => Math.Min(line.Bottom, letter.Bottom) - Math.Max(line.Top, letter.Top) > Math.Min(letter.Bottom - letter.Top, typical) * 0.3);
            if (index >= 0) { lines[index].Letters.Add(letter); }
            else { lines.Add((letter.Top, letter.Bottom, new List<Letter> { letter })); }
        }
        return string.Join("\n", lines.OrderBy(line => line.Top).Select(line =>
        {
            // Left to right as drawn, small letters wrapped in braces; spaces where letters stand apart.
            var pieces = new List<(string Text, int Direction)>();
            var isInSmall = false;
            Letter? previous = null;
            foreach (var letter in line.Letters.OrderBy(letter => (letter.Left + letter.Right) / 2))
            {
                // Joined persian letters sit apart in the file more than latin ones, so they need a wider gap to count as a space.
                var spaceGap = IsArabic(previous?.Text ?? "") && IsArabic(letter.Text) ? 0.55 : 0.3;
                if (previous is not null && previous.Text.Trim().Length > 0 && letter.Text.Trim().Length > 0 && letter.Left - previous.Right > typical * spaceGap)
                {
                    pieces.Add((" ", 0));
                }
                var text = letter.Text;
                var isSmall = letter.IsSmall && !IsNeutral(text);
                if (isSmall != isInSmall)
                {
                    if (isInSmall && pieces.Count > 0) { pieces[^1] = (pieces[^1].Text + "}", pieces[^1].Direction); }
                    if (isSmall) { text = "{" + text; }
                    isInSmall = isSmall;
                }
                pieces.Add((text, IsNeutral(letter.Text) ? 0 : IsArabic(letter.Text) ? -1 : 1));
                previous = letter;
            }
            if (isInSmall && pieces.Count > 0) { pieces[^1] = (pieces[^1].Text + "}", pieces[^1].Direction); }
            var lineDirection = pieces.Count(piece => piece.Direction == -1) * 2 > pieces.Count(piece => piece.Direction != 0) ? -1 : 1;
            // Neutrals between two runs of one direction take it; otherwise the line's.
            for (var index = 0; index < pieces.Count; index++)
            {
                if (pieces[index].Direction != 0) { continue; }
                var before = pieces.Take(index).LastOrDefault(piece => piece.Direction != 0).Direction;
                var after = pieces.Skip(index + 1).FirstOrDefault(piece => piece.Direction != 0).Direction;
                pieces[index] = (pieces[index].Text, before != 0 && before == after ? before : lineDirection);
            }
            var runs = new List<(int Direction, List<string> Text)>();
            foreach (var piece in pieces)
            {
                if (runs.Count > 0 && runs[^1].Direction == piece.Direction) { runs[^1].Text.Add(piece.Text); }
                else { runs.Add((piece.Direction, new List<string> { piece.Text })); }
            }
            IEnumerable<(int Direction, List<string> Text)> ordered = lineDirection == -1 ? Enumerable.Reverse(runs) : runs;
            var joined = string.Concat(ordered.Select(run => run.Direction == -1 ? string.Concat(Enumerable.Reverse(run.Text)) : string.Concat(run.Text)));
            return Regex.Replace(joined, " {2,}", " ").Trim().Normalize(NormalizationForm.FormKC);
        }));
    }
}
