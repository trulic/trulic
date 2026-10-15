using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using Diagnostic = Trulic.Compiler.Diagnostics.Diagnostic;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The <c>Duration</c> literal rule (TRULIC2108) and the arithmetic §3.1
/// documents, carried past analysis through emit, Roslyn and EXECUTION (#675).
///
/// <para>TRULIC2108 and TRULIC2107 are new non-overridable errors, so the
/// corpus is no evidence about them. It holds only code written before the
/// rules, and none of it names a <c>Duration</c>. The SILENCE cases are
/// therefore written out here, and each one is RUN. A silence assertion over a
/// program that does not compile proves nothing.</para>
/// </summary>
public class DurationEmitRuleTests
{
    // -------------------------------------------------------------------------
    // The silence corpus: legal programs this rule must stay quiet on.
    // -------------------------------------------------------------------------

    /// <summary>
    /// Both accepted spellings, in a position that RUNS. The ISO and the .NET
    /// text of one window must produce one value. That claim is what makes two
    /// spellings safe rather than merely tolerated.
    /// </summary>
    [Theory]
    [InlineData("P180D", 180, 0, 0, 0)]
    [InlineData("PT1H30M", 0, 1, 30, 0)]
    [InlineData("P1DT2H", 1, 2, 0, 0)]
    [InlineData("180.00:00:00", 180, 0, 0, 0)]
    [InlineData("01:30:00", 0, 1, 30, 0)]
    [InlineData("1.02:00:00", 1, 2, 0, 0)]
    public void AnAcceptedLiteral_CompilesAndDenotesItsWindow(
        string literal, int days, int hours, int minutes, int seconds)
    {
        var assembly = CompileAndLoad($$"""
            module Test.DurationLiteral

            pure Window(): Duration {
              return "{{literal}}";
            }
            """);

        var actual = Invoke(assembly, "Test.DurationLiteral.DurationLiteralFunctions", "Window");
        Assert.Equal(new TimeSpan(days, hours, minutes, seconds), actual);
    }

    /// <summary>
    /// The two spellings of one window are one value. It is written as a
    /// Trulic program rather than asserted over the parser. The claim is about
    /// what the EMITTER lowers each literal to.
    /// </summary>
    [Fact]
    public void TheTwoSpellings_OfOneWindow_AreOneValue()
    {
        var assembly = CompileAndLoad("""
            module Test.DurationSpellings

            pure SameWindow(): Boolean
              verify "one window, two spellings" {
                () == true
              }
            {
              let iso = Iso();
              let dotNet = DotNet();
              return iso == dotNet;
            }

            pure Iso(): Duration {
              return "PT1H30M";
            }

            pure DotNet(): Duration {
              return "01:30:00";
            }
            """);

        Assert.Equal(
            true,
            Invoke(assembly, "Test.DurationSpellings.DurationSpellingsFunctions", "SameWindow"));
    }

    /// <summary>
    /// A <c>Duration</c> literal stays silent and compiles in every position
    /// the value-flow walk reaches. Those are a shape field, an example, a call
    /// argument and a verify input. A rule that fired in one of them would
    /// refuse a legal program, with no way to suppress it.
    /// </summary>
    [Fact]
    public void TheAcceptedSpellings_AreSilentInEveryValuePosition()
    {
        var assembly = CompileAndLoad("""
            module Test.DurationPositions

            shape Policy {
              Inactivity: Duration

              example Standard {
                Inactivity: "P180D"
              }
            }

            pure Cutoff(now: Instant, inactivity: Duration): Instant
              verify "180 days before the reference instant" {
                ("2026-08-01T00:00:00Z", "180.00:00:00") == "2026-02-02T00:00:00Z"
              }
            {
              return now - inactivity;
            }

            pure CutoffFor(now: Instant, policy: Policy): Instant {
              return Cutoff(now, policy.Inactivity);
            }

            pure StandardCutoff(now: Instant): Instant {
              return Cutoff(now, "PT1H30M");
            }
            """);

        var type = "Test.DurationPositions.DurationPositionsFunctions";
        var reference = new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal(
            new DateTimeOffset(2026, 2, 2, 0, 0, 0, TimeSpan.Zero),
            Invoke(assembly, type, "Cutoff", reference, TimeSpan.FromDays(180)));
        Assert.Equal(
            reference - TimeSpan.FromMinutes(90),
            Invoke(assembly, type, "StandardCutoff", reference));
    }

