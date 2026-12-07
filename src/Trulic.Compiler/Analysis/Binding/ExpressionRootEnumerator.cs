using System;
using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>An expression tree a module's declarations carry, paired with the
/// value scope visible at its top.</summary>
internal readonly record struct ExpressionRoot(
    AstNode Node,
    IReadOnlyDictionary<string, string> Scope,
    IReadOnlyDictionary<string, TypeRef>? Types = null,
    TypeRef? PredicateSubject = null)
{
    /// <summary>A verify row's expectation: the emitted row guards each alias
    /// conversion in it and reports the row <c>Failed</c> where one refuses,
    /// so nothing in it lands (#751).</summary>
    public bool Expectation { get; init; }

    /// <summary>An input of a verify row that expects a rejection: the row
    /// states that the boundary refuses it, so a value its alias refuses is
    /// the row's point, not a sure failure (#751).</summary>
    public bool RejectsRowInput { get; init; }

    /// <summary>The root's own node names a form rather than calling one: a
    /// <c>rejects</c> row's member (<c>F.Big(…)</c>) or a transition row's head,
    /// which the parser synthesizes from the entry name. Only its arguments are
    /// evaluated.</summary>
    public bool PayloadOnly { get; init; }

    /// <summary>The names at a transition's root that read a field of the
    /// record it runs on (<see cref="CodeRoot.HostFields"/>), which the typed
    /// table records as fields, not parameters.</summary>
    public HashSet<string>? HostFields { get; init; }
}

/// <summary>
/// Which non-executable positions a caller takes. Each flag WITHHOLDS
/// something for a stated reason, so a caller reads what it gives up rather
/// than inferring it from the name of a boolean.
/// </summary>
[System.Flags]
internal enum RootFilter
{
    /// <summary>Every expression a declaration carries.</summary>
    None = 0,

    /// <summary>Withhold the one expression a row carries that is not a value
    /// reference — its <c>rejects</c> form, whose head names an error FORM that
    /// Trulic allows undeclared. See
    /// <see cref="ExpressionRootEnumerator.EmittedNonExecutableValueRoots"/>.</summary>
    ValueReferencesOnly = 1,

    /// <summary>Withhold what no emitter lowers — the <c>verify … forall</c>
    /// rows, and the <c>is … tagged [@Tag(…)]</c>
    /// expectation. See <see cref="ExpressionRootEnumerator.EmittedRoots"/>.</summary>
    Emitted = 2,
}

/// <summary>
/// EVERY expression tree a module carries — a strictly wider set than
/// <see cref="CodeRootEnumerator"/>'s, and the two differ on purpose.
/// <para>
/// <see cref="CodeRootEnumerator"/> answers <b>"what does verification generate
/// obligations for"</b>, so it stops at executable code: a specification block
/// is a claim ABOUT that code, an <c>example</c> is a fixture, and a tag
/// argument is metadata — none of them are part of it. This enumerator answers
/// <b>"what expressions does this module contain at all"</b>, and adds, on top
/// of the executable roots:
/// <list type="bullet">
///   <item>the specification blocks — <c>verify</c>, with or without
///   <c>forall</c>;</item>
///   <item><c>example</c> assignment values, on shapes and entities;</item>
///   <item><c>@Tag(…)</c> argument values, at the positions an emitter lowers
///   them.</item>
/// </list>
/// </para>
/// <para>
/// The distinction is load-bearing, not cosmetic. The emitters lower all three
/// of those additions to real C# through the same <c>ExpressionEmitter</c> as a
/// function body — <c>ManifestEmitter</c> for a <c>verify</c> row,
/// <c>ShapeEmitter</c>/<c>EntityEmitter</c> for an <c>example</c> value,
/// <c>CommonEmitter</c> for a tag argument — so an emit-time consumer reading
/// only VC roots sees a systematically incomplete picture: a <c>match</c> arm
/// binder inside a verify input or an example value that is invisible to
/// <see cref="BoundNames"/> is mistaken by the emitter for an import
/// qualifier, and the mangled expression turns a <c>false</c> example into a
/// <c>true</c> one — no Trulic diagnostic, no C# diagnostic. <c>forall</c>
/// rows take a different back end (SMT discharge and interpreted sampling,
/// neither through <c>ExpressionEmitter</c>) but bind
/// names in the same module and are included for the same reason: for the one
/// consumer, a missed binder is a silent mis-binding while a spurious one only
/// declines an optimisation.
/// </para>
/// <para>
/// Executable roots are DELEGATED to <see cref="CodeRootEnumerator"/> rather
/// than re-derived, so the two can never drift on the part they share; only the
/// non-executable roots are added here. That this list stays COMPLETE is not
/// left to review: <c>BindingWalkConvergenceTests.EveryAstEdgeAnEmitterLowers_</c>
/// <c>IsReachableFromTheBinderRoots</c> DERIVES the set of AST edges the
/// emitters lower through — call graph backwards from
/// <c>ExpressionEmitter</c>'s lowering entry points, forwards through the
/// AST-returning helpers those methods delegate to, read out of their IL — and
/// fails when one of them is reachable from neither this enumerator nor the
/// interior walkers. Do not add a position here without checking that the
/// gate would have caught its omission.
/// </para>
/// </summary>
internal static class ExpressionRootEnumerator
{
    private static readonly IReadOnlyDictionary<string, string> EmptyScope =
        new Dictionary<string, string>(0, StringComparer.Ordinal);

