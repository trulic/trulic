using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A call denotes the shape the EMITTER gives it, not the return type the author
/// wrote (#602 review round 19).
/// <para>
/// This is the one place in this area where asserting on
/// <c>MatchExpr.SubjectIsBoolean</c> is the right instrument rather than the
/// wrong one. Everywhere else the hazard is a MISSING annotation, and `false`
/// means "not determined", so the assertion cannot tell a correct decline from a
/// failed resolution — those cases are pinned by emit → Roslyn instead. Here the
/// hazard is the opposite and strictly worse: a WRONG `true` on a subject whose
/// emitted type is <c>Result&lt;bool, E&gt;</c> would make
/// <c>ClosingArmIndex</c> fire and <c>LiveArms</c> DROP arms that can still run.
/// Asserting the annotation is not `true` is exactly that claim.
/// </para>
/// <para>
/// It cannot be pinned through the probe corpus: a literal pattern against a
/// <c>Result</c> already fails Roslyn with CS0029 (#642 — literal patterns are
/// never type-checked against the subject), so the classification is identical
/// whether the annotation is right or wrong. The defect is invisible at the only
/// altitude the corpus measures.
/// </para>
/// </summary>
public class CallResultShapeTests
{
    private static MatchExpr SubjectOf(string source, string functionName)
    {
        var module = TrulicParser.Parse(source);
        var rewritten = UfcsRewriter.RewriteModule(module, allModules: [module]);
        var function = rewritten.Declarations
            .OfType<FunctionDecl>()
            .Single(f => f.Name == functionName);
        return Descend(function.Body!).OfType<MatchExpr>().First();
    }

    private static System.Collections.Generic.IEnumerable<AstNode> Descend(AstNode node)
    {
        yield return node;
        foreach (var child in AstWalk.Children(node))
            foreach (var descendant in Descend(child))
                yield return descendant;
    }

    private const string Rejecting = """
        module App

        error ReadError {
          Bad
        }

        pure Read(n: Integer): Boolean
          rejects ReadError
        {
          return n > 0;
        }

        pure Pick(n: Integer): Integer
          rejects ReadError
        {
          return match Read(n) {
            true => 1
            false => 2
            _ => 3
          };
        }
        """;

    private const string Plain = """
        module App

        pure Read(n: Integer): Boolean
        {
          return n > 0;
        }

        pure Pick(n: Integer): Integer
        {
          return match Read(n) {
            true => 1
            false => 2
            _ => 3
          };
        }
        """;

    [Fact]
    public void ARejectingCalleeIsNotBoolean_SoNoArmIsDropped()
    {
        var subject = SubjectOf(Rejecting, "Pick");

        Assert.False(subject.SubjectIsBoolean,
            "A rejecting callee emits Result<bool, E>, so the subject is NOT Boolean. Reporting the "
            + "declared return type here would set the annotation, close the match on the true/false "
            + "pair, and DROP the trailing arm from a switch whose scrutinee is a wrapper — a wrong "
            + "answer, not a build error.");
        // The match IS closed — by the unguarded wildcard at index 2, which
        // closes any subject. The discriminator is WHERE: a wrong Boolean
        // annotation would close it at index 1 on the true/false pair and drop
        // the wildcard, so the live-arm count is what separates the two.
        Assert.Equal(2, MatchArmSubsumption.ClosingArmIndex(subject));
        Assert.Equal(3, MatchArmSubsumption.LiveArms(subject).Count);
    }

    /// <summary>
    /// The anti-vacuity twin. Without it the assertion above would pass on a
    /// resolver that types nothing at all — which is precisely the confusion
    /// this class exists to avoid making.
    /// </summary>
    [Fact]
    public void APlainCalleeIsBoolean_SoTheTrailingArmIsCorrectlyDropped()
    {
        var subject = SubjectOf(Plain, "Pick");

        Assert.True(subject.SubjectIsBoolean,
            "A non-rejecting Boolean callee emits `bool`, so the subject IS Boolean — if this is "
            + "false the resolver has stopped typing calls entirely and the test above proves nothing.");
        Assert.Equal(1, MatchArmSubsumption.ClosingArmIndex(subject));
        Assert.Equal(2, MatchArmSubsumption.LiveArms(subject).Count);
    }
}
