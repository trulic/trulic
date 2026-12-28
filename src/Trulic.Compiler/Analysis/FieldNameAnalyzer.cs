using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Parsing;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

internal static class FieldNameAnalyzer
{
    public static IEnumerable<Diagnostic> Analyze(BoundModule hir)
    {
        var analysis = hir.Analysis;
        foreach (var list in Lists(hir))
        {
            if (list.Repeats)
                foreach (var repeat in Repeats(list))
                    yield return repeat;
            foreach (var name in list.Names)
            {
                if (list.Builds && name.Path.Count > 1)
                {
                    if (PathInBuild(list, name, hir) is { } path)
                        yield return path;
                }
                else if (name.Owner is { } owner && Unknown(name, owner, list.Reads, analysis) is { } unknown)
                    yield return unknown;
            }
        }
    }

    private sealed record FieldList(
        string Where, IReadOnlyList<Written> Names, bool Paths, bool Reads = false,
        bool Builds = false, IReadOnlyList<BoundField>? Heads = null, BoundType? Case = null, bool Repeats = true);

    private sealed record Written(SourceLocation Location, IReadOnlyList<Segment> Path, Owner? Owner, bool Condition = false);

    private sealed record Segment(string Name, BoundExpr? Index, SourceLocation? Location = null);

    private sealed record Owner(BoundType? Type, string? Name = null, IReadOnlyList<string>? Fields = null);

    private static IEnumerable<FieldList> Lists(BoundModule hir)
    {
        var analysis = hir.Analysis;
        var typed = hir.Facts;
        var visited = new HashSet<BoundNode>(ByBoundReference.Instance);
        var expectations = new HashSet<BoundNode>(ByBoundReference.Instance);

        IEnumerable<FieldList> ExpressionLists(BoundNode node)
        {
            if (!visited.Add(node)) yield break;
            switch (node)
            {
                case BoundRecordPattern pattern when SyntaxView.Of(pattern.Syntax) is FieldAssignmentSyntax:
                    break;
                case BoundRecordPattern pattern:
                    IReadOnlyList<FieldAssignmentSyntax>? written = SyntaxView.Of(pattern.Syntax) switch
                    {
                        RecordPatternSyntax recordPattern => recordPattern.Fields,
                        ConstructExpressionSyntax construct => construct.Assignments,
                        BoundCasePatternSyntax { Fields: { } boundFields } => boundFields,
                        _ => null,
                    };
                    IReadOnlyList<Written> patternNames = written is not null
                        ? [.. written.Where(a => !a.IsMapEntry)
                            .Select(a => new Written(a.Location, [.. a.Path.Select(name => new Segment(name, null))], null))]
                        : [.. pattern.Fields
                            .Select(f => new Written(f.Location, [.. f.Path.Select(name => new Segment(name, null))], null))];
                    yield return new FieldList("this pattern", patternNames, Paths: true, Reads: true);
                    break;
                case BoundRecord construct:
                    var record = RecordOf(construct, analysis);
                    var expected = expectations.Contains(construct);
                    var payload = expected || record is not null ? null : PayloadCaseOf(construct, analysis);
                    yield return new FieldList(
                        expected ? "this expectation" : "this construction",
                        [.. construct.Fields.Where(a => !a.IsMapEntry)
                            .Select(a => Name(a, record is null ? null : new Owner(record)))],
                        Paths: true, Reads: expected, Builds: (record is not null || payload is not null) && !expected,
                        Case: payload);
                    break;
                case BoundWith with:
                    var copied = HirBinder.Unwrap(with.Base).Type is { } baseType ? new Owner(baseType) : null;
                    yield return new FieldList(
                        "this `with`",
                        [.. with.Updates.Select(u => Name(u, copied)).OfType<Written>()],
                        Paths: true);
                    break;
            }
            foreach (var child in WalkChildren(node))
                foreach (var list in ExpressionLists(child))
                    yield return list;
        }

        foreach (var declaration in hir.TargetDeclarations)
        {
            if (declaration is BoundRecordDecl record)
                foreach (var example in record.Examples)
                    yield return new FieldList(
                        $"example '{example.Name}'", [.. example.Fields.Select(a => Name(a, null))], Paths: true,
                        Builds: true, Heads: record.Fields);
            var (fields, transitions) = declaration switch
            {
                BoundRecordDecl owner => (owner.Fields, owner.Transitions),
                BoundUnionDecl union => (ImmutableArray<BoundField>.Empty, union.Transitions),
                _ => (ImmutableArray<BoundField>.Empty, null),
            };
            if (transitions is not null)
            {
                if (transitions.InitRecord is { IsDefaultOrEmpty: false } seed)
                    yield return new FieldList(
                        "the `init` of this `transitions` block", [.. seed.Select(a => Name(a, null))], Paths: true,
                        Builds: true, Heads: fields);
                var entries = transitions.Entries.Concat(transitions.Handles.SelectMany(group => group.Facts));
                foreach (var entry in entries)
                {
                    foreach (var arrow in ArrowsAndClauses(entry))
                        yield return new FieldList(
                            $"the `with` of '{entry.Name}'",
                            [.. arrow.Updates.Select(update => Name(update, FieldOwner(update, typed)))],
                            Paths: true);
                }
            }
            foreach (var row in declaration.VerificationRows())
            {
                foreach (var item in row.Expectation.ExpectedItems)
                    if (ComparedReads(item, typed) is { Count: > 0 } reads)
                        yield return new FieldList("this `is { … }`", reads, Paths: false, Reads: true, Repeats: false);
                if (row.Expectation.PatternItems is { IsDefaultOrEmpty: false } items)
                    yield return new FieldList(
                        "this `is { … }`", [.. items.Select(item => Expectation(item, typed)).OfType<Written>()],
                        Paths: false, Reads: true);
                foreach (var payload in row.Expectation.ExpectedPayloads)
                    yield return new FieldList(
                        $"this `{payload.Written.Spelling} {{ … }}`",
                        [.. payload.Items.Select(item => Expectation(item, typed)).OfType<Written>()],
                        Paths: false, Reads: true);
                if (row.Expectation.Rejects is { } rejected)
                    expectations.Add(HirBinder.Unwrap(rejected));
                if (row.Expectation.Emits is { IsDefaultOrEmpty: false } emits)
                    foreach (var emitted in emits)
                        expectations.Add(HirBinder.Unwrap(emitted));
            }
        }
        foreach (var (tag, _) in hir.TagApplications())
            yield return TagList(tag, hir);

        foreach (var declaration in hir.TargetDeclarations)
        {
            if (declaration is BoundProjectionDecl or BoundUnknownDecl)
                continue;
            foreach (var list in ExpressionLists(declaration))
                yield return list;
        }
    }