    /// <summary>Every root of <paramref name="module"/>; a transition
    /// pattern's binders are typed over <paramref name="modules"/>, the set
    /// its analysis was built over, as <see cref="CodeRootEnumerator"/> reads it.</summary>
    public static IEnumerable<ExpressionRoot> Enumerate(ModuleDecl module, IReadOnlyList<ModuleDecl>? modules = null) =>
        Roots(module, RootFilter.None, modules);

    /// <summary>Expression roots of the source tree, before transition decoration
    /// copies a clause onto arrows or discards a refused clause.</summary>
    internal static IEnumerable<AstNode> WrittenNodes(ModuleDecl module)
    {
        foreach (var root in Enumerate(module))
            yield return root.Node;
        foreach (var declaration in module.Declarations)
            if (TransitionOwnership.BlockOf(declaration) is { } block)
                foreach (var entry in block.Entries)
                    if (entry.Clauses is { } clauses)
                        foreach (var node in ArrowNodes(clauses))
                            yield return node;
    }

    internal static IEnumerable<AstNode> ArrowNodes(TransitionArrow arrow)
    {
        if (arrow.Guard is { } guard) yield return guard;
        if (arrow.TargetVariant is { } target) yield return target;
        foreach (var check in arrow.Checks)
        {
            yield return check.Condition;
            yield return check.RejectsExpr;
        }
        foreach (var update in arrow.WithUpdates)
            yield return update.Value;
    }

    /// <summary>
    /// Every root an EMITTER lowers: the executable code roots, plus the
    /// <c>verify</c> rows, <c>example</c> values and <c>@Tag(…)</c> arguments
    /// that reach <c>ExpressionEmitter</c>. A rule that exists to REPLACE a
    /// Roslyn error needs exactly this set (#600): it must see what the host
    /// compiler will see, and no more.
    /// <para>
    /// Two things are withheld against <see cref="Enumerate"/>, and
    /// <see cref="RootFilter.Emitted"/> states each: a <c>forall</c> row, which
    /// the solver or the sampler discharges, and an
    /// <c>is … tagged [@Tag(…)]</c> expectation, which no emitter lowers either.
    /// Refusing one would spend an error on text the output does not contain.
    /// </para>
    /// <para>
    /// Which rules read this set, and which lowered positions a grid crosses,
    /// are recorded in <c>EmissionBoundaryMatchGridTests</c> rather than counted
    /// here.
    /// </para>
    /// </summary>
    public static IEnumerable<ExpressionRoot> EmittedRoots(ModuleDecl module, IReadOnlyList<ModuleDecl>? modules = null) =>
        Roots(module, RootFilter.Emitted, modules);

    /// <summary>The <c>verify</c> rows of <paramref name="decl"/> an emitter
    /// lowers, as <see cref="EmittedRoots"/> takes them, one declaration at a
    /// time.</summary>
    internal static IEnumerable<ExpressionRoot> EmittedSpecificationRoots(AstNode decl) =>
        SpecificationRoots(decl, RootFilter.Emitted);

    /// <summary>The <c>example</c> values of <paramref name="decl"/>
    /// (<see cref="ExampleRoots"/>).</summary>
    internal static IEnumerable<ExpressionRoot> ExampleValueRoots(AstNode decl) => ExampleRoots(decl);

