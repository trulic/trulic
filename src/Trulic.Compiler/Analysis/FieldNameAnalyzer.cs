using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax.Parsing;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The two rules for a field name written in a list of assignments (#1353):
/// a list that sets one field twice is
/// <see cref="DiagnosticCodes.DuplicateFieldName"/>, at the second
/// assignment, and a name the record does not declare is
/// <see cref="DiagnosticCodes.InvalidFieldAccess"/>, at the name, with the
/// declared fields. Before this rule each position checked its names alone or
/// not at all, and an unchecked one reached the host compiler as a duplicate
/// initializer or a missing member.
/// <para>
/// Every list is found by <see cref="Lists"/>: a construction (a value or a
/// pattern), a <c>with</c>, an <c>is { … }</c> expectation, an
/// <c>example</c>, the <c>init { … }</c> of a transitions block, a transition
/// arrow's or a fact's <c>with</c> update, and a tag's arguments. The repeat
/// rule reads all of them. The unknown rule reads the positions where no other
/// rule names an unknown field: a variant payload is
/// <see cref="DiagnosticCodes.InvalidVariantConstructionField"/>'s, a
/// pattern's is the pattern rules', and an <c>example</c> and an <c>init</c>
/// check their names where they check the missing ones. A path in a list that
/// builds a record is <see cref="DiagnosticCodes.InvalidFieldAccess"/> too, at
/// the path, where its head names a field (<see cref="FieldList.Builds"/>).
/// </para>
/// </summary>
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

    /// <summary>One list of assignments: what the messages call it, its
    /// names, whether a name may also set a field of a field another name
    /// sets whole, and whether it reads its names (an <c>is { … }</c>)
    /// rather than setting them.</summary>
    /// <param name="Builds">Whether the list builds its record from its
    /// names, so each name sets one field whole: a shape's or an entity's
    /// construction, an <c>example</c>, an <c>init { … }</c> and a tag's
    /// arguments, and a variant's or an error's payload where it is built
    /// (<see cref="Case"/>). Only a <c>with</c> has a base a path can
    /// rebuild.</param>
    /// <param name="Heads">The fields of the record an <c>example</c> or an
    /// <c>init</c> builds, whose names this rule does not judge
    /// (<see cref="Written.Owner"/> is null there).</param>
    /// <param name="Case">The case a payload builds
    /// (<see cref="VariantConstructionAnalyzer.PayloadCases"/>). Its names are
    /// <see cref="DiagnosticCodes.InvalidVariantConstructionField"/>'s, so
    /// only a path through a field it declares is judged here.</param>
    private sealed record FieldList(
        string Where, IReadOnlyList<Written> Names, bool Paths, bool Reads = false,
        bool Builds = false, IReadOnlyList<FieldDecl>? Heads = null, BoundType? Case = null);

    /// <summary>One name of a list: the node that writes it, its path, and
    /// the record whose field its first segment names, or null where the
    /// unknown rule leaves the position to another rule.</summary>
    private sealed record Written(AstNode Node, IReadOnlyList<Segment> Path, Owner? Owner, bool Condition = false);

    private sealed record Segment(string Name, AstNode? Index);

    /// <summary>The record a name is a field of: a type the analysis bound,
    /// or, for a tag's argument, the tag's own fields.</summary>
    private sealed record Owner(BoundType? Type, string? Name = null, IReadOnlyList<string>? Fields = null);

    // -----------------------------------------------------------------------
    // The lists
    // -----------------------------------------------------------------------

    private static IEnumerable<FieldList> Lists(ModuleDecl module, SymbolTable table, ModuleAnalysis analysis)
    {
        var typed = analysis.Typed;
        var cases = VariantConstructionAnalyzer.PayloadCases.For(analysis);
        var visited = new HashSet<AstNode>(ByReference.Instance);
        var patterns = new HashSet<AstNode>(ByReference.Instance);
        // The payload of a `rejects` or `emits` expectation names what a
        // row expects; it builds nothing. The declarations fill this before
        // the expressions are read.
        var expectations = new HashSet<AstNode>(ByReference.Instance);

        IEnumerable<FieldList> ExpressionLists(AstNode node, bool inPattern)
        {
            if (!visited.Add(node)) yield break;
            switch (node)
            {
                // A path's destructure is judged as the path the pattern
                // writes (ConstructExpr.WrittenAssignments).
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
            // Every place a tag is written: on the declaration, its fields
            // and payload fields, a function's parameters and return, a
            // transition's parameters, and a `tagged [ … ]` expectation.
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

    /// <summary>The record a construction builds, where its names are this
    /// rule's to judge: a shape or an entity named as itself. A variant's
    /// payload and an alias are other rules'.</summary>
    private static BoundType? RecordOf(ConstructExpr construct, TypedModule typed, ModuleAnalysis analysis) =>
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

    /// <summary>The field an <c>is { … }</c> item names: a value's
    /// (<c>Qty: 1</c>), whose owner the typing pass recorded, or a chain's
    /// (<c>Qty: &gt; 0</c>), whose names the comparison rules judge. A
    /// nested block and a bare predicate name no one field.</summary>
    private static Written? Expectation(VerifyPatternItem item, TypedModule typed)
    {
        if (item.Field is { } field)
            return Name(field, typed.TryGetFieldOwner(field, out var owner) && owner is not null ? new Owner(owner) : null);
        return item.BoundPath is { Count: > 0 } path
            ? new Written(item, [.. path.Select(name => new Segment(name, null))], null, Condition: true)
            : null;
    }

    /// <summary>The argument lists of tags. Each names the fields the tag
    /// declares.</summary>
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

    // -----------------------------------------------------------------------
    // A field set twice
    // -----------------------------------------------------------------------

    /// <summary>
    /// The names of <paramref name="list"/> that set a field an earlier name
    /// sets. Where the list holds paths (<see cref="FieldList.Paths"/>), a
    /// path that runs through a field or an element an earlier name sets
    /// whole sets it twice too (<c>In: …, In.A: …</c>,
    /// <c>Lines: …, Lines[0]: …</c>); two paths that only share a prefix
    /// (<c>In.A: …, In.B: …</c>) set different fields. An <c>is { … }</c>
    /// states one condition per field, so there a repeat is the same field
    /// named again.
    /// </summary>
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

    /// <summary>
    /// Whether two paths set one value: null when they set different ones,
    /// else the path set whole (<c>Outer</c>) and the path through it
    /// (<c>Inner</c>), the same list when both set the same value.
    /// <c>Lines[0]</c> and <c>Lines[1]</c> are two elements; <c>Lines</c> is
    /// the whole list that <c>Lines[0]</c> runs through. An index the rule
    /// cannot read as one value is no repeat it can show.
    /// </summary>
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
            // The last segment of the shorter path: a field without an index
            // is the whole value the other path indexes into.
            if (shorter[i].Index is null)
                return (shorter, longer);
            if (longer[i].Index is null && shorter.Count == longer.Count)
                return (longer, shorter);
            return null;
        }
        return shorter.Count == longer.Count ? (a, a) : (shorter, longer);
    }

    /// <summary>
    /// Whether two indexes are one index: both absent, or one expression
    /// written the same way. A node the switch does not read (an <c>if</c>, a
    /// call) answers "different". The emitter rebuilds the paths under one
    /// such index as one item (<c>ExpressionEmitter.ByItem</c>).
    /// </summary>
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

    /// <summary>
    /// A path in a list that builds its record (<see cref="FieldList.Builds"/>):
    /// nothing holds the other fields of the record the path runs through. It
    /// is judged only where its head names a field of that record, whatever the
    /// tail names; a head the record does not declare is the unknown name, which
    /// this rule names where it knows the record and the list's own rule names
    /// elsewhere. The help writes the short form that sets a record head whole
    /// (§3.15.11), the head set whole as its value for any other type, or, for
    /// a tag, the one field the argument names.
    /// </summary>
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

    // -----------------------------------------------------------------------
    // A field the record does not declare
    // -----------------------------------------------------------------------

    /// <summary>
    /// The first segment of <paramref name="name"/> that names no field of
    /// the record before it. Each step reads the field's type
    /// (<see cref="ModuleAnalysis.MemberTypeOf"/>, then the element of a list
    /// or the value of a map an index reads, through its aliases). A step over
    /// a built-in value, such as a list, has no fields: a list that reads its
    /// paths (<paramref name="reads"/>, an <c>is { … }</c>) reads a member the
    /// binder types there (<c>Lines.Length</c>), and a list that sets its paths
    /// sets nothing there. A step over a type parameter stops the walk quietly.
    /// <paramref name="headOnly"/> judges the first segment alone, for a path
    /// in a list that builds (<see cref="PathInBuild(FieldList, Written, ModuleAnalysis)"/>).
    /// </summary>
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
                // A `with` over a built-in value itself is the type checker's
                // TRULIC2010 ("has no fields to set").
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
                // An `is { … }` reads `Text` on a case's payload or a tag's
                // fields (#1249). A shape, an entity or a trait has no
                // implicit `Text` (#1353): its rendering is never what a row means.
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
                    // `self.Note` reads the receiver; a list of assignments
                    // names the field itself (probes/994-transition-self-path-with-update).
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

    /// <summary>The cases of the union, error or enum that <paramref name="type"/>
    /// names whole, through its aliases; null for any other type. Such a value
    /// has no member of its own: a case's field is read off the case, as in a
    /// body (TRULIC2123).</summary>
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

    /// <summary>The refusal of segment <paramref name="at"/>, read off a whole
    /// union, error or enum value. The help names the cases that declare it.</summary>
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

    /// <summary>The item an index reads from <paramref name="collection"/>:
    /// a list's element or a map's value, through the aliases of the
    /// collection. Null for any other type.</summary>
    private static BoundType? ItemOf(BoundType? collection, ModuleAnalysis analysis) =>
        collection is null ? null : analysis.ResolveBaseType(collection)?.Base switch
        {
            { Identity: BoundTypeIdentity.BuiltIn { Name: "List" }, TypeArguments.Count: 1 } list => list.TypeArguments[0],
            { Identity: BoundTypeIdentity.BuiltIn { Name: "Map" }, TypeArguments.Count: 2 } map => map.TypeArguments[1],
            _ => null,
        };

    /// <summary>The built-in type a value of <paramref name="type"/> is,
    /// through its aliases, or null for a declaration or a type parameter.</summary>
    private static BoundType? BuiltInOf(BoundType? type, ModuleAnalysis analysis) =>
        type is not null
        && analysis.ResolveBaseType(type)?.Base is { Identity: BoundTypeIdentity.BuiltIn } builtIn
        && analysis.DeclarationOf(builtIn) is null
            ? builtIn
            : null;

    /// <summary>
    /// The refusal of segment <paramref name="at"/>, which steps into a
    /// built-in value: one the binder types no member of that name on, in a
    /// list that reads its paths, and any name in a list that sets them,
    /// since a built-in value has no fields to set.
    /// </summary>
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

    /// <summary>The fields a value of <paramref name="type"/> has: a shape's
    /// or an entity's, or a case's payload. Null for any other type, whose
    /// members are not this rule's to list.</summary>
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
