using System;
using System.Collections.Generic;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

public static class ValueNameCaseAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));

        var diagnostics = new List<Diagnostic>();
        foreach (var site in ValueNameCase.Sites(module))
        {
            if (string.Equals(site.Name, Syntax.TrulicIdentifier.RowBlank, StringComparison.Ordinal))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DoubleUnderscoreIdentifier,
                    $"Identifier '{site.Name}' may not start with a double underscore: "
                    + $"`{site.Name}` is only the blank of a suggested row's expected value",
                    DiagnosticSeverity.Error,
                    site.Location)
                {
                    Length = Width(site),
                    Label = "double underscore is reserved",
                    Help = "use a single leading underscore (`_name`) or rename the binding",
                });
                continue;
            }
            if (ValueNameCase.IsValueName(site.Name))
                continue;
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.PascalCaseValueName,
                Message(site),
                DiagnosticSeverity.Error,
                site.Location)
            {
                Length = Width(site),
            });
        }
        return diagnostics;
    }

    private static int Width(ValueNameSite site) =>
        site.NameEnd is { } end && end.Line == site.Location.Line
            ? end.Column - site.Location.Column
            : site.Name.Length;

    private static string Message(ValueNameSite site) =>
        ValueNameCase.Suggest(site.Name) is { } suggestion
            ? $"The {site.Kind} '{site.Name}' is a value, and a value name starts lowercase: "
              + $"rename it to '{suggestion}'. A PascalCase name is a type or a case, so in a "
              + $"pattern '{site.Name}' could never bind; `trulic compile fix` renames it and every read of it."
            : $"The {site.Kind} '{site.Name}' is a value, and a value name starts lowercase. "
              + "A PascalCase name is a type or a case, so in a pattern it could never bind; "
              + "rename it to a lowercase name that is not a keyword.";
}