    /// <summary>The executable roots, plus the non-executable roots
    /// <paramref name="filter"/> admits. The ONE body behind
    /// <see cref="Enumerate"/> and <see cref="EmittedRoots"/>, so the two can
    /// differ only by that filter.</summary>
    private static IEnumerable<ExpressionRoot> Roots(ModuleDecl module, RootFilter filter, IReadOnlyList<ModuleDecl>? modules)
    {
        foreach (var root in CodeRootEnumerator.Enumerate(module, modules))
            yield return new ExpressionRoot(root.Node, root.Scope, root.Types) { HostFields = root.HostFields };

        foreach (var root in NonExecutableRoots(module, filter))
            yield return root;
    }

    /// <summary>
    /// The non-executable roots an emitter LOWERS — <c>verify</c> rows,
    /// <c>example</c> values, <c>@Tag(…)</c> arguments — restricted to the
    /// positions where a dotted name is a <b>value reference</b>, so a consumer
    /// resolving names against the host compiler
    /// (<c>UndefinedReferenceAnalyzer</c>, #636 for a qualified head, #600 for a
    /// bare name) can reach the lowered positions its own positional walk does
    /// not, without re-deriving where they are. The claim rows are
    /// <see cref="ClaimValueRoots"/>, because no emitter lowers them.
    /// <para>
    /// One position is withheld because a dotted name means something else
    /// there: a row's <c>rejects</c> form names an ERROR FORM, which Trulic
    /// conventionally allows undeclared (<c>rejects InvalidMoney("…")</c>
    /// appears in the repo's own examples, and its qualified spelling lowers to
    /// an error NAME, not to a C# expression).
    /// </para>
    /// <para>
    /// The executable roots are deliberately absent: their scoping rules
    /// (which names a <c>check</c>, a body, or a transition arrow binds) are
    /// the analyzer's own positional walk, and feeding them again here would
    /// double-report.
    /// </para>
    /// </summary>
    public static IEnumerable<ExpressionRoot> EmittedNonExecutableValueRoots(ModuleDecl module) =>
        NonExecutableRoots(module, RootFilter.Emitted | RootFilter.ValueReferencesOnly);

    /// <summary>
    /// The <c>forall</c> rows, restricted to value-reference positions like
    /// <see cref="EmittedNonExecutableValueRoots"/>, each in the claim's scope
    /// (<see cref="ClaimScope"/>). Separate from the emitted roots
    /// because no emitter lowers a claim. Consumers resolve these expressions
    /// against the claim's binding-only scope.
    /// </summary>
    public static IEnumerable<ExpressionRoot> ClaimValueRoots(ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
            foreach (var root in ClaimRootsOf(decl, RootFilter.ValueReferencesOnly))
                yield return root;
    }

    /// <summary>
    /// The CLAIM roots only — each <c>verify … forall</c> block's <c>where</c>
    /// filter and rows. These are the expressions no emitter lowers.
    /// <para>
    /// This does not re-enumerate the claim blocks:
    /// <see cref="ClaimRootsOf"/> is the ONE list of them, and
    /// <see cref="SpecificationRoots"/> folds the same list into
    /// <see cref="Enumerate"/>. A second hand-list here would have let a future
    /// claim-block owner reach <c>Enumerate</c> while missing this.
    /// </para>
    /// </summary>
    public static IEnumerable<ExpressionRoot> ClaimRoots(ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
            foreach (var root in ClaimRootsOf(decl, RootFilter.None))
                yield return root;
    }

    /// <summary>Every claim block a declaration carries: a function's, and a
    /// transitions block's (#744). The single list of claim-block owners.</summary>
    private static IEnumerable<ExpressionRoot> ClaimRootsOf(AstNode decl, RootFilter filter)
    {
        if (decl is FunctionDecl fn)
        {
            foreach (var block in fn.ForallBlocks)
                foreach (var root in QuantifiedRoots(block.Bindings, block.Where, block.Assertions, fn, filter))
                    yield return root;
            yield break;
        }
        var (transitions, host) = decl switch
        {
            ShapeDecl s => (s.Transitions, TypeRef.Simple(s.Name, s.Location)),
            EntityDecl e => (e.Transitions, TypeRef.Simple(e.Name, e.Location)),
            UnionDecl u => (u.Transitions, TypeRef.Simple(u.Name, u.Location)),
            _ => (null, null),
        };
        if (transitions is null || host is null) yield break;
        foreach (var block in transitions.ForallBlocks)
        {
            var (scope, types) = TransitionClaims.Scope(block, transitions, host);
            if (block.Where is not null)
                yield return new ExpressionRoot(block.Where, scope, types);
            foreach (var root in AssertionRoots(
                block.Assertions, scope, filter, transitionRows: true, types, predicateSubject: host))
                yield return root;
        }
    }

