using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// A union's graph is declared once (#744, Q5). When the union declares it in
/// its own <c>transitions</c> block, a shape's or an entity's
/// <c>transitions on Field</c> block over that union adds clauses only: each
/// member names a transition of the union, with the shape's own parameters,
/// and the <c>check</c>, <c>with</c> and <c>fulfills</c> clauses it adds.
/// <para>
/// <see cref="Check"/> reports what such a block may not hold, and
/// <see cref="Expand"/> rewrites it into the field machine every later pass
/// reads: one transition per non-creation transition of the union, its
/// parameters the union's followed by the shape's, its arrows the union's
/// sources and targets (marked <see cref="TransitionArrow.Inherited"/>), each
/// with the shape's own clauses. The union's guards, checks and
/// <c>otherwise</c> stay in the union's block, bound in the union's module;
/// the shape's entry calls the union's for the move and then applies its own
/// clauses. The union's block is marked <see cref="TransitionsBlock.Decorated"/>:
/// it keeps the questions and the shape holds the producers.
/// </para>
/// </summary>
public static class TransitionDecoration
{
    /// <summary>The decorating blocks of <paramref name="modules"/>: per union
    /// with a graph of its own, the shape and entity blocks over it, in
    /// declaration order.</summary>
    private static IEnumerable<(UnionDecl Union, IReadOnlyList<TransitionOwnership.Governor> Governors)> Decorations(
        IReadOnlyList<ModuleDecl> modules) =>
        TransitionOwnership.Governors(modules).Values
            .Where(governors => governors[0].Union.Transitions is not null)
            .Select(governors => (governors[0].Union, governors));

    /// <summary>
    /// The errors of the clauses-only blocks: an arrow, a <c>never</c>, an
    /// <c>init</c> or a fact's arrow that enters a state in one, or a second
    /// one over the same union, is TRULIC2003 (the union declares the graph); a member naming no
    /// transition of the union, or a clauses-only member over a union with no
    /// graph, is TRULIC2002; a member adding to a creation transition is
    /// TRULIC2163; a shape parameter named as one of the union's is TRULIC2003.
    /// A type the union's transitions take or reject that the block's module
    /// does not see as the union's module does is TRULIC2001 at the block. A
    /// block that rejects another error than the union's transitions do is
    /// TransitionAnalyzer's TRULIC2056, judged once the typed table reads the
    /// clauses.
    /// </summary>
    public static IReadOnlyList<ModuleDiagnostic> Check(IReadOnlyList<ModuleDecl> modules)
    {
        var diagnostics = new List<ModuleDiagnostic>(
            Refusals(modules, new UnionAnalyses(modules)).Select(refusal => new ModuleDiagnostic(refusal.Governor.Module.Name, refusal.Diagnostic)));

        // A clauses-only member where no union declares the graph has no
        // arrows to add to.
        var decorated = new HashSet<AstNode>(
            Decorations(modules).SelectMany(d => d.Governors).Select(g => g.Host), ByReference.Instance);
        foreach (var module in modules)
            foreach (var declaration in module.Declarations)
            {
                if (decorated.Contains(declaration) || TransitionOwnership.BlockOf(declaration) is not { TargetField: not null } block)
                    continue;
                foreach (var entry in block.Entries.Where(e => e.Clauses is not null))
                    diagnostics.Add(new ModuleDiagnostic(module.Name, new Diagnostic(
                        DiagnosticCodes.UndefinedSymbol,
                        $"transition '{entry.Name}' declares clauses and no arrow, but the type of field '{block.TargetField}' declares no graph of its own to add them to",
                        DiagnosticSeverity.Error,
                        entry.Location)
                    {
                        Help = $"declare the arrows here, `{entry.Name}: From => To`, or give the field's union a `transitions` block",
                    }));
            }
        diagnostics.AddRange(UngovernedGraphFields(modules));
        diagnostics.AddRange(InheritedCapabilityParameters(modules));
        return diagnostics;
    }