    private static IEnumerable<BoundTransitionArrow> ArrowsAndClauses(BoundTransitionEntry entry)
    {
        foreach (var arrow in entry.Arrows)
            yield return arrow;
        if (entry.Clauses is { } clauses)
            yield return clauses;
    }

    private static IEnumerable<BoundNode> WalkChildren(BoundNode node)
    {
        if (node is BoundTransitionArrow arrow)
        {
            foreach (var source in arrow.SourcePatterns) yield return source;
            if (arrow.Guard is not null) yield return arrow.Guard;
            if (!arrow.Inherited && arrow.Target is not null) yield return arrow.Target;
            foreach (var check in arrow.Checks) yield return check;
            foreach (var update in arrow.Updates) yield return update;
            foreach (var value in arrow.Events) yield return value;
            yield break;
        }
        foreach (var child in HirWalk.Children(node))
            yield return child;
    }

    private static Owner? FieldOwner(BoundFieldInit field, BoundFacts typed) =>
        typed.TryGetFieldOwner(field.Syntax, out var owner) && owner is not null
            ? new Owner(owner)
            : null;

    private static BoundType? RecordOf(BoundRecord construct, ModuleAnalysis analysis) =>
        (construct.Bare ? construct.Type : construct.Written.Type ?? analysis.ConstructType(construct.Written.WrittenType)) is var type
        && analysis.IsRecord(type)
            ? type
            : null;