    private static IEnumerable<ExpressionRoot> NonExecutableRoots(ModuleDecl module, RootFilter filter)
    {
        foreach (var decl in module.Declarations)
        {
            foreach (var root in SpecificationRoots(decl, filter))
                yield return root;
            foreach (var root in ExampleRoots(decl))
                yield return root;
            foreach (var root in TagArgumentRoots(decl))
                yield return root;
        }
    }

    /// <summary>
    /// The expression roots of ONE verify-shaped row: its subject inputs and
    /// every form its expectation can take. This is the same enumeration
    /// <see cref="Enumerate"/> folds into the module-wide set — exposed
    /// per-assertion so a consumer that needs a single row's expression
    /// closure (the mutation runner's oracle-entanglement filter) reads it
    /// from the owner instead of re-deriving the expectation's shape.
    /// Entanglement is about EVERY expression the row evaluates — a
    /// <c>rejects</c> payload argument can reference the edited symbol just as
    /// an input can — so the value-reference restriction
    /// (<see cref="EmittedNonExecutableValueRoots"/>) does not apply here.
    /// </summary>
    public static IEnumerable<ExpressionRoot> RootsOf(VerifyAssertion assertion) => RootsOf(assertion, transitionRows: false);

    /// <summary>The original roots of a row, with transition ownership explicit
    /// so its synthesized head retains <see cref="ExpressionRoot.PayloadOnly"/>.</summary>
    public static IEnumerable<ExpressionRoot> RootsOf(VerifyAssertion assertion, bool transitionRows) =>
        AssertionRoots(new[] { assertion }, EmptyScope, RootFilter.None, transitionRows);

    /// <summary>
    /// The specification blocks a declaration carries. Every declaration kind
    /// that can hold one has a case; the set is pinned by
    /// <c>BindingWalkConvergenceTests</c>, so a new specification-block owner
    /// cannot ship without either a case here or an explicit allow-list reason.
    /// </summary>
    private static IEnumerable<ExpressionRoot> SpecificationRoots(AstNode decl, RootFilter filter)
    {
        switch (decl)
        {
            case TypeAliasDecl alias:
                foreach (var block in alias.VerifyBlocks)
                    foreach (var root in AssertionRoots(
                        block.Assertions, EmptyScope, filter, transitionRows: false,
                        predicateSubject: TypeRef.Simple(alias.Name, alias.Location)))
                        yield return root;
                break;

            case FunctionDecl fn:
                foreach (var block in fn.VerifyBlocks)
                    foreach (var root in AssertionRoots(
                        block.Assertions, EmptyScope, filter, transitionRows: false,
                        predicateSubject: ExternContracts.GetSuccessType(fn)))
                        yield return root;
                if (!filter.HasFlag(RootFilter.Emitted))
                    foreach (var root in ClaimRootsOf(fn, filter))
                        yield return root;
                break;

            case ShapeDecl shape:
                foreach (var root in TransitionVerifyRoots(
                             shape.Transitions, filter, TypeRef.Simple(shape.Name, shape.Location)))
                    yield return root;
                if (!filter.HasFlag(RootFilter.Emitted))
                    foreach (var root in ClaimRootsOf(shape, filter))
                        yield return root;
                break;

            case EntityDecl entity:
                foreach (var root in TransitionVerifyRoots(
                             entity.Transitions, filter, TypeRef.Simple(entity.Name, entity.Location)))
                    yield return root;
                if (!filter.HasFlag(RootFilter.Emitted))
                    foreach (var root in ClaimRootsOf(entity, filter))
                        yield return root;
                break;

            case UnionDecl union:
                foreach (var root in TransitionVerifyRoots(
                             union.Transitions, filter, TypeRef.Simple(union.Name, union.Location)))
                    yield return root;
                if (!filter.HasFlag(RootFilter.Emitted))
                    foreach (var root in ClaimRootsOf(union, filter))
                        yield return root;
                break;
        }
    }

