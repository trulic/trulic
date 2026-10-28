using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A fact's head and an arrow's source are patterns of #1241's D16 grammar
/// (#744): <c>Captured c</c> binds the whole value, <c>Captured(amount)</c>
/// binds by position, <c>Captured { Amount: a }</c> by field, and
/// <c>Captured</c> names the case alone; a type case is named by its type,
/// a closed generic one too (<c>List&lt;Integer&gt; xs</c>). A pattern binds
/// names only: a condition is the arrow's <c>when</c> guard (TRULIC1014). A
/// source list's patterns bind the same names with the same types
/// (TRULIC2174). A <c>never</c> claim names states.
/// </summary>
public class TransitionPatternTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source)
    {
        var (module, parsed) = TrulicParser.TryParse(source);
        return module is null || parsed.Any(d => d.Severity == DiagnosticSeverity.Error)
            ? parsed
            : SemanticAnalyzer.Analyze([module]).Diagnostics;
    }

    private static List<string> Errors(string source) =>
        [.. Analyze(source)
            .Where(d => d.Severity == DiagnosticSeverity.Error
                && d.Code is not (DiagnosticCodes.MissingHappyPathVerification or DiagnosticCodes.MissingRejectionVerification))
            .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}")];

    private const string Ledger = """
        module Test.Ledger

        shape Chargeback {
          Amount: Integer
        }

        union Pay(Chargeback, List<Integer>) {
          Captured(Amount: Integer)
          Adjusted(Amount: Integer, Reason: String)
          Voided
        }

        shape Ledger {
          Total: Integer
          Count: Integer

          transitions {
            init { Total: 0, Count: 0 }
            Pay {
        {{facts}}
            }

            verify "ledger" {
              [Pay.Captured(5), Pay.Adjusted { Amount: 2, Reason: "fee" }, Chargeback { Amount: 3 }] is { Total: 4, Count: 1 }
              [Pay.Captured(5), Pay.Voided] is { Total: 0, Count: 0 }
              [[1, 2, 3]] is { Total: 3, Count: 0 }
            }
          }
        }
        """;

    private const string AllHeads =
        "      Captured(amount): _ => with { Total: Total + amount }\n"
        + "      Adjusted { Amount: a, Reason: _ }: _ => with { Total: Total + a, Count: Count + 1 }\n"
        + "      Chargeback cb: _ => with { Total: Total - cb.Amount }\n"
        + "      List<Integer> xs: _ => with { Total: Total + xs.length() }\n"
        + "      Voided: _ => with { Total: 0 }";

    private static string Facts(string facts) => Ledger.Replace("{{facts}}", facts, StringComparison.Ordinal);

    private static HandlesGroup GroupOf(string source) =>
        TrulicParser.Parse(source).Declarations.OfType<ShapeDecl>().Single(s => s.Name == "Ledger").Transitions!.Handles.Single();

    [Fact]
    public void AFactsHead_IsAPattern_ThatNamesItsCase()
    {
        var facts = GroupOf(Facts(AllHeads)).Facts;

        Assert.Equal(["Captured", "Adjusted", "Chargeback", "List<Integer>", "Voided"], facts.Select(f => f.Name));
        Assert.IsType<CallExpr>(facts[0].HeadPattern);
        Assert.IsType<ConstructExpr>(facts[1].HeadPattern);
        Assert.Equal("cb", facts[2].Binding);
        Assert.Equal("xs", facts[3].Binding);
        Assert.Null(facts[0].Binding);
        Assert.Null(facts[4].Binding);
    }

    [Fact]
    public void EveryHeadForm_BindsItsNames_TypedByTheCaseItMatches()
    {
        Assert.Empty(Errors(Facts(AllHeads)));
    }

    [Fact]
    public void APositionalHead_BindsThePayloadField_AndReadsOnlyItsType()
    {
        var errors = Errors(Facts(AllHeads.Replace("Total + amount }", "Total + amount.Missing }", StringComparison.Ordinal)));

        Assert.Contains(errors, e => e.Contains("'Missing'", StringComparison.Ordinal));
    }

    /// <summary>A positional head is checked as a <c>match</c> arm's is:
    /// its arity against the payload, and two or more fields by name.</summary>
    [Fact]
    public void APositionalHeadsArity_IsCheckedAsAMatchArmsIs()
    {
        var wrong = Errors(Facts(AllHeads.Replace("Captured(amount)", "Captured(amount, extra)", StringComparison.Ordinal)));
        Assert.Contains(wrong, e => e.StartsWith(DiagnosticCodes.PositionalVariantArity, StringComparison.Ordinal));

        var named = Errors(Facts(AllHeads.Replace("Adjusted { Amount: a, Reason: _ }", "Adjusted(a, r)", StringComparison.Ordinal)));
        Assert.Contains(named, e => e.StartsWith(DiagnosticCodes.PositionalVariantConstruction, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Captured(5)", "5")]
    [InlineData("Adjusted { Amount: 2, Reason: _ }", "2")]
    public void AHeadThatTestsAValue_IsReserved_AndPointsAtTheGuard(string head, string test)
    {
        var source = Facts(AllHeads.Replace(
            head.StartsWith("Captured", StringComparison.Ordinal) ? "Captured(amount)" : "Adjusted { Amount: a, Reason: _ }",
            head, StringComparison.Ordinal));

        var error = Assert.Single(Analyze(source), d => d.Code == DiagnosticCodes.ReservedTransitionForm);
        Assert.Contains($"`{test}` tests a value", error.Message, StringComparison.Ordinal);
        Assert.Contains("`when` guard", error.Help, StringComparison.Ordinal);
    }

    private const string Rooms = """
        module Test.Rooms

        error RoomError {
          Late
          Empty
        }

        union Desk {
          Opened(Guest: Integer)
          Tick
        }

        union Room {
          Free
          Hold(Until: Integer)
          Booked(Guest: Integer)
          Named(Guest: String)
          Staying(Guest: Integer)

          transitions {
            init Free
            Reserve(until: Integer): Free => Hold(until)
            Confirm(guest: Integer, now: Integer) {
              Hold h => Booked(guest) when h.Until >= now
              otherwise rejects RoomError.Late
            }
            Arrive: Booked(g) => Staying(g)
            Name(n: String): Free => Named(n)
            Leave {
              {{leave}}
              otherwise rejects RoomError.Empty
            }
            Desk {
              Opened(guest): Free => Booked(guest)
              Opened(guest): Booked(g) => Staying(g) when g == guest
              Opened: _ => unchanged
              Tick: Hold { Until: u } => Free when u < 3
              Tick: _ => unchanged
            }

            verify "rooms" {
              Reserve(Free, 10) == Hold(10)
              Confirm(Hold(10), 7, 5) == Booked(7)
              Confirm(Hold(10), 7, 11) rejects RoomError.Late
              Confirm(Free, 7, 1) rejects NotAllowed
              Arrive(Booked(7)) == Staying(7)
              Name(Free, "Ada") == Named("Ada")
              Leave(Staying(7)) == Free
              Leave(Booked(0)) rejects RoomError.Empty
              [Desk.Opened(4)] == Booked(4)
              [Desk.Opened(4), Desk.Opened(4)] == Staying(4)
              [Desk.Tick] from Hold(2) == Free
              [Desk.Tick] from Hold(5) == Hold(5)
            }
          }
        }
        """;

    private const string Leave = "[Booked(g), Staying { Guest: g }] => Free when g > 0";

    private static string Room(string leave = Leave) => Rooms.Replace("{{leave}}", leave, StringComparison.Ordinal);

    [Fact]
    public void ASource_IsAPattern_ThatNamesItsState_AndBinds()
    {
        var union = TrulicParser.Parse(Room()).Declarations.OfType<UnionDecl>().Single(u => u.Name == "Room");
        var confirm = union.Transitions!.Entries.Single(e => e.Name == "Confirm").Arrows[0];
        var leave = union.Transitions.Entries.Single(e => e.Name == "Leave").Arrows[0];
        var reserve = union.Transitions.Entries.Single(e => e.Name == "Reserve").Arrows[0];

        Assert.Equal(["Hold"], confirm.SourceVariants);
        Assert.IsType<BindingPattern>(Assert.Single(confirm.SourcePatterns!));
        Assert.Equal(["Booked", "Staying"], leave.SourceVariants);
        Assert.Equal(2, leave.SourcePatterns!.Count);
        Assert.Null(reserve.SourcePatterns);
    }

    [Fact]
    public void SourcesAndHeads_BindForTheGuardTheTargetAndTheChecks()
    {
        Assert.Empty(Errors(Room()));
    }

    [Fact]
    public void ASourceBinding_ReadsOnlyTheFieldsOfItsState()
    {
        var errors = Errors(Room().Replace("h.Until >= now", "h.Guest >= now", StringComparison.Ordinal));

        Assert.Contains(errors, e => e.Contains("'Guest'", StringComparison.Ordinal));
    }

    [Fact]
    public void ASourceListsPatterns_ThatBindDifferentNames_AreRefused()
    {
        var error = Assert.Single(
            Errors(Room("[Booked(g), Staying(s)] => Free when g > 0")),
            e => e.StartsWith(DiagnosticCodes.SourcePatternBindingsDiffer, StringComparison.Ordinal));

        Assert.Contains("`Booked(g)` binds `g`", error, StringComparison.Ordinal);
        Assert.Contains("`Staying(s)` binds `s`", error, StringComparison.Ordinal);
    }

    [Fact]
    public void ASourceListsPatterns_ThatBindANameAtTwoTypes_AreRefused()
    {
        var error = Assert.Single(
            Errors(Room("[Booked(g), Named(g)] => Free")),
            e => e.StartsWith(DiagnosticCodes.SourcePatternBindingsDiffer, StringComparison.Ordinal));

        Assert.Contains("`g` is `Integer` in `Booked(g)` and `String` in `Named(g)`", error, StringComparison.Ordinal);
    }

    [Fact]
    public void ASourceList_WhoseOtherSourcesNameTheirStatesAlone_BindsNothingTheyLack()
    {
        var error = Assert.Single(
            Errors(Room("[Booked(g), Staying] => Free when g > 0")),
            e => e.StartsWith(DiagnosticCodes.SourcePatternBindingsDiffer, StringComparison.Ordinal));

        Assert.Contains("`Staying` binds nothing", error, StringComparison.Ordinal);
    }

    [Fact]
    public void ASourceThatTestsAValue_IsReserved()
    {
        var error = Assert.Single(
            Analyze(Room().Replace("Tick: Hold { Until: u } => Free when u < 3", "Tick: Hold(2) => Free", StringComparison.Ordinal)),
            d => d.Code == DiagnosticCodes.ReservedTransitionForm);

        Assert.Contains("`2` tests a value", error.Message, StringComparison.Ordinal);
    }

    /// <summary>A head or a source names a case, then binds (#744 with
    /// #1241, D16): an expression over a case name names none, and the parser says
    /// so with the spelling that binds (local review N1 of c90d0c02).</summary>
    [Theory]
    [InlineData("a fact's head names a case, found `Opened[0]`", "name the case, and bind its value after it: `Captured c: ...`",
        "Opened(guest): Free => Booked(guest)", "Opened[0]: Free => Booked(5)")]
    [InlineData("a source names a case, found `Hold + 1`", "start the arrow from a state, and bind its value after it: `Hold h => ...`",
        "Tick: Hold { Until: u } => Free when u < 3", "Tick: Hold + 1 => Free")]
    public void AHeadOrASourceThatNamesNoCase_IsAParseError_ThatShowsTheBindingSpelling(
        string message, string help, string written, string unnamed)
    {
        var source = Room().Replace(written, unnamed, StringComparison.Ordinal);
        Assert.Contains(unnamed, source, StringComparison.Ordinal);

        var error = Assert.Single(Analyze(source), d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(message, error.Message);
        Assert.Equal(help, error.Help);
        Assert.Equal(source.Split('\n').ToList().FindIndex(line => line.Contains(unnamed, StringComparison.Ordinal)) + 1, error.Location.Line);
    }

    /// <summary>A comparison sub-pattern tests a value too, at a head and at
    /// a source. It is refused where it is read, before any operand is
    /// supplied for it: no tree a head or a source returns holds one.</summary>
    [Theory]
    [InlineData("head", "Opened(guest): Free => Booked(guest)", "Opened(>= 5): Free => Booked(5)")]
    [InlineData("source", "Tick: Hold { Until: u } => Free when u < 3", "Tick: Hold(< 3) => Free")]
    public void AComparisonSubPattern_IsReserved_AndPointsAtTheGuard(string role, string written, string comparison)
    {
        var error = Assert.Single(
            Analyze(Room().Replace(written, comparison, StringComparison.Ordinal)),
            d => d.Code == DiagnosticCodes.ReservedTransitionForm);

        Assert.Contains(role == "head" ? "a fact's head pattern binds names" : "a source pattern binds names", error.Message, StringComparison.Ordinal);
        Assert.Contains("a comparison", error.Message, StringComparison.Ordinal);
        Assert.Contains("`when` guard", error.Help, StringComparison.Ordinal);
    }

    [Fact]
    public void ANeverClaim_NamesStates_NotPatterns()
    {
        var diagnostics = Analyze(Room().Replace("    init Free", "    init Free\n    never Staying(g) => Hold", StringComparison.Ordinal));

        var error = Assert.Single(diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("`never`", StringComparison.Ordinal));
        Assert.Contains("names states", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheFormatter_KeepsHeadsAndSourcesAsWritten()
    {
        foreach (var source in new[] { Facts(AllHeads), Room() })
        {
            var formatted = Formatter.FormatOrThrow(source, new FormattingOptions(LineWidth: 200, IndentStyle: IndentStyle.Spaces2));
            Assert.Contains("Captured(amount): _ =>", Facts(AllHeads), StringComparison.Ordinal);
            Assert.Equal(source.ReplaceLineEndings("\n").TrimEnd(), formatted.ReplaceLineEndings("\n").TrimEnd());
        }
    }

    // ---- TRULIC2160: the retired `Case(name)` head ------------------------

    [Theory]
    [InlineData("Captured(c): _ => with { Total: Total + c.Amount }", "Captured c")]
    [InlineData("Chargeback(cb): _ => with { Total: Total - cb.Amount }", "Chargeback cb")]
    [InlineData("Voided(v): _ => with { Total: 0 }", "Voided v")]
    [InlineData("Adjusted(x): _ => with { Total: Total + x.Amount }", "Adjusted x")]
    public void ARetiredHead_IsTRULIC2160_ReadAsTheWholeValue_AndFixed(string retired, string fixedHead)
    {
        var name = retired[..retired.IndexOf('(')];
        var source = Facts(string.Join("\n", AllHeads.Split('\n')
            .Select(line => line.TrimStart().StartsWith(name, StringComparison.Ordinal) ? "      " + retired : line)));

        var errors = Errors(source);
        var error = Assert.Single(errors);
        Assert.StartsWith(DiagnosticCodes.RetiredTransitionSpelling, error, StringComparison.Ordinal);
        Assert.Contains($"Write `{fixedHead}`", error, StringComparison.Ordinal);

        var rewritten = RetiredFactBindings.Rewrite([source]).Single();
        Assert.Equal(1, rewritten.Applied);
        Assert.Contains($"      {fixedHead}: _ =>", rewritten.Output, StringComparison.Ordinal);
        Assert.Empty(Errors(rewritten.Output));
    }

    /// <summary>A head of one payload field whose arrows read the name as
    /// the field's value is the positional binding it spells.</summary>
    [Fact]
    public void AOneFieldHead_ThatReadsTheFieldsValue_IsThePositionalBinding()
    {
        var source = Facts(AllHeads);

        Assert.Empty(Errors(source));
        Assert.Equal(0, RetiredFactBindings.Rewrite([source]).Single().Applied);
    }

    /// <summary>
    /// A one-field head whose field is a record with a field of the read's
    /// name is the positional binding it spells (Codex on ef640db8): with
    /// <c>Captured(Amount: Payload)</c>, <c>c.Amount</c> reads the payload's
    /// <c>Amount</c>, an <c>Integer</c>, so the head is no retired spelling,
    /// and <c>compile fix</c> leaves it, since <c>Captured c</c> would read
    /// <c>c.Amount</c> as the <c>Payload</c>. The twin, whose record has no
    /// field of that name and whose arrow reads <c>c.Amount</c> as the
    /// <c>Payload</c>, is retired, and the fix compiles.
    /// </summary>
    [Theory]
    [InlineData("Amount", "Total: Total + c.Amount", false)]
    [InlineData("Value", "Last: c.Amount", true)]
    public void AOneFieldHead_ThatReadsAFieldOfItsRecord_IsThePositionalBinding(string payloadField, string update, bool retired)
    {
        var source = $$"""
            module Test.Payloads

            shape Payload {
              {{payloadField}}: Integer
            }

            union Pay {
              Captured(Amount: Payload)
              Voided
            }

            shape Ledger {
              Total: Integer
              Last: Payload

              transitions {
                init { Total: 0, Last: Payload { {{payloadField}}: 0 } }
                Pay {
                  Captured(c): _ => with { {{update}} }
                  Voided: _ => unchanged
                }
              }
            }
            """;

        var errors = Errors(source);
        if (retired)
        {
            Assert.StartsWith(DiagnosticCodes.RetiredTransitionSpelling, Assert.Single(errors), StringComparison.Ordinal);
            var rewritten = RetiredFactBindings.Rewrite([source]).Single();
            Assert.Equal(1, rewritten.Applied);
            Assert.Empty(Errors(rewritten.Output));
        }
        else
        {
            Assert.Empty(errors);
            Assert.Equal(0, RetiredFactBindings.Rewrite([source]).Single().Applied);
        }
    }

    /// <summary>
    /// A read of the head's name under a binder that rebinds it is not a
    /// read of the head's binding (Codex on c90d0c02): in
    /// <c>Items.map(c =&gt; c.Amount)</c> and in a match arm
    /// <c>Some(c) =&gt; c.Amount</c>, <c>c</c> is the lambda's or the arm's,
    /// an <c>Item</c> with an <c>Amount</c>. So <c>Captured(c)</c>, whose own
    /// reads take <c>c</c> as the <c>Integer</c> it holds, is the positional
    /// binding it spells, and <c>compile fix</c> leaves it, where rewriting
    /// it to <c>Captured c</c> would change what the outer reads mean. The
    /// twin reads <c>c.Amount</c> outside the shadow and stays retired.
    /// </summary>
    [Theory]
    [InlineData("Total + c + Items.map(c => c.Amount).length()", false)]
    [InlineData("Total + c + match Last { Some(c) => c.Amount, None => 0 }", false)]
    [InlineData("Total + c.Amount + Items.map(c => c.Amount).length()", true)]
    public void AReadUnderABinderThatRebindsTheHeadsName_IsNotTheHeadsRead(string total, bool retired)
    {
        var source = $$"""
            module Test.Shadow

            shape Item {
              Amount: Integer
            }

            union Pay {
              Captured(Amount: Integer)
              Voided
            }

            shape Ledger {
              Total: Integer
              Items: List<Item>
              Last: Option<Item>

              transitions {
                init { Total: 0, Items: [], Last: None }
                Pay {
                  Captured(c): _ => with { Total: {{total}} }
                  Voided: _ => unchanged
                }
              }
            }
            """;

        var rewritten = RetiredFactBindings.Rewrite([source]).Single();
        if (retired)
        {
            Assert.Contains(Errors(source), e => e.StartsWith(DiagnosticCodes.RetiredTransitionSpelling, StringComparison.Ordinal));
            Assert.Equal(1, rewritten.Applied);
        }
        else
        {
            Assert.Empty(Errors(source));
            Assert.Equal(0, rewritten.Applied);
        }
    }

    /// <summary>
    /// A one-field head whose positional reading is ill-typed where the
    /// whole-value reading fits is the retired spelling (#744 with #1241,
    /// D16; local review B3 and N3 of c90d0c02): before D16 it bound the
    /// event, and the program compiled. <c>c.Amount</c> at a <c>Payload</c>
    /// field reads the payload's <c>Amount</c>, an <c>Integer</c>, by
    /// position; <c>Big(c)</c> and <c>Last: c</c> read an <c>Integer</c>
    /// where an <c>Ev</c> is required. Each is TRULIC2160 alone, and
    /// <c>compile fix</c> writes the whole-value head, which compiles.
    /// </summary>
    [Theory]
    [InlineData("Payload", "Captured(Amount: Payload)", "", "with { Last: c.Amount }", "Payload { Amount: 0 }", "Ev.Captured(Payload { Amount: 5 })")]
    [InlineData("Ev", "Captured(Amount: Integer)", "when Big(c)", "with { Last: c }", "Ev.Shipped", "Ev.Captured(50)")]
    public void AOneFieldHead_WhosePositionalReadingIsIllTyped_IsTheRetiredSpelling(
        string last, string captured, string guard, string with, string seed, string fact)
    {
        var source = $$"""
            module Test.Migrate

            shape Payload {
              Amount: Integer
            }

            union Ev {
              {{captured}}
              Shipped
            }

            union Status {
              Draft
              Paid
            }

            pure Big(e: Ev): Boolean {
              return match e {
                Ev.Shipped => false
                _ => true
              };
            }

            shape Order {
              Status: Status
              Last: {{last}}

              transitions on Status {
                init { Status: Draft, Last: {{seed}} }
                Ev {
                  Captured(c) {
                    Draft => Paid {{guard}}
                      {{with}}
                    _ => unchanged
                  }
                  Shipped: _ => unchanged
                }

                verify "rows" {
                  [{{fact}}] is { Status: Paid }
                }
              }
            }
            """;

        Assert.StartsWith(DiagnosticCodes.RetiredTransitionSpelling, Assert.Single(Errors(source)), StringComparison.Ordinal);
        var rewritten = RetiredFactBindings.Rewrite([source]).Single();
        Assert.Equal(1, rewritten.Applied);
        Assert.Contains("Captured c {", rewritten.Output, StringComparison.Ordinal);
        Assert.Empty(Errors(rewritten.Output));
    }

    private const string ParameterAndSourceBindOneName = """
        module Exp.ParamClash

        union S {
          Free
          Hold(Until: Integer)

          transitions {
            init Free
            Park(u: Integer): Free => Hold(u)
            Bump(u: Integer): Hold(u) => Hold(u + 1)

            verify "v" {
              Park(Free, 1) == Hold(1)
              Bump(Hold(1), 5) == Hold(2)
            }
          }
        }
        """;

    private const string HeadAndSourceBindOneName = """
        module Exp.HeadSourceClash

        union Ev {
          Captured(Amount: Integer)
        }

        union S {
          Draft
          Hold(Until: Integer)
          Paid

          transitions {
            init Draft
            Park(u: Integer): Draft => Hold(u)

            Ev {
              Captured(a) {
                Hold(a) => Paid when a > 0
                _ => unchanged
              }
            }

            verify "v" {
              [Ev.Captured(5)] from Hold(3) == Paid
              [Ev.Captured(0)] == Draft
            }
          }
        }
        """;

    private const string WholeBindingAndSourceBindOneName = """
        module Exp.WholeSourceClash

        union Ev {
          Captured(Amount: Integer)
        }

        union S {
          Draft
          Hold(Until: Integer)
          Paid

          transitions {
            init Draft
            Park(u: Integer): Draft => Hold(u)

            Ev {
              Captured c {
                Hold(c) => Paid when c.Amount > 0
                _ => unchanged
              }
            }

            verify "v" {
              [Ev.Captured(5)] from Hold(3) == Paid
              [Ev.Captured(0)] == Draft
            }
          }
        }
        """;

    /// <summary>
    /// One name an arrow reads names one value (#744 with #1241, D16; local
    /// review B2 of c90d0c02): a source pattern that binds the name of the
    /// transition's parameter, of the fact head's binder, or of the fact's
    /// whole-value binding is TRULIC2003 at the source's binder, naming both,
    /// rather than two declarations of the name in the generated C#.
    /// </summary>
    [Theory]
    [InlineData(nameof(ParameterAndSourceBindOneName), "`u` is bound twice on this arrow: by the parameter `u` of `Bump` and by the source `Hold(u)`", "Hold(u) => Hold(u + 1)")]
    [InlineData(nameof(HeadAndSourceBindOneName), "`a` is bound twice on this arrow: by the head `Captured(a)` and by the source `Hold(a)`", "Hold(a) => Paid")]
    [InlineData(nameof(WholeBindingAndSourceBindOneName), "`c` is bound twice on this arrow: by the head `Captured c` and by the source `Hold(c)`", "Hold(c) => Paid")]
    public void ASourceBinder_ThatRebindsANameTheArrowAlreadyBinds_IsTRULIC2003(string fixture, string message, string arrow)
    {
        var source = (string)typeof(TransitionPatternTests)
            .GetField(fixture, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        var error = Assert.Single(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.DuplicateDeclaration, error.Code);
        Assert.StartsWith(message, error.Message, StringComparison.Ordinal);
        var line = source.Split('\n').ToList().FindIndex(l => l.Contains(arrow, StringComparison.Ordinal));
        Assert.Equal(line + 1, error.Location.Line);
    }

    private static string ReservedBinders(string bump, string head, string factSource) => $$"""
        module Exp.SelfBinder

        union Ev {
          Captured(Amount: Integer)
        }

        union S {
          Free
          Hold(Until: Integer)
          Paid

          transitions {
            init Free
            Park(u: Integer): Free => Hold(u)
            Bump: {{bump}}

            Ev {
              {{head}} {
                {{factSource}}
                _ => unchanged
              }
            }

            verify "v" {
              Park(Free, 1) == Hold(1)
              Bump(Hold(1)) == Hold(2)
              [Ev.Captured(5)] from Hold(3) == Paid
              [Ev.Captured(0)] == Free
            }
          }
        }
        """;

    private const string CapabilityBinder = """
        module Exp.CapabilityBinder

        union St {
          Draft
          Timed(At: Instant)
        }

        shape Order {
          Status: St
          Note: String

          transitions on Status {
            using [Moment]
            Stamp: Draft => Timed(Moment)
            Restamp: Timed(moment) => Timed(moment)
          }
        }
        """;

    /// <summary>
    /// A head or a source cannot bind a name the generated code already
    /// gives the arrow (#744 with #1241, D16; local recheck R1 of
    /// 5d25a5ed, repro e17d): <c>self</c>, the host every transition takes,
    /// <c>event</c>, the fact <c>Apply</c> takes, and a capability of the
    /// block, which the entry takes by its camel-cased name. Each is
    /// TRULIC2003 at the binder, as a match arm's binder is renamed away
    /// from the same names (MatchBindingShadowRenamer); it reached C# as
    /// TRULIC0001.
    /// </summary>
    [Theory]
    [InlineData("a command's source", "Hold(self) => Hold(self + 1)", "Captured(a)", "Hold(u) => Paid when a > u", "`self` names the host a transition takes, so the source `Hold(self)` cannot bind it", "Hold(self)")]
    [InlineData("a command's field binder", "Hold { Until: self } => Hold(self + 1)", "Captured(a)", "Hold(u) => Paid when a > u", "`self` names the host a transition takes, so the source `Hold { Until: self }` cannot bind it", "Hold { Until: self }")]
    [InlineData("a fact's positional head", "Hold(n) => Hold(n + 1)", "Captured(event)", "Hold(u) => Paid when event > u", "`event` names the fact `Apply` takes, so the head `Captured(event)` cannot bind it", "Captured(event)")]
    [InlineData("a fact's whole head", "Hold(n) => Hold(n + 1)", "Captured self", "Hold(u) => Paid when self.Amount > u", "`self` names the host a transition takes, so the head `Captured self` cannot bind it", "Captured self")]
    [InlineData("a fact's field head", "Hold(n) => Hold(n + 1)", "Captured { Amount: event }", "Hold(u) => Paid when event > u", "`event` names the fact `Apply` takes, so the head `Captured { Amount: event }` cannot bind it", "Captured { Amount: event }")]
    [InlineData("a fact's source", "Hold(n) => Hold(n + 1)", "Captured(a)", "Hold(event) => Paid when a > event", "`event` names the fact `Apply` takes, so the source `Hold(event)` cannot bind it", "Hold(event) => Paid")]
    public void AHeadOrASource_ThatBindsANameTheGeneratedCodeTakes_IsTRULIC2003(
        string site, string bump, string head, string factSource, string message, string at)
    {
        Assert.NotEmpty(site);
        var source = ReservedBinders(bump, head, factSource);
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        var error = Assert.Single(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.DuplicateDeclaration, error.Code);
        Assert.StartsWith(message, error.Message, StringComparison.Ordinal);
        var line = source.Split('\n').ToList().FindIndex(l => l.Contains(at, StringComparison.Ordinal));
        Assert.Equal(line + 1, error.Location.Line);
    }

    [Fact]
    public void ASourceBinder_NamedLikeACapabilityOfTheBlock_IsTRULIC2003()
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(CapabilityBinder)]);
        var error = Assert.Single(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.DuplicateDeclaration, error.Code);
        Assert.StartsWith("`moment` names the capability `Moment` the transition takes, so the source `Timed(moment)` cannot bind it",
            error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The docs show a head and a source as written (#744 with #1241, D16):
    /// the page's row of a fact names its head pattern and the arrow's
    /// source patterns, and docs.json carries them as <c>head</c> and
    /// <c>patterns</c>, so a reader of either sees what the arrow binds.
    /// </summary>
    [Fact]
    public void TheDocs_ShowEachHeadAndSourceAsWritten()
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(Room())]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error
            && d.Code is not (DiagnosticCodes.MissingHappyPathVerification or DiagnosticCodes.MissingRejectionVerification));

        var markdown = Trulic.Compiler.CodeGen.DocumentationMarkdownEmitter.Emit(analysis.Modules[0], config: null, externTaint: null, out _);
        Assert.Contains("| `Opened(guest)` | `Booked(g) => Staying(g) when g == guest` |", markdown, StringComparison.Ordinal);
        Assert.Contains("| `Tick` | `Hold { Until: u } => Free when u < 3` |", markdown, StringComparison.Ordinal);

        var json = Trulic.Compiler.CodeGen.DocumentationJsonEmitter.Emit(analysis.Modules, analysis);
        Trulic.Compiler.Tests.CodeGen.DocArtifactSchemaTests.AssertConformsToSchema(json);
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var desk = doc.RootElement.GetProperty("modules")[0].GetProperty("unions").EnumerateArray()
            .Single(u => u.GetProperty("name").GetString() == "Room")
            .GetProperty("transitionGraph").GetProperty("handles")[0].GetProperty("members");
        var opened = desk.EnumerateArray().Where(m => m.GetProperty("name").GetString() == "Opened").ToList();
        Assert.Equal("Opened(guest)", opened[0].GetProperty("head").GetString());
        Assert.False(opened[0].TryGetProperty("binding", out _));
        Assert.False(opened[0].GetProperty("arrows")[0].TryGetProperty("patterns", out _));
        var staying = opened[1].GetProperty("arrows")[0];
        Assert.Equal("Booked(g)", staying.GetProperty("patterns").GetProperty("Booked").GetString());
        Assert.False(opened[2].TryGetProperty("head", out _));
    }

    /// <summary>A name a head or a source binds the whole value to is a
    /// value-name site, at the name, as a match arm's is, so a rename that
    /// would capture it declines.</summary>
    [Fact]
    public void ANameAPatternBindsTheWholeValueTo_IsAValueNameSite()
    {
        var room = ValueNameCase.Sites(TrulicParser.Parse(Room()));
        Assert.Contains(room, site => site is { Kind: "source binding", Name: "h", Location: { Line: 24, Column: 12 } });

        var ledger = ValueNameCase.Sites(TrulicParser.Parse(Facts(AllHeads)));
        Assert.Contains(ledger, site => site is { Kind: "fact binding", Name: "cb" });
        Assert.Contains(ledger, site => site is { Kind: "fact binding", Name: "xs" });
    }

    /// <summary>
    /// A target that names the whole state its source binds (<c>Same: Hold h
    /// =&gt; h</c>, #744; Fable recheck of d6450973) enters the case the
    /// source names, as a type case's value does: the arrow carries it, the
    /// graph draws <c>Hold</c> to <c>Hold</c>, and the diagram does not warn
    /// that <c>h</c> is no state (TRULIC2037).
    /// </summary>
    [Fact]
    public void ATargetThatNamesTheSourcesWholeBinding_EntersTheSourcesCase()
    {
        const string source = """
            module Test.Rooms

            union Room {
              Free
              Hold(Until: Integer)

              transitions {
                init Free
                Park(n: Integer): Free => Hold(n)
                Same: Hold h => h

                verify "v" {
                  Park(Free, 1) == Hold(1)
                  Same(Hold(1)) == Hold(1)
                }
              }
            }
            """;
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Code == DiagnosticCodes.UnknownTransitionState);
        var union = analysis.Modules[0].Declarations.OfType<UnionDecl>().Single(u => u.Name == "Room");
        var same = union.Transitions!.Entries.Single(e => e.Name == "Same").Arrows.Single();
        Assert.Equal("Hold", same.EnteredCase);
        var diagram = Trulic.Compiler.CodeGen.MermaidEmitter.Emit(union.Transitions, union);
        Assert.Empty(diagram.Diagnostics);
        Assert.True(TransitionGraph.Of(union.Transitions!, union).HasEdge("Hold", "Hold"));
    }
}
