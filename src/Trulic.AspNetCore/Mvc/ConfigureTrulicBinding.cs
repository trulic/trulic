using System.ComponentModel.DataAnnotations;
using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Metadata;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using Trulic.Runtime;

namespace Trulic.AspNetCore.Mvc;

/// <summary>Puts the binder before the one of MVC, which would call the constructor of a generated type.</summary>
internal sealed class ConfigureTrulicBinding : IPostConfigureOptions<MvcOptions>
{
    public void PostConfigure(string? name, MvcOptions options)
    {
        options.ModelBinderProviders.Insert(0, new TrulicModelBinderProvider());
        options.ModelMetadataDetailsProviders.Add(new CheckedType());
    }
}

/// <summary>The generated type that a parameter or a property holds.</summary>
/// <param name="Type">The type to parse, without <c>Input</c> and <c>Nullable</c>.</param>
/// <param name="IsInput">Whether it is an <see cref="Input{T}"/>.</param>
internal readonly record struct Bound(Type Type, bool IsInput)
{
    internal static Bound? Of(Type type)
    {
        var isInput = type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Input<>);
        var held = isInput ? type.GetGenericArguments()[0] : Nullable.GetUnderlyingType(type) ?? type;
        return BoundType.IsGenerated(held) ? new(held, isInput) : null;
    }
}

/// <summary>The parser checks the whole value, so MVC does not walk through it. It also reports a missing parameter.</summary>
internal sealed class CheckedType : IValidationMetadataProvider, IDisplayMetadataProvider
{
    /// <summary>The key of <see cref="ModelMetadata.AdditionalValues"/> for a place that takes no value.</summary>
    internal static readonly object IsOptional = new();

    public void CreateValidationMetadata(ValidationMetadataProviderContext context)
    {
        if (Bound.Of(context.Key.ModelType) is null) return;
        context.ValidationMetadata.ValidateChildren = false;
        if (IsPartOfHostType(context.Key)) return;
        // MVC gives a type that is not nullable this attribute. Each other rule is one of the host, and stays.
        if (context.ValidationMetadata.ValidatorMetadata.OfType<RequiredAttribute>().FirstOrDefault() is not { } required)
            context.ValidationMetadata.IsRequired ??= false;
        else if (required.AllowEmptyStrings && !context.Attributes.Contains(required))
        {
            context.ValidationMetadata.ValidatorMetadata.Remove(required);
            context.ValidationMetadata.IsRequired = false;
        }
    }

    /// <summary>JSON can fill a type of the host without the binder, so MVC still requires each part of that type.</summary>
    private static bool IsPartOfHostType(ModelMetadataIdentity place) => place switch
    {
        { ParameterInfo.Member: ConstructorInfo } => true,
        { MetadataKind: ModelMetadataKind.Property } => !typeof(ControllerBase).IsAssignableFrom(place.ContainerType) && !typeof(PageModel).IsAssignableFrom(place.ContainerType),
        _ => false,
    };

    public void CreateDisplayMetadata(DisplayMetadataProviderContext context)
    {
        if (Bound.Of(context.Key.ModelType) is null) return;
        var nullability = context.Key switch
        {
            { ParameterInfo: { } parameter } => new NullabilityInfoContext().Create(parameter).WriteState,
            { PropertyInfo: { } property } => new NullabilityInfoContext().Create(property).WriteState,
            _ => NullabilityState.Unknown,
        };
        if (nullability == NullabilityState.Nullable || context.Key.ParameterInfo is { HasDefaultValue: true })
            context.DisplayMetadata.AdditionalValues[IsOptional] = true;
    }
}

/// <summary><c>[ApiController]</c> takes each type that it does not know from the body. A type that one text holds comes from
/// the route or the query string, as for a built-in type.</summary>
internal sealed class TextParameterSource : IApplicationModelProvider
{
    // `[ApiController]` applies its rules at -900.
    public int Order => -950;

    public void OnProvidersExecuting(ApplicationModelProviderContext context)
    {
        foreach (var action in context.Result.Controllers.Where(IsApi).SelectMany(controller => controller.Actions))
            foreach (var parameter in action.Parameters)
                if (parameter.BindingInfo?.BindingSource is null && Bound.Of(parameter.ParameterType) is { } bound && BoundType.IsText(bound.Type))
                    (parameter.BindingInfo ??= new BindingInfo()).BindingSource =
                        IsInRoute(action, parameter.BindingInfo.BinderModelName ?? parameter.Name) ? BindingSource.Path : BindingSource.Query;
    }

    public void OnProvidersExecuted(ApplicationModelProviderContext context)
    {
    }

    private static bool IsApi(ControllerModel controller) =>
        controller.Attributes.Concat(controller.ControllerType.Assembly.GetCustomAttributes()).Any(attribute => attribute is IApiBehaviorMetadata);

    private static bool IsInRoute(ActionModel action, string name) =>
        action.Selectors.Concat(action.Controller.Selectors).Select(selector => selector.AttributeRouteModel?.Template).OfType<string>()
            .Any(template => Microsoft.AspNetCore.Routing.Patterns.RoutePatternFactory.Parse(Tokens(template)).GetParameter(name) is not null);

    // `[controller]` in a template is no route pattern yet.
    private static string Tokens(string template) => template.TrimStart('~').Replace("[", "", StringComparison.Ordinal).Replace("]", "", StringComparison.Ordinal);
}

/// <summary>Describes a parameter of a generated type as one parameter. MVC lists the C# properties of the type, which are
/// no names of the request.</summary>
internal sealed class CheckedParameters(IModelMetadataProvider metadata) : IApiDescriptionProvider
{
    // MVC describes its actions at -1000.
    public int Order => -900;

    public void OnProvidersExecuting(ApiDescriptionProviderContext context)
    {
        foreach (var action in context.Results)
            foreach (var declared in action.ActionDescriptor.Parameters)
            {
                if (Bound.Of(declared.ParameterType) is not { } bound) continue;
                var name = declared.BindingInfo?.BinderModelName ?? declared.Name;
                var parts = action.ParameterDescriptions.Where(part => part.ParameterDescriptor == declared || part.ParameterDescriptor is null && part.Name == name).ToList();
                if (parts.Count == 0 || parts[0].Source == BindingSource.Body) continue;
                action.ParameterDescriptions.Insert(action.ParameterDescriptions.IndexOf(parts[0]), new ApiParameterDescription
                {
                    Name = name,
                    Source = parts[0].Source,
                    Type = bound.Type,
                    ModelMetadata = metadata.GetMetadataForType(bound.Type),
                    ParameterDescriptor = declared,
                    BindingInfo = declared.BindingInfo,
                    RouteInfo = parts[0].RouteInfo,
                    IsRequired = parts[0].IsRequired,
                });
                foreach (var part in parts) action.ParameterDescriptions.Remove(part);
            }
    }

    public void OnProvidersExecuted(ApiDescriptionProviderContext context)
    {
    }
}
