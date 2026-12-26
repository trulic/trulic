using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Trulic.Runtime;

namespace Trulic.AspNetCore.Mvc;

internal sealed class TrulicModelBinderProvider : IModelBinderProvider
{
    public IModelBinder? GetBinder(ModelBinderProviderContext context)
    {
        var source = context.BindingInfo.BindingSource;
        // Another greedy source, such as [FromServices] or a binder of the host, gives a value of its own.
        if (Bound.Of(context.Metadata.ModelType) is not { } bound || context.BindingInfo.BinderType is not null
            || source is { IsGreedy: true } && source != BindingSource.Body && source != BindingSource.Header)
            return null;
        if (source == BindingSource.Header && !BoundType.IsText(bound.Type))
            throw new InvalidOperationException($"'{context.Metadata.Name}' comes from a header, which holds one text. {bound.Type} has more parts.");
        return (IModelBinder)Activator.CreateInstance(typeof(TrulicModelBinder<>).MakeGenericType(bound.Type), bound.IsInput, source)!;
    }
}

/// <summary>Reads the raw value of a parameter or a property, and runs the generated parser.</summary>
internal sealed class TrulicModelBinder<T>(bool isInput, BindingSource? source) : IModelBinder
{
    private static readonly bool IsText = BoundType.IsText(typeof(T));

    public async Task BindModelAsync(ModelBindingContext context)
    {
        var prefix = context.ModelName;
        object? raw;
        if (source == BindingSource.Body)
        {
            if (context.IsTopLevelObject) prefix = context.BinderModelName ?? "";
            var body = await RequestBody.ReadAsync(context.HttpContext, Service<JsonOptions>(context).JsonSerializerOptions);
            if (body.Status is { } status)
            {
                Refuse(context, prefix, status);
                return;
            }
            if (body.IsMalformed)
            {
                Fail(context, [new ParseError("", "InvalidFormat")], prefix);
                return;
            }
            raw = body.Raw;
        }
        else if (source == BindingSource.Header)
        {
            prefix = context.FieldName;
            var headers = context.HttpContext.Request.Headers;
            raw = RawInput.Value(BoundType.IsList(typeof(T)) ? headers.GetCommaSeparatedValues(prefix) : headers[prefix]);
        }
        else if (IsText)
        {
            // MVC clears the name of a parameter that the request does not have.
            if (prefix.Length == 0) prefix = context.FieldName;
            raw = RawInput.Named(Values(context, name => RawInput.IsBelow(name, prefix) || name.Equals(prefix, StringComparison.OrdinalIgnoreCase)), prefix);
        }
        else
        {
            var values = Below(context, prefix);
            // MVC takes the name of a parameter as the prefix when the request has that name, also for a field.
            if (values.Count == 0 && context.IsTopLevelObject && context.BinderModelName is null) values = Below(context, prefix = "");
            raw = values.Count == 0 ? null : RawInput.From(values);
        }

        if (raw is null && context.ModelMetadata.AdditionalValues.ContainsKey(CheckedType.IsOptional))
        {
            // Without a value here, MVC keeps the default of the parameter.
            return;
        }
        if (IsText && source != BindingSource.Body) raw ??= BoundType.Missing(typeof(T));
        if (isInput)
        {
            var input = Input.From<T>(raw);
            context.ModelState.Merge(input.Errors, prefix, ErrorText(context));
            context.Result = ModelBindingResult.Success(input);
            return;
        }
        var result = Input.ElementParser<T>()(raw, "", false);
        if (result.IsSuccess) context.Result = ModelBindingResult.Success(result.Value);
        else Fail(context, result.Errors, prefix);
    }

    /// <summary>The texts of the fields below <paramref name="prefix"/>, by the rest of their names.</summary>
    private static List<KeyValuePair<string, StringValues>> Below(ModelBindingContext context, string prefix)
    {
        return [.. Values(context, name => (prefix.Length == 0 || RawInput.IsBelow(name, prefix)) && BoundType.Takes(typeof(T), Rest(name)))
            .Select(value => KeyValuePair.Create(Rest(value.Key), value.Value))];

        string Rest(string name) => prefix.Length == 0 ? name : name[(prefix.Length + (name[prefix.Length] == '.' ? 1 : 0))..];
    }

    /// <summary>The texts that the binding source of the parameter lets through.</summary>
    private static List<KeyValuePair<string, StringValues>> Values(ModelBindingContext context, Func<string, bool> takes)
    {
        var request = context.HttpContext.Request;
        IEnumerable<string> names = request.Query.Keys.Concat(context.ActionContext.RouteData.Values.Keys);
        if (request.HasFormContentType) names = names.Concat(request.Form.Keys);
        var found = new List<KeyValuePair<string, StringValues>>();
        foreach (var name in names.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!takes(name) || context.ValueProvider.GetValue(name) is var value && value == ValueProviderResult.None) continue;
            // MVC refuses a request with a value that nothing checks, and an empty text is no value.
            if (RawInput.Value(value.Values) is not null) context.ModelState.TryAccept(name, state => state.SetModelValue(name, value));
            found.Add(new(name, value.Values));
        }
        return found;
    }

    private static void Fail(ModelBindingContext context, IReadOnlyList<ParseError> errors, string prefix)
    {
        context.ModelState.Merge(errors, prefix, ErrorText(context));
        context.Result = ModelBindingResult.Failed();
    }

    /// <summary>MVC gives the response 415 for this error. Any other refusal of the server keeps its status.</summary>
    private static void Refuse(ModelBindingContext context, string prefix, int status)
    {
        if (status != StatusCodes.Status415UnsupportedMediaType) throw new BadHttpRequestException("The server refused the body of the request.", status);
        context.ModelState.AddModelError(prefix, new UnsupportedContentTypeException("The body of the request is no JSON."), context.ModelMetadata);
        context.Result = ModelBindingResult.Failed();
    }

    private static Func<ParseError, string> ErrorText(ModelBindingContext context) => Service<TrulicOptions>(context).ErrorText;

    private static TOptions Service<TOptions>(ModelBindingContext context) where TOptions : class =>
        context.HttpContext.RequestServices.GetRequiredService<IOptions<TOptions>>().Value;
}
