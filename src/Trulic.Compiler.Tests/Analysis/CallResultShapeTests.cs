using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A call denotes the shape the EMITTER gives it at the CALL SITE, not the
/// return type the author wrote: a rejecting callee's call is a
/// <c>Result</c> wherever a <c>match</c> handles it, and an emitting callee's
/// call — <c>DomainOutcome&lt;T&gt;</c> at the declaration — is hoisted and
/// read through <c>.Result</c> (#694), so it denotes its <c>T</c>.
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

    /// <summary>
    /// The same, over a module SET — the orchestrator's own shape: the
    /// callee-emits map is built once for the project and passed in, exactly as
    /// <c>SemanticAnalyzer</c> does it.
    /// </summary>
    private static MatchExpr SubjectOf(string[] sources, string moduleName, string functionName)
    {
        var modules = sources.Select(TrulicParser.Parse).ToList();
        var rewritten = UfcsRewriter.RewriteModule(
            modules.Single(m => m.Name == moduleName),
            allModules: modules,
            moduleLookup: UfcsRewriter.BuildModuleLookup(modules),
            calleeEmits: UfcsRewriter.BuildCalleeEmits(modules));
        var function = rewritten.Declarations
            .OfType<FunctionDecl>()
            .Single(f => f.Name == functionName);
        return Descend(function.Body!).OfType<MatchExpr>().First();
    }

    private const string EmittingTwin = """
        module Lib

        union Ev {
          Happened
        }

        pure Read(n: Integer): Boolean
        {
          emit Ev.Happened;
          return n > 0;
        }
        """;

    private const string OwnPlainTwin = """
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

    private const string CallsTheTwin = """
        module App

        import Lib

        pure Pick(n: Integer): Integer
        {
          return match Lib.Read(n) {
            true => 1
            false => 2
            _ => 3
          };
        }
        """;

    /// <summary>
    /// A same-named function in another module answers for ITSELF. A
    /// callee-emits index keyed by simple name and ORed across the project
    /// lets <c>Lib.Read</c> — in a module <c>App</c> does not import — make
    /// <c>App.Read</c> look like it wraps.
    /// <para>
    /// Here the consequence is the arm count, the same instrument as the
    /// wrapper sweep, and it moves in the SAFE direction: the subject stops being
    /// Boolean, so a dead arm survives rather than a live one dying. That is why
    /// this cell alone is not the pin — <c>CalleeEmitsOwnershipTests</c> carries
    /// the same defect on a match with NO wildcard, where the emitter appends
    /// the fallback and Roslyn refuses it outright.
    /// </para>
    /// </summary>
    [Fact]
    public void AnEmittingTwinInAnotherModule_DoesNotWrapThisModulesOwnCallee()
    {
        var subject = SubjectOf([EmittingTwin, OwnPlainTwin], "App", "Pick");

        Assert.True(subject.SubjectIsBoolean,
            "`App.Read` does not emit and is emitted as bare `bool`, so the subject IS Boolean. "
            + "An emitting `Lib.Read` in a module App does not import answers for `Lib.Read`.");
        Assert.Equal(1, MatchArmSubsumption.ClosingArmIndex(subject));
        Assert.Equal(2, MatchArmSubsumption.LiveArms(subject).Count);
    }

    /// <summary>
    /// The twin measured on its own terms. Without it the cell above would pass
    /// on an index that had been narrowed into answering nothing — which on this
    /// path is not a safe decline but the same unreachable fallback.
    /// </summary>
    [Fact]
    public void TheEmittingTwinItself_IsReadThroughTheHoist()
    {
        var subject = SubjectOf([EmittingTwin, CallsTheTwin], "App", "Pick");

        Assert.True(subject.SubjectIsBoolean,
            "`Lib.Read` emits, so its emitted signature is `DomainOutcome<bool>`; the call site "
            + "hoists the call and the subject reads `.Result` (#694), so the subject IS Boolean.");
        Assert.Equal(1, MatchArmSubsumption.ClosingArmIndex(subject));
        Assert.Equal(2, MatchArmSubsumption.LiveArms(subject).Count);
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

    /// <summary>
    /// A payload variant construction is not a call, so its type is the union —
    /// never the return type of a function that shares the final segment.
    /// <para>
    /// This is the same instrument as the wrapper sweep and for the same reason:
    /// a literal pattern against a `Status` is not type-checked (#642), so the
    /// program classifies identically at the corpus altitude whether the
    /// annotation is right or wrong. The ARM COUNT is what moves — a wrong
    /// `true` closes the match on the literal pair and drops the live wildcard,
    /// measured as 2 live arms of 3.
    /// </para>
    /// </summary>
    [Fact]
    public void AVariantConstruction_IsNotTypedAsTheCallItResembles()
    {
        var subject = SubjectOf("""
            module App

            union Status {
              Idle
              Ready(N: Integer)
            }

            pure Ready(n: Integer): Boolean
            {
              return n > 0;
            }

            pure Pick(n: Integer): Integer
            {
              return match Status.Ready(n) {
                true => 1
                false => 2
                _ => 3
              };
            }
            """, "Pick");

        Assert.False(subject.SubjectIsBoolean,
            "`Status.Ready(n)` constructs a variant and calls nothing. Resolving the dotted "
            + "target from its final segment reported `Ready`'s Boolean return type, set the "
            + "annotation, and dropped a live arm from a switch whose scrutinee is a Status.");
        Assert.Equal(2, MatchArmSubsumption.ClosingArmIndex(subject));
        Assert.Equal(3, MatchArmSubsumption.LiveArms(subject).Count);
    }

    /// <summary>
    /// The same rule at qualifier DEPTH 2. The domain is
    /// named by the segment before the variant; reading the first segment finds
    /// the module qualifier and falls through to the visible `Ready`.
    /// </summary>
    [Fact]
    public void AModuleQualifiedConstruction_IsNotTypedAsTheCallItResembles()
    {
        var subject = SubjectOf("""
            module App

            union Status {
              Idle
              Ready(N: Integer)
            }

            pure Ready(n: Integer): Boolean
            {
              return n > 0;
            }

            pure Pick(n: Integer): Integer
            {
              return match App.Status.Ready(n) {
                true => 1
                false => 2
                _ => 3
              };
            }
            """, "Pick");

        Assert.False(subject.SubjectIsBoolean,
            "`App.Status.Ready(n)` constructs a variant behind a module qualifier. Reading the "
            + "first segment reports `Ready`'s Boolean return type and drops a live arm.");
        Assert.Equal(2, MatchArmSubsumption.ClosingArmIndex(subject));
        Assert.Equal(3, MatchArmSubsumption.LiveArms(subject).Count);
    }

    /// <summary>
    /// The anti-vacuity twin: a genuine qualified call to a Boolean function
    /// must still be typed, or the assertion above would pass on a resolver that
    /// stopped typing dotted calls altogether.
    /// </summary>
    [Fact]
    public void AQualifiedCall_IsStillTyped()
    {
        var subject = SubjectOf("""
            module App

            union Status {
              Idle
              Other(N: Integer)
            }

            pure Ready(n: Integer): Boolean
            {
              return n > 0;
            }

            pure Pick(n: Integer): Integer
            {
              return match App.Ready(n) {
                true => 1
                false => 2
                _ => 3
              };
            }
            """, "Pick");

        Assert.True(subject.SubjectIsBoolean,
            "`App.Ready(n)` is a qualified CALL — its head is a module, not a variant domain — "
            + "so the Boolean return type must still be reported.");
        Assert.Equal(1, MatchArmSubsumption.ClosingArmIndex(subject));
        Assert.Equal(2, MatchArmSubsumption.LiveArms(subject).Count);
    }

    // ---- the wrapper-shape sweep ---------------------------------------------

    /// <param name="Emitted">The C# shape `FunctionEmitter.ReturnTypeOf` gives the call.</param>
    /// <param name="Annotates">
    /// Whether `SubjectIsBoolean` may be set: the unwrapped shape, and the
    /// `DomainOutcome&lt;T&gt;` shape the call-site hoist reads through
    /// `.Result` (#694). A `Result` wrapper is what a handling `match` sees,
    /// and it is a generic instantiation, which `ResolvesToBoolean` refuses,
    /// so reporting one is safe as well as honest. A callee that both rejects
    /// and emits is no handling form (language reference §4.2): its rejection
    /// propagates, and the match sees its success value.
    /// </param>
    private sealed record WrapperShape(
        string Emitted, bool Annotates, string Source, string Function = "Read");

    private const string ThreeArms = """
          return match Read(n) {
            true => 1
            false => 2
            _ => 3
          };
        """;

    /// <summary>
    /// Every wrapper `FunctionEmitter.ReturnTypeOf` can produce, crossed
    /// against what `CallResultType` reports.
    /// <para>
    /// A "decline" on a `Result` wrapper implemented as RETURNING THE
    /// DECLARED TYPE ANYWAY is not a decline; it is a positive claim wearing a
    /// decline's name, and it is strictly worse than a CS8510: the annotation is
    /// set, the match closes on the literal pair, and a live wildcard is dropped
    /// from the emitted switch AND flagged dead by TRULIC2049, on a program that
    /// compiles. A `DomainOutcome&lt;T&gt;` wrapper is the opposite case since
    /// #694: the subject reads the hoisted call's `.Result`, so the declared
    /// type is the positive claim and a decline would keep a dead wildcard.
    /// </para>
    /// <para>
    /// The arm COUNT is the instrument, not a diagnostic: a literal pattern
    /// against a wrapper already fails Roslyn with CS0029 (#642), so every one of
    /// these classifies identically at the corpus altitude whether the annotation
    /// is right or wrong.
    /// </para>
    /// </summary>
    public static TheoryData<string> WrapperShapes()
    {
        var data = new TheoryData<string>();
        foreach (var name in Wrappers.Keys.OrderBy(k => k, StringComparer.Ordinal))
            data.Add(name);
        return data;
    }

    private static readonly IReadOnlyDictionary<string, WrapperShape> Wrappers =
        new Dictionary<string, WrapperShape>(StringComparer.Ordinal)
        {
            ["plain"] = new("T", true, $$"""
                module App

                pure Read(n: Integer): Boolean
                {
                  return n > 0;
                }

                pure Pick(n: Integer): Integer
                {
                {{ThreeArms}}
                }
                """),
            ["emits"] = new("DomainOutcome<T>", true, $$"""
                module App

                union Ev {
                  Happened
                }

                pure Read(n: Integer): Boolean
                {
                  emit Ev.Happened;
                  return n > 0;
                }

                pure Pick(n: Integer): Integer
                {
                {{ThreeArms}}
                }
                """),
            ["emits transitively"] = new("DomainOutcome<T>", true, $$"""
                module App

                union Ev {
                  Happened
                }

                pure Inner(n: Integer): Boolean
                {
                  emit Ev.Happened;
                  return n > 0;
                }

                pure Read(n: Integer): Boolean
                {
                  return Inner(n);
                }

                pure Pick(n: Integer): Integer
                {
                {{ThreeArms}}
                }
                """),
            ["rejects"] = new("Result<T, E>", false, $$"""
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
                {{ThreeArms}}
                }
                """),
            ["emits and rejects"] = new("Result<DomainOutcome<T>, E>", true, $$"""
                module App

                union Ev {
                  Happened
                }

                error ReadError {
                  Bad
                }

                pure Read(n: Integer): Boolean
                  rejects ReadError
                {
                  emit Ev.Happened;
                  return n > 0;
                }

                pure Pick(n: Integer): Integer
                  rejects ReadError
                {
                {{ThreeArms}}
                }
                """),
            // The transitive edge is spelled UFCS. `IntentInferrer`
            // runs BEFORE the rewrite lowers `n.Inner()` to `Inner(n)`, so a
            // call-graph reader that only sees bare identifiers answers
            // "does not emit" here and "emits" when the emitter re-runs it on
            // the lowered tree — the rewriter annotating Boolean while the
            // emitter wraps.
            ["emits transitively through UFCS"] = new("DomainOutcome<T>", true, $$"""
                module App

                union Ev {
                  Happened
                }

                pure Inner(n: Integer): Boolean
                  verify "inner" {
                    (1) == true
                    (0) == false
                  }
                {
                  emit Ev.Happened;
                  return n > 0;
                }

                pure Read(n: Integer): Boolean
                  verify "read" {
                    (1) == true
                    (0) == false
                  }
                {
                  return n.Inner();
                }

                pure Pick(n: Integer): Integer
                  verify "pick" {
                    (1) == 1
                    (0) == 2
                  }
                {
                {{ThreeArms}}
                }
                """),

            // The DOTTED spelling of the same edge. `Info.Inner.Read()` parses
            // as a QualifiedIdentifierExpr target because its head is
            // capitalized — the parser branches on casing, not on meaning — so
            // it is a third spelling of one call and needs its own cell, exactly
            // as the subject-shape grid needed a `ufcs` route.
            ["emits transitively through a DOTTED call"] = new("DomainOutcome<T>", true, """
                module App

                union Ev {
                  Happened
                }

                shape Wrap {
                  N: Integer

                  example One {
                    N: 1
                  }
                }

                shape Outer {
                  Inner: Wrap

                  example One {
                    Inner: Wrap.One
                  }
                }

                pure Read(w: Wrap): Boolean
                  verify "read" {
                    (Wrap.One) == true
                  }
                {
                  emit Ev.Happened;
                  return w.N > 0;
                }

                pure Caller(Info: Outer): Boolean
                  verify "caller" {
                    (Outer.One) == true
                  }
                {
                  return Info.Inner.Read();
                }

                pure Pick(o: Outer): Integer
                  verify "pick" {
                    (Outer.One) == 1
                  }
                {
                  return match Caller(o) {
                    true => 1
                    false => 2
                    _ => 3
                  };
                }
                """, Function: "Caller"),

            // A contextual callee reaches the resolver, so it reaches this
            // hazard too.
            ["contextual that emits"] = new("DomainOutcome<T>", true, $$"""
                module App

                union Ev {
                  Happened
                }

                contextual Read(n: Integer): Boolean
                {
                  emit Ev.Happened;
                  return n > 0;
                }

                pure Pick(n: Integer): Integer
                {
                {{ThreeArms}}
                }
                """),
        };

    [Theory]
    [MemberData(nameof(WrapperShapes))]
    public void EveryWrapperShape_AnnotatesExactlyWhenTheCallSiteReadsTheSuccessType(string shape)
    {
        var cell = Wrappers[shape];
        var subject = SubjectOf(cell.Source, "Pick");

        Assert.True(cell.Annotates == subject.SubjectIsBoolean,
            $"'{shape}' emits as `{cell.Emitted}`, so SubjectIsBoolean must be "
            + $"{cell.Annotates}. Reporting a declared type whose emitted form is a wrapper is an "
            + "OPTIMISTIC DECLINE — a positive claim wearing a decline's name — and it drops a live "
            + "arm rather than merely missing an annotation.");

        // The consequence, asserted where it is visible. A wrongly-annotated
        // subject closes at the `false` arm (index 1) and drops the wildcard;
        // an honest one closes at the wildcard itself (index 2) and keeps all
        // three.
        Assert.Equal(cell.Annotates ? 1 : 2, MatchArmSubsumption.ClosingArmIndex(subject));
        Assert.Equal(cell.Annotates ? 2 : 3, MatchArmSubsumption.LiveArms(subject).Count);

        // …and the claim is checked against what the EMITTER actually produced,
        // not just against the table. The two run the same inference on
        // different trees — the rewriter's before lowering, the emitter's after
        // — and that pair can disagree. Asserting the
        // annotation alone cannot see it; asserting the emitted signature
        // beside it makes the agreement the property under test.
        var emittedSignature = EmittedSignatureOf(cell.Source, cell.Function);
        var expected = cell.Emitted
            .Replace("T", "bool", StringComparison.Ordinal)
            .Replace("E", "ReadError", StringComparison.Ordinal)
            .Replace("DomainOutcome", "global::Trulic.Runtime.DomainOutcome", StringComparison.Ordinal)
            .Replace("Result", "global::Trulic.Runtime.Result", StringComparison.Ordinal);
        Assert.True(emittedSignature.Contains(expected, StringComparison.Ordinal),
            $"'{shape}' is annotated as if it emits `{cell.Emitted}`, but the emitter produced "
            + $"`{emittedSignature}`. The two inferences must agree — they read the SAME question "
            + "off different trees, and a disagreement is a wrong annotation on a program the "
            + "emitter wraps.");
    }

    private static string EmittedSignatureOf(string source, string function)
    {
        var module = TrulicParser.Parse(source);
        return Trulic.Compiler.CodeGen.CodeGenPipeline
            .EmitProject([module], ["App.trulic"], config: null)
            .SelectMany(e => e.SourceText.Split('\n'))
            .First(line => line.Contains($" {function}(", StringComparison.Ordinal)
                && line.Contains("static", StringComparison.Ordinal))
            .Trim();
    }

    /// <summary>
    /// The sweep's axis, derived from the emitter rather than recalled: the
    /// wrappers are exactly the generic names `ReturnTypeOf` can wrap a
    /// success type in. A third one added there fails here until the sweep
    /// covers it.
    /// </summary>
    [Fact]
    public void TheWrappersAreExactlyTheOnesTheEmitterCanProduce()
    {
        var returnTypeOf = typeof(Trulic.Compiler.CodeGen.CSharpEmitter).Assembly
            .GetType("Trulic.Compiler.CodeGen.FunctionEmitter")!
            .GetMethod("ReturnTypeOf", BindingFlags.NonPublic | BindingFlags.Static)!;

        var wrappers = StringLiterals(returnTypeOf)
            .Where(literal => literal.EndsWith('<'))
            .Select(literal => literal.TrimStart('{', '0', '}'))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(w => w, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            new[] { "global::Trulic.Runtime.DomainOutcome<", "global::Trulic.Runtime.Result<" },
            wrappers);

        // And the sweep covers the cross product of the two conditions that
        // apply them — emits × rejects — not a sample of it.
        Assert.Equal(
            new[] { "DomainOutcome<T>", "Result<DomainOutcome<T>, E>", "Result<T, E>", "T" },
            Wrappers.Values.Select(w => w.Emitted).Distinct(StringComparer.Ordinal)
                .OrderBy(e => e, StringComparer.Ordinal).ToArray());
    }

    private static IEnumerable<string> StringLiterals(MethodBase method)
    {
        var il = method.GetMethodBody()?.GetILAsByteArray() ?? [];
        var module = method.Module;
        for (var i = 0; i < il.Length - 4; i++)
        {
            if (il[i] != 0x72) continue; // ldstr
            string literal;
            try { literal = module.ResolveString(BitConverter.ToInt32(il, i + 1)); }
            catch (ArgumentException) { continue; }
            yield return literal;
        }
    }
}