    /// <summary>The union case <paramref name="construct"/> builds, or null when it builds a record.</summary>
    internal static BoundType? PayloadCaseOf(BoundRecord construct, ModuleAnalysis analysis)
    {
        if (HirBinder.CaseOwner(construct, construct.Written.Type, analysis) is not { } owner)
            return null;
        var scope = analysis.VariantInjectionScope();
        if (analysis.ResolveBaseType(owner)?.Base is not { } resolved
            || analysis.DeclarationOf(resolved) is null
            || analysis.VariantDomainOf(resolved, scope) is not { } domain
            || domain.Variant(RejectionForms.LastSegment(construct.Written.Head)) is not { } variant
            || variant.TypeCase is not null)
            return null;
        return analysis.CaseTypeOf(resolved, variant.Name, scope) is { Identity: BoundTypeIdentity.Case } @case
            ? @case
            : null;
    }

    private static Written Name(BoundFieldInit field, Owner? owner) =>
        new(field.Location, [.. field.Path.Select((name, i) => new Segment(name, null, field.WrittenPartSpan(i)?.Start))], owner);

    private static Written? Name(BoundExpr assignment, Owner? owner) => HirBinder.Unwrap(assignment) switch
    {
        BoundFieldInit field => Name(field, owner),
        BoundIndexedFieldUpdate indexed => new Written(
            indexed.Location, [.. indexed.Segments.Select(segment => new Segment(segment.Field, segment.Index))], owner),
        _ => null,
    };

    private static Written? Expectation(BoundExpectationItem item, BoundFacts typed)
    {
        if (item.Field is { } field)
            return Name(field, FieldOwner(field, typed));
        return item.BoundPath is { IsDefaultOrEmpty: false } path
            ? new Written(item.Location, [.. path.Select(name => new Segment(name, null))], null, Condition: true)
            : null;
    }

    /// <summary>The path of each comparison in an item such as <c>X: &gt; 0</c>, read from the
    /// value the row expects.</summary>
    private static List<Written> ComparedReads(BoundExpectationItem item, BoundFacts typed) =>
        item.Predicate is { } predicate && typed.TryGetFieldOwner(item.Syntax, out var owner) && owner is not null
            ? [.. HirWalk.DescendantsAndSelf(predicate).OfType<BoundExpr>()
                .Where(read => read.Synthesized)
                .Select(read => (read.Location, Path: read switch
                {
                    BoundPath path => (IReadOnlyList<string>)path.Parts,
                    BoundFieldReference field => [field.Name],
                    _ => [],
                }))
                .Where(read => read.Path.Count > 0)
                .GroupBy(read => string.Join(".", read.Path), StringComparer.Ordinal)
                .Select(reads => new Written(
                    reads.First().Location, [.. reads.First().Path.Select(name => new Segment(name, null))], new Owner(owner)))]
            : [];

    private static FieldList TagList(BoundTag tag, BoundModule hir)
    {
        var declared = hir.ResolveTag(tag.Name) is (_, var declaration)
            ? new Owner(null, $"@{tag.Name}", [.. declaration.Fields.Select(f => f.Name)])
            : null;
        return new FieldList($"the tag '@{tag.Name}'", [.. tag.Arguments.Select(a => Name(a, declared))],
            Paths: true, Builds: true);
    }

    private static IEnumerable<Diagnostic> Repeats(FieldList list)
    {
        // A path in a list that builds is refused on its own (PathInBuild).
        bool Judged(Written name) => !list.Builds || name.Path.Count == 1;
        for (var i = 1; i < list.Names.Count; i++)
        {
            var later = list.Names[i];
            if (!Judged(later)) continue;
            for (var j = 0; j < i; j++)
            {
                var earlier = list.Names[j];
                if (!Judged(earlier)) continue;
                if (Overlap(earlier.Path, later.Path) is not { } overlap || (!list.Paths && overlap.Outer != overlap.Inner))
                    continue;
                yield return Repeat(list, earlier, later, overlap.Outer, overlap.Inner);
                break;
            }
        }
    }

