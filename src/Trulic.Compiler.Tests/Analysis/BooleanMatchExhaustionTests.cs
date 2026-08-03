using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// #602: a Boolean subject covered by unguarded <c>true</c> and <c>false</c>
/// arms EXHAUSTS the emitted C# switch. Three questions have to agree, and this
/// class asserts each of them separately so a regression names its own layer:
/// whether the rewriter typed the subject
/// (<see cref="MatchExpr.SubjectIsBoolean"/>), where the arms close the match
/// (<see cref="MatchArmSubsumption.ClosingArmIndex"/>, which the emitter's
/// dead-arm drop and TRULIC2049 both read), and whether the emitted switch
/// needs the synthesised fallback
/// (<see cref="MatchArmSubsumption.ExhaustsEmittedSwitch"/>).
/// <para>
/// Every fire assertion has a silence twin: the closer must stay quiet on a
/// half-covered domain, on a GUARDED literal (which may fail to fire), and on a
/// subject the compiler could not positively type.
/// </para>
/// </summary>
public class BooleanMatchExhaustionTests
{
    /// <summary>
    /// The FIRST match in a module, as production analyzers and the emitter see
    /// it: after <c>UfcsRewriter</c>, which is where the annotation is written.
    /// Reading the parsed AST instead would assert about a tree no consumer of
    /// this annotation ever holds.
    /// </summary>
    private static MatchExpr RewrittenMatch(string source, string functionName = "F")
    {
        var module = UfcsRewriter.RewriteModule(TrulicParser.Parse(source));
        var function = module.Declarations.OfType<FunctionDecl>()
            .Single(f => string.Equals(f.Name, functionName, StringComparison.Ordinal));
        var found = FindMatches(function.Body!).ToList();
        Assert.NotEmpty(found);
        return found[0];
    }

    private static IEnumerable<MatchExpr> FindMatches(AstNode node)
    {
        if (node is MatchExpr match)
            yield return match;
        foreach (var child in AstWalk.Children(node))
            foreach (var nested in FindMatches(child))
                yield return nested;
    }

    // -----------------------------------------------------------------------
    // The annotation: which subjects the rewriter can positively type
    // -----------------------------------------------------------------------

