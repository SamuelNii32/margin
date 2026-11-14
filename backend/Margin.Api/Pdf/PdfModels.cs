namespace Margin.Api.Pdf;

public sealed record ExtractedParagraph(Guid Id, int ReadingOrder, int PageNumber, int PageParagraphIndex, string Text);
public sealed record PdfExtractionResult(int PageCount, IReadOnlyList<ExtractedParagraph> Paragraphs);

public sealed class PdfValidationException(string message) : Exception(message);
public sealed class ScannedPdfException(string message) : Exception(message);

public interface IPdfTextExtractor
{
    Task<PdfExtractionResult> ExtractAsync(Guid bookId, Stream pdf, CancellationToken cancellationToken);
}

