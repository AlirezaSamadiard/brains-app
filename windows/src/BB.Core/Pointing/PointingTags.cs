using System.Text.RegularExpressions;
using BB.Speech;

namespace BB.Pointing;

/// <summary>Result of parsing a [POINT:…] tag (Mac: PointingParseResult).</summary>
public sealed record PointingParseResult(string SpokenText, double? X, double? Y, string? ElementLabel, int? ScreenNumber)
{
    public bool HasCoordinate => X.HasValue && Y.HasValue;
}

public sealed record BoxTag(double X1, double Y1, double X2, double Y2, string Label, int? ScreenNumber);
public sealed record StepTag(int Number, double X, double Y, string Label, int? ScreenNumber);
public sealed record CircleTag(double X1, double Y1, double X2, double Y2, string Label, int? ScreenNumber);
public sealed record ScreenTextItem(string Text, int CenterX, int CenterY, int Width, int Height);
public sealed record LabelTag(double X, double Y, string Text, int? ScreenNumber);

/// <summary>
/// Parses BB's drawing tags with exactly the Mac's patterns:
/// [POINT:x,y:label:screenN] / [POINT:none], [BOX:x1,y1,x2,y2:label:screenN]
/// and [STEP:n:x,y:label:screenN]. Coordinates are on the 0–1000 grid.
/// </summary>
public static class PointingTags
{
    private static readonly Regex pointPattern = new(@"\[POINT:(?:none|([0-9]+)\s*,\s*([0-9]+)(?::([^\]:\s][^\]:]*?))?(?::screen([0-9]+))?)\]", RegexOptions.Compiled);
    private static readonly Regex completePointPattern = new(@"\[POINT:[^\]]*\]", RegexOptions.Compiled);
    private static readonly Regex boxPattern = new(@"\[BOX:([0-9]+)\s*,\s*([0-9]+)\s*,\s*([0-9]+)\s*,\s*([0-9]+)(?::([^\]:]*))?(?::screen([0-9]+))?\]", RegexOptions.Compiled);
    private static readonly Regex circlePattern = new(@"\[CIRCLE:([0-9]+)\s*,\s*([0-9]+)\s*,\s*([0-9]+)\s*,\s*([0-9]+)(?::([^\]:]*))?(?::screen([0-9]+))?\]", RegexOptions.Compiled);
    private static readonly Regex labelPattern = new(@"\[LABEL:([0-9]+)\s*,\s*([0-9]+):([^\]:]+)(?::screen([0-9]+))?\]", RegexOptions.Compiled);
    private static readonly Regex stepPattern = new(@"\[STEP:([0-9]+):([0-9]+)\s*,\s*([0-9]+)(?::([^\]:]*))?(?::screen([0-9]+))?\]", RegexOptions.Compiled);

    public static bool ContainsCompletePointTag(string text) => completePointPattern.IsMatch(text);

    public static PointingParseResult ParsePoint(string responseText)
    {
        var match = pointPattern.Match(responseText);
        if (!match.Success)
        {
            return new PointingParseResult(responseText, null, null, null, null);
        }

        var textWithoutTag = responseText.Remove(match.Index, match.Length);
        var spokenText = StreamingSentenceSplitter.RemovingPointTags(textWithoutTag, isFinal: true).Trim();

        if (!match.Groups[1].Success || !match.Groups[2].Success
            || !double.TryParse(match.Groups[1].Value, out var x) || !double.TryParse(match.Groups[2].Value, out var y))
        {
            return new PointingParseResult(spokenText, null, null, "none", null);
        }

        string? elementLabel = match.Groups[3].Success ? match.Groups[3].Value.Trim() : null;
        int? screenNumber = match.Groups[4].Success && int.TryParse(match.Groups[4].Value, out var parsedScreen) ? parsedScreen : null;
        return new PointingParseResult(spokenText, x, y, elementLabel, screenNumber);
    }

    public static List<BoxTag> ParseBoxes(string responseText) =>
        boxPattern.Matches(responseText).Select(match => new BoxTag(
            double.Parse(match.Groups[1].Value), double.Parse(match.Groups[2].Value),
            double.Parse(match.Groups[3].Value), double.Parse(match.Groups[4].Value),
            match.Groups[5].Success ? match.Groups[5].Value.Trim() : "",
            match.Groups[6].Success ? int.Parse(match.Groups[6].Value) : null)).ToList();

    public static List<StepTag> ParseSteps(string responseText) =>
        stepPattern.Matches(responseText).Select(match => new StepTag(
            int.Parse(match.Groups[1].Value),
            double.Parse(match.Groups[2].Value), double.Parse(match.Groups[3].Value),
            match.Groups[4].Success ? match.Groups[4].Value.Trim() : "",
            match.Groups[5].Success ? int.Parse(match.Groups[5].Value) : null)).ToList();

    /// <summary>[CIRCLE:x1,y1,x2,y2] — a hand-drawn yellow ring around a spot.</summary>
    public static List<CircleTag> ParseCircles(string responseText) =>
        circlePattern.Matches(responseText).Select(match => new CircleTag(
            double.Parse(match.Groups[1].Value), double.Parse(match.Groups[2].Value),
            double.Parse(match.Groups[3].Value), double.Parse(match.Groups[4].Value),
            match.Groups[5].Success ? match.Groups[5].Value.Trim() : "",
            match.Groups[6].Success ? int.Parse(match.Groups[6].Value) : null)).ToList();

    private static readonly Regex screenItemPattern = new(@"^""(.*)"" @ \(([0-9]+),([0-9]+)\) size ([0-9]+)x([0-9]+)$", RegexOptions.Compiled | RegexOptions.Multiline);

    /// <summary>The pieces of text in an on-device screen reading.</summary>
    public static List<ScreenTextItem> ParseScreenText(string description) =>
        screenItemPattern.Matches(description).Select(match => new ScreenTextItem(match.Groups[1].Value,
            int.Parse(match.Groups[2].Value), int.Parse(match.Groups[3].Value), int.Parse(match.Groups[4].Value), int.Parse(match.Groups[5].Value))).ToList();

    /// <summary>The on-screen text a label or circle is talking about: the closest piece whose words match (Mac: matchingTextItem).</summary>
    public static ScreenTextItem? MatchingTextItem(string? label, double x, double y, IReadOnlyList<ScreenTextItem> items)
    {
        static string Normalized(string text) => new(text.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
        if (label is null) { return null; }
        var target = Normalized(label);
        if (target.Length < 3) { return null; }
        return items.Where(item =>
        {
            var candidate = Normalized(item.Text);
            return candidate.Length >= 2 && (candidate == target || candidate.Contains(target) || (target.Contains(candidate) && candidate.Length * 2 >= target.Length));
        }).OrderBy(item => (item.CenterX - x) * (item.CenterX - x) + (item.CenterY - y) * (item.CenterY - y)).FirstOrDefault();
    }

    /// <summary>[LABEL:x,y:text] — a small handwritten label pinned to a part of the screen.</summary>
    public static List<LabelTag> ParseLabels(string responseText) =>
        labelPattern.Matches(responseText).Select(match => new LabelTag(
            double.Parse(match.Groups[1].Value), double.Parse(match.Groups[2].Value), match.Groups[3].Value.Trim(),
            match.Groups[4].Success ? int.Parse(match.Groups[4].Value) : null)).ToList();
}