    [Theory]
    // A declared Boolean parameter — the simplest spelling.
    [InlineData("pure F(n: Boolean): Integer {\n  return match n {\n    true => 1\n    false => 2\n  };\n}", "", true)]
    // Through an alias chain, however deep: the subject is unwrapped to its
    // primitive `.Value` before the literal patterns see it.
    [InlineData("pure F(n: Flag): Integer {\n  return match n {\n    true => 1\n    false => 2\n  };\n}",
        "type Flag: Boolean", true)]
    [InlineData("pure F(n: Deep): Integer {\n  return match n {\n    true => 1\n    false => 2\n  };\n}",
        "type Flag: Boolean\ntype Deep: Flag", true)]
    // A shape field, resolved through the field index.
    [InlineData("pure F(d: Doc): Integer {\n  return match d.Flag {\n    true => 1\n    false => 2\n  };\n}",
        "shape Doc {\n  Flag: Boolean\n}", true)]
    // The Boolean-producing expression forms: a comparison, a connective, a
    // negation, and a literal all denote Boolean by the language's own rules.
    [InlineData("pure F(n: Integer): Integer {\n  return match (n > 0) {\n    true => 1\n    false => 2\n  };\n}", "", true)]
    [InlineData("pure F(a: Boolean, b: Boolean): Integer {\n  return match (a && b) {\n    true => 1\n    false => 2\n  };\n}", "", true)]
    [InlineData("pure F(a: Boolean): Integer {\n  return match (!a) {\n    true => 1\n    false => 2\n  };\n}", "", true)]
    [InlineData("pure F(n: Integer): Integer {\n  return match true {\n    true => 1\n    false => 2\n  };\n}", "", true)]
    // A `let` binding inherits the type of the expression it binds.
    [InlineData("pure F(n: Integer): Integer {\n  let p = n > 0;\n  return match p {\n    true => 1\n    false => 2\n  };\n}", "", true)]
    // A call result, from the callee's declared return type.
    [InlineData("pure F(n: Integer): Integer {\n  return match P(n) {\n    true => 1\n    false => 2\n  };\n}",
        "pure P(n: Integer): Boolean {\n  return n > 0;\n}", true)]
    // NOT Boolean: another primitive, an alias over one, a union, and — the
    // control that matters most — a WRAPPER around Boolean, whose emitted
    // scrutinee no pair of literal patterns exhausts.
    [InlineData("pure F(n: Integer): Integer {\n  return match n {\n    1 => 1\n    _ => 2\n  };\n}", "", false)]
    [InlineData("pure F(n: Cents): Integer {\n  return match n {\n    1 => 1\n    _ => 2\n  };\n}",
        "type Cents: Integer", false)]
    [InlineData("pure F(s: Status): Integer {\n  return match s {\n    Draft => 1\n    _ => 2\n  };\n}",
        "union Status {\n  Draft\n  Active\n}", false)]
    [InlineData("pure F(n: Option<Boolean>): Integer {\n  return match n {\n    Some(b) => 1\n    None => 0\n  };\n}",
        "", false)]
    // Declined, not guessed: an unresolvable subject leaves the annotation
    // unset, and `false` is the conservative answer everywhere it is read.
    [InlineData("pure F(xs: List<Boolean>): Integer {\n  return match xs.length {\n    1 => 1\n    _ => 2\n  };\n}",
        "", false)]
    public void SubjectIsBoolean_IsSetOnlyForAPositivelyTypedBooleanSubject(
        string function, string preamble, bool expected)
    {
        var source = "module Test.Annot\n" + preamble + "\n" + function + "\n";
        Assert.Equal(expected, RewrittenMatch(source).SubjectIsBoolean);
    }

    [Theory]
    // The chain's intermediate is filtered out of the consumer's import. How
    // `Flag` unfolds is a property of `Flag`, declared in B — the consumer's
    // import list gets no vote on it, and gating the walk on that filter is
    // what broke this (#602 review round 3).
    [InlineData("import Probe.Lib { Flag }", "", true)]
    // ... and stays so when the consumer separately declares that same name.
    // Indexing the intermediate into the consumer's flat map would poison it
    // here and answer `false` on a legal program.
    [InlineData("import Probe.Lib { Flag }", "type Bit: Integer", true)]
    // The unfiltered control, and the one where the head itself is not
    // imported at all — which the consumer genuinely cannot name.
    [InlineData("import Probe.Lib", "", true)]
    [InlineData("import Probe.Lib { Bit }", "", false)]
    public void SubjectIsBoolean_FollowsAChainThroughItsDeclaringModule(
        string import, string consumerDecl, bool expected)
    {
        var lib = TrulicParser.Parse("""
            module Probe.Lib
            type Bit: Boolean
            type Flag: Bit
            """);
        var app = TrulicParser.Parse($$"""
            module Probe.App
            {{import}}
            {{consumerDecl}}
            pure F(n: Flag): Integer {
              return match n {
                true => 1
                false => 2
              };
            }
            """);

        var rewritten = UfcsRewriter.RewriteModule(app, allModules: [lib, app]);
        var match = FindMatches(
            rewritten.Declarations.OfType<FunctionDecl>().Single().Body!).Single();
        Assert.Equal(expected, match.SubjectIsBoolean);
    }

    [Fact]
    public void SubjectIsBoolean_IsNeverSetByTheParser()
    {
        // The annotation is derived, so a tree that has not been through the
        // rewriter must not carry it — any consumer reading a parsed AST gets
        // the conservative answer rather than a stale one.
        var module = TrulicParser.Parse("""
            module Test.Parsed
            pure F(n: Boolean): Integer {
              return match n {
                true => 1
                false => 2
              };
            }
            """);
        var parsed = FindMatches(module.Declarations.OfType<FunctionDecl>().Single().Body!).Single();
        Assert.False(parsed.SubjectIsBoolean);
    }