    /// <summary>
    /// A decorating block's parameter named like a capability of the union
    /// (#1585), which the block's entries take too; the block's own are
    /// TransitionAnalyzer.CheckWrittenParameters'. TRULIC2003 at the
    /// parameter. Not a refusal: the block stays, so its other errors are
    /// reported as well.
    /// </summary>
    private static IEnumerable<ModuleDiagnostic> InheritedCapabilityParameters(IReadOnlyList<ModuleDecl> modules)
    {
        foreach (var (union, governors) in Decorations(modules))
        {
            var block = TransitionOwnership.BlockOf(governors[0].Host)!;
            if (union.Transitions!.Decorated)
                continue;
            // A clauses-only entry of a transition the union declares; a
            // parameter repeating an earlier one is reported as that alone.
            foreach (var entry in block.Entries.Where(e => e.Clauses is not null
                && union.Transitions.Entries.Any(d => d.Name == e.Name && !d.IsCreation)))
                foreach (var parameter in entry.Params.Where((p, at) => !entry.Params.Take(at).Any(q => q.Name == p.Name)))
                    foreach (var capability in union.Transitions.Capabilities.Except(block.Capabilities, StringComparer.Ordinal)
                        .Where(c => CodeGen.CommonEmitter.CapabilityReference(c) == CodeGen.CommonEmitter.EscapeCSharpIdentifier(parameter.Name)))
                        yield return new ModuleDiagnostic(governors[0].Module.Name, new Diagnostic(
                            DiagnosticCodes.DuplicateDeclaration,
                            $"Transition '{entry.Name}' already takes the capability '{capability}' of union '{union.Name}' as "
                                + $"'{CodeGen.CommonEmitter.CapabilityReference(capability)}'. Rename this parameter.",
                            DiagnosticSeverity.Error,
                            parameter.Location));
        }
    }

    /// <summary>What <see cref="Check"/> refuses in the decorating blocks, by
    /// the block's governor. <see cref="Expand"/> leaves a refused block out,
    /// so a refusal is the only diagnostic it raises.</summary>
    private static IEnumerable<(TransitionOwnership.Governor Governor, Diagnostic Diagnostic)> Refusals(
        IReadOnlyList<ModuleDecl> modules, UnionAnalyses analyses)
    {
        var lookup = UfcsRewriter.BuildModuleLookup(modules);
        foreach (var (union, governors) in Decorations(modules))
        {
            // Already expanded (a mutant of an analysed program): nothing
            // here is written.
            if (union.Transitions!.Decorated)
                continue;
            for (var index = 0; index < governors.Count; index++)
                foreach (var diagnostic in Refusals(union, governors, index, lookup, analyses))
                    yield return (governors[index], diagnostic);
        }
    }

