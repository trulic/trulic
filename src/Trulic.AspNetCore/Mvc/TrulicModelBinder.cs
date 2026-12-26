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
        if (Bound.Of(context.Metadata.ModelType) is not { } bound || source is not null && (source == BindingSource.Services || source == BindingSource.Special))
            return null;
        return (IModelBinder)Activator.CreateInstance(typeof(TrulicModelBinder<>).MakeGenericType(bound.Type), bound.IsInput, source == BindingSource.Body)!;
    }
}

/// <summary>Reads the raw value of a parameter or a property, and runs the generated parser.</summary>
internal sealed class TrulicModelBinder<T>(bool isInput, bool isBody) : IModelBinder
{
    private static readonly bool IsText = BoundType.IsText(typeof(T));

    public async Task BindModelAsync(ModelBindingContext context)
    {
        var prefix = context.ModelName;
        object? raw;
        if (isBody)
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
        else if (IsText)
        {
            // MVC clears the name of a parameter that the request does not have.
            if (prefix.Length == 0) prefix = context.FieldName;
            var value = context.ValueProvider.GetValue(prefix);
            if (value != ValueProviderResult.None) context.ModelState.SetModelValue(prefix, value);
            raw = RawInput.Value(value.Values);
        }
        else
        {
            var values = Values(context, prefix);
            raw = values.Count == 0 ? null : RawInput.From(values);
        }

        if (raw is null && context.ModelMetadata.AdditionalValues.ContainsKey(CheckedType.IsOptional))
        {
            // Without a value here, MVC keeps the default of the parameter.
            return;
        }
        if (IsText && !isBody) raw ??= BoundType.Missing(typeof(T));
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

    /// <summary>The texts below <paramref name="prefix"/> that the binding source of the parameter lets through.</summary>
    private static List<KeyValuePair<string, StringValues>> Values(ModelBindingContext context, string prefix)
    {
        var request = context.HttpContext.Request;
        IEnumerable<string> names = request.Query.Keys.Concat(context.ActionContext.RouteData.Values.Keys);
        if (request.HasFormContentType) names = names.Concat(request.Form.Keys);
        var found = new List<KeyValuePair<string, StringValues>>();
        foreach (var name in names.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!IsBelow(name, prefix) || context.ValueProvider.GetValue(name) is var value && value == ValueProviderResult.None) continue;
            context.ModelState.SetModelValue(name, value);
            found.Add(new(prefix.Length == 0 ? name : name[prefix.Length] == '.' ? name[(prefix.Length + 1)..] : name[prefix.Length..], value.Values));
        }
        return found;
    }

    private static bool IsBelow(string name, string prefix) => prefix.Length == 0
        || name.Length > prefix.Length && name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && name[prefix.Length] is '.' or '[';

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
