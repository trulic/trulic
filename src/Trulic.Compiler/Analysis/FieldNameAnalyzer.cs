using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax.Parsing;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis;

internal static class FieldNameAnalyzer
{
    public static IEnumerable<Diagnostic> Analyze(ModuleDecl module, SymbolTable table, ModuleAnalysis analysis)
    {
        foreach (var list in Lists(module, table, analysis))
        {
            foreach (var repeat in Repeats(list))
                yield return repeat;
            foreach (var name in list.Names)
            {
                if (list.Builds && name.Path.Count > 1)
                {
                    if (PathInBuild(list, name, analysis) is { } path)
                        yield return path;
                }
                else if (name.Owner is { } owner && Unknown(name, owner, list.Reads, analysis) is { } unknown)
                    yield return unknown;
            }
        }
    }

    private sealed record FieldList(
        string Where, IReadOnlyList<Written> Names, bool Paths, bool Reads = false,
        bool Builds = false, IReadOnlyList<FieldDecl>? Heads = null, BoundType? Case = null);

    private sealed record Written(AstNode Node, IReadOnlyList<Segment> Path, Owner? Owner, bool Condition = false);

    private sealed record Segment(string Name, AstNode? Index);

    private sealed record Owner(BoundType? Type, string? Name = null, IReadOnlyList<string>? Fields = null);

