using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Verification.Purity;

/// <summary>
/// ADR-0005 purity gate. Walks the host C# implementation of an
/// <c>extern module</c> (the trees bound by its <c>impl "…"</c> clause) inside
/// the verify pipeline's in-memory compilation and flags impure constructs as
/// <see cref="DiagnosticCodes.ImpureExternImplementation"/> (TRULIC3011).
///
/// <para>Externs are trusted as pure domain primitives; an impure body silently
/// poisons every verified function that depends on it. The check has three
/// tiers: (1) a curated symbol denylist in the BannedApiAnalyzers format
/// (filesystem, network, console, ambient clock/locale, randomness,
/// sync-over-async, reflection, interop), embedded and toolchain-versioned;
/// (2) the non-symbol complement — <c>unsafe</c>/pointer/<c>stackalloc</c>/
/// <c>fixed</c> and mutable static fields; (3) the closed assembly-reference set
/// the pipeline already imposes, which keeps third-party calls from resolving at
/// all. The gate is a hard floor — there is no in-source suppression.</para>
/// </summary>
internal static class PurityGate
{
    private static readonly Lazy<HashSet<string>> BannedSymbols = new(LoadBannedSymbols);

    /// <summary>
    /// Analyse the given extern-implementation syntax trees against the purity
    /// rules. Returns one TRULIC3011 diagnostic per distinct violation
    /// (deduplicated by line + offending API on a line). Pure input yields an
    /// empty list.
    /// </summary>
    public static IReadOnlyList<CompilerDiagnostic> Analyze(
        CSharpCompilation compilation,
        IEnumerable<SyntaxTree> implTrees,
        CancellationToken cancellationToken)
    {
        var banned = BannedSymbols.Value;
        var diagnostics = new List<CompilerDiagnostic>();
        // Dedupe key includes the file path so the same banned API on the same
        // line number in two different impl files is reported once *per file*,
        // not collapsed across files.
        var seen = new HashSet<(string Path, int Line, string Key)>();

        void Report(SyntaxNodeOrToken nodeOrToken, string key, string message)
        {
            var location = nodeOrToken.GetLocation();
            if (location is null) return;
            var span = location.GetLineSpan();
            var line = span.StartLinePosition.Line + 1;
            var col = span.StartLinePosition.Character + 1;
            if (!seen.Add((span.Path, line, key))) return;
            // Prefix the file name so a developer can locate the violation when
            // a library binds multiple impl files (the SourceLocation type
            // carries only line/column, not the path).
            var fileName = Path.GetFileName(span.Path);
            var prefixed = string.IsNullOrEmpty(fileName) ? message : $"[{fileName}] {message}";
            diagnostics.Add(new CompilerDiagnostic(
                DiagnosticCodes.ImpureExternImplementation,
                prefixed,
                DiagnosticSeverity.Error,
                new SourceLocation(line, col)));
        }

        foreach (var tree in implTrees)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var model = compilation.GetSemanticModel(tree);
            var root = tree.GetRoot(cancellationToken);

            // Tier 1 — banned symbol references. `using` directives are skipped:
            // an unused import of a banned namespace is not impurity; the actual
            // call site (resolved unqualified or qualified) is still caught.
            foreach (var name in root.DescendantNodes().OfType<SimpleNameSyntax>())
            {
                if (name.FirstAncestorOrSelf<UsingDirectiveSyntax>() is not null) continue;
                // Resolve the symbol the name binds to. A using-alias
                // (`using F = System.IO.File;`) binds `F` to an alias symbol whose
                // target is the banned type; resolving the alias makes the ban
                // explicit rather than relying on the member access (`F.X`)
                // resolving to the underlying type on its own.
                var symbol = model.GetSymbolInfo(name, cancellationToken).Symbol
                    ?? (model.GetAliasInfo(name, cancellationToken) is { } alias ? alias.Target : null);
                if (symbol is null) continue;
                if (TryMatchBanned(symbol, banned, out var matched))
                    Report(name, matched, $"extern implementation uses impure API '{matched}'. " +
                        "Externs must be pure domain primitives (ADR-0001); route ambient input " +
                        "or non-determinism through a capability, not an extern.");
            }

            // Tier 2a — the `unsafe` keyword in any position. Caught at the
            // token level, so a class, struct or method modifier cannot slip
            // past a statement-shaped check.
            foreach (var token in root.DescendantTokens())
            {
                if (token.IsKind(SyntaxKind.UnsafeKeyword))
                    Report(token, "unsafe", "extern implementation uses 'unsafe', which can read arbitrary memory and is outside the purity model.");
            }

            // Tier 2b — non-symbol impurity the denylist cannot express.
            foreach (var node in root.DescendantNodes())
            {
                cancellationToken.ThrowIfCancellationRequested();

                // A zone-less value PROMOTED to an instant takes the machine's
                // offset (#724, #795). BOTH spellings live here rather than in
                // the denylist. The compiler INSERTS the implicit conversion,
                // so tier 1 has no name to resolve. The explicit constructor
                // has a name. Banning it needs the bare `#ctor`, and that
                // takes the legal two-argument form with it. The other six
                // host-zone routes are named symbols.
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

    /// <summary>
    /// A static auto/expression property with a <c>set</c> or <c>init</c>
    /// accessor — mutable static state that declares no field, so it bypasses
    /// <see cref="IsMutableStatic"/>. A get-only static property is allowed
    /// (it is a constant by another name).
    /// </summary>
    private static bool IsMutableStaticProperty(PropertyDeclarationSyntax prop)
    {
        if (!IsStatic(prop.Modifiers)) return false;
        var accessors = prop.AccessorList?.Accessors;
        if (accessors is null) return false;
        return accessors.Value.Any(a =>
            a.IsKind(SyntaxKind.SetAccessorDeclaration) || a.IsKind(SyntaxKind.InitAccessorDeclaration));
    }

    /// <summary>
    /// Whether a node promotes a zone-less value to an instant, which takes the
    /// offset from the machine's zone.
    /// <para>
    /// Two spellings, and the denylist can express neither. The compiler
    /// INSERTS the implicit conversion, so it carries no name for tier 1 to
    /// resolve. The explicit one-argument constructor has a name. Matching
    /// drops the signature, so only the bare <c>#ctor</c> can fire. That entry
    /// takes the legal <c>new DateTimeOffset(value, offset)</c> with it.
    /// </para>
    /// </summary>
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

    /// <summary>
    /// A static field that is neither <c>const</c> nor <c>readonly</c>. The
    /// <c>readonly</c>-over-a-mutable-reference case (e.g. mutating a
    /// <c>static readonly byte[]</c>) is intentionally not flagged — escape
    /// analysis to catch it is disproportionate, and constant lookup tables
    /// (crypto S-boxes) are the common, legitimate shape (ADR-0005).
    /// </summary>
    private static bool IsMutableStatic(FieldDeclarationSyntax field)
    {
        var mods = field.Modifiers;
        if (!IsStatic(mods)) return false;
        var isConst = mods.Any(m => m.IsKind(SyntaxKind.ConstKeyword));
        var isReadonly = mods.Any(m => m.IsKind(SyntaxKind.ReadOnlyKeyword));
        return !isConst && !isReadonly;
    }

    /// <summary>
    /// True if <paramref name="symbol"/>, or any enclosing type or namespace,
    /// matches a denylist entry. Member entries (<c>M:</c>/<c>P:</c>/<c>F:</c>)
    /// are compared with the signature stripped so a single entry covers every
    /// overload, matching BannedApiAnalyzers semantics.
    /// </summary>
    private static bool TryMatchBanned(ISymbol symbol, HashSet<string> banned, out string matched)
    {
        // Resolve to the unbound generic definition first: a constructed
        // generic member (`Unsafe.SizeOf<byte>`) or type (`Banned<int>`) has a
        // doc-comment id carrying the type arguments, which would not match the
        // unbound entry in the denylist.
        var original = symbol.OriginalDefinition;
        var id = original.GetDocumentationCommentId();
        if (id is not null && banned.Contains(StripSignature(id)))
        {
            matched = StripSignature(id);
            return true;
        }

        // The symbol's own type (if it is one) and each enclosing type, each
        // walked up its *base-type* chain — so banning a base class
        // (`SymmetricAlgorithm`) catches every derived factory/instance
        // (`Aes`, `RSA`, …) without enumerating them, closing the
        // `Aes.Create().Key` RNG-bypass route.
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
            // OriginalDefinition so a constructed generic base type still matches
            // its unbound definition in the denylist.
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

    /// <summary>
    /// Parses the denylist. Internal so a gate can drive the real reader over
    /// a synthetic entry. A gate on a string in the file certifies the string.
    /// </summary>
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
            // An entry is stored verbatim, and looked up by the STRIPPED doc
            // id. So an entry carrying a signature can never fire. Refuse it
            // rather than ship a line a reader counts as a rule.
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
