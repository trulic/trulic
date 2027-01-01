using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Trulic.AspNetCore.BindingPolicy;
using Trulic.Runtime;
using Policy = Trulic.AspNetCore.BindingPolicy.BindingPolicyFunctions;

namespace Trulic.AspNetCore;

/// <summary>
/// A parameter of a Minimal API endpoint that holds a value of the generated type <typeparamref name="T"/>:
/// <code>app.MapPost("/orders", (Parsed&lt;Order&gt; order) => Save(order.Value));</code>
/// <para>
/// The generated creation parser reads the JSON body, or the route and the query string for a method without a body.
/// A type that one text holds, such as an id, comes from the route or the query string by the name of the parameter.
/// The endpoint runs only when each parameter has a value. Otherwise the response is a validation problem with every
/// error (<see cref="TrulicOptions.ErrorText"/>).
/// </para>
/// </summary>
public sealed class Parsed<T> : IBindableFromHttpContext<Parsed<T>>, IEndpointParameterMetadataProvider, IParsable<Parsed<T>>
{
    // A failed request keeps its errors in RequestProblems, and no endpoint gets this instance.
    private static readonly Parsed<T> Failed = new();
    private static readonly bool IsText = BoundType.IsText(typeof(T));

    private readonly ParseResult<T> _result;

    private Parsed()
    {
    }

    /// <summary>A value for a test that calls the handler.</summary>
    public Parsed(T value) => _result = ParseResult.Success(value);

    /// <summary>The value that passed each check.</summary>
    public T Value => _result.Value;

    static async ValueTask<Parsed<T>?> IBindableFromHttpContext<Parsed<T>>.BindAsync(HttpContext context, ParameterInfo parameter)
    {
        var request = RequestProblems.Of(context);
        object? raw;
        var path = "";
        var binding = Policy.Parameter(IsText, HasBody(context.Request.Method));
        if (binding == Binding.Text)
        {
            path = parameter.Name!;
            raw = context.Request.RouteValues.TryGetValue(path, out var routed) && routed is not null
                ? RawInput.Value(RequestValues.Text(routed)) : RawInput.Named(context.Request.Query, path);
        }
        else if (binding == Binding.Body)
        {
            var body = await RequestBody.ReadAsync(context, context.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions);
            if (body.Status is { } status)
            {
                request.Refuse(status);
                return Failed;
            }
            if (body.IsMalformed)
            {
                request.Add([new ParseError("", "InvalidFormat")]);
                return Failed;
            }
            raw = body.Raw;
        }
        else
        {
            (path, var texts) = BoundType.TextsOf(typeof(T), parameter.Name!, canOmitName: true, RequestValues.Named(context.Request));
            raw = RawInput.Below(path, texts);
        }

        if (raw is null && IsOptional(parameter)) return null;
        if (binding == Binding.Text) raw ??= BoundType.Missing(typeof(T));
        var result = Input.ElementParser<T>()(raw, path, false);
        if (result.IsSuccess) return new(result.Value);
        request.Add(result.Errors);
        return Failed;
    }

    static void IEndpointParameterMetadataProvider.PopulateMetadata(ParameterInfo parameter, EndpointBuilder builder)
    {
        if (!BoundType.IsGenerated(typeof(T)))
            throw new InvalidOperationException($"The parameter '{parameter.Name}' holds {typeof(T)}, which Trulic did not generate. Bind it without Parsed<T>.");
        if (parameter.GetCustomAttributes(inherit: true).FirstOrDefault(attribute => attribute is IFromBodyMetadata) is { } source)
            throw new InvalidOperationException($"The parameter '{parameter.Name}' has the attribute [{source.GetType().Name.Replace("Attribute", "", StringComparison.Ordinal)}]. Parsed<T> finds its value itself: the body, or the route and the query string. Remove the attribute.");
        RequestProblems.Watch(builder);
        var methods = builder.Metadata.OfType<IHttpMethodMetadata>().FirstOrDefault()?.HttpMethods;
        if (Policy.Parameter(IsText, methods is not { Count: > 0 } || methods.Any(HasBody)) != Binding.Body)
            return;
        if (builder.Metadata.OfType<IAcceptsMetadata>().Any())
            throw new InvalidOperationException($"The endpoint '{builder.DisplayName}' reads its body for the parameter '{parameter.Name}' and for another one. Use one type for the whole body.");
        builder.Metadata.Add(new AcceptsMetadata(["application/json"], typeof(T), IsOptional(parameter)));
    }

    // ASP0020 refuses a route parameter whose type has no TryParse, also when it has BindAsync.
    static Parsed<T> IParsable<Parsed<T>>.Parse(string s, IFormatProvider? provider) =>
        Read(s) is { IsSuccess: true } result ? new(result.Value) : throw new FormatException($"The text is no {typeof(T).Name}.");

    static bool IParsable<Parsed<T>>.TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, [MaybeNullWhen(false)] out Parsed<T> result)
    {
        result = Read(s) is { IsSuccess: true } read ? new(read.Value) : null;
        return result is not null;
    }

    private static ParseResult<T> Read(string? text) => Input.ElementParser<T>()(RawInput.Value(text), "", false);

    private static bool HasBody(string method) => Policy.HasBody(HttpMethods.GetCanonicalizedValue(method));

    private static bool IsOptional(ParameterInfo parameter) =>
        parameter.HasDefaultValue || (parameter.Member is PropertyInfo property // of an [AsParameters] type
            ? new NullabilityInfoContext().Create(property) : new NullabilityInfoContext().Create(parameter)).WriteState == NullabilityState.Nullable;
}

/// <summary>The failures of all <see cref="Parsed{T}"/> parameters of one request.</summary>
internal sealed class RequestProblems
{
    private static readonly object Key = new();
    private static readonly Func<EndpointFilterFactoryContext, EndpointFilterDelegate, EndpointFilterDelegate> Factory = static (_, next) => invocation =>
        invocation.HttpContext.Items.TryGetValue(Key, out var found) && ((RequestProblems)found!).ToResult(invocation.HttpContext) is { } problem
            ? ValueTask.FromResult<object?>(problem) : next(invocation);

    private readonly List<ParseError> _errors = [];
    private int? _status;

    public static RequestProblems Of(HttpContext context)
    {
        if (context.Items.TryGetValue(Key, out var found)) return (RequestProblems)found!;
        var problems = new RequestProblems();
        context.Items[Key] = problems;
        return problems;
    }

    public void Refuse(int status) => _status ??= status;

    public void Add(IReadOnlyList<ParseError> errors) => _errors.AddRange(errors);

    /// <summary>Answers a request with a failure before the endpoint and each other filter runs.</summary>
    public static void Watch(EndpointBuilder builder)
    {
        if (builder.FilterFactories.Contains(Factory)) return;
        builder.FilterFactories.Insert(0, Factory);
        builder.Metadata.Add(new ProducesResponseTypeMetadata(StatusCodes.Status400BadRequest, typeof(HttpValidationProblemDetails), ["application/problem+json"]));
    }

    private IResult? ToResult(HttpContext context) => Policy.Respond(_status.HasValue, _errors.Count > 0) switch
    {
        Response.StatusProblem => TypedResults.Problem(statusCode: _status),
        Response.ValidationProblem => _errors.ToValidationProblem(context.RequestServices.GetRequiredService<IOptions<TrulicOptions>>().Value.ErrorText),
        Response.Invoke => null,
        _ => throw new InvalidOperationException(),
    };
}