    // -----------------------------------------------------------------------
    // The closing boundary
    // -----------------------------------------------------------------------

    [Theory]
    // Both literals close the match at the LATER of the two, in either order.
    [InlineData("true => 1\nfalse => 2", 1)]
    [InlineData("false => 1\ntrue => 2", 1)]
    [InlineData("true => 1\n_ when p => 3\nfalse => 2", 2)]
    // An unguarded wildcard closes it wherever it appears.
    [InlineData("true => 1\n_ => 2\nfalse => 3", 1)]
    // Nothing closes a half-covered domain, and a GUARD never closes anything:
    // when it is false the arm does not fire, so it cannot count towards the
    // cover.
    [InlineData("true => 1", -1)]
    [InlineData("true => 1\nfalse when p => 2", -1)]
    [InlineData("true when p => 1\nfalse when p => 2", -1)]
    [InlineData("true => 1\n_ when p => 2", -1)]
    public void ClosingArmIndex_IsTheArmAtWhichTheBooleanDomainIsCovered(string arms, int expected)
    {
        var source = "module Test.Close\npure F(n: Boolean, p: Boolean): Integer {\n"
            + "  return match n {\n" + arms + "\n};\n}\n";
        Assert.Equal(expected, MatchArmSubsumption.ClosingArmIndex(RewrittenMatch(source)));
    }

    [Theory]
    // A subject the rewriter CAN type, one it cannot, and one that is not
    // Boolean at all — the boundary must be the same number on both ASTs in
    // every case.
    [InlineData("module T\npure F(n: Boolean, p: Boolean): Integer {\n  return match n {\n    true => 1\n    false => 2\n    _ when p => 3\n  };\n}\n", 1)]
    [InlineData("module T\npure F(n: Integer, p: Boolean): Integer {\n  return match n {\n    true => 1\n    false => 2\n    _ when p => 3\n  };\n}\n", 1)]
    [InlineData("module T\npure F(n: Integer, p: Boolean): Integer {\n  return match n {\n    1 => 1\n    _ => 2\n    _ when p => 3\n  };\n}\n", 1)]
    [InlineData("module T\npure F(n: Boolean, p: Boolean): Integer {\n  return match n {\n    true => 1\n    _ when p => 3\n  };\n}\n", -1)]
    public void ClosingArmIndex_IsTheSameOnTheParsedAndRewrittenAst(string source, int expected)
    {
        // The boundary must be a function of the AST that BOTH holders of a
        // module see. `ComplexityAnalyzer` / `BranchSites` are handed the PARSED
        // modules at verify time (`VerifyRunner`) while the emitter holds the
        // rewritten ones; when the boundary was gated on the rewriter's
        // annotation the two disagreed, the emitter dropped arms the trace
        // requirement still counted, and TRULIC3005 demanded more distinct
        // traces than the emitted switch could produce — on a legal program
        // (#602 review round 2). This is the pin for that.
        var parsedModule = TrulicParser.Parse(source);
        var parsed = FindMatches(
            parsedModule.Declarations.OfType<FunctionDecl>().Single().Body!).Single();
        var rewritten = FindMatches(
            UfcsRewriter.RewriteModule(parsedModule)
                .Declarations.OfType<FunctionDecl>().Single().Body!).Single();

        Assert.Equal(expected, MatchArmSubsumption.ClosingArmIndex(parsed));
        Assert.Equal(expected, MatchArmSubsumption.ClosingArmIndex(rewritten));
        // And so is everything derived from it — the arm set the emitter emits,
        // with the original indices the branch table records.
        Assert.Equal(
            MatchArmSubsumption.LiveArms(parsed).Select(a => a.Index),
            MatchArmSubsumption.LiveArms(rewritten).Select(a => a.Index));
    }

