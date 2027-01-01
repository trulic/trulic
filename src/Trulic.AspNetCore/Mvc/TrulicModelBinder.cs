using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Trulic.AspNetCore.BindingPolicy;
using Trulic.Runtime;
using Policy = Trulic.AspNetCore.BindingPolicy.BindingPolicyFunctions;

namespace Trulic.AspNetCore.Mvc;

internal sealed class TrulicModelBinderProvider : IModelBinderProvider
{
    public IModelBinder? GetBinder(ModelBinderProviderContext context)
    {
        var source = context.BindingInfo.BindingSource;
        var kind = source == BindingSource.Body ? Source.Body
            : source == BindingSource.Header ? Source.Header
            : source is { IsGreedy: true } ? Source.OtherGreedy : Source.Values;
        var bound = Bound.Of(context.Metadata.ModelType);
        var binding = Policy.MvcBinding(bound.HasValue, context.BindingInfo.BinderType is not null, kind,
            bound is { } model && BoundType.IsText(model.Type));
        if (binding == Binding.Defer)
            return null;
        var (type, isInput) = bound!.Value;
        if (binding == Binding.InvalidHeader)
            throw new InvalidOperationException($"'{context.Metadata.Name}' comes from a header, which holds one text. {type} has more parts.");
        return (IModelBinder)Activator.CreateInstance(typeof(TrulicModelBinder<>).MakeGenericType(type), isInput, binding)!;
    }
}

/// <summary>Reads the raw value of a parameter or a property, and runs the generated parser.</summary>
internal sealed class TrulicModelBinder<T>(bool isInput, Binding binding) : IModelBinder
{
    public async Task BindModelAsync(ModelBindingContext context)
    {
        var prefix = context.ModelName;
        object? raw;
        List<KeyValuePair<string, StringValues>> texts = [];
        if (binding == Binding.Body)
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
        else if (binding == Binding.Header)
        {
            prefix = context.FieldName;
            var headers = context.HttpContext.Request.Headers;
            raw = RawInput.Value(BoundType.IsList(typeof(T)) ? headers.GetCommaSeparatedValues(prefix) : headers[prefix]);
        }
        else if (binding == Binding.Text)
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
        if (binding is Binding.Text or Binding.Header) raw ??= BoundType.Missing(typeof(T));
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
        if (!Policy.UseModelError(status)) throw new BadHttpRequestException("The server refused the body of the request.", status);
        context.ModelState.AddModelError(prefix, new UnsupportedContentTypeException("The body of the request is no JSON."), context.ModelMetadata);
        context.Result = ModelBindingResult.Failed();
    }

    private static Func<ParseError, string> ErrorText(ModelBindingContext context) => Service<TrulicOptions>(context).ErrorText;

    private static TOptions Service<TOptions>(ModelBindingContext context) where TOptions : class =>
        context.HttpContext.RequestServices.GetRequiredService<IOptions<TOptions>>().Value;
}
