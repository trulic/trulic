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
        List<KeyValuePair<string, StringValues>> texts = [];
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
            texts = Texts(context).FindAll(text => RawInput.IsBelow(text.Key, prefix) || text.Key.Equals(prefix, StringComparison.OrdinalIgnoreCase));
            raw = RawInput.Named(texts, prefix);
        }
        else
        {
            // MVC takes the name of a parameter as the prefix when the request has that name, also for a field.
            (prefix, texts) = BoundType.TextsOf(typeof(T), prefix, context is { IsTopLevelObject: true, BinderModelName: null }, Texts(context));
            raw = RawInput.Below(prefix, texts);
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
        }
        else
        {
            var result = Input.ElementParser<T>()(raw, "", false);
            if (result.IsSuccess) context.Result = ModelBindingResult.Success(result.Value);
            else Fail(context, result.Errors, prefix);
        }
        // The model state keeps the first form of a name. The parser gives an error the name that the type has.
        foreach (var (name, _) in texts) Keep(context, name);
    }

    /// <summary>The texts that the binding source of the parameter lets through.</summary>
    private static List<KeyValuePair<string, StringValues>> Texts(ModelBindingContext context)
    {
        var request = context.HttpContext.Request;
        IEnumerable<string> names = request.Query.Keys.Concat(context.ActionContext.RouteData.Values.Keys);
        if (request.HasFormContentType) names = names.Concat(request.Form.Keys);
        return [.. from name in names.Distinct(StringComparer.OrdinalIgnoreCase)
                   let value = context.ValueProvider.GetValue(name)
                   where value != ValueProviderResult.None
                   select KeyValuePair.Create(name, value.Values)];
    }

    /// <summary>Keeps what the user wrote, for a page that shows the form again. An empty text is no value.</summary>
    private static void Keep(ModelBindingContext context, string name)
    {
        var value = context.ValueProvider.GetValue(name);
        if (RawInput.Value(value.Values) is null) return;
        context.ModelState.TryAccept(name, state =>
        {
            state.SetModelValue(name, value);
            // MVC refuses a request with a value that nothing checks.
            if (state.GetValidationState(name) == ModelValidationState.Unvalidated) state.MarkFieldValid(name);
        });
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