    private static Diagnostic Repeat(
        FieldList list, Written earlier, Written later, IReadOnlyList<Segment> outer, IReadOnlyList<Segment> inner)
    {
        var first = $"line {earlier.Location.Line}, column {earlier.Location.Column}";
        var whole = Spelled(outer);
        var verb = list.Reads ? "names" : "sets";
        var message = outer == inner
            ? $"{Capitalized(list.Where)} {verb} '{whole}' twice; the first is at {first}."
            : $"{Capitalized(list.Where)} {verb} '{whole}' twice, whole and through '{Spelled(inner)}'; the first is at {first}.";
        var help = earlier.Condition && later.Condition
            ? $"state one condition for '{whole}': join the two with `&&`, as in `{whole}: > 0 && < 10`"
            : outer == inner
                ? $"{(list.Reads ? "name" : "set")} '{whole}' once"
                : list.Reads
                    ? $"name '{whole}' whole once, or name only its fields"
                    : $"set '{whole}' whole once, or set only its fields";
        return new Diagnostic(DiagnosticCodes.DuplicateFieldName, message, DiagnosticSeverity.Error, later.Location)
        {
            Help = help,
        };
    }

    private static (IReadOnlyList<Segment> Outer, IReadOnlyList<Segment> Inner)? Overlap(
        IReadOnlyList<Segment> a, IReadOnlyList<Segment> b)
    {
        var (shorter, longer) = a.Count <= b.Count ? (a, b) : (b, a);
        for (var i = 0; i < shorter.Count; i++)
        {
            if (!string.Equals(shorter[i].Name, longer[i].Name, StringComparison.Ordinal))
                return null;
            if (SameIndex(shorter[i].Index, longer[i].Index))
                continue;
            if (i < shorter.Count - 1)
                return null;
            if (shorter[i].Index is null)
                return (shorter, longer);
            if (longer[i].Index is null && shorter.Count == longer.Count)
                return (longer, shorter);
            return null;
        }
        return shorter.Count == longer.Count ? (a, a) : (shorter, longer);
    }

    internal static bool SameIndex(BoundExpr? a, BoundExpr? b) =>
        (a is null ? null : HirBinder.Unwrap(a), b is null ? null : HirBinder.Unwrap(b)) switch
        {
            (null, null) => true,
            (BoundLiteral x, BoundLiteral y) => x.Kind == y.Kind && x.Value == y.Value,
            (BoundFieldReference { WrittenWithSelf: true, SelfObject: null } x, BoundFieldReference { WrittenWithSelf: true, SelfObject: null } y) =>
                x.Name == y.Name,
            (BoundFieldReference { WrittenWithSelf: true, SelfObject: not null } x, BoundFieldReference { WrittenWithSelf: true, SelfObject: not null } y) =>
                x.Name == y.Name,
            (BoundReference x, BoundReference y) when x is not BoundFieldReference { WrittenWithSelf: true } && y is not BoundFieldReference { WrittenWithSelf: true } =>
                x.Name == y.Name,
            (BoundPath x, BoundPath y) =>
                (SyntaxView.Of(x.Syntax) is not QualifiedNameExpressionSyntax qx || qx.HeadTypeArguments.Count == 0)
                && (SyntaxView.Of(y.Syntax) is not QualifiedNameExpressionSyntax qy || qy.HeadTypeArguments.Count == 0)
                && x.Parts.SequenceEqual(y.Parts, StringComparer.Ordinal),
            (BoundMemberAccess x, BoundMemberAccess y) => x.Member == y.Member && SameIndex(x.Object, y.Object),
            (BoundUnary x, BoundUnary y) => x.Operator == y.Operator && SameIndex(x.Operand, y.Operand),
            (BoundBinary x, BoundBinary y) => x.Operator == y.Operator && SameIndex(x.Left, y.Left) && SameIndex(x.Right, y.Right),
            (BoundIndex x, BoundIndex y) => SameIndex(x.Collection, y.Collection) && SameIndex(x.Index, y.Index),
            _ => false,
        };

    internal static bool SameIndex(SyntaxNode? a, SyntaxNode? b) =>
        SameIndex(SyntaxView.Of(a), SyntaxView.Of(b));

