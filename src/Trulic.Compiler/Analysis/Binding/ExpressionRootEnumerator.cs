using System;
using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>An expression tree a module's declarations carry, paired with the
/// value scope visible at its top.</summary>
internal readonly record struct ExpressionRoot(
    AstNode Node,
    IReadOnlyDictionary<string, string> Scope,
    IReadOnlyDictionary<string, TypeRef>? Types = null);

/// <summary>Which tier discharges a claim. A <c>proof</c> is encoded for the
/// SMT solver; a <c>conjecture</c> is EVALUATED over sampled inputs by
/// <c>ConjectureSampler</c>'s interpreter. The two accept different programs
/// and fail differently, so a consumer that explains the tier to an author
/// must not treat them as one.</summary>
internal enum ClaimKind
{
    Proof,
    Conjecture,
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
///   <item>the specification blocks — <c>verify</c>, <c>proof</c>,
///   <c>conjecture</c>;</item>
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
/// <c>true</c> one — no Trulic diagnostic, no C# diagnostic. <c>proof</c> and
/// <c>conjecture</c> rows take a different back end (SMT discharge and
/// interpreted sampling, neither through <c>ExpressionEmitter</c>) but bind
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

    public static IEnumerable<ExpressionRoot> Enumerate(ModuleDecl module)
    {
        foreach (var root in CodeRootEnumerator.Enumerate(module))
            yield return new ExpressionRoot(root.Node, root.Scope, root.Types);

        foreach (var root in NonExecutableRoots(module, valueReferencesOnly: false, includeClaims: true))
            yield return root;
    }

