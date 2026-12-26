using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace Trulic.AspNetCore;

/// <summary>What the body of a request holds, before a parser reads it.</summary>
/// <param name="Raw">The JSON, or null for an empty body.</param>
/// <param name="Status">The status that refuses the request, such as 415 for another content type.</param>
/// <param name="IsMalformed">Whether the body is no JSON.</param>
internal readonly record struct RequestBody(object? Raw, int? Status = null, bool IsMalformed = false)
{
    internal static async ValueTask<RequestBody> ReadAsync(HttpContext context, JsonSerializerOptions? options)
    {
        var request = context.Request;
        if (request.ContentLength == 0 || context.Features.Get<IHttpRequestBodyDetectionFeature>() is { CanHaveBody: false })
            return default;
        if (!request.HasJsonContentType())
            return new(null, StatusCodes.Status415UnsupportedMediaType);
        try
        {
            return new(await request.ReadFromJsonAsync<JsonElement>(options, context.RequestAborted));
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
}