    /// <summary>
    /// The documented arithmetic, EXECUTED. Typing a row and computing it are
    /// different claims, and only the second one an author can rely on.
    /// </summary>
    [Fact]
    public void TheDocumentedArithmetic_ComputesWhatItSays()
    {
        var assembly = CompileAndLoad("""
            module Test.DurationArithmetic

            pure Later(at: Instant, span: Duration): Instant { return at + span; }
            pure Earlier(at: Instant, span: Duration): Instant { return at - span; }
            pure Total(a: Duration, b: Duration): Duration { return a + b; }
            pure Remaining(a: Duration, b: Duration): Duration { return a - b; }
            pure Between(start: Instant, end: Instant): Duration { return end - start; }
            pure Longer(a: Duration, b: Duration): Boolean { return a > b; }
            """);

        var type = "Test.DurationArithmetic.DurationArithmeticFunctions";
        var at = new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.Zero);
        var hour = TimeSpan.FromHours(1);
        var half = TimeSpan.FromMinutes(30);

        Assert.Equal(at + hour, Invoke(assembly, type, "Later", at, hour));
        Assert.Equal(at - hour, Invoke(assembly, type, "Earlier", at, hour));
        Assert.Equal(TimeSpan.FromMinutes(90), Invoke(assembly, type, "Total", hour, half));
        Assert.Equal(half, Invoke(assembly, type, "Remaining", hour, half));
        Assert.Equal(TimeSpan.FromDays(1), Invoke(assembly, type, "Between", at, at.AddDays(1)));
        Assert.Equal(true, Invoke(assembly, type, "Longer", hour, half));
        Assert.Equal(false, Invoke(assembly, type, "Longer", half, hour));
    }

    /// <summary>
    /// §3.1 promises guarded arithmetic for the integer types. This states the
    /// temporal answer: an overflow THROWS, and never wraps. The exception type
    /// differs by operation, because the host's does. It is pinned rather than
    /// smoothed over: a host catching the wrong one catches nothing.
    /// </summary>
    [Fact]
    public void TemporalOverflow_ThrowsAndNeverWraps()
    {
        var assembly = CompileAndLoad("""
            module Test.DurationOverflow

            pure Later(at: Instant, span: Duration): Instant { return at + span; }
            pure Total(a: Duration, b: Duration): Duration { return a + b; }
            pure Remaining(a: Duration, b: Duration): Duration { return a - b; }
            """);

        var type = "Test.DurationOverflow.DurationOverflowFunctions";
        var tick = TimeSpan.FromTicks(1);

        // Duration + Duration and Duration - Duration compose in ticks, so the
        // host raises OverflowException at the TimeSpan range end.
        Assert.IsType<OverflowException>(
            Throws(assembly, type, "Total", TimeSpan.MaxValue, tick));
        Assert.IsType<OverflowException>(
            Throws(assembly, type, "Remaining", TimeSpan.MinValue, tick));

        // DateTime + Duration lands outside the representable instant range.
        // DateTimeOffset reports that as an argument fault, not an arithmetic
        // one.
        Assert.IsType<ArgumentOutOfRangeException>(
            Throws(assembly, type, "Later", DateTimeOffset.MaxValue, TimeSpan.FromDays(1)));
    }

    // -------------------------------------------------------------------------
    // The refusals.
    // -------------------------------------------------------------------------

    /// <summary>
    /// A year or a month is refused, and the message says WHY rather than
    /// calling well-formed ISO 8601 malformed.
    /// </summary>
    [Theory]
    [InlineData("P1Y")]
    [InlineData("P1M")]
    [InlineData("P1Y6M")]
    public void ACalendarSpanLiteral_IsRefusedForItsLength(string literal)
    {
        var diagnostic = SingleRefusal(literal);
        Assert.Contains("not fixed lengths", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains(literal, diagnostic.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Every other refusal names BOTH accepted spellings. An author who wrote
    /// either form by mistake then reads the one they wanted.
    /// </summary>
    [Theory]
    [InlineData("5")]
    [InlineData("180")]
    [InlineData("1 day")]
    [InlineData("P2W")]
    [InlineData("2026-01-01")]
    [InlineData("")]
    // A designator with no digit run in front of it. It reads like a calendar
    // span and names none, so the message must NOT blame the month's length.
    [InlineData("PXM")]
    public void AnyOtherRefusal_NamesBothAcceptedSpellings(string literal)
    {
        var diagnostic = SingleRefusal(literal);
        Assert.Contains("ISO 8601", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("P180D", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("180.00:00:00", diagnostic.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The refusal is LOCATED at the literal, and it names the position. That
    /// is what finds it in a module with several <c>Duration</c> fields.
    /// </summary>
    [Fact]
    public void TheRefusal_IsLocatedAtTheLiteralAndNamesThePosition()
    {
        var module = TrulicParser.Parse("""
            module Test.DurationLocated

            shape Policy {
              Inactivity: Duration

              example Standard {
                Inactivity: "1 day"
              }
            }
            """);

        var diagnostic = Assert.Single(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == DiagnosticCodes.DurationLiteralNotADuration);

        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(7, diagnostic.Location.Line);
        Assert.True(diagnostic.Location.Column > 0);
        Assert.Contains("Inactivity", diagnostic.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// THE PROPERTY THAT TIES THE TWO SIDES. A text the compile-time rule
    /// accepts is a text the generated boundary parser accepts. A text it
    /// refuses is one the boundary refuses.
    /// <para>
    /// Both sides call one method, so this asserts the ROUTING rather than an
    /// agreement between two tables. It also runs the EMITTED parser, which is
    /// the half a compiler-side assertion cannot see.
    /// </para>
    /// </summary>
    [Fact]
    public void TheBoundaryParser_AcceptsExactlyWhatTheLiteralRuleAccepts()
    {
        var assembly = CompileAndLoad("""
            module Test.DurationBoundary

            type Window: Duration
            """);

        var window = assembly.GetType("Test.DurationBoundary.Window", throwOnError: true)!;
        var parse = window.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static)!;

        string[] texts =
        [
            "P180D", "PT1H30M", "P1DT2H", "180.00:00:00", "01:30:00",
            "P1Y", "P1M", "P2W", "PXM", "5", "180", "1 day", "2026-01-01", "", "PT",
        ];

        foreach (var text in texts)
        {
            var accepted = TrulicDuration.Classify(text)
                is TrulicDuration.Verdict.Iso or TrulicDuration.Verdict.DotNet;
            var result = parse.Invoke(null, [(object?)text])!;
            var succeeded = (bool)result.GetType()
                .GetProperty("IsSuccess")!.GetValue(result)!;

            Assert.True(accepted == succeeded,
                $"`{text}`: the literal rule {(accepted ? "accepts" : "refuses")} it and the "
                + $"boundary parser {(succeeded ? "accepts" : "refuses")} it.");
        }
    }

    /// <summary>
    /// A host <c>System.TimeSpan</c> passes the boundary unchanged, and an
    /// unrelated host type is refused with the structural code. The parse code
    /// is what a host branches on, so it is pinned by name.
    /// </summary>
    [Fact]
    public void TheBoundaryParser_TakesAHostTimeSpanAndRefusesTheRestAsInvalidFormat()
    {
        var assembly = CompileAndLoad("""
            module Test.DurationHostValue

            type Window: Duration
            """);

        var window = assembly.GetType("Test.DurationHostValue.Window", throwOnError: true)!;
        var parse = window.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static)!;

        var accepted = parse.Invoke(null, [(object?)TimeSpan.FromDays(180)])!;
        Assert.True((bool)accepted.GetType().GetProperty("IsSuccess")!.GetValue(accepted)!);
        // ParseResult<Window>.Value is the ALIAS struct; its own Value is the
        // TimeSpan the boundary produced.
        var parsed = accepted.GetType().GetProperty("Value")!.GetValue(accepted)!;
        Assert.Equal(TimeSpan.FromDays(180), window.GetProperty("Value")!.GetValue(parsed));

        var refused = parse.Invoke(null, [(object?)42L])!;
        Assert.False((bool)refused.GetType().GetProperty("IsSuccess")!.GetValue(refused)!);
        var errors = (System.Collections.IEnumerable)refused.GetType()
            .GetProperty("Errors")!.GetValue(refused)!;
        var codes = errors.Cast<object>()
            .Select(e => (string)e.GetType().GetProperty("Code")!.GetValue(e)!)
            .ToList();
        Assert.Equal(["InvalidFormat"], codes);
    }

    // -------------------------------------------------------------------------

    private static Diagnostic SingleRefusal(string literal)
    {
        var module = TrulicParser.Parse($$"""
            module Test.DurationRefusal

            pure Window(): Duration {
              return "{{literal}}";
            }
            """);

        return Assert.Single(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == DiagnosticCodes.DurationLiteralNotADuration);
    }

    // -------------------------------------------------------------------------
    // A window scaled by a whole count (#796).
    // -------------------------------------------------------------------------

    /// <summary>
    /// 9007199254740993 is 2^53 + 1, the first whole number a <c>double</c>
    /// cannot hold. The obvious lowering converts the count to a
    /// <c>double</c> — <c>TimeSpan</c> defines <c>operator *(TimeSpan, double)</c>
    /// — and answers one tick short. So this run is what says no <c>double</c>
    /// is on the path.
    /// </summary>
    [Fact]
    public void AWindowScaledByAWholeCount_KeepsEveryTick()
    {
        var assembly = CompileAndLoad("""
            module Test.DurationScale

            pure Scale(unit: Duration, count: Integer): Duration {
              return unit * count;
            }
            """);

        var actual = Invoke(
            assembly, "Test.DurationScale.DurationScaleFunctions", "Scale",
            TimeSpan.FromTicks(1), 9007199254740993L);

        Assert.Equal(TimeSpan.FromTicks(9007199254740993L), actual);
        Assert.NotEqual(TimeSpan.FromTicks((long)(1d * 9007199254740993L)), actual);
    }

    /// <summary>The count may be written on either side, and both orders are one
    /// value.</summary>
    [Fact]
    public void AWindowScaled_InEitherOrder_IsOneValue()
    {
        var assembly = CompileAndLoad("""
            module Test.DurationOrder

            pure WindowFirst(unit: Duration, count: Integer): Duration {
              return unit * count;
            }

            pure CountFirst(count: Integer, unit: Duration): Duration {
              return count * unit;
            }
            """);

        var type = "Test.DurationOrder.DurationOrderFunctions";
        var unit = TimeSpan.FromTicks(37);
        Assert.Equal(
            Invoke(assembly, type, "WindowFirst", unit, 1000L),
            Invoke(assembly, type, "CountFirst", 1000L, unit));
    }

    /// <summary>
    /// The product is checked, so an overflow throws rather than wrapping. That
    /// matches every other integer operation the language emits (ADR-0009).
    /// </summary>
    [Fact]
    public void AScaledWindow_ThatOverflows_Throws()
    {
        var assembly = CompileAndLoad("""
            module Test.DurationOverflow

            pure Scale(unit: Duration, count: Integer): Duration {
              return unit * count;
            }
            """);

        var thrown = Throws(
            assembly, "Test.DurationOverflow.DurationOverflowFunctions", "Scale",
            TimeSpan.FromTicks(long.MaxValue / 2), 3L);

        Assert.IsType<OverflowException>(thrown);
    }

    private static object? Invoke(Assembly assembly, string type, string method, params object[] args)
    {
        var t = assembly.GetType(type, throwOnError: true)!;
        return t.GetMethod(method, BindingFlags.Public | BindingFlags.Static)!.Invoke(null, args);
    }

    private static Exception Throws(
        Assembly assembly, string type, string method, params object[] args)
    {
        var ex = Assert.Throws<TargetInvocationException>(
            () => Invoke(assembly, type, method, args));
        return ex.InnerException!;
    }

    private static Assembly CompileAndLoad(string source)
    {
        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            // A fixture without a verify row draws TRULIC3001, which is about
            // coverage rather than about this rule. The claim here is that the
            // literal and the arithmetic are SILENT and the program runs.
            .Where(d => d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .ToList();
        Assert.True(errors.Count == 0,
            "analysis reported errors:\n"
            + string.Join("\n", errors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module).ToList();
        var compilation = CSharpCompilation.Create(
            "DurationRule_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var pe = new MemoryStream();
        var result = CompilationCache.Emit(compilation, pe);
        Assert.True(result.Success,
            "emitted C# failed to compile:\n"
            + string.Join("\n", result.Diagnostics
                .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                .Select(d => $"  {d.Location}: {d.GetMessage()}")));
        return Assembly.Load(pe.ToArray());
    }
}
