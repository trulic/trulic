using System;
using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>An expression tree a module's declarations carry, paired with the
/// value scope visible at its top.</summary>
internal readonly record struct ExpressionRoot(
    AstNode Node,
    IReadOnlyDictionary<string, string> Scope);

/// <summary>
/// EVERY expression tree a module carries — a strictly wider set than
/// <see cref="CodeRootEnumerator"/>'s, and the two differ on purpose.
/// <para>
/// <see cref="CodeRootEnumerator"/> answers <b>"what does verification generate
/// obligations for"</b>, so it stops at executable code: a specification block
/// is a claim ABOUT that code, not part of it. This enumerator answers
/// <b>"what expressions does this module contain at all"</b>, and adds the
/// specification blocks — <c>verify</c>, <c>proof</c>, <c>conjecture</c> —
/// on top.
/// </para>
/// <para>
/// The distinction is load-bearing, not cosmetic. <c>ManifestEmitter</c> lowers
/// every <c>verify</c> row to real C# through the same <c>ExpressionEmitter</c>
/// as a function body, so an emit-time consumer reading VC roots sees a
/// systematically incomplete picture. That was the #616 review's blocking
/// defect: a <c>match</c> arm binder inside a verify input was invisible to
/// <see cref="BoundNames"/>, the emitter mistook the binder for an import
/// qualifier, and the mangled row turned a false claim into a passing one — no
/// Trulic diagnostic, no C# diagnostic. <c>proof</c> and <c>conjecture</c> rows
/// take a different back end (SMT discharge and interpreted sampling, neither
/// through <c>ExpressionEmitter</c>) but bind names in the same module and are
/// included for the same reason: for the one consumer, a missed binder is a
/// silent mis-binding while a spurious one only declines an optimisation.
/// </para>
/// <para>
/// Executable roots are DELEGATED to <see cref="CodeRootEnumerator"/> rather
/// than re-derived, so the two can never drift on the part they share; only the
/// specification-block roots are added here.
/// </para>
/// </summary>
internal static class ExpressionRootEnumerator
{
    private static readonly IReadOnlyDictionary<string, string> EmptyScope =
        new Dictionary<string, string>(0, StringComparer.Ordinal);

    public static IEnumerable<ExpressionRoot> Enumerate(ModuleDecl module)
    {
        foreach (var root in CodeRootEnumerator.Enumerate(module))
            yield return new ExpressionRoot(root.Node, root.Scope);

        foreach (var decl in module.Declarations)
            foreach (var root in SpecificationRoots(decl))
                yield return root;
    }

    /// <summary>
    /// The specification blocks a declaration carries. Every declaration kind
    /// that can hold one has a case; the set is pinned by
    /// <c>SpecificationRootConvergenceTests</c>, so a new specification-block
    /// owner cannot ship without either a case here or an explicit allow-list
    /// reason.
    /// </summary>
    private static IEnumerable<ExpressionRoot> SpecificationRoots(AstNode decl)
    {
        switch (decl)
        {
            case FunctionDecl fn:
                foreach (var block in fn.VerifyBlocks)
                    foreach (var root in AssertionRoots(block.Assertions, EmptyScope))
                        yield return root;
                foreach (var proof in fn.ProofBlocks)
                    foreach (var root in QuantifiedRoots(proof.Bindings, proof.Where, proof.Assertions))
                        yield return root;
                foreach (var conjecture in fn.ConjectureBlocks)
                    foreach (var root in QuantifiedRoots(
                        conjecture.Bindings, conjecture.Where, conjecture.Assertions))
                        yield return root;
                break;

            case ShapeDecl shape:
                foreach (var root in TransitionVerifyRoots(shape.Transitions))
                    yield return root;
                break;

            case EntityDecl entity:
                foreach (var root in TransitionVerifyRoots(entity.Transitions))
                    yield return root;
                break;

            case ProjectionDecl projection:
                foreach (var block in projection.VerifyBlocks)
                    foreach (var root in AssertionRoots(block.Assertions, EmptyScope))
                        yield return root;
                break;
        }
    }

    private static IEnumerable<ExpressionRoot> TransitionVerifyRoots(TransitionsBlock? transitions)
    {
        if (transitions is null) yield break;
        foreach (var block in transitions.VerifyBlocks)
            foreach (var root in AssertionRoots(block.Assertions, EmptyScope))
                yield return root;
    }

    /// <summary>A <c>forall</c> quantifier's bindings are in scope across the
    /// block's <c>where</c> filter and every assertion row. An untyped binding
    /// inherits the enclosing function's same-named parameter; it is recorded
    /// with an empty declared type rather than dropped, because a consumer
    /// asking WHICH NAMES ARE BOUND must still see it.</summary>
    private static IEnumerable<ExpressionRoot> QuantifiedRoots(
        IReadOnlyList<ForallBinding> bindings, AstNode? where, IReadOnlyList<VerifyAssertion> assertions)
    {
        var scope = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var binding in bindings)
            scope[binding.Name] = binding.Type?.Name ?? "";

        if (where is not null)
            yield return new ExpressionRoot(where, scope);
        foreach (var root in AssertionRoots(assertions, scope))
            yield return root;
    }

    /// <summary>
    /// Every expression a verify-shaped row carries: the subject inputs, and
    /// each form the expectation can take (<c>== value</c>, <c>rejects e</c>,
    /// <c>emits [...]</c>, and an <c>is { … }</c> pattern's field paths and
    /// predicates). A row introduces no names of its own beyond what its
    /// enclosing block supplies.
    /// </summary>
    private static IEnumerable<ExpressionRoot> AssertionRoots(
        IReadOnlyList<VerifyAssertion> assertions, IReadOnlyDictionary<string, string> scope)
    {
        foreach (var assertion in assertions)
        {
            foreach (var input in assertion.Inputs)
                yield return new ExpressionRoot(input, scope);

            var expected = assertion.Expected;
            if (expected.EqualityValue is not null)
                yield return new ExpressionRoot(expected.EqualityValue, scope);
            if (expected.RejectsValue is not null)
                yield return new ExpressionRoot(expected.RejectsValue, scope);
            if (expected.EmitsValues is not null)
                foreach (var emitted in expected.EmitsValues)
                    yield return new ExpressionRoot(emitted, scope);
            if (expected.PatternItems is not null)
            {
                foreach (var item in expected.PatternItems)
                {
                    if (item.Field is not null)
                        yield return new ExpressionRoot(item.Field, scope);
                    if (item.Predicate is not null)
                        yield return new ExpressionRoot(item.Predicate, scope);
                }
            }
        }
    }
}
