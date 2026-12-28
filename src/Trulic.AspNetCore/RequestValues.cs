using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace Trulic.AspNetCore;

internal static class RequestValues
{
    /// <summary>The texts of the query string and of the route. The route wins for a name in both.</summary>
    internal static Dictionary<string, StringValues> Named(HttpRequest request)
    {
        var values = new Dictionary<string, StringValues>(request.Query, StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in request.RouteValues)
            if (value is not null)
            {
                values.Remove(name);
                values[name] = Text(value);
            }
        return values;
    }

    internal static string? Text(object value) => Convert.ToString(value, CultureInfo.InvariantCulture);
}
