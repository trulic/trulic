using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Trulic.AspNetCore.Mvc;
using Trulic.Runtime;

namespace Trulic.AspNetCore;

/// <summary>Binds the parameters of MVC actions and Razor Pages to generated types.</summary>
public static class TrulicMvcExtensions
{
    /// <summary>
    /// Runs the generated creation parser for each action parameter and each bound property of a generated type, and puts
    /// its errors in <see cref="ModelStateDictionary"/> (<see cref="TrulicOptions.ErrorText"/>). With <c>[ApiController]</c>,
    /// a request with an error gets a validation problem before the action runs.
    /// <para>An <see cref="Input{T}"/> gets the errors of the supplied fields only.</para>
    /// </summary>
    public static IMvcBuilder AddTrulic(this IMvcBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddEnumerable(ServiceDescriptor.Transient<IPostConfigureOptions<Microsoft.AspNetCore.Mvc.MvcOptions>, ConfigureTrulicBinding>());
        builder.Services.TryAddEnumerable(ServiceDescriptor.Transient<IApplicationModelProvider, TextParameterSource>());
        builder.Services.TryAddEnumerable(ServiceDescriptor.Transient<IApiDescriptionProvider, CheckedParameters>());
        return builder;
    }

    /// <summary>Adds the errors of a <see cref="ParseResult{T}"/> or an <see cref="Input{T}"/> to the model state.</summary>
    /// <param name="modelState">The model state of the action.</param>
    /// <param name="errors">The errors to add. No errors change nothing.</param>
    /// <param name="prefix">The name of the form part that the parser read.</param>
    /// <param name="errorText">The text of each error. The default is its <see cref="ParseError.Code"/>.</param>
    public static void Merge(this ModelStateDictionary modelState, IReadOnlyList<ParseError> errors, string prefix = "", Func<ParseError, string>? errorText = null)
    {
        ArgumentNullException.ThrowIfNull(modelState);
        ArgumentNullException.ThrowIfNull(errors);
        ArgumentNullException.ThrowIfNull(prefix);
        foreach (var error in errors)
        {
            var name = prefix.Length == 0 ? error.Path : error.Path.Length == 0 ? prefix : error.Path[0] == '[' ? prefix + error.Path : $"{prefix}.{error.Path}";
            modelState.AddModelError(name, errorText?.Invoke(new ParseError(name, error.Code, error.Message, error.Meta)) ?? error.Code);
        }
    }
}
