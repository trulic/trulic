using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>Checks numeric slots, list builders and declared payloads using the shared binder.</summary>
public static class NumericNarrowingAnalyzer
{
    /// <summary>
    /// What the offending slot is part of, which decides the REMEDY. An
    /// executable slot runs, so exact conversion fixes it. A <c>forall</c>
    /// row is not lowered: Z3 proves it, and the sampler evaluates it when Z3
    /// refuses, so its advice names both.
    /// </summary>
    private enum Surface { Executable, Forall }

    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, SymbolTable symbols, IReadOnlyList<ModuleDecl>? allModules = null)
    {
        var modules = allModules ?? [module];
        var (diagnostics, afterTyping) = Analyze(module, symbols, modules, ModuleAnalysis.Build(module, modules));
        return [.. diagnostics, .. afterTyping];
    }

    internal static (IReadOnlyList<Diagnostic> Diagnostics, IReadOnlyList<Diagnostic> AfterTyping) Analyze(
        ModuleDecl module, SymbolTable symbols, IReadOnlyList<ModuleDecl> modules,
        ModuleAnalysis analysis)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (symbols is null) throw new System.ArgumentNullException(nameof(symbols));

        var diagnostics = new List<Diagnostic>();
        if (analysis is null) throw new System.ArgumentNullException(nameof(analysis));

        // First wins on a duplicate module name, matching how `ModuleAnalysis`
        // indexes the same set. A duplicated name is TRULIC2060's business and
        // this rule must not throw on a program it is only inspecting.
        var lookup = new Dictionary<string, ModuleDecl>(System.StringComparer.Ordinal);
        foreach (var m in modules)
            if (!lookup.ContainsKey(m.Name))
                lookup[m.Name] = m;

        var unannotatedLets = UnannotatedLetValues(module);
        var (scopes, types, boundTypes, binders, initializers) = BinderMaps(module, analysis);
        var ctx = new Context(
            symbols,
            analysis,
            lookup,
            module.Name,
            new HashSet<AstNode>(ByReference.Instance),
            diagnostics)
        {
            Scopes = scopes,
            Types = types,
            BoundTypes = boundTypes,
            Binders = binders,
            Initializers = initializers,
            InferredLetValues = unannotatedLets.Values,
            InferredLetLeaves = unannotatedLets.Leaves,
            VisibleAliases = VisibleAliases.For(module, modules),
        };

        // A transition verify row's single input is a synthesized `CallExpr`
        // over the ENTRY's name, not a call of any function. Its slots are
        // paired against the entry's declaration here; the untyped sweep is
        // told to decline the node itself.
        foreach (var decl in module.Declarations)
        {
            var (declName, typeParams, fields, transitions) = decl switch
            {
                ShapeDecl s => (s.Name, s.TypeParams, s.Fields, s.Transitions),
                EntityDecl e => (e.Name, e.TypeParams, e.Fields, e.Transitions),
                UnionDecl u => (u.Name, u.TypeParams, (IReadOnlyList<FieldDecl>)[], u.Transitions),
                _ => (null, null, null, null),
            };
            if (declName is null || typeParams is null || fields is null || transitions is null)
                continue;

            foreach (var block in transitions.VerifyBlocks)
            {
                foreach (var assertion in block.Assertions)
                {
                    // A row of facts (#744) over a union with type cases is a
                    // list of its group's union: a type case's value stands in
                    // it as itself (#1241, D8). A row over a union without
                    // type cases stays untargeted, so a value of another type
                    // in it is still refused as a mixed list (probe 989).
                    var unions = ctx.Analysis is { } groups ? TransitionFacts.UnionsIn(groups) : null;
                    if (TransitionFacts.SequenceOf(assertion) is { } sequence
                        && TransitionFacts.GroupOf(transitions, sequence, ctx.Analysis, unions) is { } group
                        && unions?.Invoke(group.Union.Name) is { TypeCases.Count: > 0 })
                        TargetExpectedLists(sequence, new TypeRef("List", [group.Union], sequence.Location), ctx);
                    // The state a row of facts names to fold from (#744) is
                    // a value of the block's state, as a transition row's
                    // subject is: a record of the host or of another type, or
                    // a literal, there is refused here, not by the host.
                    if (TransitionFacts.FromStateOf(assertion) is { } from
                        && TransitionFacts.FromStateType(declName, fields, transitions) is { } state)
                        CheckValue(from, state, ctx, TransitionFacts.FromStatePosition(declName));
                    // A row's expected value is a value of its result, for a
                    // row of facts and a row that calls a transition alike: a
                    // value of another type could never equal it (#744).
                    // So is each field an `is { Field: value }` pattern names
                    // a value of that field's declared type.
                    if ((TransitionFacts.SequenceOf(assertion) is not null || assertion.TransitionHead() is not null)
                        && TransitionFacts.ExpectedValueType(declName, typeParams) is { } result)
                    {
                        if (assertion.Expected.EqualityValue is { } expected)
                            CheckValue(expected, result, ctx, TransitionFacts.ExpectedValuePosition(declName));
                        var resultFields = ctx.Analysis?.ConstructFields(result);
                        foreach (var item in assertion.Expected.PatternItems ?? [])
                            if (item.Field is { Path: [var name] } field
                                && resultFields?.FirstOrDefault(f => f.Name == name) is { } declared)
                                CheckValue(field.Value, declared.Type, ctx,
                                    $"field '{name}' of {TransitionFacts.ExpectedValuePosition(declName)}");
                    }
                    if (assertion.TransitionHead() is not { } head)
                        continue;
                    // Declined by POSITION, not by poisoning the entry's name.
                    // The head is call-shaped and is not a call, but that is a
                    // fact about where it sits: an entry name is not
                    // constructible in an expression, so poisoning the spelling
                    // costs every module an ordinary function that shares it.
                    // `probes/763-a-transition-entry-does-not-poison-a-spelling`
                    // pins both halves.
                    ctx.NotCalls.Add(head);
                    // The slot's owner is the entry the row names, not the
                    // entity: `amount` is a parameter of `Pay`, and `Order`
                    // declares no such thing for an author to find.
                    var entryName = ((IdentifierExpr)head.Target).Name;
                    foreach (var slot in DeclaredRowSlots(assertion, ctx))
                        CheckValue(slot.Input, slot.Declared!, ctx,
                            slot.SourceIn($"transition '{entryName}'"));
                }
            }
        }

        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case FunctionDecl func:
                    // Return sites: every expression the emitter lowers into
                    // `return …;`, checked against the declared return type.
                    if (func.Body is { } body)
                        WalkReturns(body, func.ReturnType, isReturnPosition: true, ctx);
                    CheckRowInputs(func, ctx);
                    break;

                case TypeAliasDecl alias:
                    foreach (var assertion in alias.VerifyBlocks.SelectMany(b => b.Assertions))
                    {
                        foreach (var slot in DeclaredRowSlots(assertion, ctx))
                            CheckValue(slot.Input, slot.Declared!, ctx, $"input of type alias '{alias.Name}'");
                        if (assertion.Expected.EqualityValue is { } expected)
                            CheckValue(expected, alias.BaseType, ctx,
                                $"expected value of type alias '{alias.Name}'");
                    }
                    break;

                case ShapeDecl s:
                    WalkStructureMembers(s.Name, s.Fields, s.Examples, s.Transitions, ctx, module);
                    break;

                case EntityDecl e:
                    WalkStructureMembers(e.Name, e.Fields, e.Examples, e.Transitions, ctx, module);
                    break;

                case UnionDecl u:
                    WalkStructureMembers(u.Name, [], [], u.Transitions, ctx, module, u);
                    break;
            }
        }

        // Construction-field and call-argument landing sites over every
        // expression the module carries. Riding the shared enumeration is what
        // reaches the surfaces nothing lowers — a `forall` row and its `where`
        // filter — without this consumer knowing they exist (#839).
        // The claim roots are walked first and skipped in the module-wide pass:
        // the diagnostic is the same, the remedy is not.
        var claimNodes = new HashSet<AstNode>(ByReference.Instance);
        foreach (var root in ExpressionRootEnumerator.ClaimRoots(module))
        {
            claimNodes.Add(root.Node);
            if (root.PayloadOnly) ctx.NotCalls.Add(root.Node);
            var claimCtx = ctx with { Surface = Surface.Forall, Scope = root.Scope };
            WalkValueSites(root.Node, claimCtx);
            WalkPatternSites(root.Node, root.Scope, claimCtx);
        }

        var lowered = new HashSet<AstNode>(
            ExpressionRootEnumerator.EmittedRoots(module, analysis.BuiltOver).Select(root => root.Node), ByReference.Instance);
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            if (claimNodes.Contains(root.Node))
                continue;
            if (root.PayloadOnly) ctx.NotCalls.Add(root.Node);
            if (root is { Expectation: true, Node: FieldAssignment field }
                && analysis.Typed.SlotAt(field.Value) is { } fieldSlot)
                TargetExpectedLists(field.Value, fieldSlot.Type, ctx);
            WalkValueSites(root.Node, ctx with { Scope = root.Scope, Lowered = lowered.Contains(root.Node) });
            WalkPatternSites(root.Node, root.Scope, ctx);
        }

        // A targeted fold accumulates at its slot, so the analyzers after this
        // one read the step's accumulator there (#1217). A built-in element is
        // this owner's to judge in the step (an item `add` gives it), so only
        // a list of a declared element is published.
        foreach (var targeted in ctx.ListSlotOfFold)
        {
            if (analysis.BindType(targeted.Value) is { } accumulator
                && analysis.ResolveBaseType(accumulator)?.Base is
                    { Identity: BoundTypeIdentity.BuiltIn { Name: "List" }, TypeArguments: [var element] }
                && analysis.ResolveBaseType(element)?.Base.Identity is BoundTypeIdentity.Declared)
            {
                analysis.PublishFoldSlot((CallExpr)targeted.Key, accumulator);
            }
        }
        return (diagnostics, ctx.AfterTyping);
    }

    /// <summary>
    /// A specification row's implicit input tuple is a CALL of the enclosing
    /// function, so each input binds into a declared slot — the same pairing
    /// <c>ManifestEmitter.BuildFunctionCall</c> lowers and
    /// <c>SmtEncoder.EncodeAssertion</c> encodes. A division written into an
    /// integer slot is therefore a narrowing on every row surface: a
    /// <c>verify</c> row is lowered, and Roslyn refuses a <c>decimal</c> in a
    /// <c>long</c>; a <c>forall</c> row is not lowered at all, so the
    /// narrowing reached the encoder untyped (#838, #839).
    /// <para>
    /// The pairing itself is the typing pass's, read from the table
    /// (<see cref="TypedModule.RowSlotsOf"/>), not re-derived here: it is not
    /// the raw index, and getting it wrong pairs a leading capability with the
    /// first parameter. Every slot the table holds is
    /// checked, capability slots included — the rule keys on the slot's
    /// DECLARED TYPE, so a capability that is one day numeric joins it rather
    /// than sitting in an unchecked position.
    /// </para>
    /// </summary>
    private static void CheckRowInputs(FunctionDecl func, Context ctx)
    {
        foreach (var block in func.VerifyBlocks)
        {
            CheckAssertionInputs(block.Assertions, func, ctx);
            // A list literal in the expected value takes the return slot's
            // element, as the manifest lowers it (`ManifestEmitter`). The row
            // operator owns whether the value fits the slot (TRULIC2116).
            foreach (var assertion in block.Assertions)
            {
                if (assertion.Expected.EqualityValue is { } expected)
                {
                    TargetExpectedLists(expected, func.ReturnType, ctx);
                    if (assertion.Expected.ComparisonOp is "==" or "!=")
                        CheckExpectedResults(expected, ExternContracts.GetSuccessType(func), held: false, ctx);
                }
                if (assertion.Expected.RejectsValue is { } rejected)
                    CheckRejectedPayload(rejected, ctx);
            }
        }
        foreach (var block in func.ForallBlocks)
            CheckAssertionInputs(block.Assertions, func, ctx with { Surface = Surface.Forall });
    }

    /// <summary>
    /// A row's expected value is written at the function's result type, so a
    /// stored container it holds under a branch or a builder lands there as a
    /// returned one does (#1465): each result is judged by the stored-container
    /// rule, routed as <see cref="CheckValue"/> routes a returned value. A value
    /// that types as a whole other than the slot, and a value held by no
    /// branch or builder, are the row operator's (TRULIC2116), except a stored
    /// container the row lands at an alias over the result
    /// (<see cref="LandsAtTheAlias"/>), which is judged as a returned one.
    /// </summary>
    private static void CheckExpectedResults(AstNode value, TypeRef slot, bool held, Context ctx)
    {
        if (ctx.Analysis is not { } analysis)
            return;
        if (!held)
        {
            var scopes = Scopes.At(value, ctx);
            if (Binding.ExpressionTypes.Read(
                    Unwrap(value), scopes.Scope, scopes.Types, scopes.BoundTypes, analysis, scopes.Binders) is { } whole
                && !(analysis.BindType(slot) is { } bound && ModuleAnalysis.SameType(whole, bound)))
            {
                if (LandsAtTheAlias(whole, slot, analysis))
                {
                    if (ListSlotOf(slot, ctx) is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments.Count: 1 })
                        ReportIfOptionPayloadMismatch(value, slot, ctx, null);
                    else
                        ReportIfStoredElementMismatch(value, slot, ctx, null);
                }
                return;
            }
        }
        if (ResultFlow.Branches(value))
        {
            foreach (var leaf in ResultFlow.Leaves(value))
                CheckExpectedResults(leaf, slot, held: true, ctx);
            return;
        }
        var element = ListElementTarget(slot, ctx);
        switch (Unwrap(value))
        {
            case ListExpr list when element is not null:
                foreach (var item in list.Elements)
                    CheckExpectedResults(item, element, held: true, ctx);
                return;
            case ConstructExpr { Type: { Name: "Map", TypeArgs.Count: 0 } } map
                when ListSlotOf(slot, ctx) is
                    { Identity: BoundTypeIdentity.BuiltIn { Name: "Map" }, TypeArguments: [var keyType, var entryType] }:
                foreach (var entry in map.Assignments.Where(a => a.IsMapEntry))
                {
                    CheckExpectedResults(entry.Key!, keyType.Type, held: true, ctx);
                    CheckExpectedResults(entry.Value, entryType.Type, held: true, ctx);
                }
                return;
            case CallExpr call when element is not null && ElementCallbackBodyOf(call) is { } body:
                CheckExpectedResults(body, element, held: true, ctx);
                return;
            case CallExpr repeat when element is not null && ListBuilders.IsRepeat(repeat):
                CheckExpectedResults(repeat.Arguments[0], element, held: true, ctx);
                return;
            case CallExpr added when element is not null && ListBuilders.AddedTo(added) is var (receiver, _):
                // A receiver takes the slot only where it branches; else its
                // own items type it (TRULIC2121), and the added item is the
                // `add` rule's (TRULIC2132).
                if (ResultFlow.BranchesBelow(receiver))
                    CheckExpectedResults(receiver, slot, held, ctx);
                return;
            case SomeExpr some when OptionPayloadOf(slot, ctx) is { } payload:
                CheckExpectedResults(some.Value, payload, held: true, ctx);
                return;
            case var result when held
                && ListSlotOf(slot, ctx)?.Identity is BoundTypeIdentity.BuiltIn { Name: "List" or "Map" or "Option" or "Result" }:
                ReportIfStoredElementMismatch(result, slot, ctx, null);
                return;
        }
    }

    /// <summary>
    /// Whether a row lands its expected stored container <paramref name="value"/>
    /// at the alias <paramref name="slot"/> over the result, as the manifest
    /// writes it (<c>ExpressionEmitter.EmitAliasExpectation</c>): the two
    /// sides join at a container the alias's base holds, so the value is
    /// built at that base, and the slot rules judge it there. A <c>List&lt;Count&gt;</c> beside an alias
    /// over a <c>List&lt;Money&gt;</c> joins at <c>List&lt;Decimal&gt;</c>,
    /// which lands at <c>List&lt;Money&gt;</c>, so the row builds the
    /// expectation there, and a <c>Count</c> element converts to no
    /// <c>Money</c> one. Where the join does not land at the base, the row
    /// compares at the join (<c>List&lt;Decimal&gt;</c> beside an alias over a
    /// <c>List&lt;Integer&gt;</c>), and the row operator judges it.
    /// </summary>
    private static bool LandsAtTheAlias(BoundType value, TypeRef slot, ModuleAnalysis analysis) =>
        analysis.BindType(slot) is { } bound
        && analysis.ResolveBaseType(bound) is { AliasHops: > 0, Base: var target }
        && Binding.ExpressionTypes.IsStoredContainer(value, analysis)
        && ConversionLattice.HasNumericComparisonValue(value, analysis)
        && ConversionLattice.ComparisonJoin(value, target, analysis) is { } common
        && ConversionLattice.StoredLands(common, target, analysis);

    /// <summary>
    /// A <c>rejects</c> expectation's payload values fill the member's fields
    /// as a construction's do (#1118, #1241). The constants are
    /// <see cref="RejectionRowAnalyzer"/>'s; a value of another kind, such as
    /// a variant at an <c>Integer</c> field or a text at an
    /// <c>Option&lt;String&gt;</c> one, is refused here, as it is in a body.
    /// </summary>
    private static void CheckRejectedPayload(AstNode rejected, Context ctx)
    {
        if (ctx.Analysis is not { } analysis)
            return;
        switch (rejected)
        {
            case ConstructExpr construct
                when (analysis.ConstructFields(construct.Type)
                      ?? (analysis.Typed.TypeOf(construct) is { } owner
                          ? analysis.VariantDomainOf(owner, analysis.VariantInjectionScope())
                              ?.PayloadOf(construct.Type.Name.Split('.')[^1])
                          : null)) is { } fields:
                foreach (var assignment in construct.Assignments)
                {
                    if (assignment.Path.Count == 1
                        && fields.FirstOrDefault(f => f.Name == assignment.Path[0]) is { } field
                        && !NamesAVariantOfTheSlot(assignment.Value, field.Type, analysis))
                    {
                        CheckPayloadValue(
                            assignment.Value, field.Type, ctx, $"field '{field.Name}' of '{construct.Type.Name}'");
                    }
                }
                break;
            case CallExpr { Target: var target } call
                when analysis.Typed.SymbolOf(target) is Binding.Symbol.Variant variant
                && analysis.VariantDomainOf(variant.Owner, analysis.VariantInjectionScope())?.PayloadOf(variant.Name)
                    is { } payload
                && payload.Count == call.Arguments.Count:
                for (var i = 0; i < payload.Count; i++)
                    if (!NamesAVariantOfTheSlot(call.Arguments[i], payload[i].Type, analysis))
                        CheckPayloadValue(
                        call.Arguments[i], payload[i].Type, ctx,
                        $"field '{payload[i].Name}' of '{TrulicExpressionFormatterName(target)}'");
                break;
        }
    }

    /// <summary>A value that branches is each of its results, checked as a
    /// body's value is; a constant RejectionRowAnalyzer reads.</summary>
    private static void CheckPayloadValue(AstNode value, TypeRef field, Context ctx, string source)
    {
        if (ResultFlow.Branches(value))
            CheckValue(value, field, ctx, source);
        else
            ReportIfKindsDiffer(value, field, ctx, source);
    }

    /// <summary>A bare head the slot's union declares is that variant in a
    /// <c>rejects</c> payload, whatever function shares its name (#989): the
    /// row lowers it so.</summary>
    private static bool NamesAVariantOfTheSlot(AstNode value, TypeRef slot, ModuleAnalysis analysis) =>
        TypeChecker.BareVariantSpelling(value) is { } name
        && analysis.BindType(slot) is { } slotType
        && analysis.VariantDomainOf(slotType, analysis.VariantInjectionScope())?.Declares(name) == true;

    private static string TrulicExpressionFormatterName(AstNode target) =>
        CodeGen.TrulicExpressionFormatter.Format(target);

    /// <summary>The slots the typing pass bound a row's inputs to that
    /// declare a type (<see cref="TypedModule.RowSlotsOf"/>).</summary>
    private static IEnumerable<RowSlot> DeclaredRowSlots(VerifyAssertion assertion, Context ctx) =>
        ctx.Analysis?.Typed.RowSlotsOf(assertion).Where(slot => slot.Declared is not null) ?? [];

    private static void CheckAssertionInputs(
        IReadOnlyList<VerifyAssertion> assertions, FunctionDecl func, Context ctx)
    {
        foreach (var assertion in assertions)
            foreach (var slot in DeclaredRowSlots(assertion, ctx))
                CheckValue(slot.Input, slot.Declared!, ctx, slot.SourceIn($"function '{func.Name}'"));
    }

    /// <summary>Identity, not value: two structurally identical nodes at
    /// different positions are different nodes, and only the node actually
    /// yielded at that position is declined.</summary>
    private sealed class ByReference : IEqualityComparer<AstNode>
    {
        public static readonly ByReference Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    /// <summary>Threaded state — the symbol table and the module analysis the
    /// owners are asked through, the module scope a spelling is resolved in,
    /// the call-SHAPED nodes that are not calls, and the diagnostic sink.</summary>
    private sealed record Context(
        SymbolTable Symbols,
        ModuleAnalysis? Analysis,
        IReadOnlyDictionary<string, ModuleDecl>? ModuleLookup,
        string? ConsumingModule,
        HashSet<AstNode> NotCalls,
        List<Diagnostic> Diagnostics)
    {
        public Surface Surface { get; init; } = Surface.Executable;

        /// <summary>Whether an emitter lowers the root being walked: a tag
        /// expectation is not lowered (<see cref="ExpressionRootEnumerator.EmittedRoots"/>).</summary>
        public bool Lowered { get; init; } = true;

        public List<Diagnostic> AfterTyping { get; } = [];

        /// <summary>The transition targets that build a state, whose payload
        /// <c>CheckBuiltStates</c> judges: the variant door declines them.</summary>
        public HashSet<AstNode> BuiltTargets { get; } = new(ByReference.Instance);

        /// <summary>The alias names the module being walked can spell. Held
        /// once: it is a property of the module and its imports, not of a
        /// node.</summary>
        public VisibleAliases VisibleAliases { get; init; }

        /// <summary>The two-scope question every door that reads a slot type
        /// off a DECLARATION has to ask, held once: <c>MemberTypeScope</c>
        /// memoises the consumer's import bindings, and one per node throws
        /// that away.</summary>
        public MemberTypeScope TypeScope { get; } = new(ModuleLookup, ConsumingModule);

        /// <summary>The value scope visible at the root being walked. A
        /// pattern's SUBJECT is usually a bound name — a parameter, a
        /// <c>forall</c> binding — so typing it needs the scope the root
        /// carries, and the enumerator that yields the root is what knows
        /// it.</summary>
        public IReadOnlyDictionary<string, string> Scope { get; init; } =
            new Dictionary<string, string>(0, System.StringComparer.Ordinal);

        /// <summary>
        /// The scope the BINDER threads to each node, keyed by node identity.
        /// The slot rule needs it and the division rule does not: a division is
        /// recognised syntactically, while "what type is this value" has to
        /// resolve a parameter or a <c>let</c> through the scope it is under.
        /// <para>
        /// Read from <see cref="Binding.BoundSites"/> rather than threaded by
        /// hand through this file's walk, so let-shadowing, lambda parameters,
        /// match-arm payload bindings and a proof's <c>forall</c> bindings all
        /// arrive the way every other consumer sees them.
        /// </para>
        /// </summary>
        public Dictionary<AstNode, IReadOnlyDictionary<string, string>> Scopes
        { get; init; } = new(0, ByReference.Instance);

        public Dictionary<AstNode, IReadOnlyDictionary<string, TypeRef>> Types
        { get; init; } = new(0, ByReference.Instance);

        public Dictionary<AstNode, IReadOnlyDictionary<string, BoundType>> BoundTypes
        { get; init; } = new(0, ByReference.Instance);

        public Dictionary<AstNode, ISet<string>> Binders
        { get; init; } = new(0, ByReference.Instance);

        public HashSet<AstNode> DirectListTargets
        { get; } = new(ByReference.Instance);

        /// <summary>The <c>map</c> callbacks a declared list slot reached,
        /// whose body took that slot's element; a constant callback no slot
        /// reached is the binder's <c>Integer</c> (#1075).</summary>
        public HashSet<AstNode> TargetedElementCallbacks
        { get; } = new(ByReference.Instance);

        /// <summary>The branches already refused for results with no common
        /// type (#1216), so a branch reached from two untargeted positions —
        /// an element of a list literal that is an unannotated <c>let</c>'s
        /// value — is refused once.</summary>
        public HashSet<AstNode> DisagreeingBranches
        { get; } = new(ByReference.Instance);

        /// <summary>Every value <see cref="CheckValue"/> judged at a slot,
        /// unwrapped, so a value a slot types is not read as one nothing
        /// types: the receiver of an <c>add</c> a declared list targets
        /// (#1216).</summary>
        public HashSet<AstNode> SlottedValues
        { get; } = new(ByReference.Instance);

        /// <summary>
        /// The initializer each binding in scope at a node captures
        /// (<see cref="Binding.BoundSite.BindingInitializers"/>), an untyped
        /// one included, which the binder's <c>let</c> equations leave out.
        /// </summary>
        public Dictionary<AstNode, IReadOnlyDictionary<string, AstNode>> Initializers
        { get; init; } = new(0, ByReference.Instance);

        /// <summary>
        /// The initializer of every <c>let</c> that states no type, by node
        /// identity. An annotated <c>let</c> is a declaration the emitter
        /// honours; an unannotated one lowers to <c>var</c>, so the binding
        /// takes the host type of the initializer alone.
        /// </summary>
        public HashSet<AstNode> InferredLetValues
        { get; init; } = new(ByReference.Instance);

        /// <summary>
        /// The list literals the initializer of an unannotated <c>let</c>
        /// routes a result through (<see cref="ListLeavesOf"/>), by node
        /// identity, each with that initializer: the leaf of an <c>if</c>,
        /// <c>match</c>, <c>table</c> or block takes the binding's host type
        /// as the initializer does.
        /// </summary>
        public Dictionary<AstNode, AstNode> InferredLetLeaves
        { get; init; } = new(ByReference.Instance);

        /// <summary>Every annotated <c>let</c> whose value a walk has checked
        /// against the annotation, by node identity, so the function-body walk
        /// and the module-wide walk check each one once.</summary>
        public HashSet<AstNode> CheckedLets { get; } = new(ByReference.Instance);

        /// <summary>Every list literal that seeds a <c>fold</c>, by node
        /// identity, recorded as the value walk passes the call.</summary>
        public HashSet<AstNode> FoldSeeds { get; } = new(ByReference.Instance);

        /// <summary>The fold seeds a declared list slot reached, by node
        /// identity: recorded by <see cref="CheckValue"/> for every slot that
        /// targets the fold and resolves to a list — a direct <c>List&lt;T&gt;</c>,
        /// an alias over one, a variant payload of one — and by the annotated
        /// <c>let</c> walk. A slot of another type gives the seed no element
        /// (the emitter's scalar path writes the bare literal), so it does not
        /// count. A seed in <see cref="FoldSeeds"/> and not here is one no
        /// declared list type reaches, which is the only evidence the
        /// empty-seed rule refuses on (#784).</summary>
        public HashSet<AstNode> TargetedFoldSeeds { get; } = new(ByReference.Instance);

        /// <summary>Every <c>None</c> that is the whole value of an unannotated
        /// <c>let</c> or a <c>fold</c> seed, by node identity, each a result
        /// leaf where the value branches, each with whether it seeds a fold:
        /// the host reads the binding's or the accumulator's type from it
        /// alone (#1213). A seed an <c>Option</c> slot reaches is in
        /// <see cref="TargetedFoldSeeds"/>.</summary>
        public Dictionary<AstNode, bool> UntypedNones { get; } = new(ByReference.Instance);

        /// <summary>The list slot each targeted <c>fold</c> fills, or the
        /// <c>Option</c> slot of one seeded with <c>None</c> (#1213), by call
        /// identity: a seed the slot builds accumulates at that slot, as the
        /// emitter lowers it.</summary>
        public Dictionary<AstNode, TypeRef> ListSlotOfFold { get; } = new(ByReference.Instance);

        /// <summary>The binder's scope at <paramref name="node"/>, or the
        /// root's when the walk did not reach it — declining upward rather
        /// than answering with a scope that is not this node's.</summary>
        public IReadOnlyDictionary<string, string> ScopeAt(AstNode node) =>
            Scopes.TryGetValue(node, out var scope) ? scope : Scope;

        public IReadOnlyDictionary<string, TypeRef> TypesAt(AstNode node) =>
            Types.TryGetValue(node, out var types) ? types : NoTypes;

        public IReadOnlyDictionary<string, BoundType> BoundTypesAt(AstNode node) =>
            BoundTypes.TryGetValue(node, out var types) ? types : NoBoundTypes;

        public ISet<string>? BindersAt(AstNode node) =>
            Binders.TryGetValue(node, out var binders) ? binders : null;

        private static readonly Dictionary<string, TypeRef> NoTypes =
            new(0, System.StringComparer.Ordinal);
        private static readonly Dictionary<string, BoundType> NoBoundTypes =
            new(0, System.StringComparer.Ordinal);
    }

    // -------------------------------------------------------------------------
    // Return positions (mirrors BlockReturnSemantics / TaintAnalyzer)
    // -------------------------------------------------------------------------

    /// <summary>
    /// The binder's scope at every node the module's expressions reach, keyed
    /// by node identity.
    /// <para>
    /// The roots come from <see cref="ExpressionRootEnumerator"/> — the owner of
    /// "every expression this module carries" — so the map covers the
    /// <c>verify</c> (with or without <c>forall</c>) rows, <c>example</c>
    /// values and <c>@Tag(…)</c> arguments as well as the executable roots, and
    /// each root arrives with the scope that root actually has. Asking
    /// <c>CodeRootEnumerator</c> instead would leave every claim row's value
    /// untyped, which is the blindness that enumerator documents.
    /// </para>
    /// </summary>
    private static (Dictionary<AstNode, IReadOnlyDictionary<string, string>> Scopes,
                    Dictionary<AstNode, IReadOnlyDictionary<string, TypeRef>> Types,
                    Dictionary<AstNode, IReadOnlyDictionary<string, BoundType>> BoundTypes,
                    Dictionary<AstNode, ISet<string>> Binders,
                    Dictionary<AstNode, IReadOnlyDictionary<string, AstNode>> Initializers)
        BinderMaps(ModuleDecl module, ModuleAnalysis analysis)
    {
        var scopes = new Dictionary<AstNode, IReadOnlyDictionary<string, string>>(
            ByReference.Instance);
        var types = new Dictionary<AstNode, IReadOnlyDictionary<string, TypeRef>>(
            ByReference.Instance);
        var boundTypes = new Dictionary<AstNode, IReadOnlyDictionary<string, BoundType>>(
            ByReference.Instance);
        var binders = new Dictionary<AstNode, ISet<string>>(ByReference.Instance);
        var initializers = new Dictionary<AstNode, IReadOnlyDictionary<string, AstNode>>(
            ByReference.Instance);
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            foreach (var site in BoundSites.Collect(root, analysis, _ => true))
            {
                scopes[site.Node] = site.Scope;
                types[site.Node] = site.Types;
                boundTypes[site.Node] = site.BoundTypes;
                binders[site.Node] = site.Binders;
                initializers[site.Node] = site.BindingInitializers;
            }
        }
        return (scopes, types, boundTypes, binders, initializers);
    }

    /// <summary>
    /// Every <c>let</c> initializer in the module whose binding states no
    /// type. Keyed by node identity, which is what tells an unannotated
    /// <c>let n = 1</c> from a <c>let n: Integer = 1</c> that binds the same
    /// initializer text to the same inferred name.
    /// </summary>
    private static (HashSet<AstNode> Values, Dictionary<AstNode, AstNode> Leaves) UnannotatedLetValues(ModuleDecl module)
    {
        var values = new HashSet<AstNode>(ByReference.Instance);
        var leaves = new Dictionary<AstNode, AstNode>(ByReference.Instance);
        foreach (var root in ExpressionRootEnumerator.Enumerate(module))
            Collect(root.Node);
        return (values, leaves);

        void Collect(AstNode node)
        {
            if (node is LetStatement { TypeAnnotation: null } let)
            {
                values.Add(let.Value);
                foreach (var leaf in ListLeavesOf(let.Value))
                    leaves[leaf] = let.Value;
            }
            foreach (var child in AstWalk.Children(node))
                Collect(child);
        }
    }

    private static void WalkReturns(Block block, TypeRef returnType, bool isReturnPosition, Context ctx)
    {
        foreach (var stmt in block.Statements)
        {
            switch (stmt)
            {
                case ReturnStatement ret:
                    CheckValue(ret.Value, returnType, ctx);
                    break;

                case LetStatement { TypeAnnotation: { } annotation } let:
                    ctx.CheckedLets.Add(let);
                    CheckValue(let.Value, annotation, ctx);
                    break;

                case IfStatement ifs:
                    // Each branch inherits the enclosing return position: in tail
                    // position the branch's trailing expression is emitted as a
                    // `return …;` (BlockReturnSemantics / EmitBlock).
                    WalkReturns(ifs.ThenBlock, returnType, isReturnPosition, ctx);
                    if (ifs.ElseBlock is { } elseBlock)
                        WalkReturns(elseBlock, returnType, isReturnPosition, ctx);
                    break;

                case ExprStatement { Expression: MatchExpr match } when BlockReturnSemantics.IsStatementShaped(match):
                    WalkMatchReturns(match, returnType, isReturnPosition: true, ctx);
                    break;
            }
        }

        if (block.TrailingExpr is null)
            return;

        // A statement-shaped trailing match lowers to a switch statement whose
        // arms return themselves; every other trailing expression returns its
        // own value.
        if (block.TrailingExpr is MatchExpr trailingMatch && BlockReturnSemantics.IsStatementShaped(trailingMatch))
        {
            WalkMatchReturns(trailingMatch, returnType, isReturnPosition, ctx);
            return;
        }

        if (isReturnPosition)
            CheckValue(block.TrailingExpr, returnType, ctx);
    }

    private static void WalkMatchReturns(MatchExpr match, TypeRef returnType, bool isReturnPosition, Context ctx)
    {
        foreach (var arm in match.Arms)
        {
            switch (arm.Body)
            {
                case Block armBlock:
                    WalkReturns(armBlock, returnType, isReturnPosition, ctx);
                    break;
                case ReturnStatement ret:
                    CheckValue(ret.Value, returnType, ctx);
                    break;
                default:
                    // An expression arm of a statement-shaped match lowers to
                    // `case …: return <expr>;` in return position.
                    if (isReturnPosition)
                        CheckValue(arm.Body, returnType, ctx);
                    break;
            }
        }
    }

    /// <summary>
    /// Checks a value expression against a required type. If-expression branches,
    /// match-arm bodies, and a block's trailing expression each produce the
    /// value, so the requirement flows into them; an <c>ExprStatement</c> wrapper
    /// (how a plain match arm body is stored) is unwrapped first; every other form
    /// is tested directly for a narrowing division.
    /// </summary>
    private static void CheckValue(AstNode value, TypeRef requiredType, Context ctx, string? source = null)
    {
        ctx.SlottedValues.Add(Unwrap(value));
        if (ctx.Analysis is { } analysis)
        {
            var node = Unwrap(value);
            if (analysis.Typed.JoinAt(node)?.RefusedSiblings == true) return;
            var slot = analysis.Typed.MisfitSlotAt(node) ?? analysis.Typed.SlotAt(node) ?? analysis.BindType(requiredType);
            if (slot is not null && analysis.Typed.TypeOf(node) is { } actual
                && ConversionLattice.Siblings(actual, slot, analysis) is not null)
                return;
        }
        // A value that branches is each of its results: a row's result is the
        // table's value as an arm's body is a match's (#888), and the
        // decision-table spelling of a program the match spelling refuses is
        // refused the same way. The binder owns which values branch.
        if (ResultFlow.Branches(value))
        {
            foreach (var leaf in ResultFlow.Leaves(value))
                CheckValue(leaf, requiredType, ctx, source);
            return;
        }
        switch (Unwrap(value))
        {
            case ListExpr list when ListElementTarget(requiredType, ctx) is { } elementType:
                ctx.DirectListTargets.Add(list);
                foreach (var element in list.Elements)
                    CheckValue(element, elementType, ctx, source);
                return;
            case ConstructExpr { Type: { Name: "Map", TypeArgs.Count: 0 } } map
                when ListSlotOf(requiredType, ctx) is
                    { Identity: BoundTypeIdentity.BuiltIn { Name: "Map" }, TypeArguments: [var keyType, var entryType] }:
                foreach (var entry in map.Assignments.Where(a => a.IsMapEntry))
                {
                    CheckValue(entry.Key!, keyType.Type, ctx, source);
                    CheckValue(entry.Value, entryType.Type, ctx, source);
                }
                return;
            case CallExpr map when ElementCallbackBodyOf(map) is { } body
                                   && ListElementTarget(requiredType, ctx) is { } mappedElement
                                   && (IsTargetTypedBody(body)
                                       || ListElementTarget(mappedElement, ctx) is not null
                                       || IsOptionSlot(mappedElement, ctx)):
                // A `map` callback that gives a constant gives the element of
                // the list the call fills (#1075): the emitter writes the
                // callback at the slot's element, so a constant the element
                // cannot hold is refused as it is at the element itself. A
                // callback at a list element, `xss.map(xs => [1])` at a
                // `List<List<Integer>>`, lands its body at that element too
                // (ExpressionEmitter.EmitElementCallback), so the body is
                // judged there: a literal takes the inner element, a scalar
                // fills no list, a declared list is judged at its element. A
                // body that builds a list or an `Option` is judged at the
                // element whatever the element is, because a list fills no
                // scalar element and a `Some` takes its payload from the slot.
                ctx.TargetedElementCallbacks.Add(map);
                CheckValue(body, mappedElement, ctx, source);
                return;
            case CallExpr repeat when ListBuilders.IsRepeat(repeat)
                                      && ListElementTarget(requiredType, ctx) is { } repeatedElement:
                // `List.Repeat(item, count)` builds the list of its slot as a
                // literal does (#1132): the emitter writes the item at the
                // slot's element, so the item takes the element here as a
                // literal's elements do, at a return or as a fold's seed.
                CheckValue(repeat.Arguments[0], repeatedElement, ctx, source);
                return;
            case CallExpr added when ListBuilders.AddedTo(added) is var (receiver, item)
                                     && ListElementTarget(requiredType, ctx) is { } addedElement:
                // `builder.add(item)` builds the list of its slot as the
                // builder does: the receiver takes the slot, and the added
                // item takes the slot's element as the receiver's do.
                CheckValue(receiver, requiredType, ctx, source);
                CheckValue(item, addedElement, ctx, source);
                return;
            case CallExpr noneFold when FoldSeedOf(noneFold) is { } noneSeed && IsOptionSlot(requiredType, ctx)
                                        && ResultFlow.Leaves(noneSeed).All(IsNone):
                // A `None` seed takes the `Option` the fold fills, as the
                // emitter types it (ExpressionEmitter.EmitAggregateArgs).
                foreach (var leaf in ResultFlow.Leaves(noneSeed))
                    ctx.TargetedFoldSeeds.Add(Unwrap(leaf));
                if (ctx.Analysis?.BindType(requiredType) is { } optionSlot)
                    ctx.Analysis.PublishFoldSlot(noneFold, optionSlot);
                // The step's result is the next accumulator, so each result of
                // it fills the slot the fold fills, as the emitter lowers it:
                // `Some(x)` there is judged as a `Some` at the slot is.
                ctx.ListSlotOfFold[noneFold] = requiredType;
                if (RetypeFoldCallback(noneFold, ctx) is { } noneStep)
                    CheckValue(noneStep, requiredType, ctx, source);
                return;
            case CallExpr fold when FoldSeedOf(fold) is { } seed && SeedTakesTheSlot(seed):
                // A fold's seed is its accumulator, and the accumulator is the
                // value the fold leaves in this slot (#784). The seed literal
                // therefore takes the slot the way a bare literal does, and the
                // emitter threads the same slot into it; a seed that is an
                // `if`, `match` or `table` of literals routes each result the
                // same way. At a slot that is a list through any alias the
                // literal leaves are recorded, so the empty-seed rule never
                // refuses a seed a declared list type reaches, and the seed
                // takes the slot as a bare literal or a `List.Repeat` does.
                // A seed that is itself an intrinsic call, a `map` or a nested
                // `fold`, takes the slot as that call does at a return.
                if (ListElementTarget(requiredType, ctx) is not null)
                {
                    ctx.ListSlotOfFold[fold] = requiredType;
                    var step = RetypeFoldCallback(fold, ctx);
                    foreach (var leaf in ListLeavesOf(seed))
                        ctx.TargetedFoldSeeds.Add(leaf);
                    CheckValue(seed, requiredType, ctx, source);
                    // The step's result is the next accumulator, so an item
                    // it adds takes the slot's element, as an item added at
                    // the slot does: `acc.add(x)` over a `List<Decimal>` at a
                    // `List<Integer>` is refused, not the host's CS1503.
                    if (step is not null && ListElementTarget(requiredType, ctx) is { } stepElement)
                    {
                        foreach (var result in ResultFlow.Leaves(step))
                        {
                            for (var added = Unwrap(result);
                                 added is CallExpr
                                 {
                                     Target: MemberAccessExpr { Object: var receiver, MemberName: "add" },
                                     Arguments: [var item],
                                 };
                                 added = Unwrap(receiver))
                            {
                                ctx.Analysis?.PublishFoldStepItem(item);
                                CheckValue(item, stepElement, ctx, source);
                            }
                        }
                    }
                    return;
                }
                if (!ReportIfNarrowing(fold, requiredType, ctx, source))
                    ReportIfSlotMismatch(fold, requiredType, ctx, source);
                return;
            case SomeExpr some when OptionPayloadOf(requiredType, ctx) is { } containerPayload
                                    && (ListElementTarget(containerPayload, ctx) is not null
                                        || IsOptionSlot(containerPayload, ctx)
                                        || IsBytesSlot(containerPayload, ctx)
                                        || ctx.Analysis?.BindType(containerPayload) is { } bound
                                            && ctx.Analysis.DeclarationOf(bound)?.Declaration is UnionDecl { TypeCases.Count: > 0 }
                                        || ResultFlow.Branches(some.Value)):
                // EmitSomeAt lowers the written payload as a bare value at its
                // slot. The stored Option conversion has its own payload rule.
                CheckValue(some.Value, containerPayload, ctx, source);
                return;
            case var unwrapped:
                CheckSlotValue(unwrapped, requiredType, ctx, source);
                return;
        }
    }

    /// <summary>The rules a value that routes nowhere further is judged by at
    /// its slot.</summary>
    private static void CheckSlotValue(AstNode unwrapped, TypeRef requiredType, Context ctx, string? source)
    {
        // A plain integer literal at an `Integer` slot is
        // TRULIC2054's (IntegerRangeAnalyzer); every other whole-number
        // constant past its slot's range is TRULIC2142's.
        var literalRange = ctx.Analysis is { } analysis
            ? IntegerRangeAnalyzer.CheckSlotLiterals(
                unwrapped, requiredType, analysis, ctx.ScopeAt(unwrapped))
            : [];
        ctx.Diagnostics.AddRange(literalRange);
        if (literalRange.Count == 0)
            ReportIfConstantOutsideRange(unwrapped, requiredType, ctx, source);
        ReportIfByteElementOutsideRange(unwrapped, requiredType, ctx, source);
        // Division has its specific exact-conversion remedy.
        if (!ReportIfNarrowing(unwrapped, requiredType, ctx, source))
            ReportIfSlotMismatch(unwrapped, requiredType, ctx, source);
    }

    /// <summary>
    /// A whole-number constant at a slot of a built-in numeric width is judged
    /// by its VALUE (#1035, <c>TRULIC2142</c>): the slot target-types the
    /// constant, so the host saw a constant its type cannot hold (CS0031,
    /// CS0266, CS0220) or no literal at all (CS1021). The constant is folded
    /// exactly (<see cref="WholeNumberConstants"/>) and read against the range
    /// the emitter's type mapping gives the width. A <c>Some</c> of a constant
    /// at an <c>Option</c> slot is judged at the payload, as the bare constant
    /// is, through each written <c>Option</c> layer. An alias slot declines as every rule here does
    /// (<see cref="IsTheBuiltInItself"/>); a width with no host range declines.
    /// </summary>
    private static void ReportIfConstantOutsideRange(
        AstNode value, TypeRef requiredType, Context ctx, string? source)
    {
        var where = source is null ? "here" : $"here by {source}";
        if (Unwrap(value) is SomeExpr some)
        {
            // A `Some` inside a `Some` is judged a layer down, at the slot's
            // payload, written or through an alias, as the emitter writes it
            // (EmitSomeAt).
            if (Unwrap(some.Value) is SomeExpr && OptionPayloadOf(requiredType, ctx) is { } inner)
            {
                ReportIfConstantOutsideRange(some.Value, inner, ctx, source);
                return;
            }
            if (OptionPayloadWidthOf(requiredType, ctx) is not var (payloadWidth, lead))
                return;
            // A payload that branches is each of its results, as a bare slot's
            // value is in CheckValue.
            if (ResultFlow.Branches(some.Value))
            {
                foreach (var leaf in ResultFlow.Leaves(some.Value))
                    ReportConstantOutsideRange(leaf, payloadWidth, lead, leaf, requiredType.Format(), where, ctx);
                return;
            }
            ReportConstantOutsideRange(some.Value, payloadWidth, lead, some, requiredType.Format(), where, ctx);
            return;
        }
        if (WidthOf(requiredType, ctx) is { } width)
            ReportConstantOutsideRange(value, width, HoldsLead(requiredType.Name, width), value, requiredType.Format(), where, ctx);
    }

    /// <summary>
    /// A list literal at a <c>Bytes</c> slot is a byte string, and each
    /// element is one byte (#1246): an element is a whole-number constant, a
    /// literal (decimal or hexadecimal) or constant arithmetic over literals,
    /// and it is judged against 0..255, the range a byte holds, where the host
    /// refused it as a constant <c>byte</c> cannot hold (CS0031). An element
    /// that is no constant, a parameter, a <c>let</c>, a <c>String</c> or a
    /// <c>Decimal</c>, is refused too, where the host refused the value it is
    /// (CS0266, CS0029); the message names the constructors that build a
    /// <c>Bytes</c> from a value. The slot is the built-in itself or an alias
    /// over it.
    /// </summary>
    private static void ReportIfByteElementOutsideRange(
        AstNode value, TypeRef requiredType, Context ctx, string? source)
    {
        if (Unwrap(value) is not ListExpr list || !IsBytesSlot(requiredType, ctx))
            return;
        var where = source is null ? "here" : $"here by {source}";
        foreach (var element in list.Elements)
        {
            var spelled = CodeGen.TrulicExpressionFormatter.Format(element);
            if (FoldByte(element) is not { } folded)
            {
                // An element that types as nothing is another rule's
                // (an undefined name), so it is not reported twice.
                if (TypesAsNothing(element, ctx))
                    continue;
                ctx.Diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.WholeNumberConstantOutsideSlotRange,
                    $"`{spelled}` cannot be an element of the `{requiredType.Format()}` slot required {where}: "
                    + "an element of a `Bytes` literal is one byte, a constant from 0 to 255. Write a constant "
                    + "in that range, or build the value with `Bytes.FromHex` or `Bytes.FromString`.",
                    DiagnosticSeverity.Error,
                    element.Location));
                continue;
            }
            if (folded >= 0 && folded <= 255)
                continue;
            var shown = IsByteArithmetic(element) ? $" (its value is {folded})" : string.Empty;
            ctx.Diagnostics.Add(new Diagnostic(
                DiagnosticCodes.WholeNumberConstantOutsideSlotRange,
                $"`{spelled}`{shown} cannot be an element of the `{requiredType.Format()}` slot required {where}: "
                + "an element of a `Bytes` literal is one byte, which holds 0 to 255. Write a value in that range.",
                DiagnosticSeverity.Error,
                element.Location));
        }
    }

    /// <summary>The value of a <c>Bytes</c> literal element, folded exactly:
    /// a <see cref="WholeNumberConstants"/> constant, where a hexadecimal
    /// literal is one too, as the host reads <c>0xff</c> in
    /// <c>new byte[] { 0xff }</c>; null for any other element.</summary>
    private static System.Numerics.BigInteger? FoldByte(AstNode node) => node switch
    {
        ExprStatement statement => FoldByte(statement.Expression),
        LiteralExpr { Kind: LiteralKind.HexByte, RawValue: var raw }
            when raw.Length > 2
                 && System.Numerics.BigInteger.TryParse(
                     "0" + raw.Substring(2), System.Globalization.NumberStyles.AllowHexSpecifier,
                     System.Globalization.CultureInfo.InvariantCulture, out var hex)
            => hex,
        UnaryExpr { Operator: "-", Operand: var negated } => -FoldByte(negated),
        BinaryExpr { Operator: "+" or "-" or "*" } binary
            when FoldByte(binary.Left) is { } left && FoldByte(binary.Right) is { } right
            => binary.Operator switch
            {
                "+" => left + right,
                "-" => left - right,
                _ => left * right,
            },
        _ => WholeNumberConstants.Fold(node),
    };

    /// <summary>Whether a <c>Bytes</c> element is constant arithmetic, so the
    /// message shows the value it folds to.</summary>
    private static bool IsByteArithmetic(AstNode node) =>
        FoldByte(node) is not null
        && (node is ExprStatement statement ? statement.Expression : node)
            is BinaryExpr or UnaryExpr { Operand: not LiteralExpr };

    private static bool IsBytesSlot(TypeRef slot, Context ctx)
    {
        if (slot.TypeArgs.Count != 0)
            return false;
        if (!ctx.VisibleAliases.Shadows(slot.Name))
            return string.Equals(slot.Name, "Bytes", System.StringComparison.Ordinal);
        return ctx.Analysis is { } analysis
               && analysis.BindType(slot) is { } bound
               && analysis.ResolveBaseType(bound)?.Base is
                   { Identity: BoundTypeIdentity.BuiltIn { Name: "Bytes" }, TypeArguments.Count: 0 };
    }

    /// <summary>The subject of "… holds lo to hi": the width itself, or the
    /// alias the author wrote and the width it is.</summary>
    private static string HoldsLead(string spelled, string width) =>
        string.Equals(spelled, width, System.StringComparison.Ordinal)
            ? TypeProse.Describe(width)
            : $"`{spelled}` is {TypeProse.Describe(width)}, which";

    /// <summary>The payload of an <c>Option</c> slot, spelled directly or
    /// through an alias over the <c>Option</c>; null for any other slot.</summary>
    private static TypeRef? OptionPayloadOf(TypeRef slot, Context ctx)
    {
        if (slot is { Name: "Option", TypeArgs: [var payload] } && !ctx.VisibleAliases.Shadows("Option"))
            return payload;
        return ctx.Analysis is { } analysis
               && ctx.VisibleAliases.Shadows(slot.Name)
               && analysis.BindType(slot) is { } bound
               && analysis.ResolveBaseType(bound)?.Base is
                   { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [{ } payloadType] }
            ? payloadType.Type
            : null;
    }

    /// <summary>The width of an <c>Option</c> slot's payload, spelled
    /// directly or through an alias over the <c>Option</c> (the slot is bound
    /// by its own declaration), with the lead of its message; null where the
    /// slot is no <c>Option</c> of a built-in width.</summary>
    private static (string Width, string Lead)? OptionPayloadWidthOf(TypeRef slot, Context ctx)
    {
        if (slot is { Name: "Option", TypeArgs: [{ TypeArgs.Count: 0 } payload] } && !ctx.VisibleAliases.Shadows("Option"))
            return WidthOf(payload, ctx) is { } direct ? (direct, HoldsLead(payload.Name, direct)) : null;
        if (ctx.Analysis is not { } analysis
            || !ctx.VisibleAliases.Shadows(slot.Name)
            || analysis.BindType(slot) is not { } bound
            || analysis.ResolveBaseType(bound)?.Base is not
                { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [{ } payloadType] } option
            || analysis.ResolveBaseType(payloadType)?.Base is not
                { Identity: BoundTypeIdentity.BuiltIn { Name: var width }, TypeArguments.Count: 0 })
        {
            return null;
        }
        return (width, $"`{slot.Name}` is an `{option.Type.Format()}`, and {TypeProse.Describe(width)}");
    }

    /// <summary>The untargeted sibling: the value of a <c>let</c> that states
    /// no type is the binder's <c>Integer</c>, so a constant past that width
    /// is refused where the host refused the literal (CS1021) or folded the
    /// arithmetic at <c>int</c> (CS0220).</summary>
    private static void ReportIfInferredLetConstantOutsideRange(LetStatement let, Context ctx)
    {
        // Computed-constant execution checks stay separate from VC definedness.
        if (ctx.Surface != Surface.Executable)
            return;
        // A value that branches is each of its results, as CheckValue reads
        // it: the host spells the literal of the branch taken.
        foreach (var leaf in ResultFlow.Leaves(let.Value))
        {
            ReportConstantOutsideRange(
                leaf, "Integer", TypeProse.Describe("Integer"), leaf, "Integer",
                "here by a `let` that states no type, which binds a whole number as an `Integer`", ctx);
        }
    }

    /// <summary>The other untargeted sibling: a constant <c>map</c> callback
    /// no declared list reaches gives the binder's <c>Integer</c> element
    /// (#1075), and the emitter writes it at that width, so a constant past
    /// it is refused where the host refused the constant (CS0031, CS1021).
    /// Every leaf must be a whole number, the condition under which the
    /// emitter gives the element (<c>ExpressionEmitter.BinderElementOf</c>).</summary>
    private static void ReportIfUntargetedCallbackConstantOutsideRange(AstNode body, Context ctx)
    {
        if (ctx.Surface != Surface.Executable)
            return;
        var leaves = ResultFlow.Leaves(body).ToList();
        if (!leaves.All(leaf => WholeNumberConstants.Fold(leaf) is not null))
            return;
        foreach (var leaf in leaves)
        {
            ReportConstantOutsideRange(
                leaf, "Integer", TypeProse.Describe("Integer"), leaf, "Integer",
                "here by a `map` callback that no declared list reaches, which gives a whole number as an `Integer`",
                ctx);
        }
    }

    /// <summary>A whole-number constant beside a whole-number operand that
    /// is no constant (#1212). The host runs the operation at <c>long</c>, so
    /// a constant past that range has no host spelling (CS0220, CS1021, or an ambiguous <c>ulong</c>).
    /// The operand's own type determines checked arithmetic.</summary>
    private static void ReportIfConstantOperandPastTheHost(BinaryExpr operation, Context ctx)
    {
        if (ctx.Surface != Surface.Executable || ctx.Analysis is not { } analysis)
            return;
        var (constant, other) = WholeNumberConstants.Fold(operation.Left) is not null
            ? (operation.Left, operation.Right)
            : (operation.Right, operation.Left);
        if (WholeNumberConstants.Fold(constant) is null || WholeNumberConstants.Fold(other) is not null)
            return;
        // Plain literals belong to IntegerRangeAnalyzer.
        if (operation.Operator is not ("+" or "-" or "*") && !WholeNumberConstants.IsArithmetic(constant))
            return;
        if (Binding.ExpressionTypes.Read(
                Unwrap(other), ctx.ScopeAt(other), ctx.TypesAt(other), ctx.BoundTypesAt(other),
                analysis, ctx.BindersAt(other)) is not { } otherType
            || analysis.ResolveBaseType(otherType)?.Base.Identity is not
                BoundTypeIdentity.BuiltIn { Name: "Integer" and var otherWidth })
        {
            return;
        }
        var beside = $"by `{operation.Operator}` beside {TypeProse.ArticleFor(otherWidth)} `{otherWidth}` operand";
        ReportConstantOutsideRange(
            constant, "Integer", TypeProse.Describe("Integer"), constant, "Integer",
            beside,
            ctx);
    }

    private static void ReportConstantOutsideRange(
        AstNode constant, string width, string holdsLead, AstNode at, string slotSpelling, string where, Context ctx)
    {
        // Bare Integer literals belong to IntegerRangeAnalyzer, including
        // uncaptured values. This owner retains computed-constant diagnostics.
        if (width == "Integer" && !WholeNumberConstants.IsArithmetic(constant))
            return;
        if (WholeNumberConstants.Fold(constant) is not { } value || HostRangeOf(width) is not var (lo, hi))
            return;
        if (value >= lo && value <= hi)
            return;
        var spelled = CodeGen.TrulicExpressionFormatter.Format(at);
        var folded = WholeNumberConstants.IsArithmetic(constant) ? $" (its value is {value})" : string.Empty;
        var remedy = WholeNumberConstants.IsArithmetic(constant)
            ? "Use a `Rational` operand before arithmetic, then choose a destination that represents the result exactly"
            : "Write a value in that range, or use a `Rational` destination";
        ctx.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.WholeNumberConstantOutsideSlotRange,
            $"`{spelled}`{folded} cannot fill the `{slotSpelling}` slot required {where}: {holdsLead} holds {lo} to {hi}. {remedy}.",
            DiagnosticSeverity.Error,
            at.Location));
    }

    /// <summary>The built-in width a slot's type is, by name where no alias
    /// shadows it and through the bound alias chain otherwise; null where the
    /// slot resolves to no built-in scalar.</summary>
    private static string? WidthOf(TypeRef width, Context ctx)
    {
        // A user alias over a width is judged at the width: the slot is bound
        // by its own declaration, so it resolves to its base without the
        // name-keyed hazard that makes the scalar rule decline an alias
        // (ReportIfSlotMismatch), and the host converts an in-range `int`
        // into the alias where it refused the constant itself.
        // An alias declared in another module, which no name here spells, is
        // bound by its own declaration too.
        if (width.TypeArgs.Count != 0)
            return null;
        if (!ctx.VisibleAliases.Shadows(width.Name) && HostRangeOf(width.Name) is not null)
            return width.Name;
        return ctx.Analysis is { } analysis
            && analysis.BindType(width) is { } bound
            && analysis.ResolveBaseType(bound)?.Base is
                { Identity: BoundTypeIdentity.BuiltIn { Name: var baseName }, TypeArguments.Count: 0 }
                ? baseName
                : null;
    }

    /// <summary>The values a built-in width holds, read off the host type the
    /// emitter maps it to, so the table is the host's; null for a name that
    /// maps to no bounded number.</summary>
    private static (System.Numerics.BigInteger Lo, System.Numerics.BigInteger Hi)? HostRangeOf(string width) =>
        CodeGen.TypeMappingPolicy.TypeMappingPolicyFunctions.CsType(width) switch
        {
            "long" => (long.MinValue, long.MaxValue),
            "decimal" => (new System.Numerics.BigInteger(decimal.MinValue), new System.Numerics.BigInteger(decimal.MaxValue)),
            _ => null,
        };

    /// <summary>Marks each list literal of a row's expected value as typed by
    /// the slot it fills, without judging the value against the slot.</summary>
    private static void TargetExpectedLists(AstNode value, TypeRef requiredType, Context ctx)
    {
        foreach (var leaf in ResultFlow.Leaves(value))
        {
            if (Unwrap(leaf) is not ListExpr list || ListElementTarget(requiredType, ctx) is not { } element)
                continue;
            ctx.DirectListTargets.Add(list);
            foreach (var item in list.Elements)
                TargetExpectedLists(item, element, ctx);
        }
    }

    /// <summary>The element type of a slot that binds to a list through any
    /// alias — the type the emitter writes into a list built there — or null
    /// where the slot is no list or spells no element.</summary>
    private static TypeRef? ListElementTarget(TypeRef requiredType, Context ctx)
    {
        var target = ListSlotOf(requiredType, ctx);
        return target is
        {
            Identity: BoundTypeIdentity.BuiltIn { Name: "List" },
            TypeArguments.Count: 1
        }
            ? target.TypeArguments[0].Type
            : null;
    }

    /// <summary>The base the slot's type resolves to through any alias, or
    /// the bound type itself; null where the type does not bind.</summary>
    private static BoundType? ListSlotOf(TypeRef requiredType, Context ctx) =>
        ctx.Analysis is { } analysis && analysis.BindType(requiredType) is { } bound
            ? analysis.ResolveBaseType(bound)?.Base ?? bound
            : null;

    /// <summary>Unwraps the <c>ExprStatement</c> a plain match-arm body is stored
    /// in, so its inner expression is classified rather than the wrapper.</summary>
    private static AstNode Unwrap(AstNode node) =>
        node is ExprStatement es ? Unwrap(es.Expression) : node;

    // -------------------------------------------------------------------------
    // Shape / entity member landing sites: field defaults, example assignments,
    // and transition `with` updates all assign into the declaring type's fields.
    // -------------------------------------------------------------------------

    private static void WalkStructureMembers(
        string name,
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<ExampleBlock> examples,
        TransitionsBlock? transitions,
        Context ctx,
        ModuleDecl module,
        UnionDecl? hostUnion = null)
    {
        // Field defaults narrow to the field's own type. No parser production
        // fills `FieldDecl.Default` today and no emitter lowers one, so it is
        // not an expression root; the branch stands so the position is covered
        // the day the parser starts producing it.
        foreach (var field in fields)
        {
            if (field.Default is not { } def)
                continue;
            CheckValue(def, field.Type, ctx);
            WalkValueSites(def, ctx);
        }

        // A spelled example is the construction it names, so its fields take
        // the substituted types the construction's do.
        foreach (var example in examples)
        {
            var exampleFields = example.Type is { } spelled && spelled.Name == name
                ? ctx.Analysis?.ConstructFields(spelled) ?? fields
                : fields;
            foreach (var assignment in example.Assignments)
                CheckFieldAssignment(assignment, exampleFields, ctx);
        }

        if (transitions is not null)
        {
            // A fact's arrows (#744) write the fields as a command's do.
            foreach (var update in transitions.Entries
                         .Concat(transitions.Handles.SelectMany(group => group.Facts))
                         .SelectMany(e => e.Arrows)
                         .SelectMany(a => a.WithUpdates))
            {
                CheckFieldAssignment(update, fields, ctx);
            }
            CheckBuiltStates(transitions, ctx);
            CheckComputedTargets(fields, transitions, ctx, module, hostUnion);
        }
    }

    /// <summary>
    /// A target that builds a state (#744; Codex 4408041126) fills the
    /// state's fields, whatever function shares its head's name: the
    /// call-argument door read the function's parameters at a bare head, and
    /// with no such function no door read a bare head's payload, so the host
    /// refused its overflow. The state is the one the typed table resolved
    /// the head to, as a <c>rejects</c> payload's bare head is read (#989); a
    /// qualified head's slots are the variant door's, judged here so both
    /// spellings answer alike. The receiver alone is no value in a payload
    /// (TRULIC2002, <c>TransitionTargetPayloadScopeTests</c>), so it is not
    /// judged against the field a second time.
    /// </summary>
    private static void CheckBuiltStates(TransitionsBlock transitions, Context ctx)
    {
        if (ctx.Analysis is not { } analysis)
            return;
        foreach (var arrow in transitions.Entries
                     .Concat(transitions.Handles.SelectMany(group => group.Facts))
                     .SelectMany(entry => entry.Arrows))
        {
            if (arrow.Inherited || arrow.TargetVariant is not CallExpr call)
                continue;
            List<(TypeRef Declared, bool MeansTheSame)?>? slots = call.Target switch
            {
                IdentifierExpr head
                    when analysis.Typed.SymbolOf(head) is Binding.Symbol.Variant variant
                    && analysis.VariantDomainOf(variant.Owner, analysis.VariantInjectionScope())?.PayloadOf(variant.Name)
                        is { } payload
                    && payload.Count == call.Arguments.Count =>
                    // A payload type is written in the union's module, read
                    // here as written only where it means the same (the
                    // variant door's condition).
                    [.. payload.Select(field => ((TypeRef, bool)?)(field.Type,
                        ctx.TypeScope.MemberTypeMeansTheSame(variant.Owner.Type.Name, field.Type.Name)))],
                QualifiedIdentifierExpr => VariantPayloadSlots(call, ctx),
                _ => null,
            };
            if (slots is null)
                continue;
            ctx.NotCalls.Add(call);
            ctx.BuiltTargets.Add(call);
            var caseParams = CaseTypeParams(call, ctx);
            for (var i = 0; i < call.Arguments.Count && i < slots.Count; i++)
            {
                if (slots[i] is not var (declared, meansTheSame) || call.Arguments[i] is IdentifierExpr { Name: "self" })
                    continue;
                if (NamesAny(declared, caseParams))
                    CheckPayloadLiterals(call.Arguments[i], ctx);
                CheckDeclaredSlot(call.Arguments[i], declared, meansTheSame, ctx,
                        $"payload {i + 1} of {DescribeCallee(call.Target, "variant")}");
            }
        }
    }

    /// <summary>
    /// A target that computes the value it enters (#744 with #1241, D8) fills
    /// the type case it enters, as a <c>with</c> value fills its field: a
    /// constant past an <c>Integer</c> case is refused there (TRULIC2142),
    /// where the host would refuse its overflow (Codex 4406570139 sweep).
    /// The case is read from the typed table. A union another module
    /// declares names its cases in that module's vocabulary, so only a
    /// built-in case is read against it here.
    /// </summary>
    private static void CheckComputedTargets(
        IReadOnlyList<FieldDecl> fields, TransitionsBlock transitions, Context ctx, ModuleDecl module, UnionDecl? hostUnion)
    {
        if (ctx.Analysis is not { } analysis)
            return;
        var stateUnion = hostUnion
            ?? (transitions.TargetField is { } governed
                && fields.FirstOrDefault(f => f.Name == governed) is { } field
                && ctx.Symbols.ResolveType(field.Type.Name)?.Declaration is UnionDecl held
                    ? held
                    : null);
        if (stateUnion is not { TypeParams.Count: 0, TypeCases.Count: > 0 })
            return;
        var local = module.Declarations.Any(declaration => ReferenceEquals(declaration, stateUnion));
        var entered = TransitionTargets.EnteredBy(analysis);
        foreach (var arrow in transitions.Entries
                     .Concat(transitions.Handles.SelectMany(group => group.Facts))
                     .SelectMany(entry => entry.Arrows))
        {
            if (arrow.Inherited || arrow.TargetVariant is not { } target || entered(target) is not { } entersCase)
                continue;
            if (stateUnion.TypeCases.FirstOrDefault(t => UnionCases.NameOf(t) == entersCase) is not { } caseType
                || (!local && !SymbolTable.IsBuiltInTypeName(caseType.Name)))
                continue;
            CheckValue(target, caseType, ctx);
        }
    }

    /// <summary>Checks a field assignment (an example row or a transition
    /// <c>with</c> update) against the declared field's type. Deep-path
    /// assignments (<c>a.b: …</c>) are left to codegen's construct-field
    /// coercion, matching the construction-field handling; the value's own
    /// construction / call landing sites are reached by the shared sweep.</summary>
    private static void CheckFieldAssignment(
        FieldAssignment assignment, IReadOnlyList<FieldDecl> fields, Context ctx)
    {
        if (assignment.Path.Count == 1 &&
            fields.FirstOrDefault(f => f.Name == assignment.Path[0]) is { } field)
        {
            CheckValue(assignment.Value, field.Type, ctx);
        }
    }

    // -------------------------------------------------------------------------
    // Construction-field and call-argument landing sites
    // -------------------------------------------------------------------------

    /// <summary>
    /// Finds the self-typed landing sites in one expression tree: a
    /// construction field and a call argument, each checked against the type
    /// the field / parameter it resolves to declares.
    /// <para>
    /// Recursion rides <see cref="AstWalk.EvaluatedChildren"/>, NOT
    /// <c>Children</c>: a pattern is syntactically an expression and
    /// semantically a binder, so <c>Ready(4 / 2) =&gt;</c> parses as a
    /// <see cref="CallExpr"/> indistinguishable from a call. Descending into it
    /// resolved the variant's name to a same-named module-local function and
    /// checked the pattern against THAT function's parameter type — a
    /// non-overridable TRULIC2076 read off an unrelated declaration, on a
    /// program that analyses clean and emit-compiles without it. A pattern
    /// binds a name, and its head resolved by NAME lands on whatever function
    /// shares it. Its positions ARE typed slots, so they are read from
    /// <see cref="PatternPositions"/> — the typing pass types them from the
    /// SUBJECT — rather than found by this walk.
    /// </para>
    /// </summary>
    private static void WalkValueSites(AstNode node, Context ctx)
    {
        if (node is CallExpr foldCall && FoldSeedOf(foldCall) is { } foldSeed)
        {
            foreach (var leaf in ListLeavesOf(foldSeed))
                ctx.FoldSeeds.Add(leaf);
            RecordIfUntypedNone(foldSeed, seed: true, ctx);
        }
        if (node is LetStatement { TypeAnnotation: null, Value: var noneValue })
            RecordIfUntypedNone(noneValue, seed: false, ctx);
        // An annotated `let` in a root WalkReturns does not see — a lambda's
        // block — declares the slot its value fills
        // (#784). The emitter coerces the value to the annotation there as it
        // does in a function body, so the value takes the same check; a `let`
        // WalkReturns already checked is not checked twice.
        if (node is LetStatement { TypeAnnotation: { } letType } annotatedLet && ctx.CheckedLets.Add(annotatedLet))
            CheckValue(annotatedLet.Value, letType, ctx);
        if (node is LetStatement { TypeAnnotation: null } inferredLet)
            ReportIfInferredLetConstantOutsideRange(inferredLet, ctx);
        // A `let` a use in the body typed is judged at that type, as an
        // annotation would be (#1241).
        if (node is LetStatement { TypeAnnotation: null } pinnedLet
            && ctx.Analysis?.Typed.PinOf(pinnedLet) is { } pin
            && ctx.CheckedLets.Add(pinnedLet))
        {
            CheckValue(pinnedLet.Value, pin.Type, ctx, "the use that types it");
        }
        // A fold's step gives the next accumulator, so a stored container it
        // gives is judged there as at a slot (#1467). The step of a `None`
        // seed is judged at the option the fold fills (CheckValue).
        if (node is CallExpr steppedFold && FoldSeedOf(steppedFold) is { } stepSeed
            && !ResultFlow.Leaves(stepSeed).All(IsNone)
            && steppedFold.Arguments[^1] is LambdaExpr { Body: LambdaExpr { Body: var step } }
            && ctx.Analysis is { } foldAnalysis
            && (EffectiveAccumulator(steppedFold, ctx) ?? foldAnalysis.Typed.TypeOf(steppedFold)) is { } accumulator)
        {
            foreach (var result in ResultFlow.Leaves(step))
                if (foldAnalysis.Typed.TypeOf(result) is { } stepType
                    && Binding.ExpressionTypes.IsStoredContainer(stepType, foldAnalysis))
                    CheckValue(result, accumulator.Type, ctx);
        }
        if (node is CallExpr untargetedMap && !ctx.TargetedElementCallbacks.Contains(untargetedMap)
            && ConstantCallbackOf(untargetedMap) is { } untargetedBody)
        {
            ReportIfUntargetedCallbackConstantOutsideRange(untargetedBody, ctx);
        }
        ReportIfUntargetedBranchesDisagree(node, ctx);
        if (node is BinaryExpr operation)
            ReportIfConstantOperandPastTheHost(operation, ctx);
        switch (node)
        {
            case var none when ctx.UntypedNones.TryGetValue(none, out var isSeed) && !ctx.TargetedFoldSeeds.Contains(none):
                ReportUntypedNone(none, isSeed, ctx);
                break;
            case ListExpr list when !ctx.DirectListTargets.Contains(list):
                if (list.Elements.Count == 0)
                    ReportUntypedEmptyList(list, ctx);
                else
                    ReportUntargetedListConflict(list, ctx);
                break;
            case WithExpr with
                when ctx.Analysis is { } withAnalysis
                     && Binding.ExpressionTypes.TypeNameOf(with.Base, ctx.ScopeAt(with), withAnalysis) is { } baseName
                     && FieldsOf(baseName, ctx) is { } withFields:
            {
                // A `with` update writes a field slot of the base's type, as a
                // construction field does (#1147).
                foreach (var assignment in with.Assignments.OfType<FieldAssignment>())
                {
                    if (assignment.Path.Count > 1)
                        CheckStoredContainerAtBoundSlot(assignment.Value, ctx);
                    else if (assignment.Path.Count == 1
                             && withFields.FirstOrDefault(f => f.Name == assignment.Path[0]) is { } field)
                    {
                        if (InstantiatedFieldSlot(assignment.Value, field, TypeParamsOf(ctx.Symbols.ResolveType(baseName)?.Declaration),
                                withAnalysis.Typed.TypeOf(with.Base), ctx) is { } instantiated)
                            CheckValue(assignment.Value, instantiated, ctx, $"field '{field.Name}' of '{baseName}'");
                        else
                            CheckDeclaredSlot(assignment.Value, field.Type,
                                ctx.TypeScope.MemberTypeMeansTheSame(baseName, field.Type.Name), ctx,
                                $"field '{field.Name}' of '{baseName}'");
                    }
                }
                break;
            }
            case ConstructExpr { Type: { Name: "Map", TypeArgs.Count: 2 } } map:
                foreach (var entry in map.Assignments.Where(assignment => assignment.IsMapEntry))
                {
                    CheckStoredContainerAtBoundSlot(entry.Key!, ctx);
                    CheckStoredContainerAtBoundSlot(entry.Value, ctx);
                }
                break;
            case ConstructExpr construct:
            {
                var typeName = construct.Type.Name;
                var resolvedConstruct = ctx.Analysis?.ConstructType(construct.Type);
                var constructDeclaration = resolvedConstruct is null
                    ? null
                    : ctx.Analysis?.DeclarationOf(resolvedConstruct);
                var declFields = ctx.Analysis?.ConstructFields(construct.Type);
                // A bare case of a union, `Checking { Rid: …, Nights: … }`,
                // names no type, nor does the `Room.Variants.Checking` a body's
                // lowering qualifies it to; the typed table reads the union it
                // builds (#744, local recheck R2). An error's case is a
                // rejection's payload, whose field written as it means here is
                // CheckRejectedPayload's and RejectionRowAnalyzer's; this door
                // judges only a field whose type name means another
                // declaration here, which neither reads (#1208).
                string? caseOwner = null;
                var errorCase = false;
                var literalsOnly = false;
                if (declFields is null && ctx.Analysis is { } analysis
                    && analysis.Typed.TypeOf(construct) is { } built
                    && analysis.DeclarationOf(built)?.Declaration is (UnionDecl or ErrorDecl) and var builtDeclaration
                    && analysis.VariantDomainOf(built, analysis.VariantInjectionScope())?.PayloadOf(typeName.Split('.')[^1]) is { } payload)
                {
                    declFields = payload;
                    caseOwner = built.Type.Name;
                    errorCase = builtDeclaration is ErrorDecl;
                    // A generic case's fields are the typing pass's slots;
                    // only their literals are judged here (#1536).
                    literalsOnly = built.TypeArguments.Count > 0;
                }
                var fieldOwner = constructDeclaration?.Declaration switch
                {
                    ShapeDecl shape => shape.Name,
                    EntityDecl entity => entity.Name,
                    _ when caseOwner is not null => caseOwner,
                    _ when declFields is not null && typeName.Contains('.') =>
                        typeName.Split('.')[0],
                    _ => typeName,
                };
                var caseParams = ctx.Analysis?.Typed.TypeOf(construct) is { } instance
                    ? CaseTypeParams(instance, ctx.Analysis)
                    : [];
                if (declFields is not null)
                {
                    foreach (var assignment in construct.Assignments)
                    {
                        // Root-field assignments (`Field: <expr>`) carry a directly
                        // resolvable declared type; deep paths are left to the
                        // construct-field coercion in codegen.
                        if (assignment.Path.Count != 1)
                            continue;
                        var field = declFields.FirstOrDefault(f => f.Name == assignment.Path[0]);
                        // A field's declared type is a bare name written in the
                        // module that declares the shape; the SCOPE condition is
                        // what stops it being re-resolved here. This door reads a
                        // slot off a declaration exactly as the payload doors do,
                        // so it asks their question through the same owner.
                        if (field is null)
                            continue;
                        if (literalsOnly || NamesAny(field.Type, caseParams))
                            CheckPayloadLiterals(assignment.Value, ctx);
                        if (literalsOnly)
                            continue;
                        if (InstantiatedFieldSlot(assignment.Value, field, TypeParamsOf(constructDeclaration?.Declaration),
                                ctx.Analysis?.Typed.TypeOf(construct), ctx) is { } instantiated)
                        {
                            CheckValue(assignment.Value, instantiated, ctx, $"field '{field.Name}' of '{fieldOwner}'");
                            continue;
                        }
                        var meansTheSame = ctx.TypeScope.MemberTypeMeansTheSame(fieldOwner, field.Type.Name);
                        if (!(errorCase && meansTheSame))
                            CheckDeclaredSlot(assignment.Value, field.Type, meansTheSame, ctx,
                                $"field '{field.Name}' of '{fieldOwner}'");
                    }
                }
                break;
            }

            // A member of a byte string declares its slot in the table that
            // owns the member, not in a function signature, so the door below
            // cannot see it: `CallParameterSlots` answers about a SPELLING that
            // names a declaration, and a member target names none. Every
            // carried member that takes an argument counts bytes, so the slot
            // is an Integer, and a wider number reaching it compiles to a
            // `decimal` the runtime call refuses.
            case CallExpr { Target: MemberAccessExpr bytesTarget } bytesCall
                when !ctx.NotCalls.Contains(bytesCall)
                     && ctx.Analysis is { } bytesAnalysis
                     && BytesMembers.Of(bytesTarget.MemberName) is { Parameter: { } slot } member
                     && member.Arity == bytesCall.Arguments.Count
                     && BytesMembers.ReceiverIsAByteString(
                         bytesTarget.Object, ctx.Scope, bytesAnalysis):
            {
                CheckValue(bytesCall.Arguments[0], TypeRef.Simple(slot), ctx,
                    $"the argument of '{member.Name}' on a 'Bytes'");
                break;
            }

            // A subject application fills the slots a row's inputs fill: the
            // parameters, then the capabilities in `using` order.
            case CallExpr { Target: ItExpr } application
                when ctx.Analysis?.Typed.SymbolOf(application.Target) is Binding.Symbol.Declaration subject
                     && ctx.Analysis.FunctionsByName.TryGetValue(subject.Name, out var underTest):
            {
                for (var i = 0; i < application.Arguments.Count; i++)
                    if (Binding.Typer.PositionalRowSlot(underTest, i) is ({ } type, var name, var kind))
                        CheckValue(application.Arguments[i], type, ctx,
                            Binding.RowSlot.SourceIn(kind, name, $"function '{underTest.Name}'"));
                break;
            }

            // A function call, a variant construction, an error form, a record
            // construction and a pattern destructuring share one syntax
            // (ADR-0030), so "is this node a call" is not a question about the
            // node. `CallParameterSlots` answers about the SPELLING, from the
            // declarations — which is what closes this door rather than a list
            // of nodes to skip. A slot it declines individually is skipped
            // individually; the rest of the signature still answers.
            case CallExpr call when !ctx.NotCalls.Contains(call)
                                    && ctx.Analysis?.CallParameterSlots(
                                        call.Target, ctx.BindersAt(call)) is { } slots
                                    && slots.Count == call.Arguments.Count:
            {
                var declared = ctx.Analysis!.DeclaredCallParameters(call.Target);
                for (var i = 0; i < call.Arguments.Count; i++)
                {
                    if (slots[i] is { } slot)
                    {
                        CheckValue(call.Arguments[i], slot.Type, ctx,
                            $"parameter '{slot.Name}' of {DescribeCallee(call.Target)}");
                    }
                    // A slot whose type name means another declaration here
                    // takes a constant by the width that declaration is, as
                    // the emitter target-types it there; its declaration is
                    // the typing pass's to judge (#1208).
                    else if (declared is { } parameters && parameters.Count == slots.Count
                             && parameters[i] is { } foreign)
                    {
                        var source = $"parameter '{foreign.Name}' of {DescribeCallee(call.Target)}";
                        foreach (var leaf in ResultFlow.Leaves(call.Arguments[i]))
                            ReportIfConstantOutsideRange(Unwrap(leaf), foreign.Type, ctx, source);
                    }
                }
                break;
            }

            // A variant construction and an error form are the same syntax as a
            // call. The arm above runs first and claims the node wherever the
            // spelling names a function, matching what the emitter lowers; this
            // one answers for the spellings that name only a constructor form.
            // Their payload slots are real, and the owner-qualified index is
            // the same one the pattern door reads. Only a QUALIFIED spelling is
            // checkable: a bare `Ready(…)` names no owner, and the bare-name
            // index is poisoned across unions by design.
            case CallExpr ctorCall when !ctx.BuiltTargets.Contains(ctorCall) && VariantPayloadSlots(ctorCall, ctx) is { } payloads:
            {
                var caseParams = CaseTypeParams(ctorCall, ctx);
                for (var i = 0; i < ctorCall.Arguments.Count && i < payloads.Count; i++)
                {
                    if (payloads[i] is not var (declared, meansTheSame))
                        continue;
                    if (NamesAny(declared, caseParams))
                        CheckPayloadLiterals(ctorCall.Arguments[i], ctx);
                    CheckDeclaredSlot(ctorCall.Arguments[i], declared, meansTheSame, ctx,
                        $"payload {i + 1} of {DescribeCallee(ctorCall.Target, "variant")}");
                }
                break;
            }

        }

        foreach (var child in AstWalk.EvaluatedChildren(node))
            WalkValueSites(child, ctx);
    }

    private static void CheckStoredContainerAtBoundSlot(AstNode value, Context ctx)
    {
        if (ctx.Analysis is { } analysis
            && analysis.Typed.MisfitSlotAt(value) is { } slot
            && analysis.ResolveBaseType(slot)?.Base.Identity is
                BoundTypeIdentity.BuiltIn { Name: "List" or "Map" or "Option" } container
            && analysis.Typed.TypeOf(value) is { } type
            && analysis.ResolveBaseType(type)?.Base.Identity == container)
            CheckValue(value, slot.Type, ctx);
    }

    /// <summary>Whether a <c>fold</c> seed takes the list slot the fold
    /// fills, so the fold accumulates at that slot: a seed that builds a list
    /// or has an intrinsic collection call among its leaves. Any other seed
    /// accumulates at its own type. The emitter asks this too, so the
    /// accumulator it writes is the one this rule reads.</summary>
    internal static bool SeedTakesTheSlot(AstNode seed) =>
        ListBuilders.Leaves(seed).Any() || IntrinsicSeed(seed);

    /// <summary>A fold seed with an intrinsic collection call among its
    /// result leaves (<see cref="ResultFlow.Leaves"/>), which takes a list
    /// slot as it does at a return.</summary>
    private static bool IntrinsicSeed(AstNode seed) =>
        ResultFlow.Leaves(seed).Any(leaf =>
            Unwrap(leaf) is CallExpr call && (ElementCallbackBodyOf(call) is not null || FoldSeedOf(call) is not null));

    /// <summary>The list literal a <c>fold</c> call seeds with, or null for
    /// any other call. The member is read off the call's spelling (a member
    /// access or a dotted path); which members are fold-shaped, and which
    /// argument is the seed, come from the intrinsic contract
    /// (<see cref="IntrinsicCallSignatures.CollectionOperation"/>, result kind
    /// <see cref="CollectionResultKind.FoldSeed"/>), as the type checker reads
    /// them, so a policy change cannot desynchronize this rule.</summary>
    private static AstNode? FoldSeedOf(CallExpr call)
    {
        var member = call.Target switch
        {
            MemberAccessExpr access => access.MemberName,
            QualifiedIdentifierExpr { Parts.Count: >= 2 } path => path.Parts[path.Parts.Count - 1],
            _ => null,
        };
        return member is not null
            && IntrinsicMemberCalls.IsReserved(member)
            && IntrinsicCallSignatures.CollectionOperation(member) is
                { ResultKind: CollectionResultKind.FoldSeed, ResultArgumentIndex: var index }
            && index >= 0 && index < call.Arguments.Count
                ? call.Arguments[index]
                : null;
    }

    /// <summary>The body of a callback that gives every element of the list
    /// the call fills — the operation the intrinsic contract marks
    /// <see cref="CollectionResultKind.LambdaList"/> — where that body is a
    /// constant in every leaf (<see cref="IsConstant"/>): the value the emitter
    /// writes at the slot's element (#1075). Null for any other call.</summary>
    private static AstNode? ConstantCallbackOf(CallExpr call) =>
        ElementCallbackBodyOf(call) is { } body && IsConstantBody(body) ? body : null;

    /// <summary>Whether every result leaf of a callback body is a constant
    /// the slot owner target-types (<see cref="IsConstant"/>).</summary>
    private static bool IsConstantBody(AstNode body)
    {
        var leaves = ResultFlow.Leaves(body).ToList();
        return leaves.Count > 0 && leaves.All(IsConstant);
    }

    /// <summary>
    /// Whether a callback body takes its type from the slot it fills rather
    /// than carrying one: a body that branches, whose results the host joins
    /// only at a common type (none for two declarations, or for two shapes
    /// of one trait), or a body whose every result leaf is a constant, a
    /// <c>Some</c>, a <c>None</c>, or a list a literal or <c>List.Repeat</c>
    /// builds. The emitter lands such a body at the list's element
    /// (<c>ExpressionEmitter.EmitElementCallback</c>), each result where it
    /// stands, and the host would otherwise infer the lambda from the body
    /// alone (an <c>int</c>, an <c>Option&lt;int&gt;</c>, or nothing at all
    /// for a bare <c>None</c> or a mixed <c>if</c>). One predicate for both
    /// owners.
    /// </summary>
    public static bool IsTargetTypedBody(AstNode body)
    {
        if (ResultFlow.Branches(body))
            return true;
        var leaves = ResultFlow.Leaves(body).ToList();
        return leaves.Count > 0 && leaves.All(leaf =>
            IsConstant(leaf) || Unwrap(leaf) is SomeExpr || IsNone(leaf) || ListBuilders.Builds(Unwrap(leaf)));
    }

    /// <summary>A bare <c>None</c>, in each spelling the parser gives it.</summary>
    private static bool IsNone(AstNode node) =>
        Unwrap(node) is NoneExpr or IdentifierExpr { Name: "None" } or LiteralExpr { Kind: LiteralKind.None };

    /// <summary>Whether a slot is an <c>Option</c> through any alias.</summary>
    private static bool IsOptionSlot(TypeRef slot, Context ctx) =>
        ListSlotOf(slot, ctx) is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments.Count: 1 };

    /// <summary>The body of the callback that gives every element of the list
    /// the call fills (the contract's <see cref="CollectionResultKind.LambdaList"/>
    /// operation), whatever its shape; null for any other call.</summary>
    private static AstNode? ElementCallbackBodyOf(CallExpr call)
    {
        var member = call.Target switch
        {
            MemberAccessExpr access => access.MemberName,
            QualifiedIdentifierExpr { Parts.Count: >= 2 } path => path.Parts[path.Parts.Count - 1],
            _ => null,
        };
        if (member is null
            || !IntrinsicMemberCalls.IsReserved(member)
            || IntrinsicCallSignatures.CollectionOperation(member) is not
                { ResultKind: CollectionResultKind.LambdaList, ResultArgumentIndex: var index }
            || index < 0 || index >= call.Arguments.Count
            || call.Arguments[index] is not LambdaExpr { Body: var body })
        {
            return null;
        }
        return body;
    }

    /// <summary>The list literals a seed is made of: the literal itself, or
    /// each result of an <c>if</c>, <c>match</c>, <c>table</c> or block the
    /// seed routes through (<see cref="ResultFlow.Leaves"/>), which is the
    /// routing <see cref="CheckValue"/> gives a slot. Empty for any other seed.</summary>
    private static IEnumerable<ListExpr> ListLeavesOf(AstNode seed) =>
        ResultFlow.Leaves(seed).OfType<ListExpr>();

    /// <summary>
    /// Refuses an empty list literal on the executable surface where nothing
    /// types it: an unannotated <c>let</c> value or an untargeted <c>fold</c>
    /// seed (#784). Other untargeted positions decline, because the emitter
    /// may still infer them from a sibling.
    /// </summary>
    private static void ReportUntypedEmptyList(ListExpr list, Context ctx)
    {
        if (ctx.Surface != Surface.Executable || TypedByAUse(list, ctx))
            return;
        // An empty list beside a result that types as a list joins at that
        // result's type (ExpressionEmitter.UntargetedJoinOf, #1216).
        if (ctx.InferredLetLeaves.TryGetValue(list, out var initializer)
            && !ReferenceEquals(initializer, list)
            && ASiblingTypesAsAList(initializer, ctx))
        {
            return;
        }
        var position = ctx.InferredLetValues.Contains(list) || ctx.InferredLetLeaves.ContainsKey(list)
            ? "the value of a `let` that states no type"
            : ctx.FoldSeeds.Contains(list) && !ctx.TargetedFoldSeeds.Contains(list)
                ? "the seed of a `fold` whose result no declared list type targets"
                : null;
        if (position is null)
            return;
        ctx.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ListLiteralNeedsElementType,
            $"An empty list literal here is {position}, so it has no element type. "
            + "Write the typed empty list `List<T> { }`, or declare the type the value fills.",
            DiagnosticSeverity.Error,
            list.Location)
        {
            Length = list.End is { } end && end.Line == list.Location.Line
                ? System.Math.Max(1, end.Column - list.Location.Column)
                : 1,
        });
    }

    /// <summary>Whether the typing pass gave the value its type from a later
    /// use (<c>let tags = [];</c> then <c>tags.add(name)</c>, #1241 D1), or
    /// reported uses that give it two types.</summary>
    private static bool TypedByAUse(AstNode value, Context ctx) =>
        ctx.Analysis is { } analysis
        && (analysis.Typed.UsedAtTwoTypes(value)
            || analysis.Typed.IsPinnedValue(value)
            || ctx.InferredLetLeaves.TryGetValue(value, out var initializer) && analysis.Typed.IsPinnedValue(initializer));

    private static void RecordIfUntypedNone(AstNode value, bool seed, Context ctx)
    {
        var leaves = ResultFlow.Leaves(value).ToList();
        if (leaves.All(IsNone))
        {
            foreach (var leaf in leaves)
                ctx.UntypedNones[Unwrap(leaf)] = seed;
        }
    }

    /// <summary>A <c>None</c> nothing types (#1213): the host gives an
    /// untyped <c>default</c> no type (CS8716) and a <c>fold</c> no
    /// accumulator type (CS0411). The <c>Option</c> sibling of
    /// <see cref="ReportUntypedEmptyList"/>.</summary>
    private static void ReportUntypedNone(AstNode none, bool seed, Context ctx)
    {
        if (ctx.Surface != Surface.Executable || TypedByAUse(none, ctx))
            return;
        var position = seed
            ? "the seed of a `fold` whose result no declared `Option` type targets"
            : "the value of a `let` that states no type";
        ctx.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.NoneNeedsOptionType,
            $"`None` here is {position}, so it has no payload type. Declare the `Option<T>` type the value fills.",
            DiagnosticSeverity.Error,
            none.Location));
    }

    /// <summary>
    /// A branch no slot types whose results have no common type (#1216): the
    /// typing pass records the first result that disagrees
    /// (<see cref="TypedModule.DisagreementsBelow"/>), for the value of an unannotated
    /// <c>let</c>, an operand of <c>==</c> or <c>!=</c> beside one that types
    /// as nothing and the receiver of an intrinsic member, and a branch
    /// inside a <c>Some</c>, a list literal, a <c>List.Repeat</c>, an
    /// <c>add</c> or a <c>map</c> callback in one of them. The host read the
    /// branch's type from its results alone and found none. A position a
    /// slot types is <see cref="CheckValue"/>'s, which judges each result
    /// there.
    /// </summary>
    private static void ReportIfUntargetedBranchesDisagree(AstNode node, Context ctx)
    {
        if (ctx.Surface != Surface.Executable || ctx.Analysis is not { } analysis)
            return;
        IEnumerable<AstNode> roots = node switch
        {
            LetStatement { TypeAnnotation: null, Value: var value } let when analysis.Typed.PinOf(let) is null => [value],
            IfExpr conditional => [conditional.Condition],
            IfStatement conditional => [conditional.Condition],
            BinaryExpr { Operator: "==" or "!=" } equality
                when TypesAsNothing(equality.Left, ctx) && TypesAsNothing(equality.Right, ctx) =>
                [equality.Left, equality.Right],
            MemberAccessExpr { Object: var receiver, MemberName: var member }
                when IntrinsicMemberCalls.IsReserved(member) && !ctx.SlottedValues.Contains(Unwrap(receiver)) => [receiver],
            _ => [],
        };
        foreach (var root in roots)
        {
            foreach (var disagreement in analysis.Typed.DisagreementsBelow(root))
            {
                if (analysis.Typed.JoinAt(disagreement.Branch)?.RefusedSiblings == true) continue;
                if (ctx.DisagreeingBranches.Add(disagreement.Branch))
                    ctx.Diagnostics.Add(Diagnose(disagreement, node is IfExpr or IfStatement));
            }
        }
    }

    /// <summary>The refusal of one disagreement the typing pass records, at
    /// the result that disagrees. Each code is raised by name, so the prose
    /// gate reads its severity.</summary>
    private static Diagnostic Diagnose(BranchDisagreement disagreement, bool booleanCondition)
    {
        var (earlier, other) = (disagreement.Earlier.Type.Format(), disagreement.Other.Type.Format());
        var reason = disagreement.Mismatch switch
        {
            null => disagreement.BuiltInReason ?? "neither converts to the other",
            { Kind: ConversionLattice.Misfit.TypeArguments } =>
                "their type arguments differ, and branches join no two instances of one declaration",
            _ when disagreement.Unions.Count > 0 =>
                "they fit "
                + string.Join(" and ", disagreement.Traits.Select(trait => $"the trait `{trait.Type.Format()}`")
                    .Concat(disagreement.Unions.Select(union => $"the union `{union.Type.Format()}`")))
                + ", and nothing here picks one",
            _ when disagreement.Traits.Count > 1 =>
                $"they share the traits {string.Join(" and ", disagreement.Traits.Select(trait => $"`{trait.Type.Format()}`"))}, "
                + "and nothing here picks one",
            var mismatch => TypeProse.Reason(mismatch, "their"),
        };
        var kind = disagreement.Branch switch
        {
            IfExpr => "`if`",
            MatchExpr => "`match`",
            TableExpr => "`table`",
            _ => "block",
        };
        var message = $"The branches of this {kind} give `{earlier}` and `{other}`, which have no common type: "
            + reason + (booleanCondition
                ? ". Every result of an `if` condition must convert to `Boolean`."
                : ". Nothing here states the type the value fills. "
                    + "Make every branch give one type, or state the type, as `let v: T = …` does.");
        // Built-in types are the scalar slot rule's; declarations are the
        // declared slot rule's.
        return disagreement.Mismatch switch
        {
            null => new Diagnostic(
                DiagnosticCodes.ScalarSlotTypeMismatch, message, DiagnosticSeverity.Error, disagreement.Result.Location),
            { Kind: ConversionLattice.Misfit.TypeArguments } => new Diagnostic(
                DiagnosticCodes.GenericTypeArgumentMismatch, message, DiagnosticSeverity.Error, disagreement.Result.Location),
            _ => new Diagnostic(
                DiagnosticCodes.DeclaredTypeMismatch, message, DiagnosticSeverity.Error, disagreement.Result.Location),
        };
    }

    /// <summary>Whether an operand types as nothing as a whole, so the other
    /// operand of its <c>==</c> gives it no type.</summary>
    private static bool TypesAsNothing(AstNode operand, Context ctx) =>
        ctx.Analysis is { } analysis
        && Binding.ExpressionTypes.Read(
            Unwrap(operand), ctx.ScopeAt(operand), ctx.TypesAt(operand), ctx.BoundTypesAt(operand),
            analysis, ctx.BindersAt(operand)) is null;

    /// <summary>Whether every result of a branching initializer is an
    /// empty list literal or types as a list, in its own scope, and the
    /// typed ones have a common list type
    /// (<see cref="Binding.ExpressionTypes.CommonType"/>): the emitter joins
    /// the empty ones at that list. A <c>List&lt;Integer&gt;</c> beside a
    /// <c>List&lt;String&gt;</c> has none, so the empty list stays
    /// refused.</summary>
    private static bool ASiblingTypesAsAList(AstNode initializer, Context ctx)
    {
        if (ctx.Analysis is not { } analysis)
            return false;
        // A result that holds a construction refused for a sibling pair is
        // read as it joins, where it lands the empty list as its control
        // does; a merge a use reads has no join, so its results are also
        // read as they stand (§3.3.1, #1473).
        var joined = Binding.Typer.JoinTypes(ResultFlow.Leaves(initializer), analysis.Typed.TypeOf, analysis.Typed, analysis);
        return joined is null || analysis.Typed.IsReadMerge(initializer)
            ? Lists(null) || joined is not null && Lists(joined)
            : Lists(joined);

        bool Lists(Dictionary<AstNode, BoundType?>? view)
        {
            var typed = new List<BoundType>();
            foreach (var leaf in ResultFlow.Leaves(initializer))
            {
                if (Unwrap(leaf) is ListExpr { Elements.Count: 0 })
                    continue;
                if ((view is not null && view.TryGetValue(Unwrap(leaf), out var join)
                        ? join
                        : Binding.ExpressionTypes.Read(
                            Unwrap(leaf), ctx.ScopeAt(leaf), ctx.TypesAt(leaf), ctx.BoundTypesAt(leaf), analysis, ctx.BindersAt(leaf))) is not { } type)
                {
                    return false;
                }
                typed.Add(type);
            }
            return Binding.ExpressionTypes.CommonType(typed, analysis) is { } common
                && analysis.ResolveBaseType(common)?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: "List" } };
        }
    }

    private static void ReportUntargetedListConflict(ListExpr list, Context ctx)
    {
        if (ctx.Analysis is not { } analysis) return;
        if (analysis.Typed.JoinAt(list)?.RefusedSiblings == true) return;
        // A construction refused for a sibling pair joins at its agreeing
        // instance where no slot types the list (§3.3.1, #1473).
        var composition = ExpressionTypes.ComposeList(
            list,
            ctx.ScopeAt(list),
            ctx.TypesAt(list),
            ctx.BoundTypesAt(list),
            analysis,
            ctx.BindersAt(list),
            analysis.Typed.HasNoSlot(list)
                ? Binding.Typer.JoinTypes(list.Elements, analysis.Typed.TypeOf, analysis.Typed, analysis)
                : null);
        if (composition.Kind != ExpressionTypes.ListCompositionKind.Conflict)
            return;

        var names = composition.ElementTypes
            .Select(type => type.Type.Format())
            .Distinct(System.StringComparer.Ordinal)
            .ToList();
        if (names.Count < 2) return;
        var choices = composition.ElementTypes
            .GroupBy(type => type.Type.Format(), System.StringComparer.Ordinal)
            .Select(group => group.First())
            .Where(target => composition.ElementTypes.All(
                source => analysis.ValueFitsSlot(source, target)))
            .Select(target => $"`List<{target.Type.Format()}>`")
            .ToList();
        var remedy = choices.Count > 0
            ? $"Add a direct {string.Join(" or ", choices)} type annotation."
            : "Make the elements compatible or add a compatible direct `List<T>` type annotation.";
        ctx.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ListLiteralNeedsElementType,
            $"List literal mixes {string.Join(" and ", names.Select(name => $"`{name}`"))}. "
            + remedy,
            DiagnosticSeverity.Error,
            list.Location)
        {
            Length = list.End is { } end && end.Line == list.Location.Line
                ? System.Math.Max(1, end.Column - list.Location.Column)
                : 1,
        });
    }

    /// <summary>
    /// The pattern doors, driven from the SCOPE-THREADED binder rather than
    /// from the walk above.
    /// <para>
    /// A pattern's subject is typed by <c>ExpressionTypes.TypeNameOf</c>,
    /// whose binding authority is the scope it is handed. A root's ENTRY scope
    /// is not that scope: <c>let t: Signal = s; match t { … }</c> binds `t`
    /// inside the root, so the entry scope either lacks it — a decline, and a
    /// narrowing that reaches Roslyn instead — or, worse, still holds an outer
    /// binding of the same name and answers with a STALE type, which is a
    /// wrong non-overridable error. <see cref="BoundSites"/> is the owner that
    /// threads let-shadowing, lambda parameters and arm bindings, so the scope
    /// at each <c>match</c> comes from there.
    /// </para>
    /// <para>
    /// Driven from its sites rather than by mapping node → scope, because
    /// <see cref="BoundSites.Collect"/> normalizes <c>self.&lt;field&gt;</c>
    /// before walking: a reference-keyed map would miss every node the
    /// normalizer rewrote.
    /// </para>
    /// </summary>
    private static void WalkPatternSites(
        AstNode root, IReadOnlyDictionary<string, string> rootScope, Context ctx)
    {
        if (ctx.Analysis is null)
            return;

        foreach (var site in BoundSites.Collect(
                     root, rootScope, ctx.Analysis, [], static n => n is MatchExpr or TableExpr))
        {
            switch (site.Node)
            {
                case MatchExpr match:
                    // Over the handling form (§4.2) a kind arm's payload slots
                    // are the error union's, read in the module that declares
                    // it; a value arm's are the success value's.
                    var handling = RejectionSites.HandlingOf(match);
                    foreach (var arm in match.Arms)
                    {
                        if (handling is not null
                            && !ExpressionTypes.IsWildcard(arm.Pattern)
                            && !RejectionSites.IsValueArm(handling, arm.Pattern, ctx.Analysis))
                        {
                            if (ctx.ModuleLookup is { } lookup
                                && RejectionSites.ErrorDomainOf(handling, lookup) is { } errors)
                                CheckPatternSlots(arm.Pattern, ctx, ContextOfDeclaringModule(errors, ctx));
                            continue;
                        }
                        CheckPatternSlots(arm.Pattern, ctx, ctx);
                    }
                    break;

                case TableExpr table:
                    foreach (var row in table.Rows)
                        for (var i = 0; i < row.Patterns.Count && i < table.InputVars.Count; i++)
                            CheckPatternSlots(row.Patterns[i], ctx, ctx);
                    break;
            }
        }
    }

    /// <summary>
    /// The context a union's payload slots are read in: the module that
    /// declares it, where its payload type names were written. A consumer may
    /// not import the union at all, as over the handling form's error union
    /// (§4.2). Diagnostics go to the consumer's sink.
    /// </summary>
    private static Context ContextOfDeclaringModule(VariantDomain union, Context ctx)
    {
        if (ctx.ModuleLookup is not { } lookup
            || union.DeclaringModule is not { } owner
            || string.Equals(owner, ctx.ConsumingModule, System.StringComparison.Ordinal)
            || !lookup.TryGetValue(owner, out var declaring))
            return ctx;
        var symbols = new SymbolTable(declaring.Name);
        symbols.Register(declaring);
        return new Context(
            symbols,
            ModuleAnalysis.Build(declaring, lookup.Values.ToList()),
            lookup,
            declaring.Name,
            ctx.NotCalls,
            ctx.Diagnostics)
        {
            Surface = ctx.Surface,
        };
    }

    /// <summary>
    /// Checks the narrowing at every position a destructuring pattern binds
    /// into. The positions and the type of each are the typing pass's
    /// (<see cref="PatternPositions"/>, #1241), read in the module
    /// <paramref name="typing"/> analyses; this rule supplies only its own
    /// stopping rule — a value it can classify — and reports in
    /// <paramref name="ctx"/>, the context the slot's type names were written
    /// in.
    /// </summary>
    private static void CheckPatternSlots(AstNode pattern, Context typing, Context ctx)
    {
        if (typing.Analysis is not { } analysis)
            return;
        var positions = new List<PatternPosition>();
        PatternPositions.Collect(
            pattern,
            analysis.Typed.PatternSlotOf(pattern),
            describes: null,
            analysis,
            node => ClassifyExpr(node, ctx) is "Integer" or "Decimal" or "Rational"
                           || ContainsPlainDivision(node),
            positions);

        var injectionScope = analysis.VariantInjectionScope();
        foreach (var position in positions)
        {
            if (position.Slot is not { } held || position.Describes is null
                || DeclaredTypeSubjects.ResolveBound(held, analysis, injectionScope)?.Identity.TerminalTypeName
                    is not { } declared)
                continue;
            // `Describes` is a position DESIGNATOR - `Ready(1)`, `Ready.Amount`
            // - shared byte-for-byte with TRULIC2101, which quotes it as a
            // noun. This message needs a clause after "required here by", so
            // the phrase is built HERE rather than by changing the shared
            // string out from under the other consumer.
            ReportIfNarrowing(
                position.Node, TypeRef.Simple(declared), ctx,
                $"the pattern position '{position.Describes}'");
        }
    }

    /// <summary>
    /// The declared payload types of the variant a QUALIFIED construction
    /// names, or null to decline. Owner-qualified, so a variant name two unions
    /// share is read against the one the spelling names rather than a poisoned
    /// bare key — the same key the pattern door uses, so a value and a pattern
    /// over one variant cannot be typed differently.
    /// </summary>
    private static List<(TypeRef Declared, bool MeansTheSame)?>? VariantPayloadSlots(CallExpr call, Context ctx)
    {
        if (ctx.Analysis is not { } analysis)
            return null;
        if (call.Target is not QualifiedIdentifierExpr qualified || qualified.Parts.Count < 2)
            return null;
        if (ExpressionTypes.PatternOwnerSpelling(call.Target, analysis) is not { } owner)
            return null;

        // The SCOPE condition, asked here for the same reason the pattern door
        // asks it: the index carries a payload's declared type as a bare NAME,
        // written in the LIBRARY's scope, and this module re-resolves it in its
        // own. A consumer's unrelated `type Count: Integer` beside a library
        // `type Count: Decimal` otherwise turns a legal construction into a
        // non-overridable error. One owner answers it for every door that reads
        // a slot type off a declaration.
        var scope = ctx.TypeScope;

        var variant = qualified.Parts[^1];
        // A type case holds one value of its type: `Payment.Card(card)`
        // (#1241, D8), the case the typing pass resolved the spelling to.
        if (analysis.Typed.SymbolOf(call.Target) is Symbol.Variant { Owner: var union, Name: var caseName }
            && analysis.VariantDomainOf(union, analysis.VariantInjectionScope())?.TypeCaseOf(caseName) is { } caseType)
            return call.Arguments.Count == 1 ? [(caseType, scope.MemberTypeMeansTheSame(owner, caseType.Name))] : null;
        // The whole declared type, so a payload's element (`List<Integer>`)
        // reaches the value as a return's does. A type whose name means
        // another declaration here is kept, flagged, for its constants'
        // width alone (<see cref="CheckDeclaredSlot"/>).
        var payloads = new List<(TypeRef, bool)?>(call.Arguments.Count);
        var any = false;
        for (var i = 0; i < call.Arguments.Count; i++)
        {
            var declared = analysis.VariantPayloadTypeRef(owner, variant, i);
            any |= declared is not null;
            payloads.Add(declared is null ? null : (declared, scope.MemberTypeMeansTheSame(owner, declared.Name)));
        }
        return any ? payloads : null;
    }

    /// <summary>
    /// A value at a slot a declaration states: a payload field, or a field of
    /// a construction. Where the declared type name means the same here, the
    /// value is judged against it as written. Where it means another
    /// declaration here, only a constant is judged, by the width that
    /// declaration is, as a call's parameter is (#1208). Whether a value of
    /// another declaration fills any slot is the typing pass's to judge
    /// (TRULIC2147, <c>DeclaredSlotCompatibilityGridTests</c>).
    /// </summary>
    private static void CheckDeclaredSlot(AstNode value, TypeRef declared, bool meansTheSame, Context ctx, string source)
    {
        if (meansTheSame)
        {
            CheckValue(value, declared, ctx, source);
            return;
        }
        foreach (var leaf in ResultFlow.Leaves(value))
            ReportIfConstantOutsideRange(Unwrap(leaf), declared, ctx, source);
    }

    /// <summary>
    /// The slot a field of a generic record is at in the instance a value
    /// builds or updates: the typed table's slot for the value, else the
    /// field's declared type with the instance's type arguments put in for
    /// the owner's type parameters. Null where the field's type names no type
    /// parameter, so the declared type stays the slot.
    /// </summary>
    private static TypeRef? InstantiatedFieldSlot(
        AstNode value, FieldDecl field, IReadOnlyList<string> typeParams, BoundType? instance, Context ctx)
    {
        if (!NamesAny(field.Type, typeParams) || ctx.Analysis is not { } analysis)
            return null;
        if ((analysis.Typed.MisfitSlotAt(value) ?? analysis.Typed.SlotAt(value)) is { } slot
            && !NamesAny(slot.Type, typeParams))
            return slot.Type;
        if (instance is null || instance.TypeArguments.Count != typeParams.Count)
            return null;
        var arguments = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
        for (var i = 0; i < typeParams.Count; i++)
            arguments[typeParams[i]] = instance.TypeArguments[i].Type;
        return Substituted(field.Type, arguments);

        static TypeRef Substituted(TypeRef type, Dictionary<string, TypeRef> arguments) =>
            type.TypeArgs.Count == 0 && arguments.TryGetValue(type.Name, out var argument)
                ? argument
                : new TypeRef(type.Name, [.. type.TypeArgs.Select(arg => Substituted(arg, arguments))], type.Location);
    }

    /// <summary>
    /// The typing pass judges a value's type at a generic case's payload slot, so only a
    /// literal's range is judged here (#1536). A literal's range explains no typing error,
    /// so these errors are reported after the typing pass's (<c>TypedModule.DiagnosticsBeside</c>).
    /// </summary>
    private static void CheckPayloadLiterals(AstNode value, Context ctx)
    {
        if (ctx.Surface == Surface.Executable && ctx.Lowered && ctx.Analysis is { } analysis
            && analysis.Typed.SlotAt(value) is { } slot)
            IntegerRangeAnalyzer.CheckSlotLiterals(value, slot, analysis, ctx.ScopeAt(value), ctx.AfterTyping);
    }

    private static IReadOnlyList<string> CaseTypeParams(CallExpr construction, Context ctx) =>
        ctx.Analysis is { } analysis && analysis.Typed.SymbolOf(construction.Target) is Symbol.Variant { Owner: var union }
            ? CaseTypeParams(union, analysis)
            : [];

    private static IReadOnlyList<string> CaseTypeParams(BoundType union, ModuleAnalysis analysis) =>
        analysis.DeclarationOf(union)?.Declaration is UnionDecl declaration ? declaration.TypeParams : [];

    private static bool NamesAny(TypeRef type, IReadOnlyList<string> names) =>
        type.TypeArgs.Count == 0 && names.Contains(type.Name) || type.TypeArgs.Any(arg => NamesAny(arg, names));

    private static IReadOnlyList<string> TypeParamsOf(AstNode? declaration) => declaration switch
    {
        ShapeDecl shape => shape.TypeParams,
        EntityDecl entity => entity.TypeParams,
        _ => [],
    };

    /// <summary>Names the callee for a message. The SPELLING is what the author
    /// wrote and what the owner keyed, so it is what a reader greps.</summary>
    private static string DescribeCallee(AstNode target, string noun = "function") => target switch
    {
        IdentifierExpr id => $"{noun} '{id.Name}'",
        QualifiedIdentifierExpr q => $"{noun} '{string.Join(".", q.Parts)}'",
        _ => "the callee",
    };

    /// <summary>The declared fields an unqualified construction owns, or null to
    /// decline. Qualified constructions use
    /// <see cref="ModuleAnalysis.ConstructFields"/>.</summary>
    private static IReadOnlyList<FieldDecl>? FieldsOf(string typeName, Context ctx) =>
        ctx.Symbols.ResolveType(typeName)?.Declaration switch
            {
                ShapeDecl s => s.Fields,
                EntityDecl e => e.Fields,
                _ => null,
            };

    // -------------------------------------------------------------------------
    // Narrowing test
    // -------------------------------------------------------------------------

    /// <summary>
    /// Whether <paramref name="typeName"/> names a governed built-in scalar AND
    /// is that scalar rather than an alias standing for one.
    /// </summary>
    private static bool IsTheBuiltInItself(string typeName, Context ctx) =>
        IsTheBuiltInItself(typeName, ctx.VisibleAliases);

    /// <summary>
    /// The same question, for a consumer that holds the visible-alias set but
    /// not this analyzer's walk context — <see cref="RejectionRowAnalyzer"/>,
    /// which asks it at a rejection payload's slot. Both surfaces read ONE
    /// answer: a construction and a row at the same slot cannot disagree about
    /// whether that slot is the built-in.
    /// </summary>
    public static bool IsTheBuiltInItself(string typeName, VisibleAliases aliases) =>
        ConversionLattice.Governs(typeName, typeName) && !aliases.Shadows(typeName);

    /// <summary>
    /// The alias names a module can SPELL: its own, plus the ones each import
    /// brings in, honouring a selective <c>{ … }</c> list.
    /// <para>
    /// Visibility is the question, not reachability. A name resolved over the
    /// transitive closure answers about aliases the module cannot see. An alias
    /// a selective import excludes can carry a built-in name and be retained
    /// after TRULIC2003 in its declaring module. Reading the import list keeps
    /// downstream analysis about the module doing the writing.
    /// </para>
    /// </summary>
    public readonly struct VisibleAliases
    {
        private readonly HashSet<string>? _names;

        private VisibleAliases(HashSet<string> names) => _names = names;

        public static VisibleAliases For(
            ModuleDecl module, IReadOnlyList<ModuleDecl>? scope)
        {
            var names = new HashSet<string>(System.StringComparer.Ordinal);
            foreach (var alias in module.Declarations.OfType<TypeAliasDecl>())
                names.Add(alias.Name);

            if (scope is null)
                return new VisibleAliases(names);

            var byPath = new Dictionary<string, ModuleDecl>(System.StringComparer.Ordinal);
            foreach (var other in scope)
                if (!ReferenceEquals(other, module) && !byPath.ContainsKey(other.Name))
                    byPath[other.Name] = other;

            foreach (var import in module.Imports)
            {
                if (!byPath.TryGetValue(import.ModulePath, out var imported))
                    continue;
                var selective = import.TypeList.Count > 0
                    ? new HashSet<string>(import.TypeList, System.StringComparer.Ordinal)
                    : null;
                foreach (var alias in imported.Declarations.OfType<TypeAliasDecl>())
                    if (selective is null || selective.Contains(alias.Name))
                        names.Add(alias.Name);
            }

            return new VisibleAliases(names);
        }

        /// <summary>Whether a visible alias carries this name.</summary>
        public bool Shadows(string typeName) => _names?.Contains(typeName) == true;
    }

    /// <summary>
    /// Whether a CONSTANT expression reads as the slot's scalar rather than as
    /// its own type. `42` at a `Decimal` slot is a number, `-42` at an
    /// `Integer` slot is that `Integer`, and `"2026-01-20"` at a `Date` slot is
    /// that day — so the slot rule must not read the type the binder gives any
    /// of them.
    /// <para>
    /// A NEGATED literal is the case that makes this a walk rather than a type
    /// test: `-42` parses as a <c>UnaryExpr</c> over a literal, so a rule that
    /// asked "is this node a <c>LiteralExpr</c>" refused every negative
    /// constant in a narrow slot. Constant arithmetic composes the same way.
    /// </para>
    /// <para>
    /// The slot decides too, and reading it is what keeps the rule from
    /// declining everywhere. A constant target-types only where the emitter can
    /// spell it there: a numeric constant into a numeric slot, and a string
    /// literal into <c>String</c> or one of the scalars
    /// <see cref="CodeGen.CommonEmitter.StringLiteralScalarNames"/> lists. A
    /// number at a <c>Date</c> slot spells nothing, so it is this rule's after
    /// all.
    /// </para>
    /// </summary>
    public static bool ConstantSpellsSlot(AstNode value, string slotBase) =>
        TargetTypesToItsSlot(value, slotBase);

    /// <summary>Whether <paramref name="value"/> is a CONSTANT at all — the
    /// shape <see cref="ConstantSpellsSlot"/> answers for. Anything else takes
    /// its own declared type and is not target-typed by its slot.</summary>
    public static bool IsConstant(AstNode value) =>
        Unwrap(value) switch
        {
            LiteralExpr => true,
            UnaryExpr { Operator: "-" } neg => IsConstant(neg.Operand),
            BinaryExpr { Operator: "+" or "-" or "*" } b => IsConstant(b.Left) && IsConstant(b.Right),
            _ => false,
        };

    private static bool TargetTypesToItsSlot(AstNode value, string slotBase) =>
        TargetTypesToItsSlot(value, slotBase, bare: true);

    /// <summary>Only a BARE string literal spells a scalar of
    /// <see cref="StringLiteralScalars"/>: a <c>+</c> of strings is a
    /// <c>String</c>, and the text rule and the lowering read a bare literal
    /// only.</summary>
    private static bool TargetTypesToItsSlot(AstNode value, string slotBase, bool bare) =>
        Unwrap(value) switch
        {
            LiteralExpr { Kind: LiteralKind.String } =>
                string.Equals(slotBase, "String", System.StringComparison.Ordinal)
                || (bare && StringLiteralScalars.Contains(slotBase)),
            // A WHOLE-number constant spells any numeric slot. A fractional one
            // spells only a `Decimal`: `1.50` in an `Integer` slot is a value the
            // slot cannot hold, which is this rule's question rather than a
            // target-typing.
            LiteralExpr { Kind: LiteralKind.Integer } => ConversionLattice.IsNumeric(slotBase),
            LiteralExpr { Kind: LiteralKind.Decimal } =>
                slotBase is "Decimal" or "Rational",
            LiteralExpr { Kind: LiteralKind.Boolean } =>
                string.Equals(slotBase, "Boolean", System.StringComparison.Ordinal),
            UnaryExpr { Operator: "-" } neg => TargetTypesToItsSlot(neg.Operand, slotBase, bare: false),
            BinaryExpr { Operator: "+" or "-" or "*" } b =>
                TargetTypesToItsSlot(b.Left, slotBase, bare: false)
                && TargetTypesToItsSlot(b.Right, slotBase, bare: false),
            _ => false,
        };

    /// <summary>The scalars a bare string literal spells, from the emitter's own
    /// lowering table.</summary>
    private static readonly HashSet<string> StringLiteralScalars =
        new(CodeGen.CommonEmitter.StringLiteralScalarNames, System.StringComparer.Ordinal);

    /// <summary>
    /// The general slot rule (#835, TRULIC2115): a value of one built-in scalar
    /// in a slot declared as another. Reported from the same walk as the
    /// division rule because it is the same question one step wider — this
    /// analyzer is the owner of "does this value fit this declared slot", which
    /// <c>OperandTypeGridTests.EverySiteTheSlotOwnerWalks_IsCoveredByAPosition</c>
    /// holds by reading the site kinds out of its IL.
    /// <para>
    /// The table is <see cref="Binding.ConversionLattice"/>, and there is no third answer:
    /// both the value's declared type and the slot's must BE a governed
    /// built-in scalar, not merely resolve to one. An ALIAS-typed slot declines
    /// — see <see cref="IsTheBuiltInItself"/> for why unfolding one here cannot
    /// be trusted — so `Sku` filling a `Quantity` slot stays a host error.
    /// <c>ScalarSlotFitTests.TheRuleDeclinesWhereItCannotDetermine</c> pins that
    /// residual rather than leaving it implied.
    /// </para>
    /// <para>
    /// A bare CONSTANT declines. It TARGET-TYPES to the slot, so reading its own
    /// declared type would refuse `42` at a `Decimal` slot and `"2026-01-20"`
    /// at a `Date` one. What the text may SAY is TRULIC2114's and TRULIC2105's,
    /// and what a numeric literal may narrow to is
    /// <see cref="ReportIfNarrowing"/>'s.
    /// </para>
    /// <para>
    /// The value's type is the binder's: a name an unannotated <c>let</c>
    /// binds to a whole-number constant is an <c>Integer</c>, the only whole
    /// number (ADR-0038).
    /// </para>
    /// </summary>
    private static void ReportIfSlotMismatch(
        AstNode value, TypeRef requiredType, Context ctx, string? source)
    {
        if (ctx.Analysis is null)
            return;

        if (AggregateValue(value, requiredType, ctx) is { } aggregate)
        {
            ReportSlotMismatch(value, aggregate, requiredType.Name, source, ctx);
            return;
        }
        if (ReportIfTraitNotDeclared(value, requiredType, ctx, source))
            return;
        // A value of another declaration is the typing pass's refusal.
        if (ReportIfKindsDiffer(value, requiredType, ctx, source))
            return;

        // The DECLARED names, never their resolved bases. Unfolding an alias
        // here reads `ModuleAnalysis.BaseTypeName`, which answers in the
        // CONSUMING module's scope — and a chain whose intermediate link is
        // shadowed by an unrelated same-named alias in that module resolves to
        // the wrong primitive (`probes/602-alias-chain-intermediate-collision`,
        // #630). A wrong answer there would be a false non-overridable error on
        // a legal program, so an alias-typed slot declines instead.
        // The `Option` and `List` rules bind the slot by its own declaration
        // and read its base, so an alias over either takes the same rule.
        var slotName = requiredType.Name;
        if (ListSlotOf(requiredType, ctx) is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments.Count: 1 })
        {
            ReportIfOptionPayloadMismatch(value, requiredType, ctx, source);
            return;
        }
        if (ListElementTarget(requiredType, ctx) is not null
            || ListSlotOf(requiredType, ctx) is { Identity: BoundTypeIdentity.BuiltIn { Name: "Map" }, TypeArguments.Count: 2 })
        {
            ReportIfStoredElementMismatch(value, requiredType, ctx, source);
            return;
        }
        // A result converts each arm, but never across kinds.
        if (ListSlotOf(requiredType, ctx) is { Identity: BoundTypeIdentity.BuiltIn { Name: "Result" }, TypeArguments.Count: 2 }
            && ReportIfStoredElementMismatch(value, requiredType, ctx, source))
        {
            return;
        }
        if (Capabilities.IsCapabilityOnlyType(slotName) && !ctx.VisibleAliases.Shadows(slotName))
        {
            ReportIfNotALiteralText(value, slotName, ctx, source);
            return;
        }
        if (!IsTheBuiltInItself(slotName, ctx))
            return;
        if (TargetTypesToItsSlot(value, slotName))
            return;
        // An ARITHMETIC value is judged only where both operands are
        // positively numbers. The declared reading GUESSES with one operand
        // untypeable (`leftBase ?? rightBase`), so `(if (a <= b) { at } else {
        // other }) + (b - a)` over instants answers `Duration` and an
        // `Instant` return would be refused on a correct program (measured by
        // `TemporalDomainTests`' if-fed shift row). `ArithmeticType` reads each
        // operand alone and declines a guess. A comparison, a logical
        // connective and `!` are `Boolean` for every operand
        // (`ScalarSlotFitTests.AComparisonOrLogicalValue_IsJudgedHere`).
        var baseOf = BaseOfParts(Scopes.At(value, ctx), ctx);
        // A slot that holds no number refuses a rounded result or a quotient
        // as it refuses any other number (#749). The name-keyed reading types
        // neither, so the shared typed table supplies the Rational result.
        if (!ConversionLattice.IsNumeric(slotName)
            && !Binding.ResultFlow.Branches(Unwrap(value))
            && Binding.ExpressionTypes.HoldsDivisionOrRounding(value))
        {
            if (TableBase(value, Scopes.At(value, ctx), ctx) is { } given
                && ConversionLattice.Governs(given, slotName) && !ConversionLattice.Accepts(given, slotName))
            {
                ReportSlotMismatch(value, given, slotName, source, ctx);
            }
            return;
        }
        if (Unwrap(value) is RoundedExpr rounded)
        {
            if (TableBase(rounded, Scopes.At(value, ctx), ctx) is { } roundedType
                && ConversionLattice.Governs(roundedType, slotName)
                && !ConversionLattice.Accepts(roundedType, slotName))
                ReportSlotMismatch(value, roundedType, slotName, source, ctx,
                    "Use an explicit exact representation conversion after rounding");
            return;
        }
        var declared = ValueType(value, Scopes.At(value, ctx), ctx);
        declared ??= HostJoinedLetType(value, ctx);
        if (declared is null || !IsTheBuiltInItself(declared, ctx))
            return;

        if (!ConversionLattice.Governs(declared, slotName))
            return;
        if (ConversionLattice.Accepts(declared, slotName))
            return;

        ReportSlotMismatch(value, declared, slotName, source, ctx);
    }

    /// <summary>
    /// Conformance is declared, not inferred (§3.8.2, #698): a value of a
    /// declared type fills a trait slot only when that type, or the base its
    /// aliases resolve to, names the trait in its <c>:</c> list. The emitter
    /// lowers a trait to a nominal interface a type implements only by that
    /// declaration, so a type that merely carries the trait's members reached
    /// the host as CS1503. A value typed by the trait itself, a type parameter,
    /// a built-in or a value nothing types is not judged here. True when the
    /// value was refused.
    /// </summary>
    private static bool ReportIfTraitNotDeclared(
        AstNode value, TypeRef requiredType, Context ctx, string? source)
    {
        var analysis = ctx.Analysis!;
        // A `Some` at an `Option` of a trait is judged at its payload, each
        // result of a branching payload alike. A payload that builds a list
        // of a trait is CheckValue's, which walks every list builder.
        if (Unwrap(value) is SomeExpr some && OptionPayloadOf(requiredType, ctx) is { } payload)
        {
            var refused = false;
            foreach (var leaf in ResultFlow.Leaves(some.Value))
                refused |= ReportIfTraitNotDeclared(leaf, payload, ctx, source);
            return refused;
        }
        if (analysis.BindType(requiredType) is not { } slotType
            || TraitConformance.TraitOf(slotType, analysis) is not { } trait
            || Binding.ExpressionTypes.Read(
                Unwrap(value), ctx.ScopeAt(value), ctx.TypesAt(value), ctx.BoundTypesAt(value),
                analysis, ctx.BindersAt(value)) is not { } valueType
            || TraitConformance.UndeclaredBy(valueType, trait, analysis) is not { } declaration)
        {
            return false;
        }
        var where = source is null ? "here" : $"here by {source}";
        var remedy = declaration.KindWithoutTraits is { } kind
            ? $"An {kind} declares no traits, so pass a value of a type that declares `{trait.Name}`."
            : $"Add `: {trait.Name}` to the declaration of `{declaration.Name}`, or pass a value of a type that declares it.";
        ctx.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.TraitConformanceNotDeclared,
            $"A value of type `{valueType.Type.Format()}` cannot fill the `{requiredType.Format()}` slot required {where}: "
            + $"`{declaration.Name}` does not declare `{trait.Name}`, and matching members do not make it conform. "
            + remedy,
            DiagnosticSeverity.Error,
            value.Location));
        return true;
    }

    /// <summary>
    /// A declared value at a built-in slot, or a built-in value at a declared
    /// slot (#1241): a <c>Status</c> where an <c>Integer</c> is required, an
    /// <c>Integer</c> where a <c>P</c> is, a <c>P</c> where a
    /// <c>List&lt;Integer&gt;</c> is. A value that is not an option at an
    /// <c>Option</c> slot is the same refusal: nothing wraps it in
    /// <c>Some</c>. The host converts none of them, so each reached it as
    /// CS0029. The same holds one element down in a stored container
    /// (<see cref="ConversionLattice.ElementClash"/>): a <c>List&lt;Integer&gt;</c>
    /// where a <c>List&lt;Item&gt;</c> is required. A type parameter and an
    /// untyped value decline. True when the value was refused.
    /// </summary>
    private static bool ReportIfKindsDiffer(
        AstNode value, TypeRef requiredType, Context ctx, string? source)
    {
        var analysis = ctx.Analysis!;
        if (analysis.BindType(requiredType) is not { } slotType)
            return false;
        if (Binding.ExpressionTypes.Read(
                Unwrap(value), ctx.ScopeAt(value), ctx.TypesAt(value), ctx.BoundTypesAt(value),
                analysis, ctx.BindersAt(value)) is { } valueType)
            return ReportIfKindsClash(value, valueType, slotType, requiredType.Format(), source, ctx);
        var refused = false;
        foreach (var result in analysis.Typed.ResultsAt(Unwrap(value), slotType, analysis))
        {
            if (!ReferenceEquals(result.Node, Unwrap(value))
                && result.Type is { } resultType)
                refused |= ReportIfKindsClash(result.Node, resultType, result.Slot, result.Slot.Type.Format(), source, ctx);
        }
        return refused;
    }

    private static bool ReportIfKindsClash(
        AstNode value, BoundType valueType, BoundType slotType, string slotName, string? source, Context ctx)
    {
        var analysis = ctx.Analysis!;
        if (ConversionLattice.KindClash(valueType, slotType, analysis) is { } clash)
        {
            ReportKindClash(value, valueType, slotName, clash, source, ctx);
            return true;
        }
        if (ConversionLattice.StoredLands(valueType, slotType, analysis)
            || ConversionLattice.ElementClash(valueType, slotType, analysis) is not { } element)
            return false;
        var where = source is null ? "here" : $"here by {source}";
        var valueName = valueType.Type.Format();
        ctx.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.DeclaredTypeMismatch,
            $"A value of type `{valueName}` cannot fill the `{slotName}` slot required {where}: it holds "
            + $"`{element.Value.Type.Format()}` where `{element.Slot.Type.Format()}` is required: "
            + $"{TypeProse.ElementReason(element, analysis)}. Pass a value of type `{slotName}`, or declare the slot as `{valueName}`.",
            DiagnosticSeverity.Error,
            value.Location));
        return true;
    }

    private static void ReportKindClash(
        AstNode value, BoundType valueType, string slotName, ConversionLattice.Clash clash, string? source, Context ctx)
    {
        var where = source is null ? "here" : $"here by {source}";
        var valueName = valueType.Type.Format();
        var declared = ctx.Analysis!.ResolveBaseType(valueType)?.Base is { } valueBase
            && ConversionLattice.IsDeclaredKind(valueBase, ctx.Analysis);
        var lead = $"A value of type `{valueName}` cannot fill the `{slotName}` slot required {where}: ";
        // Each code is raised by name, so the prose gate reads its severity.
        ctx.Diagnostics.Add(clash == ConversionLattice.Clash.NotAnOption
            ? new Diagnostic(
                declared ? DiagnosticCodes.DeclaredTypeMismatch : DiagnosticCodes.ScalarSlotTypeMismatch,
                lead + $"`{valueName}` is not an option, and nothing wraps a value in `Some`. Write `Some(…)` around it.",
                DiagnosticSeverity.Error,
                value.Location)
            : new Diagnostic(
                DiagnosticCodes.DeclaredTypeMismatch,
                lead + $"one is a declared type and the other is built in, and neither converts to the other. "
                + $"Pass a value of type `{slotName}`, or declare the slot as `{valueName}`.",
                DiagnosticSeverity.Error,
                value.Location));
    }

    /// <summary>The accumulator a <c>fold</c> runs at when a list slot
    /// targets it and its seed builds a list or is an intrinsic call (the
    /// fold case of <see cref="CheckValue"/>): the slot, as the emitter lowers
    /// it. Null for any other fold, which accumulates at its seed's own
    /// type.</summary>
    private static BoundType? EffectiveAccumulator(CallExpr fold, Context ctx) =>
        ctx.ListSlotOfFold.TryGetValue(fold, out var slot) ? ctx.Analysis?.BindType(slot) : null;

    /// <summary>
    /// Re-reads the binder's maps at every node of a targeted <c>fold</c>'s
    /// step with its effective accumulator (<see cref="EffectiveAccumulator"/>),
    /// so every later walk — the step check, a nested <c>fold</c> over the
    /// accumulator, a value site in the body — sees the accumulator the
    /// emitter lowers, not the standalone seed's type: <c>[bill]</c> at a
    /// <c>List&lt;Totalled&gt;</c> return gives <c>acc</c> that type, not
    /// <c>List&lt;Bill&gt;</c>. The binder retypes each nested callback from
    /// that entry scope (<see cref="BoundSites.CollectUnder"/>). The
    /// <c>let</c> equations stay the root walk's, which this entry scope does
    /// not carry: a <c>let n = 1</c> above the fold still reads as its
    /// initializer inside the step.
    /// </summary>
    private static AstNode? RetypeFoldCallback(CallExpr fold, Context ctx)
    {
        if (ctx.Analysis is not { } analysis
            || EffectiveAccumulator(fold, ctx) is not { } accumulator
            || Binding.ExpressionTypes.FoldStep(
                fold, accumulator, ctx.ScopeAt(fold), ctx.TypesAt(fold), ctx.BoundTypesAt(fold),
                analysis, ctx.BindersAt(fold))
                is not var (_, step))
        {
            return null;
        }
        foreach (var site in BoundSites.CollectUnder(
                     step.Body, step.Scope, step.Types, step.BoundTypes, analysis, static _ => true))
        {
            ctx.Scopes[site.Node] = site.Scope;
            ctx.Types[site.Node] = site.Types;
            ctx.BoundTypes[site.Node] = site.BoundTypes;
            ctx.Binders[site.Node] = site.Binders;
        }
        return step.Body;
    }

    /// <summary>
    /// A slot of a type that only a capability has (<c>Collation</c>) takes
    /// the literal text that names its value, or a branch whose every result
    /// is one (<see cref="CheckValue"/> judges each result), and nothing else:
    /// no Trulic value has that type, and the emitter converts only a literal
    /// text (<c>CommonEmitter</c>'s string-literal table). Whether the text names a
    /// value is TRULIC2114's question, and a <c>None</c> the typing pass
    /// refuses at every capability slot (TRULIC2157).
    /// </summary>
    private static void ReportIfNotALiteralText(AstNode value, string slotName, Context ctx, string? source)
    {
        if (Unwrap(value) is LiteralExpr { Kind: LiteralKind.String } or NoneExpr)
            return;
        var where = source is null ? "here" : $"here by {source}";
        var what = ValueType(value, Scopes.At(value, ctx), ctx) is { } declared
            ? TypeProse.Describe(declared)
            : $"`{CodeGen.TrulicExpressionFormatter.Format(Unwrap(value))}`";
        ctx.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ScalarSlotTypeMismatch,
            $"{TypeProse.Capitalised(what)} cannot fill the `{slotName}` slot required {where}: "
            + $"only a literal locale text spells a `{slotName}`. Write the text in the row, as in \"sv-SE\".",
            DiagnosticSeverity.Error,
            value.Location));
    }

    private static void ReportSlotMismatch(
        AstNode value, string declared, string slotName, string? source, Context ctx,
        string? remedy = null)
    {
        var where = source is null ? "here" : $"here by {source}";

        ctx.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ScalarSlotTypeMismatch,
            $"{TypeProse.Describe(declared)} cannot fill the `{slotName}` "
            + $"slot required {where}: "
            + (remedy ?? TypeProse.Remedy(declared, slotName)) + ".",
            DiagnosticSeverity.Error,
            value.Location));
    }

    /// <summary>
    /// The aggregate name of a value at a scalar slot when the value is a
    /// container or a map's entry, or null. The declared reading names no
    /// entry, and an aggregate fills no scalar slot, so the host refused both
    /// before (#1143). The slot is bound by its own declaration, so an alias
    /// slot resolves to its base here without the name-keyed hazard that
    /// makes the rule below decline one: an aggregate fills no alias over a
    /// scalar either.
    /// </summary>
    private static string? AggregateValue(AstNode value, TypeRef slot, Context ctx) =>
        ctx.Analysis!.BindType(slot) is { } slotType
        && ctx.Analysis.ResolveBaseType(slotType)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: var slotBase }
        && ConversionLattice.Governs(slotBase, slotBase)
        // Only a list literal takes a scalar slot's type: a byte list literal
        // is a `Bytes` (`probes/722-byte-list-literal-argument`).
        && !(Unwrap(value) is ListExpr && slotBase == "Bytes")
            ? Binding.ExpressionTypes.Read(
                  value, ctx.ScopeAt(value), ctx.TypesAt(value), ctx.BoundTypesAt(value), ctx.Analysis,
                  ctx.BindersAt(value)) is { } bound
                ? Binding.ExpressionTypes.AggregateName(bound, ctx.Analysis) is { } aggregate
                    ? AliasNameOf(bound, value, ctx) ?? aggregate
                    : null
                // A list the value builds whose element the binder cannot
                // name yet, `[1]` or `List.Repeat(1, 2)`, is a `List` all the
                // same; it fills no scalar.
                : ListBuilders.Builds(Unwrap(value)) ? "List" : null
            : null;

    /// <summary>The alias a value is declared as, such as <c>Tags</c> over a
    /// <c>List&lt;String&gt;</c>, so that a message names the type the author
    /// wrote.</summary>
    private static string? AliasNameOf(BoundType bound, AstNode value, Context ctx) =>
        bound.Identity is BoundTypeIdentity.Declared
        && Binding.ExpressionTypes.NameHere(bound, value, ctx.Analysis!) is { } name
        && ctx.Analysis!.IsAliasName(name)
            ? name
            : null;

    /// <summary>
    /// A declared list at a <c>List</c> slot, or a declared map at a
    /// <c>Map</c> slot, is judged at its element (#1035), key and value:
    /// the emitter converts no element of a value it did not build, so
    /// <c>TrulicList&lt;long&gt;</c> at a <c>TrulicList&lt;decimal&gt;</c> slot
    /// was the host's CS0029 in both directions, where a bare
    /// <c>Decimal</c> at an <c>Integer</c> slot was already
    /// <c>TRULIC2115</c>. A list the slot
    /// builds — a literal, a <c>List.Repeat</c>, a constant <c>map</c>
    /// callback, a targeted <c>fold</c> seed — never reaches here: those take
    /// the slot's element above. Both elements must positively be a governed
    /// built-in scalar; a shape and a type parameter decline, and the slot
    /// resolves through its own alias as the <c>Option</c> rule's does.
    /// </summary>
    private static bool ReportIfStoredElementMismatch(
        AstNode value, TypeRef requiredType, Context ctx, string? source)
    {
        var scopes = Scopes.At(value, ctx);
        if (ctx.Analysis!.BindType(requiredType) is not { } slotType
            || Binding.ExpressionTypes.Read(
                Unwrap(value), scopes.Scope, scopes.Types, scopes.BoundTypes, ctx.Analysis!, scopes.Binders)
            is not { } valueType)
        {
            return false;
        }
        var where = source is null ? "here" : $"here by {source}";
        // A scalar fills no list and no map: `true` or `1` at the
        // `List<Integer>` element of a `List<List<Integer>>` was the host's
        // cast of a `bool` or an `int` to a `TrulicList<long>`, and `n` at a
        // `Map<String, Integer>` its CS1503. The slot is any list or map
        // through its alias; the value is any governed built-in scalar
        // through its own.
        if (ctx.Analysis!.ResolveBaseType(slotType)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: "List" or "Map" } container
            && ctx.Analysis!.ResolveBaseType(valueType)?.Base is
                { Identity: BoundTypeIdentity.BuiltIn { Name: var scalar }, TypeArguments.Count: 0 }
            && ConversionLattice.Governs(scalar, scalar))
        {
            var noun = container.Name.ToLowerInvariant();
            ctx.Diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ScalarSlotTypeMismatch,
                $"{TypeProse.DescribeCapitalised(valueType.Type.Format())} cannot fill the "
                + $"`{slotType.Type.Format()}` slot required {where}: {TypeProse.Describe(scalar)} is not a {noun}, "
                + $"and this language defines no conversion between them. Write a {noun}, or declare the slot as "
                + $"{TypeProse.Describe(valueType.Type.Format())}.",
                DiagnosticSeverity.Error,
                value.Location));
            return true;
        }
        if (StoredScalars(valueType, slotType, ctx) is not var (mismatch, code))
            return false;
        var slotContainer = ctx.Analysis!.ResolveBaseType(slotType)?.Base.Type.Format() ?? slotType.Type.Format();
        ctx.Diagnostics.Add(new Diagnostic(
            code,
            $"{TypeProse.DescribeCapitalised(valueType.Type.Format())} cannot fill the "
            + $"`{slotType.Type.Format()}` slot required {where}: {mismatch} "
            + $"Declare the value as a `{slotContainer}` (a `let` takes an annotation), "
            + $"or declare the slot as a `{valueType.Type.Format()}`.",
            DiagnosticSeverity.Error,
            value.Location));
        return true;
    }

    /// <summary>The first scalar mismatch inside a stored list or map, or
    /// the first clash of a container with a scalar inside a stored list,
    /// map, option or result, as diagnostic prose. Pairs the emitter converts
    /// through <see cref="ConversionLattice.StoredLands"/> are not
    /// mismatches. An option's payload and a result's arms convert, so a
    /// scalar mismatch there is the payload rule's
    /// (<see cref="ReportIfOptionPayloadMismatch"/>); a clash of kinds is no
    /// conversion anywhere. With the prose comes its code: one alias where
    /// another is required is the whole-value rule's
    /// <see cref="DiagnosticCodes.DeclaredTypeMismatch"/>, every other pair
    /// <see cref="DiagnosticCodes.ScalarSlotTypeMismatch"/>.</summary>
    private static (string Reason, string Code)? StoredScalars(BoundType value, BoundType slot, Context ctx)
    {
        if (ctx.Analysis!.ResolveBaseType(value)?.Base is not
                { Identity: BoundTypeIdentity.BuiltIn { Name: "List" or "Map" or "Option" or "Result" } container } valueBase
            || ctx.Analysis.ResolveBaseType(slot)?.Base is not
                { Identity: BoundTypeIdentity.BuiltIn { Name: var slotContainer } } slotBase
            || container.Name != slotContainer
            || valueBase.TypeArguments.Count == 0
            || valueBase.TypeArguments.Count != slotBase.TypeArguments.Count
            || ConversionLattice.StoredLands(value, slot, ctx.Analysis))
        {
            return null;
        }
        if (container.Name is "Option" or "Result")
        {
            for (var i = 0; i < valueBase.TypeArguments.Count; i++)
            {
                if (DifferingKinds(valueBase.TypeArguments[i], slotBase.TypeArguments[i], ctx) is var (valueKind, slotKind))
                {
                    var part = container.Name == "Option" ? "payload" : i == 0 ? "success value" : "error";
                    return ($"an {(container.Name == "Option" ? "option" : "result")} converts its {part} only "
                        + $"within one kind, and `{valueKind}` does not fill `{slotKind}` there: one is a container "
                        + "and the other is not.", DiagnosticCodes.ScalarSlotTypeMismatch);
                }
            }
            return null;
        }
        for (var i = 0; i < valueBase.TypeArguments.Count; i++)
        {
            var part = container.Name == "List" ? "element" : i == 0 ? "key" : "value";
            var head = $"a {container.Name.ToLowerInvariant()} converts its {part}s one by one, and ";
            if (DifferingScalars(valueBase.TypeArguments[i], slotBase.TypeArguments[i], ctx) is var (valueScalar, slotScalar, aliases))
            {
                return aliases
                    ? (head + AliasElement(valueScalar, slotScalar, part), DiagnosticCodes.DeclaredTypeMismatch)
                    : (head + $"{TypeProse.Describe(valueScalar)} {part} does not convert to {TypeProse.Describe(slotScalar)} one.",
                        DiagnosticCodes.ScalarSlotTypeMismatch);
            }
            if (DifferingKinds(valueBase.TypeArguments[i], slotBase.TypeArguments[i], ctx) is var (valueKind, slotKind))
            {
                return (head + $"`{valueKind}` {part}s do not fill `{slotKind}` {part}s: one is a container and the other is not.",
                    DiagnosticCodes.ScalarSlotTypeMismatch);
            }
        }
        return null;
    }

    /// <summary>The first pair inside two types of one container shape where
    /// one side is a built-in container and the other a governed built-in
    /// scalar, layer by layer: a <c>List&lt;Integer&gt;</c> element where a
    /// <c>UserId</c> is required, or the reverse. The emitter converts no
    /// element across kinds, so the host refused it (CS1503). Null where no
    /// layer clashes so, or a layer is no built-in type.</summary>
    private static (string Value, string Slot)? DifferingKinds(BoundType value, BoundType slot, Context ctx, int depth = 0)
    {
        if (ModuleAnalysis.SameType(value, slot) || depth > 16)
            return null;
        if (ctx.Analysis!.ResolveBaseType(value)?.Base is not { Identity: BoundTypeIdentity.BuiltIn { Name: var valueName } } valueBase
            || ctx.Analysis.ResolveBaseType(slot)?.Base is not { Identity: BoundTypeIdentity.BuiltIn { Name: var slotName } } slotBase)
        {
            return null;
        }
        var valueContainer = valueName is "List" or "Option" or "Map" or "Result" && valueBase.TypeArguments.Count > 0;
        var slotContainer = slotName is "List" or "Option" or "Map" or "Result" && slotBase.TypeArguments.Count > 0;
        if (valueContainer != slotContainer)
        {
            var scalar = valueContainer ? slotName : valueName;
            return ConversionLattice.Governs(scalar, scalar) ? (value.Type.Format(), slot.Type.Format()) : null;
        }
        if (!valueContainer || valueName != slotName || valueBase.TypeArguments.Count != slotBase.TypeArguments.Count)
            return null;
        for (var i = 0; i < valueBase.TypeArguments.Count; i++)
            if (DifferingKinds(valueBase.TypeArguments[i], slotBase.TypeArguments[i], ctx, depth + 1) is { } pair)
                return pair;
        return null;
    }

    /// <summary>The first pair of governed built-in scalars inside two
    /// types of one container shape that does not land as written, layer by
    /// layer; null where every pair lands or a layer is no built-in
    /// container. A pair whose bases convert but whose aliases do not
    /// (<c>Count</c> at <c>Money</c>: an <c>Integer</c> widens to a
    /// <c>Decimal</c>, but an alias converts only to its base) is named by
    /// its aliases, with <c>Aliases</c> set.</summary>
    private static (string Value, string Slot, bool Aliases)? DifferingScalars(BoundType value, BoundType slot, Context ctx, int depth = 0)
    {
        // One type holds no differing scalar, and a recursive alias
        // (`type Pile: List<Result<Integer, Pile>>`) ends the walk.
        if (ModuleAnalysis.SameType(value, slot) || depth > 16)
            return null;
        if (ctx.Analysis!.ResolveBaseType(value)?.Base is not { Identity: BoundTypeIdentity.BuiltIn { Name: var valueName } } valueBase
            || ctx.Analysis.ResolveBaseType(slot)?.Base is not { Identity: BoundTypeIdentity.BuiltIn { Name: var slotName } } slotBase)
        {
            return null;
        }
        if (valueBase.TypeArguments.Count == 0 && slotBase.TypeArguments.Count == 0)
        {
            if (!IsTheBuiltInItself(valueName, ctx)
                || !IsTheBuiltInItself(slotName, ctx)
                || !ConversionLattice.Governs(valueName, slotName)
                || ConversionLattice.Between(value, slot, ctx.Analysis) is not null)
                return null;
            if (!ConversionLattice.Accepts(valueName, slotName))
                return (valueName, slotName, false);
            // The bases convert and the two types do not: two aliases off
            // one chain. Siblings over one base are the sibling rule's.
            return string.Equals(valueName, slotName, System.StringComparison.Ordinal)
                ? null
                : (value.Type.Format(), slot.Type.Format(), true);
        }
        if (valueName is not ("List" or "Option" or "Map" or "Result")
            || valueName != slotName
            || valueBase.TypeArguments.Count != slotBase.TypeArguments.Count)
        {
            return null;
        }
        for (var i = 0; i < valueBase.TypeArguments.Count; i++)
            if (DifferingScalars(valueBase.TypeArguments[i], slotBase.TypeArguments[i], ctx, depth + 1) is { } pair)
                return pair;
        return null;
    }

    /// <summary>The clause for one alias where another is required inside a
    /// container, in the whole-value rule's words.</summary>
    private static string AliasElement(string value, string slot, string part) =>
        $"a `{value}` {part} does not convert to a `{slot}` one: an alias converts to its base, never to another alias.";

    /// <summary>
    /// The slot rule one <c>Option</c> layer down (#1147): a value of an
    /// <c>Option</c> of one built-in scalar at an <c>Option</c> slot of another
    /// is judged by <see cref="ConversionLattice.Accepts"/>, layer by layer
    /// through nested <c>Option</c> types. An alias on either side declines,
    /// as the scalar rule does.
    /// </summary>
    private static void ReportIfOptionPayloadMismatch(
        AstNode value, TypeRef requiredType, Context ctx, string? source)
    {
        var scopes = Scopes.At(value, ctx);
        if (ctx.Analysis!.BindType(requiredType) is not { } slotType)
            return;
        var where = source is null ? "here" : $"here by {source}";
        // A `Some` of a constant is judged by its constant, which takes the
        // payload slot's type by the rule a bare constant follows.
        if (Unwrap(value) is SomeExpr some
            && ConstantPayloadMismatch(some, slotType, scopes, ctx) is { } mismatch)
        {
            ctx.Diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ScalarSlotTypeMismatch,
                $"`{CodeGen.TrulicExpressionFormatter.Format(some)}` cannot fill the "
                + $"`{slotType.Type.Format()}` slot required {where}: "
                + TypeProse.PayloadRemedy(mismatch.ValueBase, mismatch.SlotBase) + ".",
                DiagnosticSeverity.Error,
                value.Location));
            return;
        }
        if (Binding.ExpressionTypes.Read(
                Unwrap(value), scopes.Scope, scopes.Types, scopes.BoundTypes, ctx.Analysis!, scopes.Binders)
            is not { } valueType)
            return;
        // A payload of another kind than the slot's, at any depth, converts
        // nowhere: an `Option<List<Integer>>` at an `Option<UserId>`.
        if (StoredScalars(valueType, slotType, ctx) is var (kinds, kindsCode))
        {
            ctx.Diagnostics.Add(new Diagnostic(
                kindsCode,
                $"{TypeProse.DescribeCapitalised(valueType.Type.Format())} cannot fill the "
                + $"`{slotType.Type.Format()}` slot required {where}: {kinds} Declare the value as "
                + $"`{slotType.Type.Format()}` (a `let` takes an annotation), "
                + $"or declare the slot as `{valueType.Type.Format()}`.",
                DiagnosticSeverity.Error,
                value.Location));
            return;
        }
        var valuePayload = valueType;
        var slotPayload = slotType;
        var peeled = new List<(BoundType Value, BoundType Slot)>();
        while (OptionPayload(ctx.Analysis!.ResolveBaseType(valuePayload)?.Base ?? valuePayload) is { } innerValue
               && OptionPayload(ctx.Analysis!.ResolveBaseType(slotPayload)?.Base ?? slotPayload) is { } innerSlot)
        {
            // An alias over an option of itself (`type A: Option<A>`) never
            // reaches a payload; it is refused as itself elsewhere. A pair
            // repeats only by bound identity: two aliases of one spelling from
            // two modules are two layers.
            if (peeled.Any(pair => ModuleAnalysis.SameType(pair.Value, valuePayload)
                                   && ModuleAnalysis.SameType(pair.Slot, slotPayload)))
                return;
            peeled.Add((valuePayload, slotPayload));
            valuePayload = innerValue;
            slotPayload = innerSlot;
        }
        // Stored containers follow the same rule beneath Option layers.
        if (StoredScalars(valuePayload, slotPayload, ctx) is var (stored, storedCode))
        {
            ctx.Diagnostics.Add(new Diagnostic(
                storedCode,
                $"{TypeProse.DescribeCapitalised(valueType.Type.Format())} cannot fill the "
                + $"`{slotType.Type.Format()}` slot required {where}: {stored} Declare the value as "
                + $"`{slotType.Type.Format()}` (a `let` takes an annotation), "
                + $"or declare the slot as `{valueType.Type.Format()}`.",
                DiagnosticSeverity.Error,
                value.Location));
            return;
        }
        // One alias where another is required: their bases convert, the
        // aliases do not, as the whole-value rule says.
        if (DifferingScalars(valuePayload, slotPayload, ctx) is (var valueAlias, var slotAlias, true))
        {
            ctx.Diagnostics.Add(new Diagnostic(
                DiagnosticCodes.DeclaredTypeMismatch,
                $"{TypeProse.DescribeCapitalised(valueType.Type.Format())} cannot fill the "
                + $"`{slotType.Type.Format()}` slot required {where}: an option converts its payload, and "
                + AliasElement(valueAlias, slotAlias, "payload") + " Declare the value as "
                + $"`{slotType.Type.Format()}` (a `let` takes an annotation), "
                + $"or declare the slot as `{valueType.Type.Format()}`.",
                DiagnosticSeverity.Error,
                value.Location));
            return;
        }
        // A stored payload can read through its alias at a built-in slot.
        // A written Some takes its payload type from the slot.
        if (slotPayload is not { Identity: BoundTypeIdentity.BuiltIn, TypeArguments.Count: 0 }
            || Unwrap(value) is SomeExpr && valuePayload.Identity is not BoundTypeIdentity.BuiltIn
            || ctx.Analysis.ResolveBaseType(valuePayload)?.Base.TypeArguments.Count != 0
            || DifferingScalars(valuePayload, slotPayload, ctx) is not (var valueBase, var slotBase, false))
            return;

        ctx.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ScalarSlotTypeMismatch,
            $"{TypeProse.DescribeCapitalised(valueType.Type.Format())} cannot fill the "
            + $"`{slotType.Type.Format()}` slot required {where}: "
            + TypeProse.PayloadRemedy(valueBase, slotBase) + ".",
            DiagnosticSeverity.Error,
            value.Location));
    }

    /// <summary>
    /// The constant inside <c>Some</c> layers that does not spell its payload
    /// slot (#1147): <c>Some(1.5)</c> at an <c>Option&lt;Integer&gt;</c> slot.
    /// A layer that holds a typed value, or a slot that is no built-in scalar,
    /// declines.
    /// </summary>
    private static (string ValueBase, string SlotBase)? ConstantPayloadMismatch(
        SomeExpr some, BoundType slot, Scopes scopes, Context ctx)
    {
        if (OptionPayload(slot) is not { } payload)
            return null;
        if (some.Value is SomeExpr inner)
            return ConstantPayloadMismatch(inner, payload, scopes, ctx);
        if (!IsConstant(some.Value)
            || payload is not { Identity: BoundTypeIdentity.BuiltIn { Name: var slotBase }, TypeArguments.Count: 0 }
            || !IsTheBuiltInItself(slotBase, ctx)
            || TargetTypesToItsSlot(some.Value, slotBase))
        {
            return null;
        }
        return ValueType(some.Value, scopes, ctx) is { } valueBase && ConversionLattice.Governs(valueBase, slotBase)
            ? (valueBase, slotBase)
            : null;
    }

    private static BoundType? OptionPayload(BoundType type) =>
        type is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [var payload] }
            ? payload
            : null;

    /// <summary>The binder's scope at a value, or a callback's own.</summary>
    private sealed record Scopes(
        IReadOnlyDictionary<string, string> Scope,
        IReadOnlyDictionary<string, TypeRef> Types,
        IReadOnlyDictionary<string, BoundType> BoundTypes,
        ISet<string>? Binders)
    {
        public static Scopes At(AstNode node, Context ctx) =>
            new(ctx.ScopeAt(node), ctx.TypesAt(node), ctx.BoundTypesAt(node), ctx.BindersAt(node));
    }

    /// <summary>
    /// The built-in base of each part of a value, read in the binder's scope
    /// at that part, for <c>Rounding.ResultIsWhole</c>. A <c>match</c> arm or a <c>table</c>
    /// row binds payload names that the scope at the value does not hold
    /// (#749). A part the walk did not reach is read in
    /// <paramref name="outer"/>.
    /// </summary>
    private static Func<AstNode, string?> BaseOfParts(Scopes outer, Context ctx) => part =>
    {
        var scopes = ctx.Scopes.ContainsKey(part) ? Scopes.At(part, ctx) : outer;
        return Binding.ExpressionTypes.BoundBuiltInBase(
            part, scopes.Scope, scopes.Types, scopes.BoundTypes, ctx.Analysis!, scopes.Binders);
    };

    /// <summary>The built-in base of the type the typed table records for a
    /// value, including exact fractional computation.</summary>
    private static string? TableBase(AstNode node, Scopes scopes, Context ctx) =>
        Binding.ExpressionTypes.BoundBuiltInBase(
            node, scopes.Scope, scopes.Types, scopes.BoundTypes, ctx.Analysis!, scopes.Binders);

    /// <summary>
    /// The type a value gives at a slot. Arithmetic is
    /// <see cref="ArithmeticType"/>'s; any other value is its declared type, or
    /// the binder's for an intrinsic result.
    /// </summary>
    private static string? ValueType(AstNode value, Scopes scopes, Context ctx) =>
        Unwrap(value) is BinaryExpr { Operator: "+" or "-" or "*" } or UnaryExpr { Operator: "-" }
            ? ArithmeticType(Unwrap(value), scopes, ctx)
            : Binding.ExpressionTypes.TypeNameOf(value, scopes.Scope, ctx.Analysis!)
              ?? IntrinsicResultType(value, scopes, ctx);

    private static string? ArithmeticType(AstNode node, Scopes scopes, Context ctx) =>
        Binding.ExpressionTypes.BoundBuiltInBase(node, scopes.Scope, scopes.Types,
            scopes.BoundTypes, ctx.Analysis!, scopes.Binders);

    /// <summary>
    /// The built-in type the binder gives an intrinsic member's result, such as
    /// <c>Integer</c> for <c>s.Length</c> or <c>xs.count(p)</c>, or null. The
    /// declared reading types no intrinsic, and the emitter lowers each of
    /// these to the C# type of its result, so the slot rule reads that type
    /// (#1083).
    /// </summary>
    private static string? IntrinsicResultType(AstNode value, Scopes scopes, Context ctx)
    {
        var target = Unwrap(value) is CallExpr call ? call.Target : Unwrap(value);
        var member = target switch
        {
            MemberAccessExpr access => access.MemberName,
            QualifiedIdentifierExpr { Parts.Count: >= 2 } path => path.Parts[^1],
            _ => null,
        };
        if (member is null || !IntrinsicMemberCalls.IsReserved(member))
            return null;
        // The call form of a zero-argument member lowers as its parenless
        // form, so it is typed as that form (`xs.Length()` as `xs.Length`).
        var typed = Unwrap(value) is CallExpr { Arguments.Count: 0 } && IntrinsicMemberCalls.ZeroArgument(member)
            ? target
            : Unwrap(value);
        return Binding.ExpressionTypes.Read(
                typed, scopes.Scope, scopes.Types, scopes.BoundTypes,
                ctx.Analysis!, scopes.Binders)?.Identity
            is BoundTypeIdentity.BuiltIn builtIn
            ? builtIn.Name
            : null;
    }

    /// <summary>
    /// The type the emitter's <c>var</c> gives an unannotated <c>let</c> over
    /// a branch of plain numbers the binder leaves untyped: the host joins
    /// the results as whole values (the typing pass's join, <see cref="TypedModule.JoinAt"/>),
    /// at the widest, and a whole-number constant is an <c>Integer</c>; a
    /// branch of constants alone is the <c>long</c> the emitter writes
    /// (<see cref="WholeNumberConstants.AllResultsFold"/>). So
    /// <c>let v = if (p) { 1 } else { d }; return v;</c> over a <c>Decimal</c>
    /// <c>d</c> is judged as the <c>Decimal</c> the host gives it. Null
    /// for any other value, and where a result is not one of those numbers.
    /// </summary>
    private static string? HostJoinedLetType(AstNode value, Context ctx)
    {
        if (Unwrap(value) is not IdentifierExpr id
            || !ctx.Initializers.TryGetValue(value, out var initializers)
            || !initializers.TryGetValue(id.Name, out var bound)
            || !ctx.InferredLetValues.Contains(bound)
            || !ResultFlow.Branches(Unwrap(bound)))
        {
            return null;
        }
        if (WholeNumberConstants.AllResultsFold(bound))
            return "Integer";
        string? widest = null;
        foreach (var leaf in ResultFlow.Leaves(bound))
        {
            var type = LeafType(leaf);
            if (type is null || !ConversionLattice.IsNumeric(type))
                return null;
            if (widest is null || !ConversionLattice.Accepts(type, widest))
                widest = type;
        }
        return widest;

        string? LeafType(AstNode leaf)
        {
            if (WholeNumberConstants.Fold(leaf) is not null)
                return "Integer";
            // Division and rounding retain the shared table's Rational type.
            if (Binding.ExpressionTypes.HoldsDivisionOrRounding(leaf))
            {
                return TableBase(leaf, Scopes.At(leaf, ctx), ctx);
            }
            return ValueType(leaf, Scopes.At(leaf, ctx), ctx);
        }
    }

    /// <summary>Reports TRULIC2076 for a division at an integer slot, and
    /// says whether it did.</summary>
    private static bool ReportIfNarrowing(
        AstNode value, TypeRef requiredType, Context ctx, string? source)
    {
        if (ctx.Analysis!.BaseTypeName(requiredType) != "Integer")
            return false;
        if (ClassifyExpr(value, ctx) != "Rational")
            return false;
        // Require an actual `/` on the value path so the diagnostic is precisely
        // about division, never a bare Decimal.
        if (!ContainsPlainDivision(value))
            return false;

        // A row's implicit tuple binds positionally, so the author never wrote
        // the call the requirement comes from — naming the slot is what makes
        // "required here" point at something.
        var where = source is null ? "here" : $"here by {source}";

        ctx.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.DivisionResultRequiresExactConversion,
            $"this division produces a Rational, but a value of type '{requiredType.Format()}' is " +
            $"required {where}; `/` never truncates, so the narrowing must be explicit",
            DiagnosticSeverity.Error,
            value.Location)
        {
            Help = ctx.Surface switch
            {
                Surface.Forall => ForallHelp,
                _ => ExecutableHelp,
            },
        });
        return true;
    }

    private const string ExecutableHelp =
        "select any required grid, then use `.toIntegerExact()`; rounding retains Rational";

    private const string ForallHelp = ExecutableHelp;

    private static string? ClassifyExpr(AstNode node, Context ctx) =>
        Binding.ExpressionTypes.BoundBuiltInBase(node, ctx.ScopeAt(node),
            ctx.TypesAt(node), ctx.BoundTypesAt(node), ctx.Analysis!, ctx.BindersAt(node));

    /// <summary>True when the value-producing path reaches a plain <c>/</c> — a
    /// division whose Rational result becomes the value (not one consumed by a
    /// call, index, or already-decorated <c>rounded</c> form).</summary>
    private static bool ContainsPlainDivision(AstNode node) => node switch
    {
        BinaryExpr { Operator: "/" } => true,
        BinaryExpr { Operator: "+" or "-" or "*" } bin =>
            ContainsPlainDivision(bin.Left) || ContainsPlainDivision(bin.Right),
        UnaryExpr { Operator: "-" } neg => ContainsPlainDivision(neg.Operand),
        _ => false,
    };

}
