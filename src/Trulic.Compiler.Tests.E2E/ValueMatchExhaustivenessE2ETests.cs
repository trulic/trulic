using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The pipeline tier for TRULIC2101 (#642) and TRULIC2102 (#599), preferred over
/// an analyzer-level assertion because both codes make a claim about what the
/// EMITTED code does, and only running it settles that.
/// <list type="bullet">
///   <item><description>The <b>throw</b> TRULIC2102 warns about is executed: the
///   warned program still compiles (the code is a band-2 overridable warning),
///   and calling it with an uncovered value raises
///   <c>InvalidOperationException("Non-exhaustive match")</c>. Without this the
///   warning would be an unverified claim about run-time behaviour.</description></item>
///   <item><description>The program TRULIC2102 stays silent on is EXECUTED to the
///   right values, so "silent" is not confused with "silently
///   broken".</description></item>
///   <item><description>TRULIC2101 replaces a Roslyn CS0029; the fixture whose
///   emitted C# carries that error is asserted to be refused at ANALYSIS,
///   before any C# is emitted.</description></item>
/// </list>
/// </summary>
public class ValueMatchExhaustivenessE2ETests
{
    /// <summary>
    /// Legal-but-warned and legal-and-silent programs in ONE module, so the
    /// executed values and the diagnostic set come from the same compilation.
    /// </summary>
    private const string WarnedSource = """
        module Test.ValueExh

        // TRULIC2102 fires here. The program is still legal — the code is
        // overridable — and the emitted switch carries the synthesised fallback
        // the warning is about.
        pure Name(n: Integer): String
          verify "the listed values" {
            (1) == "one"
            (2) == "two"
          }
        {
          return match n {
            1 => "one"
            2 => "two"
          };
        }

        // The silence twin, identical but for the catch-all. Executed, so
        // "TRULIC2102 stayed quiet" is paired with "and the program is right".
        pure SafeName(n: Integer): String
          verify "the catch-all" {
            (1) == "one"
            (9) == "many"
          }
        {
          return match n {
            1 => "one"
            2 => "two"
            _ => "many"
          };
        }

        // A Boolean subject closed by its two values, with no wildcard at all.
        // The rule must stay silent AND the function must compute correctly.
        pure Flip(b: Boolean): Integer
          verify "both values" {
            (true) == 1
            (false) == 2
          }
        {
          return match b {
            true => 1
            false => 2
          };
        }
        """;

    /// <param name="allowedErrorCode">
    /// A single diagnostic code the fixture may carry, named explicitly rather
    /// than waived by severity. Exactly one caller uses it: an <c>Opaque</c>
    /// subject has no literal spelling, so no <c>verify</c> row can supply an
    /// input for it and TRULIC3001 is unavoidable for such a fixture — the same
    /// property that puts the domain on TRULIC2102's path in the first place.
    /// Every other code still fails the fixture.
    /// </param>
    private static (Type Functions, System.Collections.Generic.IReadOnlyList<Trulic.Compiler.Diagnostics.Diagnostic> Diagnostics)
        CompileAndLoad(string source, string typeName, string? allowedErrorCode = null)
    {
        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Where(d => d.Code != allowedErrorCode)
            .ToList();
        Assert.True(errors.Count == 0,
            "The fixture must be analysis-clean before it is emitted — production aborts on "
            + "analysis errors before any verify phase runs:\n"
            + string.Join(Environment.NewLine, errors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(emitted);

        var compilation = CSharpCompilation.Create(
            "ValueExh_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var result = compilation.Emit(peStream);
        Assert.True(result.Success,
            "Emitted code failed to compile:\n" + string.Join(
                Environment.NewLine,
                result.Diagnostics
                    .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                    .Select(d => $"  {d.Id} {d.Location}: {d.GetMessage()}")));

        var assembly = Assembly.Load(peStream.ToArray());
        var functions = assembly.GetType(typeName);
        Assert.NotNull(functions);
        return (functions!, analysis.Diagnostics);
    }

    private static object? Call(Type functions, string name, params object[] args)
    {
        var method = functions.GetMethod(name, BindingFlags.Public | BindingFlags.Static);
        Assert.True(method is not null, $"{name} was not emitted.");
        return method!.Invoke(null, args);
    }

    [Fact]
    public void TheWarnedMatch_ActuallyThrowsOnAnUncoveredValue()
    {
        var (functions, diagnostics) = CompileAndLoad(WarnedSource, "Test.ValueExh.ValueExhFunctions");

        // Exactly one TRULIC2102, on `Name` — the silence twins draw none.
        var warnings = diagnostics
            .Where(d => d.Code == DiagnosticCodes.NonExhaustiveValueMatch)
            .ToList();
        Assert.Single(warnings);
        Assert.Equal(Trulic.Compiler.Diagnostics.DiagnosticSeverity.Warning, warnings[0].Severity);
        Assert.Contains("match on 'n'", warnings[0].Message, StringComparison.Ordinal);

        // The covered values still work…
        Assert.Equal("one", Call(functions, "Name", 1L));
        Assert.Equal("two", Call(functions, "Name", 2L));

        // …and the uncovered one throws precisely what the warning says. The
        // exception is what makes this a defect rather than a style note, so it
        // is asserted by identity and message, not by "something threw".
        var ex = Assert.Throws<TargetInvocationException>(
            () => Call(functions, "Name", 3L));
        var inner = Assert.IsType<InvalidOperationException>(ex.InnerException);
        Assert.Equal("Non-exhaustive match", inner.Message);

        // The silence twins compute correctly — "no warning" and "no defect".
        Assert.Equal("one", Call(functions, "SafeName", 1L));
        Assert.Equal("many", Call(functions, "SafeName", 7L));
        Assert.Equal(1L, Call(functions, "Flip", true));
        Assert.Equal(2L, Call(functions, "Flip", false));
    }

    [Fact]
    public void DeadIllTypedArm_StaysLegal_AndTheProgramRuns()
    {
        // The arm past the unguarded wildcard is dropped by codegen, so there is
        // no emitted pattern to be ill-typed and the program must stay
        // buildable. Executed rather than merely compiled: the claim is that
        // the dropped arm changes nothing observable, and only running it says
        // so.
        var (functions, diagnostics) = CompileAndLoad("""
            module Test.DeadArm

            pure Pick(n: Integer): Integer
              verify "the wildcard answers everything" {
                (1) == 1
                (7) == 1
              }
            {
              return match n {
                _ => 1
                true => 2
              };
            }
            """, "Test.DeadArm.DeadArmFunctions");

        Assert.DoesNotContain(diagnostics,
            d => d.Code == DiagnosticCodes.LiteralPatternTypeMismatch);
        // Still reported dead — one diagnostic removed, not two.
        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.UnreachableMatchArm);

        Assert.Equal(1L, Call(functions, "Pick", 1L));
        Assert.Equal(1L, Call(functions, "Pick", 7L));
    }

    [Fact]
    public void IllTypedLiteralArm_IsRefusedAtAnalysis_BeforeAnyCSharpIsEmitted()
    {
        // #642's repro. The failure TRULIC2101 replaces is a pair of CS0029
        // conversion errors against generated C# — a report in the wrong
        // language, at the wrong stage. The refusal belongs in Trulic's own
        // vocabulary, so this asserts the ANALYSIS refusal AND that no Roslyn
        // error reaches the author.
        var module = TrulicParser.Parse("""
            module Test.IllTyped

            pure Pick(n: Integer): Integer
              verify "rows" {
                (1) == 3
                (2) == 3
              }
            {
              return match n {
                true => 1
                false => 2
                _ => 3
              };
            }
            """);

        var diagnostics = SemanticAnalyzer.Analyze([module]).Diagnostics;
        var errors = diagnostics.Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error).ToList();

        Assert.NotEmpty(errors);
        Assert.All(errors, d => Assert.Equal(DiagnosticCodes.LiteralPatternTypeMismatch, d.Code));
        Assert.Equal(2, errors.Count);

        // The pipeline aborts here, so no C# is emitted for it — the CS0029
        // this code replaces is unreachable by construction.
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.GeneratedCodeCompileFailure);
    }

    /// <summary>
    /// The host value each <c>Opaque</c> name's member takes, for the covered
    /// and uncovered cases. Kept beside the theory rather than in
    /// <c>InlineData</c> because none of these types has a constant form — and
    /// that is the same fact the theory is about, one level down.
    /// </summary>
    private static (object Covered, object Uncovered) Values(string subjectType) => subjectType switch
    {
        "Date" => (new DateOnly(1, 5, 20), new DateOnly(2026, 5, 20)),
        "Time" => (new TimeOnly(1, 0), new TimeOnly(2, 0)),
        "Instant" => (new DateTimeOffset(new System.DateTime(1, 5, 20), TimeSpan.Zero),
                      new DateTimeOffset(new System.DateTime(2026, 5, 20), TimeSpan.Zero)),
        "LocalDateTime" => (new System.DateTime(1, 5, 20), new System.DateTime(2026, 5, 20)),
        // Guid.Variant reads the variant field, not a whole byte: this pair is
        // 1 and 0, checked in the assertion below rather than assumed.
        "Uuid" => (Guid.Parse("11111111-1111-1111-1111-111111111111"), Guid.Empty),
        "Bytes" => (Trulic.Runtime.TrulicBytes.From(new byte[1]),
                    Trulic.Runtime.TrulicBytes.From(new byte[3])),
        "Duration" => (TimeSpan.FromDays(1), TimeSpan.FromDays(2)),
        "CalendarDuration" => (Trulic.Runtime.CalendarDuration.OfMonths(1),
                               Trulic.Runtime.CalendarDuration.OfMonths(2)),
        _ => throw new ArgumentOutOfRangeException(nameof(subjectType), subjectType, null),
    };

    /// <summary>
    /// The other <c>Opaque</c> names declare no field, so a destructure over
    /// one reads a host member Trulic does not declare. It is refused at the
    /// field (TRULIC2123, §3.15.2) before any exhaustiveness question, and
    /// never reaches the host (#680, #688, #1241).
    /// </summary>
    [Theory]
    [InlineData("Instant", "Year")]
    [InlineData("LocalDateTime", "Year")]
    [InlineData("Duration", "Days")]
    [InlineData("CalendarDuration", "Months")]
    [InlineData("Uuid", "Variant")]
    [InlineData("Bytes", "Length")]
    public void OpaqueSubject_WithNoDeclaredField_IsRefusedAtTheField(string subjectType, string member)
    {
        var diagnostics = Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([Trulic.Compiler.Syntax.TrulicParser.Parse($$"""
            module Test.OpaqueExh

            pure SafeEra(d: {{subjectType}}): Integer {
              return match d {
                {{subjectType}} { {{member}}: 1 } => 1
                _ => 0
              };
            }
            """)]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .ToList();
        var refusal = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.UndeclaredMember, refusal.Code);
        Assert.StartsWith($"`{subjectType}` declares no field `{member}` to match", refusal.Message, StringComparison.Ordinal);
        Assert.Equal(5, refusal.Location.Line);
    }

    /// <summary>
    /// TRULIC2102 over an <c>Opaque</c> subject, taken all the way to the
    /// throw. The rule owns that domain because an <c>Opaque</c> value can
    /// carry a destructuring arm, and the claim it makes there — an uncovered
    /// value reaches the synthesised fallback — is only true if such a program
    /// COMPILES. It does, and it throws.
    /// <para>
    /// The destructuring arm is the one route that both lands on this rule and
    /// compiles. A literal arm is refused by TRULIC2101 first, a comparison arm
    /// is TRULIC2030's and emits CS9135, a guarded wildcard is TRULIC2097's,
    /// and TRULIC2100 refuses a bare-identifier arm (#674). So this
    /// fixture must destructure: on any other route the assertion below would
    /// describe code that never runs.
    /// </para>
    /// <para>
    /// WHAT THIS ROUTE RESTS ON: a destructure reads a field the subject
    /// declares (§3.15.2). <c>Date.Year</c> and <c>Time.Hour</c> are time
    /// components the language declares (#1106), so those two compile and
    /// throw. Every other <c>Opaque</c> name declares no field, and its host
    /// member is refused at analysis (TRULIC2123, #1241), which
    /// <see cref="OpaqueSubject_WithNoDeclaredField_IsRefusedAtTheField"/>
    /// holds. TRULIC2102's <c>Opaque</c> row is reachable through the two
    /// declared components only.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("Date", "Year")]
    [InlineData("Time", "Hour")]
    public void OpaqueSubject_ReachesTheSynthesisedThrow(string subjectType, string member)
    {
        var (functions, diagnostics) = CompileAndLoad($$"""
            module Test.OpaqueExh

            // Warned, legal, and emitted: the switch ends in the fallback the
            // warning is about. Neither function carries a `verify` row,
            // because an Opaque subject has no literal spelling to write one
            // with — the same property that puts this domain on this rule's
            // path. Both are therefore driven from the host side below, which
            // is the only way the claim can be checked at all.
            pure Era(d: {{subjectType}}): Integer {
              return match d {
                {{subjectType}} { {{member}}: 1 } => 1
              };
            }

            // The silence twin: the same match with a catch-all draws no
            // warning and no throw.
            pure SafeEra(d: {{subjectType}}): Integer {
              return match d {
                {{subjectType}} { {{member}}: 1 } => 1
                _ => 0
              };
            }
            """, "Test.OpaqueExh.OpaqueExhFunctions", DiagnosticCodes.MissingHappyPathVerification);

        var warnings = diagnostics
            .Where(d => d.Code == DiagnosticCodes.NonExhaustiveValueMatch)
            .ToList();
        Assert.Single(warnings);
        Assert.Contains($"values of {subjectType}", warnings[0].Message, StringComparison.Ordinal);

        var (covered, uncovered) = Values(subjectType);

        // Compiled — which is the half an analyzer-only assertion cannot supply
        // — and the covered value still computes.
        Assert.Equal(1L, Call(functions, "Era", covered));

        // The uncovered value throws precisely what the warning promises. This
        // is the claim TRULIC2102 makes, so it is RUN rather than asserted.
        var ex = Assert.Throws<TargetInvocationException>(
            () => Call(functions, "Era", uncovered));
        var inner = Assert.IsType<InvalidOperationException>(ex.InnerException);
        Assert.Equal("Non-exhaustive match", inner.Message);

        // The twin: silent, and right. Also the check that `covered` and
        // `uncovered` really differ at the matched member — otherwise both
        // rows above could pass against a fixture that matches nothing.
        Assert.Equal(1L, Call(functions, "SafeEra", covered));
        Assert.Equal(0L, Call(functions, "SafeEra", uncovered));
    }
}
