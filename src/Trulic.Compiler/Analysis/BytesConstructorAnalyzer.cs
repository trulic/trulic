using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

public static class BytesConstructorAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl>? allModules = null) =>
        Analyze(module, allModules, ModuleAnalysis.BuildWithoutCallReturnTypes);

    internal static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl>? allModules,
        System.Func<ModuleDecl, IReadOnlyList<ModuleDecl>, ModuleAnalysis> buildAnalysis)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        var modules = allModules ?? [module];
        var builtInHeads = new System.Lazy<IReadOnlyCollection<Binding.ValueHeadedQualifiedNames.Site>>(
            () => Binding.BuiltInHeadedQualifiedNames.Collect(
                module, buildAnalysis(module, modules)), false);
        var diagnostics = new List<Diagnostic>();
        foreach (var root in Binding.ExpressionRootEnumerator.Enumerate(module))
            Walk(root.Node, builtInHeads, diagnostics);
        return diagnostics;
    }

    private static void Walk(
        AstNode node,
        System.Lazy<IReadOnlyCollection<Binding.ValueHeadedQualifiedNames.Site>> builtInHeads,
        List<Diagnostic> diagnostics)
    {
        if (node is CallExpr { Target: QualifiedIdentifierExpr { Parts: { Count: 2 } parts } target } call
            && parts[0] == "Bytes"
            && builtInHeads.Value.Contains(new(target.Location, target.End, parts[0])))
        {
            Validate(parts[1], call, diagnostics);
        }
        foreach (var child in AstWalk.Children(node))
            Walk(child, builtInHeads, diagnostics);
    }

    private static void Validate(string ctor, CallExpr call, List<Diagnostic> diagnostics)
    {
        switch (ctor)
        {
            case "FromHex":
                if (!TrySingleStringLiteral(call, "Bytes.FromHex", diagnostics, out var hex)) return;
                if (hex.Length % 2 != 0 || !hex.All(IsHexDigit))
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.InvalidBytesLiteral,
                        $"'Bytes.FromHex(\"{hex}\")' is not a valid even-length hexadecimal literal.",
                        DiagnosticSeverity.Error,
                        call.Location));
                break;
            case "FromString":
                if (!TrySingleStringLiteral(call, "Bytes.FromString", diagnostics, out var text)) return;
                var unpaired = UnpairedSurrogateAt(text);
                if (unpaired >= 0)
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.InvalidBytesLiteral,
                        $"'Bytes.FromString' cannot encode this literal: the code unit at "
                        + $"index {unpaired} is an unpaired surrogate, which has no UTF-8 "
                        + "encoding.",
                        DiagnosticSeverity.Error,
                        call.Location));
                break;
            case "Empty":
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.InvalidBytesLiteral,
                    "'Bytes.Empty' is a value, not a function — write it without parentheses.",
                    DiagnosticSeverity.Error,
                    call.Location));
                break;
        }
    }

    private static bool TrySingleStringLiteral(
        CallExpr call, string name, List<Diagnostic> diagnostics, out string value)
    {
        value = "";
        if (call.Arguments.Count == 1 && call.Arguments[0] is LiteralExpr { Kind: LiteralKind.String } lit)
        {
            value = lit.RawValue;
            return true;
        }
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.InvalidBytesLiteral,
            $"'{name}' is a compile-time constructor and requires exactly one string literal argument.",
            DiagnosticSeverity.Error,
            call.Location));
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