    private static IEnumerable<Diagnostic> Refusals(
        UnionDecl union,
        IReadOnlyList<TransitionOwnership.Governor> governors,
        int index,
        IReadOnlyDictionary<string, ModuleDecl> lookup,
        UnionAnalyses analyses)
    {
        static Diagnostic Error(string code, string message, SourceLocation location, string? help = null) =>
            new(code, message, DiagnosticSeverity.Error, location) { Help = help };

        var graph = union.Transitions!;
        var governor = governors[index];
        var block = TransitionOwnership.BlockOf(governor.Host)!;
        var owner = $"{KindOf(governor.Host)} '{governor.HostName}'";
        if (index > 0)
        {
            yield return Error(DiagnosticCodes.DuplicateDeclaration,
                $"union '{union.Name}' is already decorated by {KindOf(governors[0].Host)} '{governors[0].HostName}'; "
                    + $"the `transitions on {block.TargetField}` block of {owner} adds clauses to the same graph a second time",
                block.Location,
                "keep one shape's or entity's block over the union, and move these clauses there");
            yield break;
        }
        // A name may be overloaded: the shape's clauses for it decorate
        // every overload, so each check below reads them all.
        var transitions = graph.Entries.GroupBy(e => e.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        if (block.InitState is not null)
            yield return Error(DiagnosticCodes.DuplicateDeclaration,
                $"`init` in the `transitions on {block.TargetField}` block of {owner}: union '{union.Name}' declares its graph, entry included, in its own `transitions` block, so this block adds clauses only",
                block.InitLocation ?? block.Location,
                $"declare the entry in union '{union.Name}'");
        foreach (var claim in block.Never)
            yield return Error(DiagnosticCodes.DuplicateDeclaration,
                $"`never` in the `transitions on {block.TargetField}` block of {owner}: union '{union.Name}' declares its graph in its own `transitions` block, so this block adds clauses only",
                claim.HeaderLocation ?? claim.Location,
                $"state the claim in union '{union.Name}'");
        // A fact's arrow that names a target is an edge of the union's graph,
        // which the union's `never`, reachability and diagrams read from the
        // union's block alone. A fact that keeps the state (`unchanged`, or
        // `with { … }` with no target) adds to the shape's record only.
        foreach (var group in block.Handles)
            foreach (var fact in group.Facts)
                foreach (var arrow in fact.Arrows.Where(arrow => arrow.TargetVariant is not null))
                    yield return Error(DiagnosticCodes.DuplicateDeclaration,
                        $"fact '{fact.Name}' of `{group.Union.Format()}` in the `transitions on {block.TargetField}` block of {owner} enters a state, "
                            + $"but union '{union.Name}' declares its graph in its own `transitions` block; this block adds clauses only, "
                            + "and a fact that enters a state is an arrow of that graph",
                        arrow.Location,
                        $"keep the state here (`=> unchanged`, or `=> with {{ ... }}`), or give union '{union.Name}' a transition "
                            + "for the move and call it from the code that takes the fact");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in block.Entries)
        {
            if (entry.Clauses is null)
            {
                yield return Error(DiagnosticCodes.DuplicateDeclaration,
                    $"transition '{entry.Name}' in the `transitions on {block.TargetField}` block of {owner} declares an arrow, "
                        + $"but union '{union.Name}' declares its graph in its own `transitions` block; this block adds clauses only",
                    entry.Location,
                    $"write `{entry.Name}` with its `check` and `with` clauses and no arrow, or move the arrow to union '{union.Name}'");
                continue;
            }
            if (!seen.Add(entry.Name))
            {
                yield return Error(DiagnosticCodes.DuplicateDeclaration,
                    $"transition '{entry.Name}' is given clauses twice in the `transitions on {block.TargetField}` block of {owner}",
                    entry.Location,
                    "merge the two into one");
                continue;
            }
            if (!transitions.TryGetValue(entry.Name, out var declared))
            {
                yield return Error(DiagnosticCodes.UndefinedSymbol,
                    $"'{entry.Name}' names no transition of union '{union.Name}', whose block declares "
                        + (graph.Entries.Count == 0 ? "none" : string.Join(", ", transitions.Keys.Select(n => $"`{n}`"))),
                    entry.Location);
                continue;
            }
            if (declared.All(overload => overload.IsCreation))
            {
                yield return Error(DiagnosticCodes.CreationArrowNotAllowed,
                    $"transition '{entry.Name}' of union '{union.Name}' enters from `init`, and a shape's or an entity's block holds no creation transition; "
                        + $"{owner} gives it no clauses",
                    entry.Location);
                continue;
            }
            foreach (var parameter in entry.Params.Where(p => declared.Any(overload => !overload.IsCreation && overload.Params.Any(q => q.Name == p.Name))))
                yield return Error(DiagnosticCodes.DuplicateDeclaration,
                    $"parameter '{parameter.Name}' of transition '{entry.Name}' is already a parameter of the transition in union '{union.Name}'; "
                        + "the shape's parameters follow the union's, so each name is taken once",
                    parameter.Location,
                    "rename the shape's parameter");
        }

        // The shape's entries take the union's parameters and pass on the
        // union's rejections, so the shape's module spells their types: each
        // must name there what it names in the union's module. (The union's
        // guards and checks are not read on the shape: its entry runs them
        // through the union's.) A value the union rejects with lends the
        // declared error its type is, which the shape's entries spell from
        // its module, so no import is owed; a type of that name the shape's
        // module declares or imports would still read as it, and is refused
        // as for a static owner (D42). Both lends read a module's names as
        // its imports bring them in, so a private namesake in an imported
        // module holds none (O5-S6).
        var reported = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (entry, what, typeName, lentFrom) in LentTypeNames(graph.Entries, analyses, governor.UnionModule))
        {
            var simple = typeName.Contains('.') ? typeName[(typeName.LastIndexOf('.') + 1)..] : typeName;
            var declaringName = lentFrom ?? VariantDomains.VisibleTypeDeclaringModule(governor.UnionModule, simple, lookup)?.Name;
            if (declaringName is null)
                continue;
            var ownership = VariantDomains.ResolveTypeOwnership(governor.Module, simple, lookup);
            if (ownership.HasVisibleContest)
                continue;
            var seenThere = ownership.IsAccessible ? ownership.Declaring : null;
            if (seenThere?.Name == declaringName || lentFrom is not null && seenThere is null || !reported.Add(simple))
                continue;
            yield return Error(DiagnosticCodes.UndefinedType,
                $"the `transitions on {block.TargetField}` block of {owner} takes over transition '{entry.Name}' of union '{union.Name}', "
                    + $"whose {what} {(lentFrom is null ? "names" : "rejects with")} '{simple}' of module '{declaringName}'; "
                    + (seenThere is null
                        ? $"module '{governor.Module.Name}' does not import it, and the shape's entries name it"
                        : $"in module '{governor.Module.Name}' '{simple}' is the one module '{seenThere.Name}' declares"),
                block.Location,
                lentFrom is null
                    ? $"import it: `import {declaringName} {{ {simple} }}`"
                    : seenThere!.Name == governor.Module.Name
                        ? $"rename the '{simple}' module '{governor.Module.Name}' declares"
                        : $"import only the names you use from '{seenThere.Name}', leaving out '{simple}'");
        }