    internal static bool SameIndex(SyntaxView? a, SyntaxView? b) =>
        (UnwrapParens(a), UnwrapParens(b)) switch
        {
            (null, null) => true,
            (LiteralExpressionSyntax x, LiteralExpressionSyntax y) => x.LiteralKind == y.LiteralKind && x.RawValue == y.RawValue,
            (NameExpressionSyntax x, NameExpressionSyntax y) => x.Name == y.Name,
            (QualifiedNameExpressionSyntax x, QualifiedNameExpressionSyntax y) =>
                x.HeadTypeArguments.Count == 0 && y.HeadTypeArguments.Count == 0
                && x.Parts.SequenceEqual(y.Parts, StringComparer.Ordinal),
            (MemberAccessExpressionSyntax x, MemberAccessExpressionSyntax y) =>
                x.MemberName == y.MemberName && SameIndex(x.Object, y.Object),
            (UnaryExpressionSyntax x, UnaryExpressionSyntax y) =>
                x.Operator == y.Operator && SameIndex(x.Operand, y.Operand),
            (BinaryExpressionSyntax x, BinaryExpressionSyntax y) =>
                x.Operator == y.Operator && SameIndex(x.Left, y.Left) && SameIndex(x.Right, y.Right),
            (IndexExpressionSyntax x, IndexExpressionSyntax y) =>
                SameIndex(x.Collection, y.Collection) && SameIndex(x.Index, y.Index),
            _ => false,
        };

    private static SyntaxView? UnwrapParens(SyntaxView? view)
    {
        while (view is ParenthesizedExpressionSyntax { Expression: { } inner })
            view = inner;
        return view;
    }

    private static string Spelled(IEnumerable<Segment> path) =>
        string.Join(".", path.Select(segment => segment.Index is null
            ? segment.Name
            : $"{segment.Name}[{segment.Index.Spelling}]"));

    private static string Capitalized(string text) => char.ToUpperInvariant(text[0]) + text[1..];

    private static Diagnostic? PathInBuild(FieldList list, Written name, BoundModule hir)
    {
        var analysis = hir.Analysis;
        if (name.Owner is { } owner && Unknown(name, owner, reads: false, analysis, headOnly: true) is { } unknown)
            return unknown;
        var path = name.Path.Select(segment => segment.Name).ToList();
        var declared = list.Heads?.FirstOrDefault(field => string.Equals(field.Name, path[0], StringComparison.Ordinal));
        var payloadHead = list.Case is { } payload
            && FieldsOf(payload, analysis)?.Contains(path[0], StringComparer.Ordinal) == true;
        if (name.Owner is null && declared is null && !payloadHead)
            return null;
        // The short form `H: { … }` builds a record; a head of another type is set whole as its value.
        var head = name.Owner is { Type: { } record }
            ? analysis.MemberTypeOf(record, path[0])
            : payloadHead
                ? analysis.MemberTypeOf(list.Case!, path[0])
                : declared is null ? null : declared.Type.Type ?? hir.BindWritten(declared.Type);
        var shortForm = "…";
        for (var i = path.Count - 1; i > 0; i--)
            shortForm = $"{{ {path[i]}: {shortForm} }}";
        return new Diagnostic(
            DiagnosticCodes.InvalidFieldAccess,
            $"{Capitalized(list.Where)} sets '{string.Join(".", path)}', a path; it builds the record, so it sets each field whole.",
            DiagnosticSeverity.Error,
            name.Location)
        {
            Help = name.Owner?.Fields is not null
                ? $"a tag argument names one of the tag's fields; write '{path[0]}: …'"
                : analysis.IsRecord(head)
                    ? $"write '{path[0]}: {shortForm}' (the short form sets '{path[0]}' whole); only a `with` sets a field through a path"
                    : $"set '{path[0]}' whole: write '{path[0]}: …'",
        };
    }