    private static IEnumerable<FieldList> Lists(ModuleDecl module, SymbolTable table, ModuleAnalysis analysis)
    {
        var typed = analysis.Typed;
        var cases = VariantConstructionAnalyzer.PayloadCases.For(analysis);
        var visited = new HashSet<AstNode>(ByReference.Instance);
        var patterns = new HashSet<AstNode>(ByReference.Instance);
        var expectations = new HashSet<AstNode>(ByReference.Instance);

        IEnumerable<FieldList> ExpressionLists(AstNode node, bool inPattern)
        {
            if (!visited.Add(node)) yield break;
            switch (node)
            {
                case ConstructExpr { FromPath: true }:
                    break;
                case ConstructExpr construct:
                    var record = inPattern ? null : RecordOf(construct, typed, analysis);
                    var expected = expectations.Contains(construct);
                    var payload = inPattern || expected || record is not null ? null : cases.Of(construct)?.Case;
                    yield return new FieldList(
                        expected ? "this expectation" : inPattern ? "this pattern" : "this construction",
                        [.. (construct.WrittenAssignments ?? construct.Assignments).Where(a => !a.IsMapEntry)
                            .Select(a => Name(a, record is null ? null : new Owner(record)))],
                        Paths: true, Reads: expected || inPattern, Builds: (record is not null || payload is not null) && !expected,
                        Case: payload);
                    break;
                case WithExpr with:
                    var copied = typed.TypeOf(with.Base) is { } baseType ? new Owner(baseType) : null;
                    yield return new FieldList(
                        "this `with`",
                        [.. with.Assignments.Select(a => Name(a, copied)).OfType<Written>()],
                        Paths: true);
                    break;
            }
            foreach (var pattern in AstWalk.PatternChildren(node))
                patterns.Add(pattern);
            foreach (var child in AstWalk.Children(node))
                foreach (var list in ExpressionLists(child, inPattern || patterns.Contains(child)))
                    yield return list;
        }

        foreach (var declaration in module.Declarations)
        {
            var (fields, examples, transitions, verifyBlocks) = declaration switch
            {
                ShapeDecl shape => (shape.Fields, shape.Examples, shape.Transitions, (IReadOnlyList<VerifyBlock>)[]),
                EntityDecl entity => (entity.Fields, entity.Examples, entity.Transitions, []),
                UnionDecl union => ([], [], union.Transitions, []),
                TypeAliasDecl alias => ([], [], null, alias.VerifyBlocks),
                FunctionDecl function => ([], [], null, function.VerifyBlocks),
                _ => ((IReadOnlyList<FieldDecl>)[], (IReadOnlyList<ExampleBlock>)[], (TransitionsBlock?)null,
                    (IReadOnlyList<VerifyBlock>)[]),
            };
            foreach (var example in examples)
                yield return new FieldList(
                    $"example '{example.Name}'", [.. example.Assignments.Select(a => Name(a, null))], Paths: true,
                    Builds: true, Heads: fields);
            var tags = new List<TagApplication>(declaration switch
            {
                ShapeDecl shape => shape.Tags,
                EntityDecl entity => entity.Tags,
                FunctionDecl function => function.ReturnTags,
                _ => [],
            });
            var payloads = declaration switch
            {
                UnionDecl union => union.Variants.SelectMany(variant => variant.Fields),
                ErrorDecl error => error.Variants.SelectMany(variant => variant.Fields),
                TraitDecl trait => trait.Fields,
                TagDecl tag => tag.Fields,
                _ => [],
            };
            tags.AddRange(fields.Concat(payloads).SelectMany(field => field.Tags));
            var assertions = verifyBlocks.SelectMany(block => block.Assertions);
            if (declaration is FunctionDecl fn)
            {
                assertions = assertions.Concat(fn.ForallBlocks.SelectMany(block => block.Assertions));
                tags.AddRange(fn.Params.SelectMany(parameter => parameter.Tags));
            }
            if (transitions is not null)
            {
                if (transitions.InitRecord is { } seed)
                    yield return new FieldList(
                        "the `init` of this `transitions` block", [.. seed.Select(a => Name(a, null))], Paths: true,
                        Builds: true, Heads: fields);
                var entries = transitions.Entries.Concat(transitions.Handles.SelectMany(group => group.Facts));
                foreach (var entry in entries)
                {
                    tags.AddRange(entry.Params.SelectMany(parameter => parameter.Tags));
                    foreach (var arrow in entry.Arrows)
                        yield return new FieldList(
                            $"the `with` of '{entry.Name}'",
                            [.. arrow.WithUpdates.Select(update => Name(update,
                                typed.TryGetFieldOwner(update, out var governed) && governed is not null
                                    ? new Owner(governed) : null))],
                            Paths: true);
                }
                assertions = assertions
                    .Concat(transitions.VerifyBlocks.SelectMany(block => block.Assertions))
                    .Concat(transitions.ForallBlocks.SelectMany(block => block.Assertions));
            }
            foreach (var assertion in assertions)
            {
                if (assertion.Expected.PatternItems is { } items)
                    yield return new FieldList(
                        "this `is { … }`", [.. items.Select(item => Expectation(item, typed)).OfType<Written>()],
                        Paths: false, Reads: true);
                tags.AddRange(assertion.Expected.TaggedWith ?? []);
                if (assertion.Expected.RejectsValue is { } rejected)
                    expectations.Add(rejected);
                foreach (var emitted in assertion.Expected.EmitsValues ?? [])
                    expectations.Add(emitted);
            }
            foreach (var list in TagLists(tags, table))
                yield return list;
        }

        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
            foreach (var list in ExpressionLists(root.Node, inPattern: false))
                yield return list;
    }

    private static BoundType? RecordOf(ConstructExpr construct, BoundFacts typed, ModuleAnalysis analysis) =>
        (typed.TypeOf(construct.Type) ?? analysis.ConstructType(construct.Type)) is var type && analysis.IsRecord(type)
            ? type
            : null;

    private static Written Name(FieldAssignment field, Owner? owner) =>
        new(field, [.. field.Path.Select(name => new Segment(name, null))], owner);

    private static Written? Name(AstNode assignment, Owner? owner) => assignment switch
    {
        FieldAssignment field => Name(field, owner),
        IndexedFieldAssignment indexed => new Written(
            indexed, [.. indexed.Segments.Select(segment => new Segment(segment.FieldName, segment.Index))], owner),
        _ => null,
    };

