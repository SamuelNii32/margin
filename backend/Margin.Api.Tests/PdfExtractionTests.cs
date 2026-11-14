using Margin.Api.Configuration;
using Margin.Api.Pdf;
using Microsoft.Extensions.Options;
using System.Diagnostics;

namespace Margin.Api.Tests;

public sealed class PdfExtractionTests
{
    [Fact]
    public async Task Extracts_selectable_text_with_correct_source_pages()
    {
        await using var pdf = PdfFixtureBuilder.Create(
            "The first page has enough selectable letters to become a useful paragraph for a reader.",
            "The second page also contains selectable source text and preserves its original page mapping.");
        var extractor = CreateExtractor(minimumLetters: 10, lowTextRatio: .8);

        var result = await extractor.ExtractAsync(Guid.Parse("10000000-0000-0000-0000-000000000001"), pdf, CancellationToken.None);

        Assert.Equal(2, result.PageCount);
        Assert.Contains(result.Paragraphs, paragraph => paragraph.PageNumber == 1 && paragraph.Text.Contains("first page"));
        Assert.Contains(result.Paragraphs, paragraph => paragraph.PageNumber == 2 && paragraph.Text.Contains("second page"));
        Assert.Equal(result.Paragraphs.Count, result.Paragraphs.Select(x => x.Id).Distinct().Count());
    }

    [Fact]
    public async Task Rejects_image_like_pdf_and_explains_ocr_limit()
    {
        await using var pdf = PdfFixtureBuilder.Create("1", "2", "3");
        var extractor = CreateExtractor(minimumLetters: 10, lowTextRatio: .6);

        var exception = await Assert.ThrowsAsync<ScannedPdfException>(() => extractor.ExtractAsync(Guid.NewGuid(), pdf, CancellationToken.None));

        Assert.Contains("OCR", exception.Message);
    }

    [Fact]
    public void Reconstructs_line_break_hyphenation_only_before_lowercase()
    {
        var result = ParagraphReconstructor.Reconstruct("A carefully con-\nsidered choice.\n\nKEEP-\nCALM");

        Assert.Contains(result, value => value.Contains("considered"));
        Assert.Contains(result, value => value.Contains("KEEP-"));
        Assert.DoesNotContain(result, value => value.Contains("KEEPCALM"));
    }

    [Fact]
    public async Task Extracts_maximum_page_dense_fixture_for_container_memory_verification()
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("MARGIN_RUN_PDF_MEMORY_TEST"), "1", StringComparison.Ordinal))
            return;

        const int pageCount = 800;
        var pageTexts = Enumerable.Range(1, pageCount)
            .Select(page => string.Join(' ', Enumerable.Repeat(
                $"Page {page} contains selectable text for a representative long-book extraction check.", 48)))
            .ToArray();
        await using var pdf = PdfFixtureBuilder.Create(pageTexts);
        var extractor = new PdfPigTextExtractor(Options.Create(new PdfProcessingOptions
        {
            MaxPages = pageCount,
            MinimumLettersPerUsablePage = 40,
            MaximumLowTextPageRatio = .7
        }));

        var result = await extractor.ExtractAsync(Guid.Parse("10000000-0000-0000-0000-000000000800"), pdf, TestContext.Current.CancellationToken);
        var process = Process.GetCurrentProcess();

        Console.WriteLine($"PDF_MEMORY_RESULT pages={result.PageCount} bytes={pdf.Length} paragraphs={result.Paragraphs.Count} peakWorkingSetBytes={process.PeakWorkingSet64}");
        Assert.Equal(pageCount, result.PageCount);
        Assert.True(result.Paragraphs.Count >= pageCount);
    }

    private static PdfPigTextExtractor CreateExtractor(int minimumLetters, double lowTextRatio) => new(Options.Create(new PdfProcessingOptions
    {
        MaxPages = 20,
        MinimumLettersPerUsablePage = minimumLetters,
        MaximumLowTextPageRatio = lowTextRatio
    }));
}