    private static Diagnostic? Unknown(Written name, Owner owner, bool reads, ModuleAnalysis analysis, bool headOnly = false)
    {
        var type = owner.Type;
        for (var i = 0; i < (headOnly ? 1 : name.Path.Count); i++)
        {
            var segment = name.Path[i];
            (string? ownerName, IReadOnlyList<string>? fields) = i == 0 && owner.Fields is { } tagFields
                ? ((string?)owner.Name!, (IReadOnlyList<string>?)tagFields)
                : type is not null && FieldsOf(type, analysis) is { } declared
                    ? ((string?)type.Name.Format(), (IReadOnlyList<string>?)declared)
                    : ((string?)null, (IReadOnlyList<string>?)null);
            if (!reads && i > 0 && type is not null
                && analysis.ResolveBaseType(type) is { } viewed && analysis.DeclarationOf(viewed.Base)?.Declaration is TraitDeclarationSyntax)
                return NoFieldToSet(name, i, type, $"the fields of the trait '{type.Name.Format()}' can only be read");
            if (fields is null)
            {
                // An `is { … }` reads `Text` on every value (#1249).
                if (reads && IntrinsicMemberCalls.UniversalProjection(segment.Name)) return null;
                if (reads && type is not null && WholeCases(type, analysis) is { } cases)
                {
                    // An alias over one reads its base through `Value` (§3.3.1).
                    if (HirReader.AliasValue(type, segment.Name, analysis) is not { } held)
                        return NoCaseMember(name, i, type, cases);
                    type = segment.Index is null ? held : ItemOf(held, analysis);
                    continue;
                }
                if (!reads && i > 0 && type is not null && WholeCases(type, analysis) is not null)
                    return NoFieldToSet(name, i, type, $"a '{type.Name.Format()}' value is one of its cases");
                if (BuiltInOf(type, analysis) is not { } builtIn || i == 0 && !reads) return null;
                if (reads && ScalarMemberPatterns.MemberTypeOf(type!, segment.Name, name.Location, analysis) is { } member)
                {
                    type = segment.Index is null ? member : ItemOf(member, analysis);
                    continue;
                }
                return NoMember(name, i, type!, builtIn, reads, analysis);
            }
            if (!fields.Contains(segment.Name, StringComparer.Ordinal))
            {
                var record = (i > 0 || owner.Fields is null) && type is not null && analysis.UnionOfCase(type) is null;
                if (reads && !record && IntrinsicMemberCalls.UniversalProjection(segment.Name))
                    return null;
                var closest = Suggestions.ClosestKeyword(segment.Name, fields);
                var list = fields.Count == 0 ? "no fields" : string.Join(", ", fields.Select(f => $"`{f}`"));
                return new Diagnostic(
                    DiagnosticCodes.InvalidFieldAccess,
                    $"Field '{segment.Name}' does not exist on '{ownerName}'.",
                    DiagnosticSeverity.Error,
                    name.Location)
                {
                    Help = i == 0 && segment.Name == "self" && name.Path.Count > 1
                        ? $"a list of fields names the field itself: write `{Spelled(name.Path.Skip(1))}: …` without `self.`"
                        : closest is null
                            ? $"'{ownerName}' declares {list}"
                            : $"did you mean `{closest}`? '{ownerName}' declares {list}",
                };
            }
            if (type is null) return null;
            type = analysis.MemberTypeOf(type, segment.Name);
            if (segment.Index is null || type is null) continue;
            var item = ItemOf(type, analysis);
            if (item is null && !reads) return NoItemToSet(name, i, type);
            type = item;
        }
        return null;
    }

    private static IReadOnlyList<VariantCase>? WholeCases(BoundType type, ModuleAnalysis analysis) =>
        analysis.UnionOfCase(type) is null && analysis.ResolveBaseType(type) is { } resolved
            ? analysis.DeclarationOf(resolved.Base)?.Declaration switch
            {
                UnionDeclarationSyntax union => UnionCases.Of(union),
                ErrorDeclarationSyntax error => [.. error.Variants.Select(VariantCase.Of)],
                EnumDeclarationSyntax e => [.. e.Members.Select(VariantCase.OfEnumMember)],
                _ => null,
            }
            : null;

    private static Diagnostic NoCaseMember(Written name, int at, BoundType type, IReadOnlyList<VariantCase> cases)
    {
        var segment = name.Path[at];
        var owner = type.Name.Format();
        var carriers = cases
            .Where(c => c.Fields.Any(f => string.Equals(f.Name, segment.Name, StringComparison.Ordinal)))
            .Select(c => c.Name)
            .ToList();
        return new Diagnostic(
            DiagnosticCodes.InvalidFieldAccess,
            $"'{owner}' has no member '{segment.Name}'.",
            DiagnosticSeverity.Error,
            name.Location)
        {
            Help = carriers.Count == 0
                ? $"a '{owner}' value is one of its cases and has no member a path can read; compare it whole, or `match` on its cases"
                : $"`{segment.Name}` belongs to the case {string.Join(" and ", carriers.Select(c => $"`{c}`"))}, not to every '{owner}': compare the value whole, `== {owner}.{carriers[0]}(…)`",
        };
    }

