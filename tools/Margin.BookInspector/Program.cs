using System.Text.Json;
using Margin.Api.Books;
using Margin.Api.Configuration;
using Margin.Api.Domain;
using Margin.Api.Pdf;
using Microsoft.Extensions.Options;
using UglyToad.PdfPig;

if (args.Length != 1 || !File.Exists(args[0]))
{
    Console.Error.WriteLine("Usage: Margin.BookInspector <pdf-path>");
    return 2;
}

var bookId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
await using var extractionStream = File.OpenRead(args[0]);
var extractor = new PdfPigTextExtractor(Options.Create(new PdfProcessingOptions()));
var extraction = await extractor.ExtractAsync(bookId, extractionStream, CancellationToken.None);
var paragraphs = extraction.Paragraphs.Select(x => new Paragraph
{
    Id = x.Id, BookId = bookId, ReadingOrder = x.ReadingOrder, PageNumber = x.PageNumber,
    PageParagraphIndex = x.PageParagraphIndex, Text = x.Text
}).ToList();
await using var candidateStream = File.OpenRead(args[0]);
var candidates = new ChapterCandidateDetector().Detect(candidateStream, paragraphs);
using var bookmarkDocument = PdfDocument.Open(args[0]);
var bookmarkLevels = bookmarkDocument.TryGetBookmarks(out var bookmarks)
    ? bookmarks.GetNodes().GroupBy(x => x.Level).ToDictionary(x => x.Key, x => x.Count())
    : new Dictionary<int, int>();
Console.WriteLine(JsonSerializer.Serialize(new
{
    extraction.PageCount,
    ParagraphCount = paragraphs.Count,
    FirstMappedPage = paragraphs.Min(x => x.PageNumber),
    LastMappedPage = paragraphs.Max(x => x.PageNumber),
    CandidateCount = candidates.Count,
    CandidateSources = candidates.GroupBy(x => x.Source).ToDictionary(x => x.Key, x => x.Count()),
    BookmarkLevels = bookmarkLevels,
    CandidatePages = candidates.Select(x => x.StartPage).ToArray()
}));
return 0;
