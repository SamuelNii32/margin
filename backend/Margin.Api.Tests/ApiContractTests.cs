using System.Text.Json;
using Margin.Api.Books;
using Margin.Api.Domain;
using Margin.Api.Serialization;

namespace Margin.Api.Tests;

public sealed class ApiContractTests
{
    [Theory]
    [InlineData(ProcessingStatus.Pending, "pending")]
    [InlineData(ProcessingStatus.Processing, "processing")]
    [InlineData(ProcessingStatus.Ready, "ready")]
    [InlineData(ProcessingStatus.Failed, "failed")]
    public void Book_list_status_is_a_lowercase_string_not_a_number(ProcessingStatus status, string expected)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        ApiJson.Configure(options);
        var dto = new BookSummaryDto(Guid.NewGuid(), "Book", "book.pdf", 256, status, null, DateTimeOffset.UnixEpoch);

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(new[] { dto }, options));
        var book = json.RootElement[0];
        var statusProperty = book.GetProperty("status");

        Assert.Equal("Book", book.GetProperty("title").GetString());
        Assert.Equal(256, book.GetProperty("pageCount").GetInt32());
        Assert.Equal(JsonValueKind.String, statusProperty.ValueKind);
        Assert.Equal(expected, statusProperty.GetString());
    }

    [Fact]
    public void Undefined_enum_values_cannot_silently_serialize_as_numbers()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        ApiJson.Configure(options);
        var dto = new BookSummaryDto(Guid.NewGuid(), "Book", "book.pdf", 1, (ProcessingStatus)99, null, DateTimeOffset.UnixEpoch);

        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(dto, options));
    }
}
