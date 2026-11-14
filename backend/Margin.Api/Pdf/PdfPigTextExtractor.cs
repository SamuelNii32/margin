using System.Security.Cryptography;
using System.Text;
using Margin.Api.Configuration;
using Microsoft.Extensions.Options;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace Margin.Api.Pdf;

public sealed class PdfPigTextExtractor(IOptions<PdfProcessingOptions> options) : IPdfTextExtractor
{
    private readonly PdfProcessingOptions settings = options.Value;

    public Task<PdfExtractionResult> ExtractAsync(Guid bookId, Stream pdf, CancellationToken cancellationToken)
    {
        return Task.Run(() => Extract(bookId, pdf, cancellationToken), cancellationToken);
    }

    private PdfExtractionResult Extract(Guid bookId, Stream pdf, CancellationToken cancellationToken)
    {
        try
        {
            using var document = PdfDocument.Open(pdf);
            if (document.NumberOfPages > settings.MaxPages)
                throw new PdfValidationException($"This PDF has {document.NumberOfPages} pages; the configured limit is {settings.MaxPages}.");

            var pageTexts = new List<string>(document.NumberOfPages);
            for (var number = 1; number <= document.NumberOfPages; number++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                pageTexts.Add(ExtractLayoutText(document.GetPage(number)));
            }

            var lowTextPages = pageTexts.Count(text => text.Count(char.IsLetter) < settings.MinimumLettersPerUsablePage);
            if (pageTexts.Count == 0 || (double)lowTextPages / pageTexts.Count > settings.MaximumLowTextPageRatio)
                throw new ScannedPdfException("This PDF does not contain enough selectable text. It may be scanned; OCR is outside this version of Margin.");

            var repeatedMargins = FindRepeatedMargins(pageTexts);
            var paragraphs = new List<ExtractedParagraph>();
            var readingOrder = 0;
            for (var pageIndex = 0; pageIndex < pageTexts.Count; pageIndex++)
            {
                var pageParagraphs = ParagraphReconstructor.Reconstruct(pageTexts[pageIndex], repeatedMargins);
                for (var paragraphIndex = 0; paragraphIndex < pageParagraphs.Count; paragraphIndex++)
                {
                    paragraphs.Add(new ExtractedParagraph(
                        DeterministicId(bookId, pageIndex + 1, paragraphIndex),
                        readingOrder++, pageIndex + 1, paragraphIndex, pageParagraphs[paragraphIndex]));
                }
            }

            if (paragraphs.Count == 0)
                throw new ScannedPdfException("No readable paragraphs could be extracted. OCR is outside this version of Margin.");
            return new PdfExtractionResult(document.NumberOfPages, paragraphs);
        }
        catch (ScannedPdfException) { throw; }
        catch (PdfValidationException) { throw; }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new PdfValidationException($"The PDF could not be read: {exception.Message}");
        }
    }

    private static HashSet<string> FindRepeatedMargins(IReadOnlyList<string> pages)
    {
        if (pages.Count < 3) return [];
        var occurrences = new Dictionary<string, int>();
        foreach (var page in pages)
        {
            var lines = page.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
            foreach (var candidate in lines.Take(2).Concat(lines.TakeLast(2)).Select(ParagraphReconstructor.NormalizeMargin).Distinct())
            {
                if (candidate.Length is > 0 and < 120) occurrences[candidate] = occurrences.GetValueOrDefault(candidate) + 1;
            }
        }
        var threshold = Math.Max(3, (int)Math.Ceiling(pages.Count * 0.6));
        return occurrences.Where(x => x.Value >= threshold).Select(x => x.Key).ToHashSet();
    }

    private static string ExtractLayoutText(Page page)
    {
        var letters = page.Letters.Where(x => !string.IsNullOrEmpty(x.Value)).ToList();
        if (letters.Count == 0) return string.Empty;

        var lines = new List<List<Letter>>();
        foreach (var letter in letters.OrderByDescending(x => x.StartBaseLine.Y).ThenBy(x => x.StartBaseLine.X))
        {
            var tolerance = Math.Max(2, letter.PointSize * 0.35);
            var line = lines.FirstOrDefault(candidate => Math.Abs(candidate.Average(x => x.StartBaseLine.Y) - letter.StartBaseLine.Y) <= tolerance);
            if (line is null) lines.Add([letter]); else line.Add(letter);
        }

        var builder = new StringBuilder();
        foreach (var line in lines.OrderByDescending(x => x.Average(letter => letter.StartBaseLine.Y)))
        {
            Letter? previous = null;
            foreach (var letter in line.OrderBy(x => x.StartBaseLine.X))
            {
                if (previous is not null && !char.IsWhiteSpace(previous.Value[^1]) && !char.IsWhiteSpace(letter.Value[0]))
                {
                    var gap = letter.StartBaseLine.X - previous.EndBaseLine.X;
                    if (gap > Math.Max(1, previous.Width * 0.45)) builder.Append(' ');
                }
                builder.Append(letter.Value);
                previous = letter;
            }
            builder.AppendLine();
        }
        return builder.ToString();
    }

    private static Guid DeterministicId(Guid bookId, int page, int index)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{bookId:N}:{page}:{index}"));
        return new Guid(hash.AsSpan(0, 16));
    }
}
