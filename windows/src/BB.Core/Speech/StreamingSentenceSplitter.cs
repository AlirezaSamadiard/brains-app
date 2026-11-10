using System.Text;
using System.Text.RegularExpressions;

namespace BB.Speech;

public enum SpokenLanguage { English, Persian }

public static class SpokenLanguageDetector
{
    /// <summary>Persian is detected by its script — any Arabic-script letter means Persian (Mac: SpokenLanguage.detect).</summary>
    public static SpokenLanguage Detect(string text)
    {
        var persianLetterCount = 0;
        var latinLetterCount = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var value = rune.Value;
            if ((value >= 0x0600 && value <= 0x06FF) || (value >= 0xFB50 && value <= 0xFDFF)) { persianLetterCount++; }
            else if (value < 0x0250 && Rune.IsLetter(rune)) { latinLetterCount++; }
        }
        return persianLetterCount > latinLetterCount / 3 && persianLetterCount > 0 ? SpokenLanguage.Persian : SpokenLanguage.English;
    }

    public static bool ContainsPersian(string text) => text.Any(character => character >= '؀' && character <= 'ۿ');
}

/// <summary>
/// Turns a streaming AI answer into speakable pieces as soon as each is
/// complete — a line-for-line port of the Mac's StreamingSentenceSplitter.
/// English is cut at sentence ends and long commas; Persian is never cut at
/// commas: the first sentence goes at once, later ones are grouped (≥100
/// characters) so the intonation flows.
/// </summary>
public sealed class StreamingSentenceSplitter
{
    private int consumedCharacterCount;

    private static readonly Regex completeTagPattern = new(@"\[(?:POINT|BOX|STEP|CIRCLE|LABEL|JOB|REMEMBER):[^\]]*\]", RegexOptions.Compiled);

    public List<string> TakeCompletedSentences(string accumulatedText, bool isFinal)
    {
        var speakableText = SpeakableText(accumulatedText, isFinal);
        if (speakableText.Length <= consumedCharacterCount) { return new List<string>(); }

        var pendingText = speakableText[consumedCharacterCount..];
        var completedSentences = new List<string>();
        var currentSentence = new StringBuilder();
        var charactersConsumedThisPass = 0;
        var isPersian = SpokenLanguageDetector.ContainsPersian(pendingText);

        foreach (var character in pendingText)
        {
            currentSentence.Append(character);
            var isSentenceEnd = ".!?؟…\n".Contains(character);
            var isFirstPiece = consumedCharacterCount == 0 && completedSentences.Count == 0;
            bool shouldBreak;
            if (isPersian)
            {
                var minimumPieceLength = isFirstPiece ? 20 : 100;
                shouldBreak = (isSentenceEnd && currentSentence.Length >= minimumPieceLength)
                    || (character == '\n' && currentSentence.Length > 1);
            }
            else
            {
                var minimumClauseLength = isFirstPiece ? 18 : 60;
                var isLongClauseBreak = (character == ',' || character == ';') && currentSentence.Length > minimumClauseLength;
                shouldBreak = isSentenceEnd || isLongClauseBreak;
            }
            if (shouldBreak && currentSentence.ToString().Trim().Length > 1)
            {
                completedSentences.Add(currentSentence.ToString());
                charactersConsumedThisPass += currentSentence.Length;
                currentSentence.Clear();
            }
        }

        if (isFinal && currentSentence.ToString().Trim().Length > 0)
        {
            completedSentences.Add(currentSentence.ToString());
            charactersConsumedThisPass += currentSentence.Length;
        }

        consumedCharacterCount += charactersConsumedThisPass;
        return completedSentences;
    }

    private static readonly Regex fencedCodePattern = new(@"```[\s\S]*?```", RegexOptions.Compiled);
    private static readonly Regex inlineCodePattern = new(@"`[^`\n]*`", RegexOptions.Compiled);

    /// <summary>
    /// What BB actually says out loud (Mac: speakableText): no drawing tags and
    /// never code — code blocks and `inline code` stay in the chat but are
    /// skipped in speech. Emphasis marks are dropped and Arabic letter forms
    /// become Persian (ي→ی, ك→ک). While streaming, unfinished code is held back.
    /// </summary>
    public static string SpeakableText(string text, bool isFinal)
    {
        var speakable = RemovingPointTags(text, isFinal);
        speakable = fencedCodePattern.Replace(speakable, " ");
        var openFence = speakable.IndexOf("```", StringComparison.Ordinal);
        if (openFence >= 0) { speakable = speakable[..openFence]; }
        speakable = inlineCodePattern.Replace(speakable, "");
        var openTick = speakable.LastIndexOf('`');
        if (openTick >= 0) { speakable = isFinal ? speakable.Replace("`", "") : speakable[..openTick]; }
        speakable = speakable.Replace("*", "").Replace("__", "");
        return speakable.Replace('ي', 'ی').Replace('ك', 'ک');
    }

    /// <summary>
    /// Strips complete [POINT:…] / [BOX:…] / [STEP:…] tags and, while
    /// streaming, holds back any trailing partial tag ("[POI…") so it's never read aloud.
    /// </summary>
    public static string RemovingPointTags(string text, bool isFinal)
    {
        var cleanedText = completeTagPattern.Replace(text, "");
        if (!isFinal)
        {
            var lastOpenBracketIndex = cleanedText.LastIndexOf('[');
            if (lastOpenBracketIndex >= 0) { cleanedText = cleanedText[..lastOpenBracketIndex]; }
        }
        return cleanedText;
    }
}
