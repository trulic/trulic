using System;
using System.Collections.Generic;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// A value name spelled PascalCase is refused, once, at its declaration
/// (<see cref="DiagnosticCodes.PascalCaseValueName"/>, #1241, D16). The
/// message names the rename, which <c>trulic compile fix</c> applies to the
/// declaration and every read of it (<see cref="ValueNameCaseRewriter"/>),
/// and which the editor offers as a quick fix.
/// <para>
/// Runs on the original AST: the sites are surface syntax
/// (<see cref="ValueNameCase.Sites"/>). The reads keep resolving as they did,
/// so a program with a PascalCase parameter gets this one error rather than a
/// cascade from every place it is read.
/// </para>
/// </summary>
public static class ValueNameCaseAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));

        var diagnostics = new List<Diagnostic>();
        foreach (var site in ValueNameCase.Sites(module))
        {
            if (ValueNameCase.IsValueName(site.Name))
                continue;
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.PascalCaseValueName,
                Message(site),
                DiagnosticSeverity.Error,
                site.Location)
            {
                Length = site.Name.Length,
            });
        }
        return diagnostics;
    }

    private static string Message(ValueNameSite site) =>
        ValueNameCase.Suggest(site.Name) is { } suggestion
            ? $"The {site.Kind} '{site.Name}' is a value, and a value name starts lowercase: "
              + $"rename it to '{suggestion}'. A PascalCase name is a type or a case, so in a "
              + $"pattern '{site.Name}' could never bind; `trulic compile fix` renames it and every read of it."
            : $"The {site.Kind} '{site.Name}' is a value, and a value name starts lowercase. "
              + "A PascalCase name is a type or a case, so in a pattern it could never bind; "
              + "rename it to a lowercase name that is not a keyword.";
}