    /// <summary>
    /// The values of an <c>example</c> block's assignments. Each one parses as
    /// an ARBITRARY expression (<c>ParseExampleBlock</c> reuses the field
    /// assignment production), so an example value can carry a <c>match</c>, a
    /// <c>table</c>, or a lambda — and every binder in it. <c>ShapeEmitter</c>
    /// and <c>EntityEmitter</c> lower each value through
    /// <c>ExpressionEmitter.EmitCoerced</c> into a <c>static readonly</c>
    /// initializer, so a binder here is emitted code by any measure. An example
    /// is evaluated in a static initializer with nothing else in scope, so the
    /// root's scope is empty.
    /// </summary>
    private static IEnumerable<ExpressionRoot> ExampleRoots(AstNode decl)
    {
        var examples = decl switch
        {
            ShapeDecl shape => shape.Examples,
            EntityDecl entity => entity.Examples,
            _ => null,
        };
        if (examples is null) yield break;

        foreach (var example in examples)
            foreach (var assignment in example.Assignments)
                yield return new ExpressionRoot(assignment.Value, EmptyScope);
    }

    /// <summary>
    /// The argument values of every <c>@Tag(…)</c> application at a position an
    /// emitter LOWERS. Tag arguments parse as arbitrary expressions, and
    /// <c>CommonEmitter.EmitFieldTagAttributes</c> / <c>EmitParameterTagAttributes</c>
    /// lower each one through <c>ExpressionEmitter.Emit</c> into a C# attribute
    /// argument. A binder there could only fail loudly today (an attribute
    /// argument must be a constant, so a <c>match</c> does not survive the host
    /// compiler) — but "fails loudly" is a property of the current C# target,
    /// not of the binder, and this consumer's safe direction is to
    /// over-approximate.
    /// <para>
    /// Which positions those are is not a guess: the two tag-attribute emitters
    /// are called only from the shape / entity field emission and the function
    /// / transition / facade parameter emission, which
    /// <c>BindingWalkConvergenceTests.TagAttributes_AreEmittedOnlyForFieldsAndParameters</c>
    /// pins. Tags on a union variant's payload field, a trait field, a tag
    /// declaration's own fields, or a declaration itself reach no emitter, and
    /// are deliberately not enumerated — walking a union's variants here would
    /// re-derive variant structure the #613 owner rule reserves for
    /// <c>VariantDomains</c>, for a position where a binder cannot be lowered
    /// at all.
    /// </para>
    /// </summary>
    private static IEnumerable<ExpressionRoot> TagArgumentRoots(AstNode decl)
    {
        switch (decl)
        {
            case ShapeDecl shape:
                foreach (var root in FieldTagRoots(shape.Fields)) yield return root;
                foreach (var root in TransitionParamTagRoots(shape.Transitions)) yield return root;
                break;

            case EntityDecl entity:
                foreach (var root in FieldTagRoots(entity.Fields)) yield return root;
                foreach (var root in TransitionParamTagRoots(entity.Transitions)) yield return root;
                break;

            case UnionDecl union:
                foreach (var root in TransitionParamTagRoots(union.Transitions)) yield return root;
                break;

            case FunctionDecl fn:
                foreach (var param in fn.Params)
                    foreach (var root in TagRoots(param.Tags))
                        yield return root;
                break;
        }
    }

    private static IEnumerable<ExpressionRoot> FieldTagRoots(IReadOnlyList<FieldDecl> fields)
    {
        foreach (var field in fields)
            foreach (var root in TagRoots(field.Tags))
                yield return root;
    }

    private static IEnumerable<ExpressionRoot> TransitionParamTagRoots(TransitionsBlock? transitions)
    {
        if (transitions is null) yield break;
        foreach (var entry in transitions.Entries)
            foreach (var param in entry.Params)
                foreach (var root in TagRoots(param.Tags))
                    yield return root;
    }

    private static IEnumerable<ExpressionRoot> TagRoots(
        IReadOnlyList<TagApplication> tags,
        IReadOnlyDictionary<string, string>? scope = null,
        IReadOnlyDictionary<string, TypeRef>? types = null)
    {
        foreach (var tag in tags)
            foreach (var arg in tag.Args)
                yield return new ExpressionRoot(arg.Value, scope ?? EmptyScope, types);
    }