    private static Written? Expectation(VerifyPatternItem item, BoundFacts typed)
    {
        if (item.Field is { } field)
            return Name(field, typed.TryGetFieldOwner(field, out var owner) && owner is not null ? new Owner(owner) : null);
        return item.BoundPath is { Count: > 0 } path
            ? new Written(item, [.. path.Select(name => new Segment(name, null))], null, Condition: true)
            : null;
    }

    private static IEnumerable<FieldList> TagLists(IReadOnlyList<TagApplication> tags, SymbolTable table)
    {
        foreach (var tag in tags)
        {
            var declared = table.ResolveType(tag.Name)?.Declaration is TagDecl decl
                ? new Owner(null, $"@{tag.Name}", [.. decl.Fields.Select(f => f.Name)])
                : null;
            yield return new FieldList($"the tag '@{tag.Name}'", [.. tag.Args.Select(a => Name(a, declared))],
                Paths: true, Builds: true);
        }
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
        var first = $"line {earlier.Node.Location.Line}, column {earlier.Node.Location.Column}";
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
        return new Diagnostic(DiagnosticCodes.DuplicateFieldName, message, DiagnosticSeverity.Error, later.Node.Location)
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

    internal static bool SameIndex(AstNode? a, AstNode? b) => (a, b) switch
    {
        (null, null) => true,
        (LiteralExpr x, LiteralExpr y) => x.Kind == y.Kind && x.RawValue == y.RawValue,
        (IdentifierExpr x, IdentifierExpr y) => x.Name == y.Name,
        (QualifiedIdentifierExpr x, QualifiedIdentifierExpr y) => x.HeadTypeArguments.Count == 0
            && y.HeadTypeArguments.Count == 0 && x.Parts.SequenceEqual(y.Parts, StringComparer.Ordinal),
        (MemberAccessExpr x, MemberAccessExpr y) => x.MemberName == y.MemberName && SameIndex(x.Object, y.Object),
        (UnaryExpr x, UnaryExpr y) => x.Operator == y.Operator && SameIndex(x.Operand, y.Operand),
        (BinaryExpr x, BinaryExpr y) => x.Operator == y.Operator && SameIndex(x.Left, y.Left) && SameIndex(x.Right, y.Right),
        (IndexExpr x, IndexExpr y) => SameIndex(x.Collection, y.Collection) && SameIndex(x.Index, y.Index),
        _ => false,
    };

    private static string Spelled(IEnumerable<Segment> path) =>
        string.Join(".", path.Select(segment => segment.Index is null
            ? segment.Name
            : $"{segment.Name}[{TrulicExpressionFormatter.Format(segment.Index)}]"));

    private static string Capitalized(string text) => char.ToUpperInvariant(text[0]) + text[1..];

    private static Diagnostic? PathInBuild(FieldList list, Written name, ModuleAnalysis analysis)
    {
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
                : declared is null ? null : analysis.BindType(declared.Type);
        var shortForm = "…";
        for (var i = path.Count - 1; i > 0; i--)
            shortForm = $"{{ {path[i]}: {shortForm} }}";
        return new Diagnostic(
            DiagnosticCodes.InvalidFieldAccess,
            $"{Capitalized(list.Where)} sets '{string.Join(".", path)}', a path; it builds the record, so it sets each field whole.",
            DiagnosticSeverity.Error,
            name.Node.Location)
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
            var (ownerName, fields) = i == 0 && owner.Fields is { } tagFields
                ? (owner.Name!, tagFields)
                : type is not null && FieldsOf(type, analysis) is { } declared
                    ? (type.Type.Format(), declared)
                    : (null, null);
            if (fields is null)
            {
                // An `is { … }` reads `Text` on every value (#1249).
                if (reads && IntrinsicMemberCalls.UniversalProjection(segment.Name)) return null;
                if (reads && type is not null && WholeCases(type, analysis) is { } cases)
                {
                    // An alias over one reads its base through `Value` (§3.3.1).
                    if (Binding.ExpressionTypes.AliasValue(type, segment.Name, analysis) is not { } held)
                        return NoCaseMember(name, i, type, cases);
                    type = segment.Index is null ? held : ItemOf(held, analysis);
                    continue;
                }
                if (BuiltInOf(type, analysis) is not { } builtIn || i == 0 && !reads) return null;
                if (reads && ScalarMemberPatterns.MemberTypeOf(type!, segment.Name, name.Node.Location, analysis) is { } member)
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
                    name.Node.Location)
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
            if (segment.Index is not null)
                type = ItemOf(type, analysis);
        }
        return null;
    }