    [Fact]
    public void ClosingArmIndex_DoesNotDependOnTheSubjectAnnotation()
    {
        // The soundness argument for reading the arms alone, made executable:
        // flipping the annotation by hand must not move the boundary. The two
        // closing arms are themselves emitted, so a non-Boolean subject fails
        // Roslyn on `case true:` (CS0029) before any later arm could matter —
        // pinned as the `exhaustive/boolean-literals/integer-subject` matrix
        // cell.
        var module = TrulicParser.Parse("""
            module Test.Annot
            pure F(n: Boolean, p: Boolean): Integer {
              return match n {
                true => 1
                false => 2
                _ when p => 3
              };
            }
            """);
        var match = FindMatches(module.Declarations.OfType<FunctionDecl>().Single().Body!).Single();

        Assert.Equal(1, MatchArmSubsumption.ClosingArmIndex(match));
        Assert.Equal(1, MatchArmSubsumption.ClosingArmIndex(match with { SubjectIsBoolean = true }));
    }

    [Fact]
    public void SubjectAnnotation_GatesTheFallbackAlone_NotTheEmittedArmSet()
    {
        // The reason `LogicHasher` may exclude the annotation, made executable.
        // Flipping it changes exactly one thing: whether the synthesised
        // `_ => throw` fallback is appended. It does NOT move the live arm set,
        // so it cannot move an arm INDEX either — and arm indices are the
        // branch-outcome ids `EmitRecordedOutcome` records, which every trace
        // and coverage claim is fingerprinted over. A claim's truth therefore
        // cannot depend on the annotation, so folding it into the Logic Hash
        // would only invalidate cached claims for no change in logic.
        var module = TrulicParser.Parse("""
            module Test.Gate
            pure F(n: Boolean, p: Boolean): Integer {
              return match n {
                true => 1
                false => 2
                _ when p => 3
              };
            }
            """);
        var off = FindMatches(module.Declarations.OfType<FunctionDecl>().Single().Body!).Single();
        var on = off with { SubjectIsBoolean = true };

        Assert.Equal(
            MatchArmSubsumption.LiveArms(off).Select(a => a.Index),
            MatchArmSubsumption.LiveArms(on).Select(a => a.Index));
        // ... and the one thing it does gate, asserted in both directions so
        // this test cannot pass by the annotation being inert everywhere.
        Assert.False(MatchArmSubsumption.ExhaustsEmittedSwitch(off));
        Assert.True(MatchArmSubsumption.ExhaustsEmittedSwitch(on));
    }

