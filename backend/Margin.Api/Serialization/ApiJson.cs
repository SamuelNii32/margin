using System.Text.Json;
using System.Text.Json.Serialization;

namespace Margin.Api.Serialization;

public static class ApiJson
{
    public static void Configure(JsonSerializerOptions options)
    {
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
    }
}