    private static IReadOnlyList<UnionVariant>? WholeCases(BoundType type, ModuleAnalysis analysis) =>
        analysis.UnionOfCase(type) is null && analysis.ResolveBaseType(type) is { } resolved
            ? analysis.DeclarationOf(resolved.Base)?.Declaration switch
            {
                UnionDecl union => union.Variants,
                ErrorDecl error => error.Variants,
                EnumDecl e => e.Variants,
                _ => null,
            }
            : null;

    private static Diagnostic NoCaseMember(Written name, int at, BoundType type, IReadOnlyList<UnionVariant> cases)
    {
        var segment = name.Path[at];
        var owner = type.Type.Format();
        var carriers = cases
            .Where(c => c.Fields.Any(f => string.Equals(f.Name, segment.Name, StringComparison.Ordinal)))
            .Select(c => c.Name)
            .ToList();
        return new Diagnostic(
            DiagnosticCodes.InvalidFieldAccess,
            $"'{owner}' has no member '{segment.Name}'.",
            DiagnosticSeverity.Error,
            name.Node.Location)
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
        var segment = name.Path[at];
        var owner = type.Type.Format();
        var receiver = ((BoundTypeIdentity.BuiltIn)builtIn.Identity).Name;
        var members = IntrinsicReceivers.MembersOf(receiver)
            .Where(member => ScalarMemberPatterns.MemberTypeOf(type, member, name.Node.Location, analysis) is not null)
            .ToList();
        var closest = Suggestions.ClosestKeyword(segment.Name, members);
        return new Diagnostic(
            DiagnosticCodes.InvalidFieldAccess,
            reads
                ? $"'{owner}' has no member '{segment.Name}'."
                : $"'{owner}' has no field '{segment.Name}' to set.",
            DiagnosticSeverity.Error,
            name.Node.Location)
        {
            Help = !reads
                ? $"a built-in value has no fields: set it whole, `{Spelled(name.Path.Take(at))}: …`"
                : closest is not null
                    ? $"did you mean `{closest}`?"
                    : members.Count == 0
                        ? $"'{owner}' has no member a path can read; compare it whole"
                        : $"'{owner}' reads {string.Join(", ", members.Select(m => $"`{m}`"))}",
        };
    }

    private static IReadOnlyList<string>? FieldsOf(BoundType type, ModuleAnalysis analysis)
    {
        if (analysis.UnionOfCase(type) is { } union)
            return analysis.VariantDomainOf(union, analysis.VariantInjectionScope())
                ?.PayloadOf(((BoundTypeIdentity.Case)type.Identity).CaseName)
                ?.Select(field => field.Name).ToList();
        return analysis.ResolveBaseType(type) is { } resolved
            ? analysis.DeclarationOf(resolved.Base)?.Declaration switch
            {
                ShapeDecl shape => [.. shape.Fields.Select(field => field.Name)],
                EntityDecl entity => [.. entity.Fields.Select(field => field.Name)],
                TraitDecl trait => [.. trait.Fields.Select(field => field.Name)],
                _ => null,
            }
            : null;
    }

    private sealed class ByReference : IEqualityComparer<AstNode>
    {
        public static readonly ByReference Instance = new();

        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);

        public int GetHashCode(AstNode obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
