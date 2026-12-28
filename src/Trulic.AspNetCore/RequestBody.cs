using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Net.Http.Headers;

namespace Trulic.AspNetCore;

/// <summary>What the body of a request holds, before a parser reads it.</summary>
/// <param name="Raw">The JSON, or null for an empty body.</param>
/// <param name="Status">The status that refuses the request, such as 415 for another content type.</param>
/// <param name="IsMalformed">Whether the body is no JSON.</param>
internal readonly record struct RequestBody(object? Raw, int? Status = null, bool IsMalformed = false)
{
    internal static async ValueTask<RequestBody> ReadAsync(HttpContext context, JsonSerializerOptions options)
    {
        var request = context.Request;
        if (request.ContentLength == 0 || context.Features.Get<IHttpRequestBodyDetectionFeature>() is { CanHaveBody: false })
            return default;
        if (!request.HasJsonContentType() || Encoded(request) is not { } encoding)
            return new(null, StatusCodes.Status415UnsupportedMediaType);
        try
        {
            var body = encoding == Encoding.UTF8 ? request.Body : Encoding.CreateTranscodingStream(request.Body, encoding, Encoding.UTF8, leaveOpen: true);
            return new(await JsonSerializer.DeserializeAsync<JsonElement>(body, options, context.RequestAborted));
        }
        catch (BadHttpRequestException refused)
        {
            return new(null, refused.StatusCode);
        }
        catch (JsonException)
        {
            return new(null, IsMalformed: true);
        }
    }

    /// <summary>The encoding of the body, or null for one that .NET does not know. <c>ReadFromJsonAsync</c> throws an
    /// exception for that one.</summary>
    private static Encoding? Encoded(HttpRequest request)
    {
        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var type) || !type.Charset.HasValue) return Encoding.UTF8;
        var name = HeaderUtilities.RemoveQuotes(type.Charset);
        if (name.Equals("utf-8", StringComparison.OrdinalIgnoreCase)) return Encoding.UTF8;
        try
        {
            return Encoding.GetEncoding(name.ToString());
        }
        catch (Exception unknown) when (unknown is ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
