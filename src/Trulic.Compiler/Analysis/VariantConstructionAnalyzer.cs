using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Enforces ADR-0013: a union / error variant with two or more payload fields
/// must be constructed (and destructured in a <c>match</c> pattern) by named
/// record — <c>TooManyItems { Count: c, Max: m }</c> — never positionally —
/// <c>TooManyItems(c, m)</c>. Positional construction at arity ≥ 2 lets two
/// same-typed fields be silently swapped, the argument-order bug class named
/// fields exist to remove. Positional stays legal at 0–1 fields, where nothing
/// can be misordered. Produces <see cref="DiagnosticCodes.PositionalVariantConstruction"/>
/// (TRULIC2067); <see cref="CollectSites"/> feeds the same locations to
/// <c>compile fix</c>'s positional→named rewrite.
/// </summary>
public static class VariantConstructionAnalyzer
{
    /// <summary>One positional-construction violation: the offending call, the
    /// variant it targets (for the declared field order), and the variant's
    /// owning union/error name.</summary>
    public sealed record Site(CallExpr Call, UnionVariant Variant, string OwnerName);

    public static IEnumerable<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl>? importedModules = null)
    {
        foreach (var site in CollectSites(module, importedModules))
        {
            var fieldList = string.Join(", ", site.Variant.Fields.Select(f => $"{f.Name}: …"));
            yield return new Diagnostic(
                DiagnosticCodes.PositionalVariantConstruction,
                $"Variant '{site.OwnerName}.{site.Variant.Name}' has {site.Variant.Fields.Count} payload fields "
                + $"and must be constructed by name: '{site.Variant.Name} {{ {fieldList} }}', not positionally. "
                + "Positional construction can silently swap two same-typed fields (ADR-0013).",
                DiagnosticSeverity.Error,
                site.Call.Location);
        }
    }

    /// <summary>
    /// Collects every positional construction / destructure of a variant with
    /// two or more payload fields, in declaration order over the module. Shared
    /// by <see cref="Analyze"/> and the <c>compile fix</c> rewriter. Imported
    /// modules are indexed too (ADR-0013 covers every <em>visible</em> variant),
    /// so a positionally-constructed imported variant is still flagged; when they
    /// are unavailable (a single-file <c>compile fix</c>) only local variants are
    /// resolved.
    /// </summary>
    public static IReadOnlyList<Site> CollectSites(
        ModuleDecl module, IReadOnlyList<ModuleDecl>? importedModules = null)
    {
        var variants = BuildVariantIndex(module, importedModules);
        var sites = new List<Site>();
        foreach (var root in RootNodes(module))
        {
            foreach (var node in Descendants(root))
            {
                if (node is not CallExpr call)
                    continue;
                var resolved = Resolve(call.Target, variants);
                if (resolved is null || resolved.Value.Variant.Fields.Count < 2)
                    continue;
                // A positional variant application always carries plain-expression
                // arguments; the named record form parses as ConstructExpr, never
                // reaching here. Zero-arg calls to a ≥2-field variant are still
                // wrong (all fields unset) and are reported too.
                sites.Add(new Site(call, resolved.Value.Variant, resolved.Value.Owner));
            }
        }
        return sites;
    }

    // -------------------------------------------------------------------------
    // Variant index + resolution
    // -------------------------------------------------------------------------

    private readonly record struct VariantRef(UnionVariant Variant, string Owner);

    private sealed class VariantIndex
    {
        public Dictionary<string, VariantRef> ByQualified { get; } = new(System.StringComparer.Ordinal);
        public Dictionary<string, List<VariantRef>> ByName { get; } = new(System.StringComparer.Ordinal);
    }

    private static VariantIndex BuildVariantIndex(
        ModuleDecl module, IReadOnlyList<ModuleDecl>? importedModules)
    {
        var index = new VariantIndex();
        void Add(string owner, UnionVariant v)
        {
            var key = $"{owner}.{v.Name}";
            if (!index.ByQualified.ContainsKey(key)) // first owner wins
                index.ByQualified[key] = new VariantRef(v, owner);
            if (!index.ByName.TryGetValue(v.Name, out var list))
                index.ByName[v.Name] = list = new List<VariantRef>();
            list.Add(new VariantRef(v, owner));
        }
        // Index the module first, then imports — ADR-0013 covers every visible
        // variant. A same-named union in an import does not shadow the local one
        // (first owner wins on a qualified-name collision; both contribute to the
        // bare-name ambiguity guard).
        foreach (var m in new[] { module }.Concat(importedModules ?? System.Array.Empty<ModuleDecl>()))
            foreach (var decl in m.Declarations)
            {
                switch (decl)
                {
                    case UnionDecl u:
                        foreach (var v in u.Variants) Add(u.Name, v);
                        break;
                    case ErrorDecl e:
                        foreach (var v in e.Variants) Add(e.Name, v);
                        break;
                }
            }
        return index;
    }

    private static VariantRef? Resolve(AstNode target, VariantIndex index)
    {
        switch (target)
        {
            case QualifiedIdentifierExpr q when q.Parts.Count >= 2:
                var key = $"{q.Parts[^2]}.{q.Parts[^1]}";
                return index.ByQualified.TryGetValue(key, out var qref) ? qref : null;

            case IdentifierExpr id when index.ByName.TryGetValue(id.Name, out var list):
                // A bare variant name resolves only when unambiguous: a single
                // declared variant carries that name. An ambiguous name is left
                // to the type checker rather than guessed here.
                return list.Count == 1 ? list[0] : (VariantRef?)null;

            default:
                return null;
        }
    }

    // -------------------------------------------------------------------------
    // Module-wide expression traversal
    // -------------------------------------------------------------------------

    /// <summary>Every expression / statement root reachable from a module's
    /// declarations. Descendants are enumerated from these via
    /// <see cref="AstWalk.Children"/>.</summary>
    internal static IEnumerable<AstNode> RootNodes(ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case FunctionDecl fn:
                    foreach (var n in FunctionRoots(fn)) yield return n;
                    break;
                case ShapeDecl s:
                    foreach (var n in StructureRoots(s.Fields, s.Checks, s.Transitions, s.Examples)) yield return n;
                    break;
                case EntityDecl e:
                    foreach (var n in StructureRoots(e.Fields, e.Checks, e.Transitions, e.Examples)) yield return n;
                    break;
                case ProjectionDecl p:
                    yield return p.InitBlock;
                    foreach (var h in p.Handlers) yield return h.Body;
                    foreach (var n in p.VerifyBlocks.SelectMany(AssertionRoots)) yield return n;
                    break;
                case ExampleBlock ex:
                    foreach (var a in ex.Assignments) yield return a;
                    break;
                case TypeAliasDecl alias:
                    foreach (var c in alias.Checks) { yield return c.Condition; yield return c.RejectsExpr; }
                    break;
            }
        }
    }

    private static IEnumerable<AstNode> FunctionRoots(FunctionDecl fn)
    {
        foreach (var c in fn.Checks) { yield return c.Condition; yield return c.RejectsExpr; }
        if (fn.Body is not null) yield return fn.Body;
        foreach (var n in fn.VerifyBlocks.SelectMany(AssertionRoots)) yield return n;
        foreach (var n in fn.ProofBlocks.SelectMany(b => b.Assertions).SelectMany(AssertionNodes)) yield return n;
        foreach (var n in fn.ConjectureBlocks.SelectMany(b => b.Assertions).SelectMany(AssertionNodes)) yield return n;
    }

    private static IEnumerable<AstNode> StructureRoots(
        IReadOnlyList<FieldDecl> fields, IReadOnlyList<CheckClause> checks,
        TransitionsBlock? transitions, IReadOnlyList<ExampleBlock> examples)
    {
        foreach (var f in fields)
            if (f.Default is not null) yield return f.Default;
        foreach (var c in checks) { yield return c.Condition; yield return c.RejectsExpr; }
        if (transitions is not null)
        {
            foreach (var entry in transitions.Entries)
                foreach (var arrow in entry.Arrows)
                {
                    yield return arrow.TargetVariant;
                    foreach (var chk in arrow.Checks) { yield return chk.Condition; yield return chk.RejectsExpr; }
                    foreach (var upd in arrow.WithUpdates) yield return upd;
                }
            foreach (var n in transitions.VerifyBlocks.SelectMany(AssertionRoots)) yield return n;
        }
        foreach (var ex in examples)
            foreach (var a in ex.Assignments) yield return a;
    }

    private static IEnumerable<AstNode> AssertionRoots(VerifyBlock block) =>
        block.Assertions.SelectMany(AssertionNodes);

    private static IEnumerable<AstNode> AssertionNodes(VerifyAssertion a)
    {
        foreach (var input in a.Inputs) yield return input;
        var e = a.Expected;
        if (e.EqualityValue is not null) yield return e.EqualityValue;
        if (e.RejectsValue is not null) yield return e.RejectsValue;
        if (e.EmitsValues is not null) foreach (var v in e.EmitsValues) yield return v;
        if (e.PatternItems is not null)
            foreach (var item in e.PatternItems)
            {
                if (item.Field is not null) yield return item.Field;
                if (item.Predicate is not null) yield return item.Predicate;
            }
    }

    private static IEnumerable<AstNode> Descendants(AstNode root)
    {
        yield return root;
        foreach (var child in AstWalk.Children(root))
            foreach (var d in Descendants(child))
                yield return d;
    }
}
