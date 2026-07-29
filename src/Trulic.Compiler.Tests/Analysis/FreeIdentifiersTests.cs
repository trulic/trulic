using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// <see cref="FreeIdentifiers.ReferencesNameOutside"/> — the query a consumer
/// asks when its answer depends on a value NOT having been narrowed. It is a
/// safety predicate: a consumer refuses when it says true, so a missed
/// reference is an UNDER-refusal, the unsafe direction.
///
/// <para>The head of a qualified path (<c>order</c> in <c>order.Amount</c>)
/// counts as a reference. That branch had no direct coverage — a mutant
/// deleting it survived all 987 verification tests, because the only consumer
/// so far asks about integer/decimal subjects, which are rarely the head of a
/// dotted path. #601's original bug survived for exactly this reason: nothing
/// pinned the predicate itself, only its callers' happy paths.</para>
/// </summary>
public class FreeIdentifiersTests
{
    /// <summary>The `match` inside the body of the single parsed function.</summary>
    private static (AstNode Root, MatchExpr Match) ParseBody(string source)
    {
        var module = TrulicParser.Parse(source);
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        var match = FindMatch(fn.Body!);
        Assert.NotNull(match);
        return (fn.Body!, match!);
    }

    private static MatchExpr? FindMatch(AstNode node)
    {
        if (node is MatchExpr m) return m;
        foreach (var child in AstWalk.Children(node))
        {
            var found = FindMatch(child);
            if (found is not null) return found;
        }
        return null;
    }

    /// <summary>
    /// The condition of the single shape <c>check</c> in the parsed module.
    /// A shape check is where the parser actually produces a
    /// <see cref="QualifiedIdentifierExpr"/>: the atom parser folds a bare
    /// <c>head.member</c> chain into one, while the same text inside a function
    /// body (<c>let a = order.Amount;</c>) parses as a
    /// <see cref="MemberAccessExpr"/> over an <see cref="IdentifierExpr"/> —
    /// which is why a fixture written there pins the IDENTIFIER case and leaves
    /// this one open. Measured, after a first attempt did exactly that.
    /// </summary>
    private static AstNode ParseShapeCheck(string source)
    {
        var module = TrulicParser.Parse(source);
        var shape = module.Declarations.OfType<ShapeDecl>().Single(s => s.Checks.Count > 0);
        return shape.Checks.Single().Condition;
    }

    private const string QualifiedSource = @"
module Test.Free

shape Inner { Rate: Integer }

shape Outer {
  Inner: Inner
  check Inner.Rate > 0 rejects Bad(""x"")
}
";

    [Fact]
    public void QualifiedPathHead_CountsAsAReferenceOutsideTheExcludedSubtree()
    {
        // `Inner.Rate` is a QualifiedIdentifierExpr; its HEAD is `Inner`.
        // AstWalk gives that node no children, so deleting the case makes the
        // whole path invisible — "nothing else mentions the subject", the
        // UNDER-refusal direction.
        var condition = ParseShapeCheck(QualifiedSource);
        var excluded = ((BinaryExpr)condition).Right;   // the literal `0`

        Assert.True(FreeIdentifiers.ReferencesNameOutside(condition, excluded, "Inner"));
    }

    [Fact]
    public void QualifiedPathHead_InsideTheExcludedSubtree_DoesNotCount()
    {
        // The control: the same head, but the qualified path IS the excluded
        // subtree. Without this, the test above would also pass for a mutant
        // that ignored `excluded` entirely and answered like `ReferencesName`.
        var condition = ParseShapeCheck(QualifiedSource);
        var excluded = ((BinaryExpr)condition).Left;    // `Inner.Rate` itself

        Assert.False(FreeIdentifiers.ReferencesNameOutside(condition, excluded, "Inner"));
    }

    [Fact]
    public void BareIdentifier_OutsideTheExcludedSubtree_CountsAsAReference()
    {
        var (root, match) = ParseBody(@"
module Test.Free

pure F(xs: List<Integer>, n: Integer): List<Integer> {
  if (n <= 5) { return xs; }
  return xs.filter(q => match n {
    _ when n > 3 => true,
  });
}
");
        Assert.True(FreeIdentifiers.ReferencesNameOutside(root, match, "n"));
    }

    [Fact]
    public void NameMentionedOnlyInsideTheExcludedSubtree_DoesNotCount()
    {
        // The property the whole refusal rule rests on: a subject nothing else
        // in the root mentions cannot have been narrowed by the root, so the
        // consumer may still answer. If this ever flips, every obligation in
        // the family refuses and it does no work at all.
        var (root, match) = ParseBody(@"
module Test.Free

pure F(ns: List<Integer>, n: Integer): List<Integer> {
  let unrelated = ns.length;
  return ns.filter(x => match n {
    _ when n > 0 => true,
    _ when n < 0 => false,
  });
}
");
        Assert.False(FreeIdentifiers.ReferencesNameOutside(root, match, "n"));
        // ...while a name the rest of the root DOES mention is still seen.
        Assert.True(FreeIdentifiers.ReferencesNameOutside(root, match, "ns"));
    }
}