        // The shape's clauses reject the error the union's transitions do, so
        // the block keeps one channel. A clause may reject with a field's
        // value, whose error the typed table answers, so TransitionAnalyzer
        // judges it on the expanded block (DecoratingChannel).
    }

    /// <summary>The type names the shape's entries take from the union's
    /// block: a parameter's type and its arguments (creation transitions
    /// excepted, which the shape does not take) and the error of each
    /// rejection, with the clause that names each. A static owner is its
    /// name; a value the binder reads in <paramref name="unionModule"/> is
    /// the declared error its type is, with the module that declares it.</summary>
    private static IEnumerable<(TransitionEntry Entry, string What, string TypeName, string? LentFrom)> LentTypeNames(
        IReadOnlyList<TransitionEntry> entries, UnionAnalyses analyses, ModuleDecl unionModule)
    {
        static IEnumerable<string> Names(TypeRef type) => type.TypeArgs.SelectMany(Names).Prepend(type.Name);
        foreach (var entry in entries)
        {
            if (!entry.IsCreation)
                foreach (var parameter in entry.Params)
                    foreach (var name in Names(parameter.Type))
                        yield return (entry, $"parameter '{parameter.Name}'", name, null);
            var payloads = entry.Arrows.SelectMany(a => a.Checks.Select(c => c.RejectsExpr))
                .Concat(entry.OtherwiseRejects is { } otherwise ? [otherwise] : []);
            foreach (var payload in payloads)
            {
                var what = $"`rejects {CodeGen.TrulicExpressionFormatter.Format(payload)}`";
                if (TransitionRejections.ErrorUnionOf(payload) is { } name)
                    yield return (entry, what, name, null);
                else if (TransitionRejections.ErrorOf(payload, analyses.For(unionModule)) is { DeclaringModule: { } module } error)
                    yield return (entry, what, error.Name, module);
            }
        }
    }

    /// <summary>The analysis of each union module one pass reads, built once
    /// and only for a union whose block is read.</summary>
    private sealed class UnionAnalyses(IReadOnlyList<ModuleDecl> modules)
    {
        private readonly Dictionary<ModuleDecl, ModuleAnalysis> _built = new(ModuleReference.Instance);

        public ModuleAnalysis For(ModuleDecl module)
        {
            if (!_built.TryGetValue(module, out var analysis))
                _built[module] = analysis = ModuleAnalysis.Build(module, modules);
            return analysis;
        }

        private sealed class ModuleReference : IEqualityComparer<ModuleDecl>
        {
            public static readonly ModuleReference Instance = new();
            public bool Equals(ModuleDecl? x, ModuleDecl? y) => ReferenceEquals(x, y);
            public int GetHashCode(ModuleDecl obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
        }
    }

    /// <summary>
    /// The hint on a field that holds a union with a graph of its own when no
    /// block governs the field (TRULIC2164, R3.5): a <c>with</c> update can
    /// set it to any state. Silent once a shape or an entity decorates the
    /// union, since a union is decorated once.
    /// </summary>
    private static IEnumerable<ModuleDiagnostic> UngovernedGraphFields(IReadOnlyList<ModuleDecl> modules)
    {
        var lookup = UfcsRewriter.BuildModuleLookup(modules);
        var decorated = new HashSet<string>(TransitionOwnership.Governors(modules).Keys, StringComparer.Ordinal);
        foreach (var module in modules)
            foreach (var declaration in module.Declarations)
            {
                var (fields, block) = declaration switch
                {
                    ShapeDecl s => (s.Fields, s.Transitions),
                    EntityDecl e => (e.Fields, e.Transitions),
                    _ => (null, null),
                };
                if (fields is null)
                    continue;
                foreach (var field in fields)
                {
                    if (field.Type.TypeArgs.Count > 0 || field.Name == block?.TargetField
                        || TransitionOwnership.UnionNamed(module, field.Type.Name, lookup) is not { } held
                        || held.Union.Transitions is null
                        || decorated.Contains(TransitionOwnership.Key(held.Module, held.Union)))
                        continue;
                    yield return new ModuleDiagnostic(module.Name, new Diagnostic(
                        DiagnosticCodes.UngovernedGraphField,
                        $"field '{field.Name}' of {KindOf(declaration)} '{HostName(declaration)}' holds union '{held.Union.Name}', "
                            + $"whose `transitions` block declares its graph, but no `transitions on {field.Name}` block governs it: "
                            + "a `with` update can set it to any state",
                        DiagnosticSeverity.Info,
                        field.Location)
                    {
                        Help = $"add `transitions on {field.Name} {{ }}`: the field then moves only along the union's arrows, "
                            + "and the block may add `check` and `with` clauses to them",
                    });
                }
            }
    }

    /// <summary>
    /// The program every later pass reads: each decorating block rewritten
    /// into the field machine the union's graph and its clauses make, and the
    /// union's block marked <see cref="TransitionsBlock.Decorated"/>. A block
    /// <see cref="Check"/> refuses is left out. Idempotent: a union already
    /// marked is skipped.
    /// </summary>
    public static IReadOnlyList<ModuleDecl> Expand(IReadOnlyList<ModuleDecl> modules)
    {
        var analyses = new UnionAnalyses(modules);
        var refused = new HashSet<AstNode>(Refusals(modules, analyses).Select(r => r.Governor.Host), ByReference.Instance);
        var replacements = new Dictionary<AstNode, AstNode>(ByReference.Instance);
        foreach (var (union, governors) in Decorations(modules))
        {
            if (union.Transitions!.Decorated)
                continue;
            replacements[union] = union with { Transitions = union.Transitions with { Decorated = true } };
            // The union's block is judged where it is written, so a value it
            // rejects with lends the declared error its type is.
            var lends = TransitionRejections.Rejects(union.Transitions);
            var lent = lends
                ? TransitionRejections.BlockError(union.Transitions, analyses.For(governors[0].UnionModule))
                : null;
            foreach (var governor in governors)
            {
                var block = TransitionOwnership.BlockOf(governor.Host)!;
                // The decorations already put on an arrow: the next overload
                // a decoration stands on carries a copy of its clauses.
                var written = new HashSet<AstNode>(ByReference.Instance);
                // A block Check refused, a second one included, is left out,
                // so the refusal is the only diagnostic it raises.
                var kept = refused.Contains(governor.Host) ? null : block with
                {
                    Decorating = true,
                    // The union's entry, so the shape's graph has the union's
                    // final states (Replay stays the union's).
                    InitState = union.Transitions.InitState,
                    LentErrorUnion = lends ? lent?.Name ?? "" : null,
                    LentErrorModule = lent?.DeclaringModule,
                    Never = [],
                    Capabilities = [.. union.Transitions.Capabilities.Concat(block.Capabilities).Distinct(StringComparer.Ordinal)],
                    WrittenCapabilities = block.Capabilities,
                    // Each transition of the union, overloads apart, linked
                    // to its own by index. The shape's clauses name a
                    // transition, so they decorate every overload of it.
                    Entries = [.. union.Transitions.Entries
                        .Select((entry, at) => (Entry: entry, At: at))
                        .Where(lent => !lent.Entry.IsCreation)
                        .Select(lent => Inherit(
                            lent.Entry, lent.At,
                            block.Entries.FirstOrDefault(e => e.Name == lent.Entry.Name && e.Clauses is not null),
                            InstanceArguments(union, governor.Host, block),
                            written))],
                };
                replacements[governor.Host] = governor.Host switch
                {
                    ShapeDecl shape => shape with { Transitions = kept },
                    EntityDecl entity => entity with { Transitions = kept },
                    _ => governor.Host,
                };
            }
        }
        if (replacements.Count == 0)
            return modules;
        return [.. modules.Select(module => module.Declarations.Any(replacements.ContainsKey)
            ? module with
            {
                Declarations = [.. module.Declarations.Select(d => replacements.TryGetValue(d, out var r) ? r : d)],
            }
            : module)];
    }

    /// <summary>Whether <paramref name="block"/> is a decorating block as
    /// <see cref="Expand"/> wrote it (<see cref="TransitionsBlock.Decorating"/>):
    /// its graph is its union's, even where the union lends it no arrow.</summary>
    public static bool Decorates(TransitionsBlock block) => block.Decorating;

    /// <summary>
    /// The spans of a decorating block's transitions whose clauses stand on
    /// more than one arrow (<see cref="TransitionArrow.ClauseCopy"/>), by
    /// module: a pass that reads every arrow reads each clause there once per
    /// copy, so what it reports there twice alike it reports once.
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<(SourceLocation Start, SourceLocation End)>> CopiedClauseSpans(
        IReadOnlyList<ModuleDecl> modules)
    {
        var spans = new Dictionary<string, IReadOnlyList<(SourceLocation, SourceLocation)>>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            var own = new List<(SourceLocation, SourceLocation)>();
            foreach (var block in module.Declarations.Select(TransitionOwnership.BlockOf))
            {
                if (block is not { Decorating: true })
                    continue;
                foreach (var entry in block.Entries)
                {
                    if (!entry.Arrows.Any(arrow => arrow.ClauseCopy))
                        continue;
                    var clauses = entry.Arrows.SelectMany(ClauseNodes).ToList();
                    var end = clauses.Select(node => node.End ?? node.Location)
                        .Aggregate(entry.End ?? entry.Location, (latest, at) => Later.Compare(at, latest) > 0 ? at : latest);
                    own.Add((entry.Location, end));
                }
            }
            if (own.Count > 0)
                spans[module.Name] = own;
        }
        return spans;

        static IEnumerable<AstNode> ClauseNodes(TransitionArrow arrow) =>
            [.. arrow.Checks, .. arrow.WithUpdates];
    }

    private static readonly Comparer<SourceLocation> Later = Comparer<SourceLocation>.Create(
        (a, b) => a.Line != b.Line ? a.Line.CompareTo(b.Line) : a.Column.CompareTo(b.Column));

    /// <summary>Whether <paramref name="at"/> lies in one of
    /// <paramref name="spans"/>, both ends included.</summary>
    public static bool Within(SourceLocation at, IReadOnlyList<(SourceLocation Start, SourceLocation End)> spans) =>
        spans.Any(span => Later.Compare(span.Start, at) <= 0 && Later.Compare(at, span.End) <= 0);

    /// <summary>
    /// Where a pass reports what <paramref name="arrow"/> of
    /// <paramref name="entry"/> owes in <paramref name="block"/>: the arrow,
    /// or for an inherited arrow (#744, Q5), whose position is the union's
    /// and may be in another module, the transition the decorating block
    /// writes, or the block itself where it writes none.
    /// </summary>
    public static SourceLocation SiteOf(TransitionsBlock block, TransitionEntry entry, TransitionArrow arrow) =>
        !arrow.Inherited ? arrow.Location
        : entry.Arrows.Any(a => a.Checks.Count > 0 || a.WithUpdates.Count > 0 || a.Fulfills.Count > 0) ? entry.Location
        : block.Location;

    /// <summary>
    /// One transition of the union with the shape's clauses for it, if any:
    /// the union's parameters then the shape's, and the union's arrows as
    /// their sources and targets only, each carrying the shape's clauses.
    /// The union's guards, checks and <c>otherwise</c> stay in the union's
    /// block, read in the union's module; the shape's entry runs them
    /// through the union's entry (<c>TransitionEmitter</c>), and the docs
    /// show them (<see cref="Displayed"/>).
    /// </summary>
    private static TransitionEntry Inherit(
        TransitionEntry declared, int at, TransitionEntry? decoration, IReadOnlyDictionary<string, TypeRef> instance,
        HashSet<AstNode> written)
    {
        var clauses = decoration?.Clauses;
        // The first arrow of the first overload the decoration stands on
        // holds its clauses as written; every other arrow holds a copy.
        var first = decoration is not null && written.Add(decoration);
        var arrows = declared.Arrows
            .Select((arrow, index) => new TransitionArrow(
                arrow.SourceVariants,
                arrow.TargetVariant is { } target ? AstClone.Deep(target) : null,
                [.. (clauses?.Checks ?? []).Select(AstClone.Deep)],
                [.. (clauses?.WithUpdates ?? []).Select(AstClone.Deep)],
                clauses?.Fulfills ?? [],
                arrow.Location)
            {
                End = arrow.End,
                FromInit = arrow.FromInit,
                WithTrailingComma = clauses?.WithTrailingComma ?? false,
                Inherited = true,
                ClauseCopy = decoration is not null && !(first && index == 0),
                // The union's `because` on the arrow (#744): the record's
                // docs show it beside the arrow, as the union's do.
                StatedRationale = arrow.StatedRationale,
            })
            .ToList();
        return new TransitionEntry(
            declared.Name,
            [.. declared.Params.Select(p => AstClone.Deep(p) with { Type = Substitute(p.Type, instance) }), .. decoration?.Params ?? []],
            arrows,
            decoration?.Location ?? declared.Location)
        {
            Doc = decoration?.Doc ?? declared.Doc,
            End = decoration?.End ?? declared.End,
            LentFrom = at,
            // The union's header `because` (#744): a decorating block writes
            // clauses only, so the rationale it shows is the union's.
            StatedRationale = declared.StatedRationale,
        };
    }

    /// <summary>
    /// The type arguments of the union instance the governed field holds,
    /// by the union's type parameter: <c>{ T: Integer }</c> for a field
    /// <c>Box&lt;Integer&gt;</c> over <c>union Box&lt;T&gt;</c>. Empty for a
    /// union with no type parameters, or a field that does not spell them.
    /// </summary>
    private static Dictionary<string, TypeRef> InstanceArguments(UnionDecl union, AstNode host, TransitionsBlock block)
    {
        var fields = host switch
        {
            ShapeDecl shape => shape.Fields,
            EntityDecl entity => entity.Fields,
            _ => [],
        };
        var held = fields.FirstOrDefault(f => f.Name == block.TargetField)?.Type;
        if (union.TypeParams.Count == 0 || held is null || held.TypeArgs.Count != union.TypeParams.Count)
            return new Dictionary<string, TypeRef>(StringComparer.Ordinal);
        return union.TypeParams.Zip(held.TypeArgs, (name, argument) => (name, argument))
            .ToDictionary(pair => pair.name, pair => pair.argument, StringComparer.Ordinal);
    }

    /// <summary><paramref name="type"/> with each type parameter of the
    /// union replaced by the instance's argument for it.</summary>
    private static TypeRef Substitute(TypeRef type, IReadOnlyDictionary<string, TypeRef> instance)
    {
        if (instance.Count == 0)
            return type;
        if (type.TypeArgs.Count == 0 && instance.TryGetValue(type.Name, out var argument))
            return AstClone.Deep(argument) with { Location = type.Location };
        return type with { TypeArgs = [.. type.TypeArgs.Select(t => Substitute(t, instance))] };
    }

    /// <summary>The number of parameters a decorating block's entry takes
    /// from its union's transition, which come first.</summary>
    public static int LentParameterCount(TransitionEntry entry, UnionDecl stateUnion) =>
        LentEntry(entry, stateUnion)?.Params.Count ?? 0;

    /// <summary>The union's transition a decorating block's
    /// <paramref name="entry"/> takes (<see cref="TransitionEntry.LentFrom"/>),
    /// or null for an entry that takes none.</summary>
    public static TransitionEntry? LentEntry(TransitionEntry entry, UnionDecl stateUnion) =>
        entry.LentFrom is { } at && stateUnion.Transitions?.Entries is { } entries && at < entries.Count
            ? entries[at]
            : null;

    /// <summary>
    /// The block the docs and the editor show for <paramref name="block"/>:
    /// itself, or for a decorating block the union's graph with the shape's
    /// clauses after the union's on each arrow, as one machine reads it.
    /// With <paramref name="creation"/> the union's creation transitions are
    /// kept too, so a diagram starts where they enter. For display only:
    /// no pass binds or emits it.
    /// </summary>
    public static TransitionsBlock Displayed(TransitionsBlock block, UnionDecl? stateUnion, bool creation = false)
    {
        if (!Decorates(block) || stateUnion?.Transitions is not { } own || ReferenceEquals(own, block))
            return block;
        // Each of the shape's transitions by the union's transition it
        // takes, so overloads of one name stay apart and in order.
        var shapeEntries = block.Entries.Where(e => e.LentFrom is not null)
            .ToDictionary(e => e.LentFrom!.Value);
        var entries = new List<TransitionEntry>();
        for (var at = 0; at < own.Entries.Count; at++)
        {
            var declared = own.Entries[at];
            if (declared.IsCreation)
            {
                if (creation)
                    entries.Add(declared);
                continue;
            }
            if (!shapeEntries.TryGetValue(at, out var entry))
                continue;
            entries.Add(entry with
            {
                Arrows = [.. declared.Arrows.Select((arrow, index) =>
                    index < entry.Arrows.Count && entry.Arrows[index] is var mine
                        ? arrow with
                        {
                            Checks = [.. arrow.Checks, .. mine.Checks],
                            WithUpdates = mine.WithUpdates,
                            Fulfills = [.. arrow.Fulfills, .. mine.Fulfills],
                        }
                        : arrow)],
                OtherwiseRejects = declared.OtherwiseRejects,
                OtherwiseLocation = declared.OtherwiseLocation,
            });
        }
        return block with { Entries = entries };
    }

    private static string KindOf(AstNode host) => host is EntityDecl ? "entity" : "shape";

    private static string HostName(AstNode host) => host is EntityDecl entity ? entity.Name : ((ShapeDecl)host).Name;

    private sealed class ByReference : IEqualityComparer<AstNode>
    {
        public static readonly ByReference Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