    private static BoundType? ItemOf(BoundType? collection, ModuleAnalysis analysis) =>
        collection is null ? null : analysis.ResolveBaseType(collection)?.Base switch
        {
            { Identity: BoundTypeIdentity.BuiltIn { Name: "List" }, TypeArguments.Count: 1 } list => list.TypeArguments[0],
            { Identity: BoundTypeIdentity.BuiltIn { Name: "Map" }, TypeArguments.Count: 2 } map => map.TypeArguments[1],
            _ => null,
        };

    private static BoundType? BuiltInOf(BoundType? type, ModuleAnalysis analysis) =>
        type is not null
        && analysis.ResolveBaseType(type)?.Base is { Identity: BoundTypeIdentity.BuiltIn } builtIn
        && analysis.DeclarationOf(builtIn) is null
            ? builtIn
            : null;

    private static Diagnostic NoMember(
        Written name, int at, BoundType type, BoundType builtIn, bool reads, ModuleAnalysis analysis)
    {
        if (!reads) return NoFieldToSet(name, at, type, "a built-in value has no fields");
        var segment = name.Path[at];
        var owner = type.Name.Format();
        var receiver = ((BoundTypeIdentity.BuiltIn)builtIn.Identity).Name;
        if (segment.Location is { } location
            && MemberSpellings.CollectionReplacement(segment.Name) is { } replacement
            && IntrinsicMemberCalls.ZeroArgument(replacement) && IntrinsicReceivers.Carries(receiver, replacement))
            return MemberSpellings.OldSpelling(segment.Name, location);
        var members = IntrinsicReceivers.MembersOf(receiver)
            .Where(member => ScalarMemberPatterns.MemberTypeOf(type, member, name.Location, analysis) is not null)
            .ToList();
        var closest = Suggestions.ClosestKeyword(segment.Name, members);
        return new Diagnostic(
            DiagnosticCodes.InvalidFieldAccess,
            $"'{owner}' has no member '{segment.Name}'.",
            DiagnosticSeverity.Error,
            name.Location)
        {
            Help = closest is not null
                ? $"did you mean `{closest}`?"
                : members.Count == 0
                    ? $"'{owner}' has no member a path can read; compare it whole"
                    : $"'{owner}' reads {string.Join(", ", members.Select(m => $"`{m}`"))}",
        };
    }

    private static Diagnostic NoFieldToSet(Written name, int at, BoundType type, string reason) =>
        new(DiagnosticCodes.InvalidFieldAccess,
            $"'{type.Name.Format()}' has no field '{name.Path[at].Name}' to set.",
            DiagnosticSeverity.Error,
            name.Location)
        {
            Help = $"{reason}: set it whole, `{Spelled(name.Path.Take(at))}: …`",
        };

    private static Diagnostic NoItemToSet(Written name, int at, BoundType type)
    {
        var field = Spelled([.. name.Path.Take(at), name.Path[at] with { Index = null }]);
        return new(DiagnosticCodes.InvalidFieldAccess,
            $"'{type.Name.Format()}' has no item to set through '{Spelled(name.Path.Take(at + 1))}'.",
            DiagnosticSeverity.Error,
            name.Location)
        {
            Help = $"an index names an item of a `List` or an entry of a `Map`: set the field whole, `{field}: …`",
        };
    }

    private static List<string>? FieldsOf(BoundType type, ModuleAnalysis analysis)
    {
        if (analysis.UnionOfCase(type) is { } union)
            return analysis.VariantDomainOf(union, analysis.VariantInjectionScope())
                ?.PayloadOf(((BoundTypeIdentity.Case)type.Identity).CaseName)
                ?.Select(field => field.Name).ToList();
        return analysis.ResolveBaseType(type) is { } resolved
            ? analysis.DeclarationOf(resolved.Base)?.Declaration switch
            {
                RecordDeclarationSyntax record => [.. record.Fields.Select(field => field.Name).OfType<string>()],
                TraitDeclarationSyntax trait => [.. trait.Fields.Select(field => field.Name).OfType<string>()],
                _ => null,
            }
            : null;
    }

    private sealed class ByBoundReference : IEqualityComparer<BoundNode>
    {
        public static readonly ByBoundReference Instance = new();

        public bool Equals(BoundNode? x, BoundNode? y) => ReferenceEquals(x, y);

        public int GetHashCode(BoundNode obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