    private static IEnumerable<ExpressionRoot> TransitionVerifyRoots(
        TransitionsBlock? transitions, RootFilter filter, TypeRef predicateSubject)
    {
        if (transitions is null) yield break;
        // A whole record is its one state (#744): a row's `from` names none,
        // which TRULIC2006 refuses with its help, and nothing emits it.
        Func<VerifyAssertion, AstNode, bool>? withheld = transitions.WholeRecord
            ? (assertion, input) => ReferenceEquals(input, TransitionFacts.FromStateOf(assertion))
            : null;
        foreach (var block in transitions.VerifyBlocks)
            foreach (var root in AssertionRoots(
                block.Assertions, EmptyScope, filter, transitionRows: true,
                predicateSubject: predicateSubject, withheld: withheld))
                yield return root;
    }

    /// <summary>
    /// The value scope a claim block's <c>where</c> filter and assertion rows
    /// are written in (<see cref="ClaimScope"/>).
    /// </summary>
    private static IEnumerable<ExpressionRoot> QuantifiedRoots(
        IReadOnlyList<ForallBinding> bindings, AstNode? where, IReadOnlyList<VerifyAssertion> assertions,
        FunctionDecl owner, RootFilter filter)
    {
        var (scope, types) = ClaimScope(bindings, owner);

        if (where is not null)
            yield return new ExpressionRoot(where, scope, types);
        foreach (var root in AssertionRoots(
                     assertions, scope, filter, transitionRows: false, types,
                     predicateSubject: ExternContracts.GetSuccessType(owner)))
            yield return root;
    }

    /// <summary>
    /// The names a claim block binds, and their declared types. The ONE answer
    /// to "what is in scope inside this claim", so a consumer that reasons over
    /// a row cannot see a different set from the one the walk itself uses.
    /// <para>
    /// Only the names in the <c>forall</c> list are in scope. A binding that
    /// names a parameter inherits its type unless it writes another one.
    /// </para>
    /// <para>
    /// An untyped binding INHERITS the same-named parameter's type — read off
    /// the parameter list, exactly as <see cref="ForallBindingTypes"/> records
    /// for every consumer, so a preceding binding of the same name cannot stand
    /// in for it.
    /// <c>probes/839-untyped-forall-binding-inherits-its-type</c> pins it. A
    /// binding that names no parameter and writes no type is BOUND but not
    /// typed — an empty string, which
    /// <see cref="ExpressionTypes.TypeNameOf"/> reads as "not a type
    /// name" rather than as a type.
    /// </para>
    /// </summary>
    internal static (Dictionary<string, string> Scope, Dictionary<string, TypeRef> Types) ClaimScope(
        IReadOnlyList<ForallBinding> bindings, FunctionDecl owner)
    {
        var scope = new Dictionary<string, string>(StringComparer.Ordinal);
        var types = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
        foreach (var binding in bindings)
        {
            var declaredType = ForallBindingTypes.BeforeTyping(binding, owner);
            var declared = declaredType?.Name;
            scope[binding.Name] = declared ?? "";
            if (declaredType is not null) types[binding.Name] = declaredType;
            else types.Remove(binding.Name);
        }
        return (scope, types);
    }

    internal static IEnumerable<ExpressionRoot> FunctionClaimValueRoots(
        ForallBlock block, FunctionDecl owner) =>
        QuantifiedRoots(block.Bindings, block.Where, block.Assertions, owner, RootFilter.ValueReferencesOnly);

    internal static IEnumerable<ExpressionRoot> TransitionClaimValueRoots(ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
        {
            if (decl is FunctionDecl) continue;
            foreach (var root in ClaimRootsOf(decl, RootFilter.ValueReferencesOnly))
                yield return root;
        }
    }

