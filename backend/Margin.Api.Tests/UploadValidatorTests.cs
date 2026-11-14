using Margin.Api.Configuration;
using Margin.Api.Pdf;
using Microsoft.AspNetCore.Http;

namespace Margin.Api.Tests;

public sealed class UploadValidatorTests
{
    [Fact]
    public async Task Rejects_non_pdf_content_even_with_pdf_extension()
    {
        var bytes = "not a pdf"u8.ToArray();
        var file = new FormFile(new MemoryStream(bytes), 0, bytes.Length, "file", "notes.pdf");

        var exception = await Assert.ThrowsAsync<PdfValidationException>(() => UploadValidator.ValidateAsync(file, new PdfProcessingOptions(), CancellationToken.None));

        Assert.Contains("not a valid PDF", exception.Message);
    }

    [Fact]
    public async Task Rejects_files_over_configured_limit()
    {
        var bytes = "%PDF-12345"u8.ToArray();
        var file = new FormFile(new MemoryStream(bytes), 0, bytes.Length, "file", "book.pdf");

        var exception = await Assert.ThrowsAsync<PdfValidationException>(() => UploadValidator.ValidateAsync(file, new PdfProcessingOptions { MaxFileBytes = 5 }, CancellationToken.None));

        Assert.Contains("configured", exception.Message);
    }
}

