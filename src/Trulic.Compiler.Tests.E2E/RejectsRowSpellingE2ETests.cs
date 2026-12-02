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
/// member fails and reports both. The verdict is the property, so a
/// compiled-text assertion would state less: a row can carry a type test and
/// still be checked against the wrong member.
/// <para>
/// THE SPELLING AXIS IS HAND-KEPT. It is read off the parser: a rejection
/// expression is <c>ParseExpr</c>, and the name-headed forms it produces are a
/// bare name, a qualified name, either of those with a positional payload, and
/// either of those with a braced payload. Nothing enumerates that set, so
/// another spelling can join the parser without joining this grid. What that
/// costs is bounded rather than silent: <c>RejectionForms</c> declines a form
/// it does not know, and a declined form reports the row <c>Unverified</c> —
/// the row stops claiming, rather than passing on any rejection.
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
                (2) rejects Beta
                (1) rejects {{spelling}}
              }
            {
              if (n == 1) { reject E.Alpha { Max: 10 }; }
              if (n == 2) { reject E.Beta { Max: 10 }; }
              return n;
            }
            """);

        Assert.Equal(4, entries.Count);
        var ctx = new RecordingRunContext();
        entries[3].Run(ctx);
        return ctx;
    }

    /// <summary>
    /// An expectation names the fields it compares and builds no value, so a
    /// braced payload states nothing about the fields it omits — the rule
    /// §6.1.3 and §7.5 both state, for a rejection and for an event alike.
    /// </summary>
    [Theory]
    [InlineData("rejects E.Alpha { Max: 10 }", true, null, null, null)]
    [InlineData("rejects E.Alpha { Seen: 3 }", true, null, null, null)]
    [InlineData("rejects E.Alpha { Seen: 4 }", false, "3", "4", "Alpha.Seen")]
    public void APartialPayload_ComparesOnlyTheFieldsItWrites(
        string expectation, bool passes, string? actual, string? expected, string? message)
    {
        var entries = CompileManifest($$"""
            module Probe.PartialPayload

            error E {
              Alpha(Max: Integer, Seen: Integer)
            }

            pure F(n: Integer): Integer
              rejects E
              verify "happy" { (5) == 5 }
              verify "row" { (11) {{expectation}} }
            {
              if (n > 10) {
                reject E.Alpha { Max: 10, Seen: 3 };
              }
              return n;
            }
            """);

        Assert.Equal(2, entries.Count);
        AssertOutcome(entries[1], passes, actual, expected, message);
    }

    /// <summary>The same rule on the other expectation §7.5 states it for.</summary>
    [Theory]
    [InlineData("Ev.Ran { N: 5 }", true, null, null, null)]
    [InlineData("Ev.Ran { M: 6 }", true, null, null, null)]
    [InlineData("Ev.Ran { M: 7 }", false, "6", "7", "events[0].M")]
    public void APartialEmitsPayload_ComparesOnlyTheFieldsItWrites(
        string event_, bool passes, string? actual, string? expected, string? message)
    {
        var entries = CompileManifest($$"""
            module Probe.PartialEmits

            union Ev {
              Ran(N: Integer, M: Integer)
            }

            pure F(n: Integer): Integer
              verify "row" { (5) == 5 emits [ {{event_}} ] }
            {
              emit Ev.Ran { N: n, M: 6 };
              return n;
            }
            """);

        AssertOutcome(Assert.Single(entries), passes, actual, expected, message);
    }

    private static void AssertOutcome(
        VerifyEntry entry, bool passes, string? actual, string? expected, string? message)
    {
        var ctx = new RecordingRunContext();
        entry.Run(ctx);

        Assert.Equal(passes ? VerifyOutcome.Pass : VerifyOutcome.Fail, ctx.Outcome);
        if (passes) return;
        Assert.Equal(actual, ctx.Actual);
        Assert.Equal(expected, ctx.Expected);
        Assert.Equal(message, ctx.Message);
    }

    /// <summary>
    /// A payload field is a TARGET-TYPED position, so a value the slot cannot
    /// hold is refused where a construction at that slot is refused — and by
    /// the same owner, with the same message. The emitter holds no separate
    /// oracle deciding which pairs it will compare.
    /// <para>
    /// The ROW and a BODY construction over the identical value and slot are
    /// both refused by analysis, with one code and one reason (#842, #1118,
    /// #1241): a text is not an option, and nothing wraps it in <c>Some</c>.
    /// Both failed to lower in the host before.
    /// </para>
    /// <para>
    /// It replaces a pin asserting that the row declined and the module still
    /// built. That decline was the emitter answering a typing question it did
    /// not own: it read <c>Unverified</c> on legal rows the language would have
    /// lowered, because the oracle deciding "can I compare this" was narrower
    /// than the coercion owner it stood in for.
    /// </para>
    /// </summary>
    [Fact]
    public void APayloadValueTheSlotCannotLower_IsRefusedWhereAConstructionIs()
    {
        const string row = """
            module Probe.UnholdableSlot

            error E {
              Boom(Note: Option<String>)
            }

            pure F(n: Integer): Integer
              rejects E
              verify "happy" { (5) == 5 }
              verify "row" { (11) rejects Boom { Note: "why" } }
            {
              if (n > 10) {
                reject E.Boom { Note: Some("why") };
              }
              return n;
            }
            """;
        const string construction = """
            module Probe.UnholdableSlotCtor

            error E {
              Boom(Note: Option<String>)
            }

            pure F(n: Integer): Integer
              rejects E
              verify "happy" { (5) == 5 }
              verify "row" { (11) rejects Boom }
            {
              if (n > 10) {
                reject E.Boom { Note: "why" };
              }
              return n;
            }
            """;

        var rowError = Assert.Single(Errors(row));
        var constructionError = Assert.Single(Errors(construction));

        Assert.Equal(Trulic.Compiler.Diagnostics.DiagnosticCodes.ScalarSlotTypeMismatch, rowError.Code);
        Assert.Equal(rowError.Code, constructionError.Code);
        const string Reason = "`String` is not an option, and nothing wraps a value in `Some`. Write `Some(…)` around it.";
        Assert.EndsWith(Reason, rowError.Message, StringComparison.Ordinal);
        Assert.EndsWith(Reason, constructionError.Message, StringComparison.Ordinal);
    }

    private static List<Trulic.Compiler.Diagnostics.Diagnostic> Errors(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)];

    /// <summary>
    /// A member of ANOTHER visible error type is a claim the call can never
    /// meet. The row fails and names the channel; nothing type-tests, because
    /// the rejection's static type could never hold that pattern (CS8121).
    /// </summary>
    [Fact]
    public void AMemberOfAnotherErrorType_FailsTheRow_AndBuildsTheModule()
    {
        var entries = CompileManifest("""
            module Probe.ForeignOwner

            error MyErr { Boom(Max: Integer) }
            error Other { Boom(Max: Integer) }

            pure F(n: Integer): Integer
              rejects MyErr
              verify "happy" { (5) == 5 }
              verify "row" { (1) rejects Other.Boom { Max: 1 } }
            {
              if (n == 1) {
                reject MyErr.Boom { Max: 1 };
              }
              return n;
            }
            """);

        Assert.Equal(2, entries.Count);
        var ctx = new RecordingRunContext();
        entries[1].Run(ctx);

        Assert.Equal(VerifyOutcome.Fail, ctx.Outcome);
        // Both slots carry a qualified member: two bare names would read the
        // same, which is the case this arm exists for.
        Assert.Equal("MyErr.Boom", ctx.Actual);
        Assert.Equal("Other.Boom", ctx.Expected);
        Assert.Equal(
            "Other.Boom is not a member of MyErr, the error this call rejects with",
            ctx.Message);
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
    public void ARowOfFacts_ResolvesTheSameSpellings(
        string spelling, bool passes, string? actual, string? expected, string? message)
    {
        // Re-expressed from a projection row (#744, D5): the refusing fact is
        // a `check`, and the row folds through the block's `Replay`.
        var entries = CompileManifest($$"""
            module Probe.RejectsReadModel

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

              transitions {
                init { Balance: 0 }

                LedgerEvent {
                  Deposited evt: _ => with { Balance: Balance + evt.Amount }
                    check evt.Amount >= 0 rejects LedgerError.Refused(evt.Amount)
                  Withdrawn evt: _ => with { Balance: Balance - evt.Amount }
                    check evt.Amount <= Balance rejects LedgerError.Overdrawn(evt.Amount)
                }

                verify "a negative deposit is refused" {
                  [LedgerEvent.Deposited { Amount: -1 }] rejects LedgerError.Refused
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
            }
            """);

        Assert.Equal(4, entries.Count);
        var ctx = new RecordingRunContext();
        entries[3].Run(ctx);

        Assert.Equal(passes ? VerifyOutcome.Pass : VerifyOutcome.Fail, ctx.Outcome);
        if (passes) return;
        Assert.Equal(actual, ctx.Actual);
        Assert.Equal(expected, ctx.Expected);
        Assert.Equal(message, ctx.Message);
    }

    /// <summary>
    /// A payload value's bare head is resolved FROM THE SLOT, and a FIELDLESS
    /// variant is written as a bare name rather than as a call — so the two
    /// spellings of "a variant of the slot's type" must bind the same way.
    /// A call head alone left <c>Inner: Flat</c> unqualified, and the emitted
    /// module failed to compile with CS0103 over a name the author never wrote,
    /// costing every row in it.
    /// </summary>
    [Theory]
    [InlineData(1, "Bump(7)", true)]
    [InlineData(1, "Flat", false)]
    [InlineData(2, "Flat", true)]
    [InlineData(2, "Bump(7)", false)]
    public void ANestedVariantPayload_BindsFromTheSlot_CallHeadOrBareName(
        int input, string inner, bool passes)
    {
        var entries = CompileManifest($$"""
            module Probe.NestedSlot

            union Code {
              Bump(By: Integer)
              Flat
            }

            error Wrapped {
              Wrap(Inner: Code)
            }

            pure F(n: Integer): Integer
              rejects Wrapped
              verify "happy" { (5) == 5 }
              verify "row" { ({{input}}) rejects Wrap { Inner: {{inner}} } }
            {
              if (n == 1) {
                reject Wrapped.Wrap { Inner: Code.Bump { By: 7 } };
              }
              if (n == 2) {
                reject Wrapped.Wrap { Inner: Code.Flat };
              }
              return n;
            }
            """);

        Assert.Equal(2, entries.Count);
        var ctx = new RecordingRunContext();
        entries[1].Run(ctx);

        Assert.Equal(passes ? VerifyOutcome.Pass : VerifyOutcome.Fail, ctx.Outcome);
    }

    /// <summary>
    /// A <c>handles</c> group that declares NO <c>rejects</c> contract cannot
    /// reject, and analysis refuses a row of its facts claiming one
    /// (TRULIC2007), earlier than emission. So the manifest emitter's total
    /// fold is never reached with a rejection expectation. Re-expressed from a
    /// projection row, which the parser refused (#744, D5).
    /// </summary>
    [Fact]
    public void ARowOfFactsWithoutAContract_IsRefusedBeforeItCanBeEmitted()
    {
        var source = """
            module Probe.ContractFreeReadModel

            error LedgerError {
              Overdrawn(Attempted: Integer)
            }

            union LedgerEvent {
              Deposited(Amount: Integer)
            }

            shape Ledger {
              Balance: Integer

              transitions {
                init { Balance: 0 }

                LedgerEvent {
                  Deposited evt: _ => with { Balance: Balance + evt.Amount }
                }

                verify "deposits accumulate" {
                  [ LedgerEvent.Deposited { Amount: 30 } ] is { Balance: 30 }
                }

                verify "the row under test" {
                  [ LedgerEvent.Deposited { Amount: 30 } ] rejects LedgerError.Overdrawn
                }
              }
            }
            """;

        var refusal = Assert.Single(
            SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics,
            d => d.Severity == Diagnostics.DiagnosticSeverity.Error);

        Assert.Equal(Diagnostics.DiagnosticCodes.UndeclaredRejection, refusal.Code);
        Assert.Contains("declares no `rejects` clause", refusal.Message);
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
