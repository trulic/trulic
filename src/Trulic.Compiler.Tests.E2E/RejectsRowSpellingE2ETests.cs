using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Executing grid for the <c>rejects</c> verify row (#967, #979). Each cell
/// compiles a module, runs the emitted row, and reads its verdict — a row that
/// names the member the call produces passes, and a row that names another
/// member fails and reports both. The manifest type-tested one spelling and
/// passed every other row on any rejection, so a compiled-text assertion would
/// have stayed green through the defect.
/// <para>
/// THE SPELLING AXIS IS HAND-KEPT. It is read off the parser: a rejection
/// expression is <c>ParseExpr</c>, and the name-headed forms it produces are a
/// bare name, a qualified name, either of those with a positional payload, and
/// either of those with a braced payload. Nothing enumerates that set, so a
/// seventh spelling joins the parser without joining this grid. What it costs
/// is bounded rather than silent: <c>RejectionForms</c> declines a form it does
/// not know, and a declined form reports the row <c>Unverified</c> — the row
/// stops claiming, rather than passing on any rejection the way the defect did.
/// </para>
/// </summary>
public class RejectsRowSpellingE2ETests
{
    /// <summary>Each spelling paired with the same spelling over a member the
    /// call does not produce.</summary>
    public static TheoryData<string, string> Spellings() => new()
    {
        { "Alpha", "Beta" },
        { "E.Alpha", "E.Beta" },
        { "Alpha(10)", "Beta(10)" },
        { "E.Alpha(10)", "E.Beta(10)" },
        { "Alpha { Max: 10 }", "Beta { Max: 10 }" },
        { "E.Alpha { Max: 10 }", "E.Beta { Max: 10 }" },
    };

    [Theory]
    [MemberData(nameof(Spellings))]
    public void RightMember_Passes_AndWrongMember_Fails(string right, string wrong)
    {
        var pass = RunRowUnderTest(right);
        Assert.Equal(VerifyOutcome.Pass, pass.Outcome);

        var fail = RunRowUnderTest(wrong);
        Assert.Equal(VerifyOutcome.Fail, fail.Outcome);
        Assert.Equal("Alpha", fail.Actual);
        Assert.Equal("Beta", fail.Expected);
    }

    [Theory]
    [InlineData("Alpha { Max: 9 }")]
    [InlineData("E.Alpha { Max: 9 }")]
    [InlineData("Alpha(9)")]
    [InlineData("E.Alpha(9)")]
    public void WrittenPayload_ThatDiffers_FailsTheRow(string spelling)
    {
        var ctx = RunRowUnderTest(spelling);

        Assert.Equal(VerifyOutcome.Fail, ctx.Outcome);
        Assert.Equal("10", ctx.Actual);
        Assert.Equal("9", ctx.Expected);
        Assert.Equal("Alpha.Max", ctx.Message);
    }

    [Theory]
    [InlineData("Alpha")]
    [InlineData("E.Alpha")]
    public void SpellingWithoutAPayload_ComparesTheMemberOnly(string spelling)
    {
        Assert.Equal(VerifyOutcome.Pass, RunRowUnderTest(spelling).Outcome);
    }

    private static RecordingRunContext RunRowUnderTest(string spelling)
    {
        var entries = CompileManifest($$"""
            module Probe.RejectsSpelling

            error E {
              Alpha(Max: Integer)
              Beta(Max: Integer)
            }

            pure F(n: Integer): Integer
              rejects E
              verify "happy" { (5) == 5 }
              verify "rows" {
                (1) rejects Alpha
                (1) rejects {{spelling}}
              }
            {
              if (n == 1) { reject E.Alpha { Max: 10 }; }
              return n;
            }
            """);

        Assert.Equal(3, entries.Count);
        var ctx = new RecordingRunContext();
        entries[2].Run(ctx);
        return ctx;
    }

    [Theory]
    [InlineData("Alpha", true, null, null, null)]
    [InlineData("Beta", false, "Alpha", "Beta", null)]
    [InlineData("Alpha { Max: 9 }", false, "10", "9", "Alpha.Max")]
    public void ATransitionRow_ResolvesTheSameSpellings(
        string spelling, bool passes, string? actual, string? expected, string? message)
    {
        var entries = CompileManifest($$"""
            module Probe.RejectsTransition

            union S {
              Draft
              Paid
            }

            error TE {
              Alpha(Max: Integer)
              Beta(Max: Integer)
            }

            entity Ord {
              Id: Uuid
              Amount: Integer
              Status: S

              transitions on Status {
                Pay(amount: Integer) {
                  Draft => Paid
                    check amount == Amount
                      rejects TE.Alpha { Max: 10 }
                }

                verify "rows" {
                  Pay(Ord.Draft, 5) is { Status: S.Paid }
                  Pay(Ord.Draft, 9) rejects TE.Alpha
                  Pay(Ord.Draft, 9) rejects {{spelling}}
                }
              }

              example Draft {
                Id: "11111111-1111-1111-1111-111111111111"
                Amount: 5
                Status: S.Draft
              }
            }
            """);

        Assert.Equal(3, entries.Count);
        var ctx = new RecordingRunContext();
        entries[2].Run(ctx);

        Assert.Equal(passes ? VerifyOutcome.Pass : VerifyOutcome.Fail, ctx.Outcome);
        if (passes) return;
        Assert.Equal(actual, ctx.Actual);
        Assert.Equal(expected, ctx.Expected);
        Assert.Equal(message, ctx.Message);
    }

    [Theory]
    [InlineData("LedgerError.Overdrawn(50)", true, null, null, null)]
    [InlineData("Overdrawn", true, null, null, null)]
    [InlineData("LedgerError.Overdrawn(5)", false, "50", "5", "Overdrawn.Attempted")]
    [InlineData("Refused", false, "Overdrawn", "Refused", null)]
    public void AProjectionRow_ResolvesTheSameSpellings(
        string spelling, bool passes, string? actual, string? expected, string? message)
    {
        var entries = CompileManifest($$"""
            module Probe.RejectsProjection

            error LedgerError {
              Overdrawn(Attempted: Integer)
              Refused(Attempted: Integer)
            }

            union LedgerEvent {
              Deposited(Amount: Integer)
              Withdrawn(Amount: Integer)
            }

            shape Ledger {
              Balance: Integer
            }

            projection Ledger handles LedgerEvent rejects LedgerError {
              init {
                Balance: 0,
              }

              when Deposited(evt) {
                return state with { Balance: state.Balance + evt.Amount };
              }

              when Withdrawn(evt) {
                if (evt.Amount > state.Balance) {
                  reject LedgerError.Overdrawn(evt.Amount);
                }
                return state with { Balance: state.Balance - evt.Amount };
              }

              verify "deposits accumulate" {
                [
                  LedgerEvent.Deposited { Amount: 30 },
                  LedgerEvent.Withdrawn { Amount: 10 },
                ] is { Balance: 20 }
              }

              verify "an overdraw aborts the fold" {
                [
                  LedgerEvent.Deposited { Amount: 5 },
                  LedgerEvent.Withdrawn { Amount: 50 },
                ] rejects LedgerError.Overdrawn
              }

              verify "the row under test" {
                [
                  LedgerEvent.Deposited { Amount: 5 },
                  LedgerEvent.Withdrawn { Amount: 50 },
                ] rejects {{spelling}}
              }
            }
            """);

        Assert.Equal(3, entries.Count);
        var ctx = new RecordingRunContext();
        entries[2].Run(ctx);

        Assert.Equal(passes ? VerifyOutcome.Pass : VerifyOutcome.Fail, ctx.Outcome);
        if (passes) return;
        Assert.Equal(actual, ctx.Actual);
        Assert.Equal(expected, ctx.Expected);
        Assert.Equal(message, ctx.Message);
    }

    internal static IReadOnlyList<VerifyEntry> CompileManifest(string source)
    {
        var module = TrulicParser.Parse(source);

        var analysisErrors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(analysisErrors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module)
            .Concat(ManifestEmitter.Emit(module))
            .ToList();

        var compilation = CSharpCompilation.Create(
            "RejectsRows_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var emitResult = compilation.Emit(peStream);
        Assert.True(emitResult.Success,
            "Emitted code failed to compile:\n" + string.Join(
                Environment.NewLine,
                emitResult.Diagnostics
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => $"  {d.Location}: {d.GetMessage()}")));

        return EmittedManifest.EntriesIn(Assembly.Load(peStream.ToArray()));
    }
}
