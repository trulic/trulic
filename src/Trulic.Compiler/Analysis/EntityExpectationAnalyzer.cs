using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

/// <summary>An expectation that writes an entity field its comparison ignores (TRULIC2222). A verify row compares
/// with declared equality, and an entity compares by its identity fields at every depth (ADR-0021). So a field that
/// a construction or a <c>with</c> writes beside the identity, in an expected value, a pattern's field value, an event
/// or a rejection payload, is never compared. A deliberate identity check names an example or checks the identity
/// fields alone, and writes no other field.</summary>
internal static class EntityExpectationAnalyzer
{
    internal static IEnumerable<Diagnostic> Analyze(BoundModule hir, Docs.DocHiddenSource? hidden = null)
    {
        var analysis = hir.Analysis;
        foreach (var declaration in hir.Declarations)
        {
            var subject = declaration is BoundFunctionDecl { Synthesized: false } function ? function : null;
            foreach (var row in declaration.VerificationRows())
            {
                if (row.Synthesized)
                    continue;
                foreach (var diagnostic in RowDiagnostics(row, subject ?? row.ObservationIn(hir), hir, hidden))
                    yield return diagnostic;
            }
        }
    }

    /// <summary>Where an ignored field sits: the row's result, or the payload of the expected case <see cref="Case"/>,
    /// at <see cref="Path"/> from it. <see cref="Reachable"/> holds while the path runs through record fields only, so
    /// an <c>is { … }</c> item can name it.</summary>
    private sealed record Site(string Kind, ImmutableArray<string> Path, bool Reachable, string? Case = null)
    {
        public bool Payload => Kind is "event" or "rejection";

        public Site Into(string field) => this with { Path = Path.Add(field) };

        public Site Contained() => this with { Reachable = false };
    }

    private sealed record Ignored(SourceLocation At, int Length, string Entity, IReadOnlyList<string> Identity, IReadOnlyList<(string Field, BoundExpr Value)> Fields, Site Site);

    private static IEnumerable<Diagnostic> RowDiagnostics(
        BoundVerifyRow row, BoundFunctionDecl? subject, BoundModule hir, Docs.DocHiddenSource? hidden)
    {
        var analysis = hir.Analysis;
        var expected = row.Expectation;
        var found = new List<(Ignored Ignored, BoundExpr? Root)>();
        if (expected.Equality is { } equality)
            foreach (var ignored in Walk(equality, new Site("result", [], true), analysis))
                found.Add((ignored, equality));
        foreach (var item in expected.PatternItems ?? [])
        {
            if (item.Field is { } field)
                foreach (var ignored in Walk(field.Value, new Site("result", field.Path, true), analysis))
                    found.Add((ignored, null));
            else if (item.Predicate is { } predicate)
                foreach (var nested in HirWalk.DescendantsAndSelf(predicate).OfType<BoundBinary>())
                    if (nested is { Operator: "==", Synthesized: false } && SyntaxView.Of(nested.Syntax) is FieldExpectationSyntax { Path: { } path } written
                        && written.Value is not null)
                        foreach (var ignored in Walk(nested.Right, new Site("result", NestedPath(nested.Syntax, path), true), analysis))
                            found.Add((ignored, null));
        }
        foreach (var emitted in expected.Emits ?? [])
            foreach (var ignored in Payload(emitted, "event", analysis))
                found.Add((ignored, null));
        if (expected.Rejects is { } rejects)
            foreach (var ignored in Payload(rejects, "rejection", analysis))
                found.Add((ignored, null));

        foreach (var (ignored, root) in found)
        {
            var value = ignored.Fields[0].Value;
            var written = hidden?.Spell(hir.Syntax, value) ?? SyntaxSpelling.Spell(value.Syntax);
            yield return Report(ignored, written, row, root, subject, analysis);
        }
    }

    /// <summary>The path of a nested item <c>Line: { Invoice: … }</c>: the paths of the items that enclose it, then
    /// its own.</summary>
    private static ImmutableArray<string> NestedPath(SyntaxNode item, IReadOnlyList<string> own)
    {
        var path = new List<string>(own);
        for (var node = item.Parent; node is not null; node = node.Parent)
            if (SyntaxView.Of(node) is FieldExpectationSyntax { Path: { } outer })
                path.InsertRange(0, outer);
        return [.. path];
    }

    /// <summary>The fields an event or a rejection payload writes: its own fields and its <c>is { … }</c> items are
    /// compared as the payload names them, and each value is walked for the entities it writes.</summary>
    private static IEnumerable<Ignored> Payload(BoundExpr head, string kind, ModuleAnalysis analysis)
    {
        switch (HirBinder.Unwrap(head))
        {
            case BoundRecord record when !IsEntity(record.Type, analysis, out _):
            {
                var site = new Site(kind, [], true, record.Written.Spelling);
                foreach (var field in record.Fields.Concat(record.Items.Select(item => item.Field).OfType<BoundFieldInit>()))
                    foreach (var ignored in Walk(field.Value, site.Into(string.Join(".", field.Path)), analysis))
                        yield return ignored;
                break;
            }
            case BoundCall { Target: BoundVariantSymbol variant } call:
            {
                var site = new Site(kind, [], true, SyntaxSpelling.Spell(call.Callee.Syntax));
                var declared = analysis.VariantDomainOf(variant.Owner, analysis.VariantInjectionScope())?.PayloadOf(variant.Name);
                for (var i = 0; i < call.Arguments.Length; i++)
                    foreach (var ignored in Walk(
                        call.Arguments[i], declared is not null && i < declared.Count ? site.Into(declared[i].Name) : site.Contained(), analysis))
                        yield return ignored;
                break;
            }
            default:
                foreach (var ignored in Walk(head, new Site(kind, [], false), analysis))
                    yield return ignored;
                break;
        }
    }