    // -----------------------------------------------------------------------
    // What the emitter asks
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData("true => 1\nfalse => 2", true)]
    [InlineData("true => 1\nfalse => 2\n_ when p => 3", true)]
    [InlineData("true => 1\n_ => 2", true)]
    [InlineData("true => 1", false)]
    [InlineData("true => 1\nfalse when p => 2", false)]
    [InlineData("_ when p => 1", false)]
    public void ExhaustsEmittedSwitch_DecidesWhetherTheFallbackIsSynthesised(string arms, bool expected)
    {
        var source = "module Test.Exhaust\npure F(n: Boolean, p: Boolean): Integer {\n"
            + "  return match n {\n" + arms + "\n};\n}\n";
        Assert.Equal(expected, MatchArmSubsumption.ExhaustsEmittedSwitch(RewrittenMatch(source)));
    }

    [Fact]
    public void ExhaustsEmittedSwitch_IsFalseForAFullVariantCover()
    {
        // A union cover closes the match in Trulic but NOT in C#: the arms are
        // type patterns over the backing records and `_` still catches null, so
        // the fallback stays reachable and load-bearing. Pinned because the
        // owner's Trulic-level answer (`ClosedByUnguardedArms` with the variant
        // set) is deliberately not the one the emitter asks.
        var source = """
            module Test.Union
            union Status {
              Draft
              Active
            }
            pure F(s: Status): Integer {
              return match s {
                Draft => 1
                Active => 2
              };
            }
            """;
        var match = RewrittenMatch(source);
        Assert.False(MatchArmSubsumption.ExhaustsEmittedSwitch(match));
        // ... while the Trulic-level question, asked with the domain, says the
        // match IS total. The two answers differ by design.
        Assert.True(MatchArmSubsumption.ClosedByUnguardedArms(
            match, ["Draft", "Active"], subjectIsBoolean: false));
    }

    // -----------------------------------------------------------------------
    // The analyzer half: codegen must never drop an unflagged arm
    // -----------------------------------------------------------------------

    private static List<Diagnostic> UnreachableArmWarnings(string source)
    {
        var module = TrulicParser.Parse(source);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var rewritten = UfcsRewriter.RewriteModule(module, symbols);
        return TransitionAnalyzer.CheckMatchExhaustiveness(rewritten, symbols)
            .Where(d => d.Code == DiagnosticCodes.UnreachableMatchArm)
            .ToList();
    }

    [Fact]
    public void ArmAfterABooleanPair_IsReportedUnreachable()
    {
        var diag = Assert.Single(UnreachableArmWarnings("""
            module Test.Dead
            pure F(n: Boolean, p: Boolean): Integer {
              return match n {
                true => 1
                false => 2
                _ when p => 3
              };
            }
            """));

        Assert.Equal("TRULIC2049", diag.Code);
        Assert.Equal(DiagnosticSeverity.Warning, diag.Severity);
        // The message must name the dead arm's position and why it is dead, so
        // the author can find the arm to delete.
        Assert.Equal(
            "Match arm 3 is unreachable because arms 1-2 already cover both Boolean values (true and false)",
            diag.Message);
        Assert.Equal(6, diag.Location.Line);
    }

    [Fact]
    public void ArmAfterAWildcard_KeepsItsOwnWording()
    {
        // The wildcard closer's message is unchanged by #602 — the two closers
        // report different reasons through the same code.
        var diag = Assert.Single(UnreachableArmWarnings("""
            module Test.DeadWildcard
            pure F(n: Boolean): Integer {
              return match n {
                true => 1
                _ => 2
                false => 3
              };
            }
            """));

        Assert.Equal(
            "Match arm 3 is unreachable because arm 2 is a wildcard (_) that matches all values",
            diag.Message);
    }

    [Theory]
    // Nothing after the closer: the pair IS the last thing in the match.
    [InlineData("true => 1\nfalse => 2")]
    // The pair completes on the LAST arm, so the guarded arm between them is
    // still reachable — a false positive here would flag working code.
    [InlineData("true => 1\n_ when p => 3\nfalse => 2")]
    // Half a domain closes nothing.
    [InlineData("true => 1\n_ when p => 2")]
    // A guarded literal may fail to fire, so the pair never completes.
    [InlineData("true when p => 1\nfalse => 2\n_ => 3")]
    public void ReachableArms_ProduceNoUnreachableWarning(string arms)
    {
        var source = "module Test.Silence\npure F(n: Boolean, p: Boolean): Integer {\n"
            + "  return match n {\n" + arms + "\n};\n}\n";
        Assert.Empty(UnreachableArmWarnings(source));
    }

    [Fact]
    public void BooleanLiteralArms_OverANonBooleanSubject_ProduceNoUnreachableWarning()
    {
        // The closer is gated on the subject's type, not on the arms' shape: a
        // union subject whose variants happen to be named `True`/`False` covers
        // nothing Boolean, and a later arm stays live.
        Assert.Empty(UnreachableArmWarnings("""
            module Test.NotBoolean
            union Tri {
              Yes
              No
              Maybe
            }
            pure F(t: Tri, p: Boolean): Integer {
              return match t {
                Yes => 1
                No => 2
                _ when p => 3
              };
            }
            """));
    }
}
