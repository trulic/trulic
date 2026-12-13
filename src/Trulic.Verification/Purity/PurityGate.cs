using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Verification.Purity;

internal static class PurityGate
{
    private static readonly Lazy<HashSet<string>> BannedSymbols = new(LoadBannedSymbols);

    public static IReadOnlyList<CompilerDiagnostic> Analyze(
        CSharpCompilation compilation,
        IEnumerable<SyntaxTree> implTrees,
        CancellationToken cancellationToken)
    {
        var banned = BannedSymbols.Value;
        var diagnostics = new List<CompilerDiagnostic>();
        var seen = new HashSet<(string Path, int Line, string Key)>();

        void Report(SyntaxNodeOrToken nodeOrToken, string key, string message)
        {
            var location = nodeOrToken.GetLocation();
            if (location is null) return;
            var span = location.GetLineSpan();
            var line = span.StartLinePosition.Line + 1;
            var col = span.StartLinePosition.Character + 1;
            if (!seen.Add((span.Path, line, key))) return;
            var fileName = Path.GetFileName(span.Path);
            var prefixed = string.IsNullOrEmpty(fileName) ? message : $"[{fileName}] {message}";
            diagnostics.Add(new CompilerDiagnostic(
                DiagnosticCodes.ImpureExternImplementation,
                prefixed,
                DiagnosticSeverity.Error,
                new SourceLocation(line, col))
            {
                SourceFile = string.IsNullOrEmpty(span.Path) ? null : span.Path,
            });
        }

        foreach (var tree in implTrees)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var model = compilation.GetSemanticModel(tree);
            var root = tree.GetRoot(cancellationToken);

            foreach (var name in root.DescendantNodes().OfType<SimpleNameSyntax>())
            {
                if (name.FirstAncestorOrSelf<UsingDirectiveSyntax>() is not null) continue;
                var symbol = model.GetSymbolInfo(name, cancellationToken).Symbol
                    ?? (model.GetAliasInfo(name, cancellationToken) is { } alias ? alias.Target : null);
                if (symbol is null) continue;
                if (TryMatchBanned(symbol, banned, out var matched))
                    Report(name, matched, $"extern implementation uses impure API '{matched}'. " +
                        "Externs must be pure domain primitives (ADR-0001); route ambient input " +
                        "or non-determinism through a capability, not an extern.");
            }

            foreach (var token in root.DescendantTokens())
            {
                if (token.IsKind(SyntaxKind.UnsafeKeyword))
                    Report(token, "unsafe", "extern implementation uses 'unsafe', which can read arbitrary memory and is outside the purity model.");
            }

            // Tier 2b — non-symbol impurity the denylist cannot express.
            foreach (var node in root.DescendantNodes())
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (IsAmbientZonePromotion(model, node, cancellationToken))
                {
                    Report(node, "System.DateTimeOffset",
                        "extern implementation converts a zone-less 'System.DateTime' to a "
                        + "'System.DateTimeOffset', which takes the offset from the machine's "
                        + "zone. State the offset, or take the value as a capability.");
                }

                switch (node)
                {
                    case StackAllocArrayCreationExpressionSyntax:
                    case ImplicitStackAllocArrayCreationExpressionSyntax:
                        Report(node, "stackalloc", "extern implementation uses 'stackalloc', which is outside the purity model.");
                        break;
                    case FixedStatementSyntax:
                        Report(node, "fixed", "extern implementation uses a 'fixed' block, which pins and dereferences memory and is outside the purity model.");
                        break;
                    case PointerTypeSyntax:
                    case FunctionPointerTypeSyntax:
                        Report(node, "pointer", "extern implementation uses a pointer type, which is outside the purity model.");
                        break;
                    case FieldDeclarationSyntax field when IsMutableStatic(field):
                        Report(field.Declaration.Variables.FirstOrDefault() is { } v ? v : (SyntaxNodeOrToken)field,
                            "mutable-static",
                            "extern implementation declares a mutable static field, which is hidden, ambient, non-deterministic state. " +
                            "Use 'const' or 'static readonly' for constant tables, or model the state as a capability.");
                        break;
                    case PropertyDeclarationSyntax prop when IsMutableStaticProperty(prop):
                        Report(prop, "mutable-static-property",
                            "extern implementation declares a mutable static property, which is hidden, ambient, non-deterministic state. " +
                            "Use 'const' or 'static readonly' fields for constant tables, or model the state as a capability.");
                        break;
                    case EventDeclarationSyntax ev when IsStatic(ev.Modifiers):
                        Report(ev, "static-event", "extern implementation declares a static event, which is hidden, ambient, mutable state.");
                        break;
                    case EventFieldDeclarationSyntax evf when IsStatic(evf.Modifiers):
                        Report(evf, "static-event", "extern implementation declares a static event, which is hidden, ambient, mutable state.");
                        break;
                }
            }
        }

        return diagnostics;
    }

    private static bool IsStatic(SyntaxTokenList modifiers) =>
        modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword));

    private static bool IsMutableStaticProperty(PropertyDeclarationSyntax prop)
    {
        if (!IsStatic(prop.Modifiers)) return false;
        var accessors = prop.AccessorList?.Accessors;
        if (accessors is null) return false;
        return accessors.Value.Any(a =>
            a.IsKind(SyntaxKind.SetAccessorDeclaration) || a.IsKind(SyntaxKind.InitAccessorDeclaration));
    }

    private static bool IsAmbientZonePromotion(
        SemanticModel model, SyntaxNode node, CancellationToken cancellationToken)
    {
        // The explicit constructor, in both its named and target-typed forms.
        if (node is BaseObjectCreationExpressionSyntax creation)
        {
            var constructed = model.GetSymbolInfo(creation, cancellationToken).Symbol;
            if (constructed is IMethodSymbol { MethodKind: MethodKind.Constructor } ctor
                && ctor.ContainingType.ToDisplayString() == "System.DateTimeOffset"
                && ctor.Parameters.Length == 1
                && ctor.Parameters[0].Type.ToDisplayString() == "System.DateTime")
            {
                return true;
            }
        }

        // The conversion the compiler inserts.
        if (node is not ExpressionSyntax expression) return false;
        var info = model.GetTypeInfo(expression, cancellationToken);
        if (info.Type is null || info.ConvertedType is null) return false;
        if (SymbolEqualityComparer.Default.Equals(info.Type, info.ConvertedType)) return false;

        return info.Type.ToDisplayString() == "System.DateTime"
            && info.ConvertedType.ToDisplayString() == "System.DateTimeOffset";
    }

    private static bool IsMutableStatic(FieldDeclarationSyntax field)
    {
        var mods = field.Modifiers;
        if (!IsStatic(mods)) return false;
        var isConst = mods.Any(m => m.IsKind(SyntaxKind.ConstKeyword));
        var isReadonly = mods.Any(m => m.IsKind(SyntaxKind.ReadOnlyKeyword));
        return !isConst && !isReadonly;
    }

    private static bool TryMatchBanned(ISymbol symbol, HashSet<string> banned, out string matched)
    {
        var original = symbol.OriginalDefinition;
        var id = original.GetDocumentationCommentId();
        if (id is not null && banned.Contains(StripSignature(id)))
        {
            matched = StripSignature(id);
            return true;
        }

        if (original is ITypeSymbol typeSelf && TypeOrBaseBanned(typeSelf, banned, out matched))
            return true;
        for (var t = original.ContainingType; t is not null; t = t.ContainingType)
        {
            if (TypeOrBaseBanned(t, banned, out matched)) return true;
        }

        for (var ns = NamespaceOf(original); ns is not null && !ns.IsGlobalNamespace; ns = ns.ContainingNamespace)
        {
            var nid = "N:" + ns.ToDisplayString();
            if (banned.Contains(nid)) { matched = nid; return true; }
        }

        matched = string.Empty;
        return false;
    }

    private static bool TypeOrBaseBanned(ITypeSymbol? type, HashSet<string> banned, out string matched)
    {
        for (var t = type; t is not null; t = t.BaseType)
        {
            var tid = t.OriginalDefinition.GetDocumentationCommentId();
            if (tid is not null && banned.Contains(tid)) { matched = tid; return true; }
        }
        matched = string.Empty;
        return false;
    }

    private static INamespaceSymbol? NamespaceOf(ISymbol symbol) => symbol switch
    {
        INamespaceSymbol ns => ns,
        ITypeSymbol type => type.ContainingNamespace,
        _ => symbol.ContainingType?.ContainingNamespace ?? symbol.ContainingNamespace,
    };

    private static string StripSignature(string docId)
    {
        var paren = docId.IndexOf('(');
        return paren >= 0 ? docId.Substring(0, paren) : docId;
    }

    private static HashSet<string> LoadBannedSymbols()
    {
        var asm = typeof(PurityGate).Assembly;
        var resourceName = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith("BannedSymbols.txt", StringComparison.Ordinal))
            ?? throw new InvalidOperationException("Embedded BannedSymbols.txt resource not found.");

        using var stream = asm.GetManifestResourceStream(resourceName)!;
        using var reader = new StreamReader(stream);
        return ReadBannedSymbols(reader);
    }

    internal static HashSet<string> ReadBannedSymbols(TextReader reader)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
                continue;
            // Strip an optional trailing `; note` (BannedApiAnalyzers format).
            var semi = trimmed.IndexOf(';');
            if (semi >= 0) trimmed = trimmed.Substring(0, semi).Trim();
            if (trimmed.Length == 0) continue;
            if (trimmed.Contains('('))
            {
                throw new InvalidOperationException(
                    $"BannedSymbols.txt entry '{trimmed}' carries a signature. Lookup strips "
                    + "the signature, so this entry can never match. Write the member without "
                    + "its parameter list, and accept that it bans every overload.");
            }
            set.Add(trimmed);
        }
        return set;
    }
}