    /// <summary>The entity fields that <paramref name="value"/> writes and its comparison ignores. The walk follows the
    /// value the row compares: each result of a <c>?:</c>, a <c>match</c>, a <c>table</c> or a block, and the base of a
    /// <c>with</c>. A condition, a guard or a call argument is not compared, so the walk does not enter it.
    /// <paramref name="overwritten"/> holds the paths that an enclosing <c>with</c> sets, which the base does not
    /// decide.</summary>
    private static IEnumerable<Ignored> Walk(BoundExpr value, Site site, ModuleAnalysis analysis, HashSet<string>? overwritten = null)
    {
        overwritten ??= NoPaths;
        switch (HirBinder.Unwrap(value))
        {
            case BoundRecord record:
            {
                var written = record.Fields.Where(field => field.Path.Length > 0 && !overwritten.Contains(string.Join(".", field.Path))).ToList();
                if (IsEntity(record.Type, analysis, out var entity))
                {
                    var identity = EntityIdentityAnalyzer.IdentityFieldsOf(entity);
                    var ignoredFields = written.Where(field => !identity.Contains(field.Path[0], StringComparer.Ordinal)).ToList();
                    if (ignoredFields.Count > 0)
                        yield return new Ignored(
                            ignoredFields[0].Location, ignoredFields[0].Syntax.Span.Length, entity.Name ?? "", identity,
                            [.. ignoredFields.Select(field => (string.Join(".", field.Path), field.Value))],
                            site);
                    // An identity field compares by its own equality, which may again be an entity's.
                    written = [.. written.Where(field => field.Path.Length == 1 && identity.Contains(field.Path[0], StringComparer.Ordinal))];
                }
                // A pattern does not name a field of a case, so a case written as a record contains its fields.
                var fieldSite = record.Type is { } type && analysis.ResolvedDeclarationOf(type)?.Declaration is UnionDeclarationSyntax
                    ? site.Contained()
                    : site;
                foreach (var field in written)
                {
                    var path = string.Join(".", field.Path);
                    foreach (var inner in Walk(field.Value, fieldSite.Into(path), analysis, Below(overwritten, path)))
                        yield return inner;
                }
                break;
            }
            case BoundWith with:
            {
                var updates = with.Updates.Select(HirBinder.Unwrap).OfType<BoundFieldInit>()
                    .Where(update => !overwritten.Contains(string.Join(".", update.Path))).ToList();
                foreach (var update in updates)
                {
                    var path = string.Join(".", update.Path);
                    if (IgnoredPath(with.Type, update.Path, analysis) is { } owner)
                        yield return new Ignored(
                            update.Location, update.Syntax.Span.Length, owner.Name ?? "", EntityIdentityAnalyzer.IdentityFieldsOf(owner),
                            [(path, update.Value)], site);
                    else
                        foreach (var inner in Walk(update.Value, site.Into(path), analysis, Below(overwritten, path)))
                            yield return inner;
                }
                var set = new HashSet<string>(overwritten, StringComparer.Ordinal);
                foreach (var update in updates)
                    set.Add(string.Join(".", update.Path));
                foreach (var inner in Walk(with.Base, site, analysis, set))
                    yield return inner;
                break;
            }
            case BoundConditional conditional:
                foreach (var inner in Walk(conditional.Then, site, analysis, overwritten).Concat(Walk(conditional.Else, site, analysis, overwritten)))
                    yield return inner;
                break;
            case BoundMatch match:
                foreach (var arm in match.Arms)
                    foreach (var inner in Walk(arm.Body, site, analysis, overwritten))
                        yield return inner;
                break;
            case BoundBlock { Result: { } result }:
                foreach (var inner in Walk(result, site, analysis, overwritten))
                    yield return inner;
                break;
            case BoundTable table:
                foreach (var tableRow in table.Rows)
                    foreach (var inner in Walk(tableRow.Result, site, analysis, overwritten))
                        yield return inner;
                break;
            case BoundList list:
                foreach (var element in list.Elements)
                    foreach (var inner in Walk(element, site.Contained(), analysis))
                        yield return inner;
                break;
            case BoundMap map:
                foreach (var entry in map.Entries)
                    foreach (var inner in Walk(entry.Value, site.Contained(), analysis))
                        yield return inner;
                break;
            case BoundSome some:
                foreach (var inner in Walk(some.Value, site.Contained(), analysis))
                    yield return inner;
                break;
            case BoundCall { Target: BoundVariantSymbol } call:
                foreach (var argument in call.Arguments)
                    foreach (var inner in Walk(argument, site.Contained(), analysis))
                        yield return inner;
                break;
        }
    }

