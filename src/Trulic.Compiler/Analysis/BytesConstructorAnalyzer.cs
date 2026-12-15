using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using ModuleDecl = Trulic.Compiler.Ast.ModuleDecl;

namespace Trulic.Compiler.Analysis;

public static class BytesConstructorAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl>? allModules = null) =>
        Analyze(module, allModules, ModuleAnalysis.BuildWithoutCallReturnTypes);

    internal static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl>? allModules,
        Func<ModuleDecl, IReadOnlyList<ModuleDecl>, ModuleAnalysis> buildAnalysis)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (module.SyntaxTree is not { } tree || ModuleSyntax.Of(tree) is not { } syntax)
            return [];
        var modules = allModules ?? [module];
        return Analyze(syntax, () => Binding.BuiltInHeadedQualifiedNames.Collect(
            module, buildAnalysis(module, modules)));
    }

    internal static IReadOnlyList<Diagnostic> Analyze(
        ModuleSyntax module,
        Func<IReadOnlyCollection<Binding.ValueHeadedQualifiedNames.Site>> builtInHeads)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        var lazyHeads = new Lazy<IReadOnlyCollection<Binding.ValueHeadedQualifiedNames.Site>>(builtInHeads, false);
        var diagnostics = new List<Diagnostic>();
        foreach (var root in SyntaxWalk.WrittenRoots(module))
            Walk(root, lazyHeads, diagnostics);
        return diagnostics;
    }

    private static void Walk(
        SyntaxView view,
        Lazy<IReadOnlyCollection<Binding.ValueHeadedQualifiedNames.Site>> builtInHeads,
        List<Diagnostic> diagnostics)
    {
        switch (view)
        {
            case CallExpressionSyntax { Target: QualifiedNameExpressionSyntax { Parts: { Count: 2 } parts } target } call
                when parts[0] == "Bytes"
                    && builtInHeads.Value.Contains(new(target.Location, target.End, parts[0])):
                Validate(parts[1], call.Arguments, call.Location, diagnostics);
                break;
            case CasePayloadPatternSyntax { Target: CasePatternSyntax { Parts: { Count: 2 } parts } target } pattern
                when parts[0] == "Bytes"
                    && builtInHeads.Value.Contains(new(target.Location, target.End, parts[0])):
                Validate(parts[1], pattern.Arguments, pattern.Location, diagnostics);
                break;
        }
        foreach (var child in SyntaxWalk.Children(view))
            Walk(child, builtInHeads, diagnostics);
    }

    private static void Validate(
        string ctor, IReadOnlyList<SyntaxView> arguments, SourceLocation callLocation, List<Diagnostic> diagnostics)
    {
        switch (ctor)
        {
            case "FromHex":
                if (!TrySingleStringLiteral(arguments, callLocation, "Bytes.FromHex", diagnostics, out var hex)) return;
                if (hex.Length % 2 != 0 || !hex.All(IsHexDigit))
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.InvalidBytesLiteral,
                        $"'Bytes.FromHex(\"{hex}\")' is not a valid even-length hexadecimal literal.",
                        DiagnosticSeverity.Error,
                        callLocation));
                break;
            case "FromString":
                if (!TrySingleStringLiteral(arguments, callLocation, "Bytes.FromString", diagnostics, out var text)) return;
                var unpaired = UnpairedSurrogateAt(text);
                if (unpaired >= 0)
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.InvalidBytesLiteral,
                        $"'Bytes.FromString' cannot encode this literal: the code unit at "
                        + $"index {unpaired} is an unpaired surrogate, which has no UTF-8 "
                        + "encoding.",
                        DiagnosticSeverity.Error,
                        callLocation));
                break;
            case "Empty":
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.InvalidBytesLiteral,
                    "'Bytes.Empty' is a value, not a function — write it without parentheses.",
                    DiagnosticSeverity.Error,
                    callLocation));
                break;
        }
    }

    private static bool TrySingleStringLiteral(
        IReadOnlyList<SyntaxView> arguments, SourceLocation callLocation, string name,
        List<Diagnostic> diagnostics, out string value)
    {
        value = "";
        if (arguments.Count == 1)
        {
            if (arguments[0] is LiteralExpressionSyntax { LiteralKind: LiteralKind.String, RawValue: { } exprRaw })
            {
                value = exprRaw;
                return true;
            }
            if (arguments[0] is LiteralPatternSyntax { LiteralKind: LiteralKind.String, RawValue: { } patRaw })
            {
                value = patRaw;
                return true;
            }
        }
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.InvalidBytesLiteral,
            $"'{name}' is a compile-time constructor and requires exactly one string literal argument.",
            DiagnosticSeverity.Error,
            callLocation));
        return false;
    }

    private static int UnpairedSurrogateAt(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsSurrogate(text[i])) continue;
            if (char.IsHighSurrogate(text[i])
                && i + 1 < text.Length
                && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
                continue;
            }
            return i;
        }
        return -1;
    }

    private static bool IsHexDigit(char c) =>
        (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
}
