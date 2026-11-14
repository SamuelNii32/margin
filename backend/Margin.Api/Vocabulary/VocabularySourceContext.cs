using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Margin.Api.Domain;

namespace Margin.Api.Vocabulary;

public sealed record VocabularySource(
    Paragraph Paragraph,
    int StartOffset,
    int EndOffset,
    string SelectedText,
    string OriginalSentence,
    string SurroundingContext,
    string ContextHash);

public static partial class VocabularySourceContext
{
    public const int MaxWords = 12;
    public const int MaxCharacters = 160;
    private const int MaxContextCharacters = 2000;

    public static VocabularySource Create(
        IReadOnlyList<Paragraph> orderedParagraphs,
        Guid paragraphId,
        int startOffset,
        int endOffset,
        string selectedText)
    {
        var index = orderedParagraphs.ToList().FindIndex(x => x.Id == paragraphId);
        if (index < 0) throw new ArgumentException("The selected paragraph does not belong to this book.");
        var paragraph = orderedParagraphs[index];
        if (startOffset < 0 || endOffset <= startOffset || endOffset > paragraph.Text.Length)
            throw new ArgumentException("The selected text range is not valid for this paragraph.");
        if (!IsTextElementBoundary(paragraph.Text, startOffset) || !IsTextElementBoundary(paragraph.Text, endOffset))
            throw new ArgumentException("The selection splits a Unicode character. Adjust the selection and try again.");

        var actual = paragraph.Text[startOffset..endOffset];
        if (!string.Equals(actual, selectedText, StringComparison.Ordinal))
            throw new ArgumentException("The selected text no longer matches the stored book text.");
        if (SplitsWord(paragraph.Text, startOffset, endOffset))
            throw new ArgumentException("The selection cuts through a word. Select the complete word or phrase and try again.");
        if (string.IsNullOrWhiteSpace(actual) || !actual.Any(char.IsLetterOrDigit))
            throw new ArgumentException("Select a word or short phrase containing letters or numbers.");
        if (new StringInfo(actual).LengthInTextElements > MaxCharacters)
            throw new ArgumentException($"Select no more than {MaxCharacters} characters.");
        if (WordPattern().Matches(actual).Count > MaxWords)
            throw new ArgumentException($"Select no more than {MaxWords} words.");

        var sentenceRange = FindSentence(paragraph.Text, startOffset, endOffset);
        var sentence = paragraph.Text[sentenceRange.Start..sentenceRange.End].Trim();
        var pieces = new List<string>();
        if (index > 0) pieces.Add(Tail(orderedParagraphs[index - 1].Text, 400));
        pieces.Add(Window(paragraph.Text, sentenceRange.Start, sentenceRange.End, 1200));
        if (index + 1 < orderedParagraphs.Count) pieces.Add(Head(orderedParagraphs[index + 1].Text, 400));
        var context = string.Join("\n\n", pieces.Where(x => !string.IsNullOrWhiteSpace(x)));
        if (context.Length > MaxContextCharacters) context = context[..MaxContextCharacters];
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{paragraph.Id:N}:{startOffset}:{endOffset}:{context}"))).ToLowerInvariant();
        return new VocabularySource(paragraph, startOffset, endOffset, actual, sentence, context, fingerprint);
    }

    public static string NormalizeSelection(string value) =>
        WhitespacePattern().Replace(value.Trim(), " ").ToLowerInvariant();

    private static bool IsTextElementBoundary(string value, int offset)
    {
        if (offset == 0 || offset == value.Length) return true;
        return Array.BinarySearch(StringInfo.ParseCombiningCharacters(value), offset) >= 0;
    }

    private static bool SplitsWord(string text, int startOffset, int endOffset)
    {
        foreach (Match match in WordPattern().Matches(text))
        {
            var tokenStart = match.Index;
            var tokenEnd = match.Index + match.Length;
            if (startOffset > tokenStart && startOffset < tokenEnd) return true;
            if (endOffset > tokenStart && endOffset < tokenEnd) return true;
        }
        return false;
    }

    private static (int Start, int End) FindSentence(string text, int selectionStart, int selectionEnd)
    {
        var start = 0;
        for (var i = selectionStart - 1; i >= 0; i--)
        {
            if (IsSentenceBoundary(text, i)) { start = i + 1; break; }
        }
        while (start < text.Length && char.IsWhiteSpace(text[start])) start++;

        var end = text.Length;
        for (var i = selectionEnd; i < text.Length; i++)
        {
            if (IsSentenceBoundary(text, i)) { end = i + 1; break; }
        }
        while (end > start && char.IsWhiteSpace(text[end - 1])) end--;
        return (start, end);
    }

    private static bool IsSentenceBoundary(string text, int index)
    {
        if (index < 0 || index >= text.Length || text[index] is not ('.' or '!' or '?')) return false;
        if (index + 1 < text.Length && !char.IsWhiteSpace(text[index + 1])) return false;
        if (text[index] != '.') return true;
        var wordStart = index - 1;
        while (wordStart >= 0 && char.IsLetter(text[wordStart])) wordStart--;
        var tokenLength = index - wordStart - 1;
        return tokenLength == 0 || tokenLength > 3;
    }

    private static string Window(string text, int sentenceStart, int sentenceEnd, int max)
    {
        if (text.Length <= max) return text;
        var extra = Math.Max(0, max - (sentenceEnd - sentenceStart));
        var start = Math.Max(0, sentenceStart - extra / 2);
        var end = Math.Min(text.Length, Math.Max(sentenceEnd, start + max));
        start = Math.Max(0, end - max);
        return text[start..end];
    }

    private static string Head(string value, int max) => value.Length <= max ? value : value[..max];
    private static string Tail(string value, int max) => value.Length <= max ? value : value[^max..];

    [GeneratedRegex(@"[\p{L}\p{N}\p{M}]+(?:['’\-‐‑‒–—][\p{L}\p{N}\p{M}]+)*", RegexOptions.CultureInvariant)]
    private static partial Regex WordPattern();
    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespacePattern();
}