    private static readonly HashSet<string> NoPaths = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>The overwritten paths below the field at <paramref name="path"/>, relative to that field.</summary>
    private static HashSet<string> Below(HashSet<string> overwritten, string path)
    {
        if (overwritten.Count == 0)
            return overwritten;
        var prefix = path + ".";
        return new HashSet<string>(overwritten.Where(p => p.StartsWith(prefix, StringComparison.Ordinal)).Select(p => p.Substring(prefix.Length)), StringComparer.Ordinal);
    }

    /// <summary>The entity that a <c>with</c> path passes at a field outside its identity, or null when every entity on
    /// the path is entered through an identity field.</summary>
    private static EntityDeclarationSyntax? IgnoredPath(BoundType? type, ImmutableArray<string> path, ModuleAnalysis analysis)
    {
        foreach (var field in path)
        {
            if (type is null)
                return null;
            if (IsEntity(type, analysis, out var entity)
                && !EntityIdentityAnalyzer.IdentityFieldsOf(entity).Contains(field, StringComparer.Ordinal))
                return entity;
            type = analysis.MemberTypeOf(type, field);
        }
        return null;
    }

    private static bool IsEntity(BoundType? type, ModuleAnalysis analysis, out EntityDeclarationSyntax entity)
    {
        entity = null!;
        if (type is null || analysis.ResolvedDeclarationOf(type)?.Declaration is not EntityDeclarationSyntax found)
            return false;
        entity = found;
        return true;
    }

    private static Diagnostic Report(
        Ignored ignored, string written, BoundVerifyRow row, BoundExpr? root, BoundFunctionDecl? subject, ModuleAnalysis analysis)
    {
        var names = ignored.Fields.Select(field => $"`{field.Field}`").ToList();
        var listed = names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];
        var identity = string.Join(", ", ignored.Identity.Select(field => $"`{field}`"));
        var site = ignored.Site;
        var first = ignored.Fields[0].Field;
        var byIdentity = $"name an example of `{ignored.Entity}` to compare by identity alone";
        string help;
        if (site is { Payload: true, Reachable: true, Case: { } expectedCase })
            help = $"check the field in the payload's braces, as in `{expectedCase} {{ {string.Join(".", site.Path.Append(first))}: {written} }}`; "
                + $"check only {identity} there, or {byIdentity}";
        else if (site.Reachable)
            help = $"check the field with a pattern, as in `is {{ {string.Join(".", site.Path.Append(first))}: {written} }}`; "
                + $"check only {identity} in the pattern, or {byIdentity}";
        else
            help = "a pattern does not reach into a list, a map, an `Option` or a case; write a predicate in `is { … }` "
                + $"that reads the field through `it(…)`, or {byIdentity}";
        return new Diagnostic(
            DiagnosticCodes.IgnoredEntityField,
            $"`{ignored.Entity}` compares by its identity {identity}, so this expectation does not check {listed}",
            DiagnosticSeverity.Error,
            ignored.At)
        {
            Length = ignored.Length,
            Label = "not compared",
            Help = help,
            Fix = root is not null && subject is not null ? PatternFix(row, root, subject, analysis) : null,
        };
    }

    /// <summary>The opt-in rewrite of <c>== E { … }</c> into <c>is { … }</c> with the same fields, values and order.
    /// It applies only where the pattern checks at least what the comparison checks: a <c>==</c> row whose expected
    /// value is a construction of the function's own result type that writes every identity field.</summary>
    private static SourceFix? PatternFix(BoundVerifyRow row, BoundExpr root, BoundFunctionDecl subject, ModuleAnalysis analysis)
    {
        if (row.Expectation is not { Comparison: "==", WrittenSyntax: { Kind: SyntaxKind.EqualsExpectation } written }
            || HirBinder.Unwrap(root) is not BoundRecord { Bare: false } record
            || SyntaxView.Of(record.Syntax) is not ConstructExpressionSyntax construct
            || !IsEntity(record.Type, analysis, out var entity)
            || subject.SuccessType.Type is not { } result
            || record.Type is null
            || !ModuleAnalysis.SameType(result, record.Type))
            return null;
        var identity = EntityIdentityAnalyzer.IdentityFieldsOf(entity);
        var fields = new HashSet<string>(record.Fields.Where(field => field.Path.Length == 1).Select(field => field.Path[0]), StringComparer.Ordinal);
        if (!identity.All(fields.Contains)
            || written.Node.FirstToken() is not { Kind: TokenKind.EqualEqual } equals
            || construct.Node.DescendantTokens().FirstOrDefault(token => token.Kind == TokenKind.LBrace) is not { } open)
            return null;
        var tree = written.Node.Tree;
        return new SourceFix(
            "Check the written fields with `is { … }`",
            [new SourceChange(tree.GetLocation(equals.Span.Start), tree.GetLocation(open.Span.Start), "is ")],
            OptIn: true);
    }
}