    /// <summary>
    /// Every expression a verify-shaped row carries: the subject inputs, and
    /// each form the expectation can take (<c>== value</c>, <c>rejects e</c>,
    /// <c>emits [...]</c>, an <c>is { … }</c> pattern's field paths and
    /// predicates, and the tag applications of <c>is value tagged [@Tag(…)]</c>).
    /// A row introduces no names of its own beyond what its enclosing block
    /// supplies.
    /// <para>
    /// <paramref name="filter"/> withholds two of them, and
    /// <see cref="RootFilter"/> states why for each. An <c>is { … }</c>
    /// pattern's field PATH needs no such treatment: it is stored as
    /// <see cref="FieldAssignment.Path"/>, a list of names rather than an
    /// expression, so no traversal can mistake it for one — while the
    /// assignment's VALUE is an ordinary expression and must be walked.
    /// </para>
    /// <para>
    /// <paramref name="transitionRows"/> says the rows sit in a
    /// <see cref="TransitionsBlock"/>, which is the one fact their shape cannot
    /// carry. A transition row's first input is CALL-SHAPED and is not a call:
    /// <c>ParseTransitionVerifyAssertion</c> synthesizes the head from the
    /// entry name, and <c>ManifestEmitter.EmitTransitionRunBody</c> reads that
    /// name back off the identifier rather than resolving a declaration. So a
    /// consumer asking which names the row REFERENCES takes the head's
    /// ARGUMENTS and leaves the head, which is the split
    /// <c>SiblingCallQualifier.RewriteTransitionRow</c> already makes and the
    /// decline <see cref="VerifyAssertion.TransitionHead"/> requires. The head
    /// is withheld only from the value-reference form: the bound-names walk
    /// wants every node a row carries.
    /// </para>
    /// </summary>
    private static IEnumerable<ExpressionRoot> AssertionRoots(
        IReadOnlyList<VerifyAssertion> assertions, IReadOnlyDictionary<string, string> scope,
        RootFilter filter, bool transitionRows,
        IReadOnlyDictionary<string, TypeRef>? types = null,
        TypeRef? predicateSubject = null,
        Func<VerifyAssertion, AstNode, bool>? withheld = null)
    {
        var valueReferencesOnly = filter.HasFlag(RootFilter.ValueReferencesOnly);
        foreach (var assertion in assertions)
        {
            var synthesizedHead = transitionRows && valueReferencesOnly
                ? assertion.TransitionHead()
                : null;
            var rejectsRow = assertion.Expected.RejectsValue is not null;
            foreach (var input in assertion.Inputs)
            {
                if (synthesizedHead is not null && ReferenceEquals(input, synthesizedHead))
                {
                    foreach (var argument in synthesizedHead.Arguments)
                        yield return new ExpressionRoot(argument, scope, types) { RejectsRowInput = rejectsRow };
                    continue;
                }
                if (withheld?.Invoke(assertion, input) == true)
                    continue;
                yield return new ExpressionRoot(input, scope, types)
                {
                    RejectsRowInput = rejectsRow,
                    PayloadOnly = transitionRows && ReferenceEquals(input, assertion.TransitionHead()),
                };
            }

            var expected = assertion.Expected;
            if (expected.EqualityValue is not null)
                yield return new ExpressionRoot(expected.EqualityValue, scope, types) { Expectation = true };
            if (expected.RejectsValue is not null && !valueReferencesOnly)
                yield return new ExpressionRoot(expected.RejectsValue, scope, types) { Expectation = true, PayloadOnly = true };
            if (expected.EmitsValues is not null)
                foreach (var emitted in expected.EmitsValues)
                    yield return new ExpressionRoot(emitted, scope, types) { Expectation = true };
            if (expected.PatternItems is not null)
            {
                foreach (var item in expected.PatternItems)
                {
                    if (item.Field is not null)
                        yield return new ExpressionRoot(item.Field, scope, types) { Expectation = true };
                    if (item.Predicate is not null)
                        yield return new ExpressionRoot(item.Predicate, scope, types, predicateSubject) { Expectation = true };
                }
            }
            // `is value tagged [@Tag(Field: expr)]`. No emitter lowers a tag
            // expectation — the taint analyzer reads it and the formatter renders
            // it back to Trulic — so it is the one tag position the
            // over-approximate walks would otherwise miss, while an EMITTED
            // consumer must not see it: a rule that replaces a host diagnostic
            // would spend an error on text the output does not contain
            // (`probes/600-non-total-match-in-a-tag-expectation`).
            if (expected.TaggedWith is not null && !filter.HasFlag(RootFilter.Emitted))
                foreach (var root in TagRoots(expected.TaggedWith, scope, types))
                    yield return root;
        }
    }
}