    /// <summary>
    /// Every root an EMITTER lowers: the executable code roots, plus the
    /// <c>verify</c> rows, <c>example</c> values and <c>@Tag(…)</c> arguments
    /// that reach <c>ExpressionEmitter</c>. A rule that exists to REPLACE a
    /// Roslyn error needs exactly this set (#600): it must see what the host
    /// compiler will see, and no more.
    /// <para>
    /// <c>proof</c> and <c>conjecture</c> rows are the one thing withheld
    /// against <see cref="Enumerate"/>. No emitter lowers them — a proof is
    /// encoded for the solver and a conjecture is interpreted by
    /// <c>ConjectureSampler</c> — so there is no host diagnostic to replace,
    /// and refusing one would spend an error on text the output does not
    /// contain.
    /// </para>
    /// </summary>
    public static IEnumerable<ExpressionRoot> EmittedRoots(ModuleDecl module)
    {
        foreach (var root in CodeRootEnumerator.Enumerate(module))
            yield return new ExpressionRoot(root.Node, root.Scope, root.Types);

        foreach (var root in NonExecutableRoots(module, valueReferencesOnly: false, includeClaims: false))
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
        NonExecutableRoots(module, valueReferencesOnly: true, includeClaims: false);

    /// <summary>
    /// The <c>proof</c> and <c>conjecture</c> rows, restricted to value-reference
    /// positions like <see cref="EmittedNonExecutableValueRoots"/>, and each in
    /// the scope its own tier discharges it in. Separate from the emitted roots
    /// because no emitter lowers a claim: a consumer whose rule replaces a host
    /// diagnostic has nothing to replace here, so it reads only what a claim's
    /// QUALIFIED heads still have to resolve (#636).
    /// </summary>
    public static IEnumerable<ExpressionRoot> ClaimValueRoots(ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
            if (decl is FunctionDecl fn)
                foreach (var (root, _) in ClaimRootsOf(fn, valueReferencesOnly: true))
                    yield return root;
    }

    /// <summary>
    /// The CLAIM roots only, each tagged with the tier that discharges it — a
    /// <c>proof</c> block's <c>where</c> filter and rows, then a
    /// <c>conjecture</c>'s. These are the expressions no emitter lowers, and
    /// the two kinds are NOT one surface: <c>ProofConjectureDispatcher</c>
    /// sends a proof to the SMT encoder and a conjecture to
    /// <c>ConjectureSampler</c>, so what is true of one is false of the other.
    /// A consumer whose ADVICE differs by tier reads the split from here rather
    /// than deciding per node kind — and so does the SCOPE each root carries,
    /// which is the one its own tier discharges in
    /// (see <see cref="QuantifiedRoots"/>).
    /// <para>
    /// This does not re-enumerate the claim blocks:
    /// <see cref="ClaimRootsOf"/> is the ONE list of them, and
    /// <see cref="SpecificationRoots"/> folds the same list into
    /// <see cref="Enumerate"/>. A second hand-list here would have let a future
    /// claim-block owner reach <c>Enumerate</c> while missing this, and silently
    /// take the executable tier's answer.
    /// </para>
    /// </summary>
    public static IEnumerable<(ExpressionRoot Root, ClaimKind Kind)> ClaimRoots(ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
            if (decl is FunctionDecl fn)
                foreach (var tagged in ClaimRootsOf(fn, valueReferencesOnly: false))
                    yield return tagged;
    }

    /// <summary>Every claim block a function carries, each root tagged with the
    /// tier that discharges it. The single list of claim-block owners.</summary>
    private static IEnumerable<(ExpressionRoot Root, ClaimKind Kind)> ClaimRootsOf(
        FunctionDecl fn, bool valueReferencesOnly)
    {
        foreach (var proof in fn.ProofBlocks)
            foreach (var root in QuantifiedRoots(
                proof.Bindings, proof.Where, proof.Assertions, fn, ClaimKind.Proof, valueReferencesOnly))
                yield return (root, ClaimKind.Proof);
        foreach (var conjecture in fn.ConjectureBlocks)
            foreach (var root in QuantifiedRoots(
                conjecture.Bindings, conjecture.Where, conjecture.Assertions, fn,
                ClaimKind.Conjecture, valueReferencesOnly))
                yield return (root, ClaimKind.Conjecture);
    }

    private static IEnumerable<ExpressionRoot> NonExecutableRoots(
        ModuleDecl module, bool valueReferencesOnly, bool includeClaims)
    {
        foreach (var decl in module.Declarations)
        {
            foreach (var root in SpecificationRoots(decl, valueReferencesOnly, includeClaims))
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
    public static IEnumerable<ExpressionRoot> RootsOf(VerifyAssertion assertion) =>
        AssertionRoots(new[] { assertion }, EmptyScope, valueReferencesOnly: false);

    /// <summary>
    /// The specification blocks a declaration carries. Every declaration kind
    /// that can hold one has a case; the set is pinned by
    /// <c>BindingWalkConvergenceTests</c>, so a new specification-block owner
    /// cannot ship without either a case here or an explicit allow-list reason.
    /// </summary>
    private static IEnumerable<ExpressionRoot> SpecificationRoots(
        AstNode decl, bool valueReferencesOnly, bool includeClaims)
    {
        switch (decl)
        {
            case FunctionDecl fn:
                foreach (var block in fn.VerifyBlocks)
                    foreach (var root in AssertionRoots(block.Assertions, EmptyScope, valueReferencesOnly))
                        yield return root;
                if (includeClaims)
                    foreach (var (root, _) in ClaimRootsOf(fn, valueReferencesOnly))
                        yield return root;
                break;

            case ShapeDecl shape:
                foreach (var root in TransitionVerifyRoots(shape.Transitions, valueReferencesOnly))
                    yield return root;
                break;

            case EntityDecl entity:
                foreach (var root in TransitionVerifyRoots(entity.Transitions, valueReferencesOnly))
                    yield return root;
                break;

            case ProjectionDecl projection:
                foreach (var block in projection.VerifyBlocks)
                    foreach (var root in AssertionRoots(block.Assertions, EmptyScope, valueReferencesOnly))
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

    private static IEnumerable<ExpressionRoot> TagRoots(IReadOnlyList<TagApplication> tags)
    {
        foreach (var tag in tags)
            foreach (var arg in tag.Args)
                yield return new ExpressionRoot(arg.Value, EmptyScope);
    }

    private static IEnumerable<ExpressionRoot> TransitionVerifyRoots(
        TransitionsBlock? transitions, bool valueReferencesOnly)
    {
        if (transitions is null) yield break;
        foreach (var block in transitions.VerifyBlocks)
            foreach (var root in AssertionRoots(block.Assertions, EmptyScope, valueReferencesOnly))
                yield return root;
    }

    /// <summary>
    /// The value scope a claim block's <c>where</c> filter and assertion rows
    /// are written in — <b>the scope the claim's own tier discharges it in</b>,
    /// which is not one scope for the two tiers.
    /// <para>
    /// A <c>proof</c> is encoded for the solver, and
    /// <c>SmtEncoder.DischargeInternal</c> introduces each binding first, then
    /// every parameter the bindings did not already claim. So a proof may
    /// reference a parameter it never quantified, and a binding that names a
    /// parameter SHADOWS it — the order here is the encoder's.
    /// <c>probes/839-a-claim-references-an-unquantified-parameter</c> and
    /// <c>probes/839-a-forall-binding-shadows-its-parameter</c> pin both
    /// directions.
    /// </para>
    /// <para>
    /// A <c>conjecture</c> is SAMPLED, and <c>ConjectureSampler</c> draws its
    /// runtime assignment from <c>conjecture.Bindings</c> alone — §6.10's
    /// "within each binding's domain". An enclosing parameter the claim never
    /// quantified has no domain to draw from and evaluates as
    /// <c>unbound `s`</c>, so seeding one here would type a name the tier
    /// cannot bind. The parameter list is therefore read for INHERITANCE only.
    /// <c>ClaimScopeTierAgreementTests</c> (verification tests) derives both
    /// sides and fails if either tier moves;
    /// <c>probes/839-a-conjecture-references-an-unquantified-parameter</c>
    /// records the decline.
    /// </para>
    /// <para>
    /// An untyped binding INHERITS the same-named parameter's type — read off
    /// the parameter list, exactly as <c>SmtEncoder.ResolveBindingType</c> and
    /// the sampler's own <c>b.Type ?? enclosingFunction.Params…</c> both do, so
    /// a preceding binding of the same name cannot stand in for it.
    /// <c>probes/839-untyped-forall-binding-inherits-its-type</c> pins it.
    /// </para>
    /// <para>
    /// The empty string remains for a binding that inherits nothing — no
    /// same-named parameter — because a consumer asking WHICH NAMES ARE BOUND
    /// must still see the name. It means "bound, and genuinely untypeable".
    /// </para>
    /// </summary>
    private static IEnumerable<ExpressionRoot> QuantifiedRoots(
        IReadOnlyList<ForallBinding> bindings, AstNode? where, IReadOnlyList<VerifyAssertion> assertions,
        FunctionDecl owner, ClaimKind kind, bool valueReferencesOnly)
    {
        var (scope, types) = ClaimScope(bindings, owner, kind);

        if (where is not null)
            yield return new ExpressionRoot(where, scope, types);
        foreach (var root in AssertionRoots(assertions, scope, valueReferencesOnly, types))
            yield return root;
    }

    /// <summary>
    /// The names a claim block binds, and their declared types. The ONE answer
    /// to "what is in scope inside this claim", so a consumer that reasons over
    /// a row cannot see a different set from the one the walk itself uses.
    /// <para>
    /// A <c>proof</c> sees the function's parameters whether or not its
    /// <c>forall</c> quantifies them; a <c>conjecture</c> is EVALUATED over
    /// sampled inputs, so it sees only what it quantifies. A binding with no
    /// written type takes the type of the parameter it names, and one that
    /// names none is BOUND but not typed — an empty string, which
    /// <see cref="ExpressionTypes.ResolveDeclaredType"/> reads as "not a type
    /// name" rather than as a type.
    /// </para>
    /// </summary>
    internal static (Dictionary<string, string> Scope, Dictionary<string, TypeRef> Types) ClaimScope(
        IReadOnlyList<ForallBinding> bindings, FunctionDecl owner, ClaimKind kind)
    {
        var scope = new Dictionary<string, string>(StringComparer.Ordinal);
        var types = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
        if (kind == ClaimKind.Proof)
        {
            foreach (var param in owner.Params)
            {
                scope[param.Name] = param.Type.Name;
                types[param.Name] = param.Type;
            }
        }
        foreach (var binding in bindings)
        {
            var declaredType = binding.Type ?? ParameterTypeRef(owner, binding.Name);
            var declared = declaredType?.Name;
            scope[binding.Name] = declared ?? "";
            if (declaredType is not null) types[binding.Name] = declaredType;
            else types.Remove(binding.Name);
        }
        return (scope, types);
    }

    private static TypeRef? ParameterTypeRef(FunctionDecl owner, string name)
    {
        foreach (var param in owner.Params)
            if (string.Equals(param.Name, name, StringComparison.Ordinal))
                return param.Type;
        return null;
    }

    /// <summary>
    /// Every expression a verify-shaped row carries: the subject inputs, and
    /// each form the expectation can take (<c>== value</c>, <c>rejects e</c>,
    /// <c>emits [...]</c>, an <c>is { … }</c> pattern's field paths and
    /// predicates, and the tag applications of <c>is value tagged [@Tag(…)]</c>).
    /// A row introduces no names of its own beyond what its enclosing block
    /// supplies.
    /// <para>
    /// <paramref name="valueReferencesOnly"/> withholds the one expression a row
    /// carries that is not a value reference — its <c>rejects</c> form; see
    /// <see cref="EmittedNonExecutableValueRoots"/>. It is <c>false</c> for the
    /// bound-names walk, which wants every expression a row carries. An
    /// <c>is { … }</c> pattern's field PATH needs no such treatment: it is
    /// stored as <see cref="FieldAssignment.Path"/>, a list of names rather than
    /// an expression, so no traversal can mistake it for one — while the
    /// assignment's VALUE is an ordinary expression and must be walked.
    /// </para>
    /// </summary>
    private static IEnumerable<ExpressionRoot> AssertionRoots(
        IReadOnlyList<VerifyAssertion> assertions, IReadOnlyDictionary<string, string> scope,
        bool valueReferencesOnly, IReadOnlyDictionary<string, TypeRef>? types = null)
    {
        foreach (var assertion in assertions)
        {
            foreach (var input in assertion.Inputs)
                yield return new ExpressionRoot(input, scope, types);

            var expected = assertion.Expected;
            if (expected.EqualityValue is not null)
                yield return new ExpressionRoot(expected.EqualityValue, scope, types);
            if (expected.RejectsValue is not null && !valueReferencesOnly)
                yield return new ExpressionRoot(expected.RejectsValue, scope, types);
            if (expected.EmitsValues is not null)
                foreach (var emitted in expected.EmitsValues)
                    yield return new ExpressionRoot(emitted, scope, types);
            if (expected.PatternItems is not null)
            {
                foreach (var item in expected.PatternItems)
                {
                    if (item.Field is not null)
                        yield return new ExpressionRoot(item.Field, scope, types);
                    if (item.Predicate is not null)
                        yield return new ExpressionRoot(item.Predicate, scope, types);
                }
            }
            // `is value tagged [@Tag(Field: expr)]`. No emitter lowers a tag
            // expectation today — the taint analyzer reads it and the formatter
            // renders it back to Trulic — but it is the one tag position the
            // enumeration would otherwise miss, and the cost of carrying it is
            // one more name in an over-approximate set.
            if (expected.TaggedWith is not null)
                foreach (var root in TagRoots(expected.TaggedWith))
                    yield return root;
        }
    }
}
