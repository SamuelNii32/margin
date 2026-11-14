using Margin.Api.Configuration;

namespace Margin.Api.Pdf;

public static class UploadValidator
{
    public static async Task ValidateAsync(IFormFile file, PdfProcessingOptions options, CancellationToken cancellationToken)
    {
        if (file.Length == 0) throw new PdfValidationException("Choose a non-empty PDF file.");
        if (file.Length > options.MaxFileBytes) throw new PdfValidationException($"The file exceeds the configured {options.MaxFileBytes / 1024 / 1024} MB limit.");
        if (!string.Equals(Path.GetExtension(file.FileName), ".pdf", StringComparison.OrdinalIgnoreCase))
            throw new PdfValidationException("Only PDF files are supported.");

        await using var stream = file.OpenReadStream();
        var signature = new byte[5];
        if (await stream.ReadAsync(signature, cancellationToken) != signature.Length || !"%PDF-"u8.SequenceEqual(signature))
            throw new PdfValidationException("The uploaded file is not a valid PDF document.");
    }
}
