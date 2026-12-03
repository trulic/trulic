using System.Reflection;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// An arm of the handling form may name a case of the success value, which it
/// tests as it would over a subject of the success type (language reference
/// §4.2, "The handling form"). Every such arm that analysis accepts compiles
/// and runs.
/// <para>
/// The grid crosses the SPELLING of the success arm (the case bare, qualified
/// by its union, under the module qualifier, through an alias of the union,
/// through the <c>Variants</c> holder, a case nested in a case's payload, a
/// record pattern that binds its field, a record pattern with a nested case,
/// a type case, and a binding with no case arm), the SUCCESS type the callee returns (a union, a union with a
/// type case, a generic union, an alias of a union, an alias of an error,
/// which is a value there, and an <c>Option</c> of a union, whose arms wrap
/// each spelling in <c>Some</c>), the ERROR the callee rejects with (declared
/// in the module of the match, in the library, a local error named like the
/// module qualifier, and a local error named like the error the success alias
/// renames), and the ORDER of the arms (the success arm first, after the error
/// arm, and after the binding, where it is unreachable).
/// </para>
/// <para>
/// Two sub-cubes are omitted: only the union with a type case has a type-case
/// cell, because a union with one emits as a wrapper whose arms take another
/// path, and the other success types are kept free of one so that the path of
/// a union of inline cases is the one they test; a binding has no success arm
/// to move, so it has the first order only.
/// </para>
/// <para>
/// Every legal cell analyses clean (an arm after the binding is the one
/// TRULIC2049 warning), compiles under Roslyn, and passes every verify row,
/// whose expectations name the arm each input reaches. A case qualified by a
/// local error of the success error's name names that local error, so the
/// call never rejects with it (TRULIC2100).
/// </para>
/// <para>
/// The axes are hand-kept: nothing enumerates the spellings of a success arm.
/// </para>
/// </summary>
public sealed class HandlingFormSuccessArmGridTests
{
    [Theory]
    [InlineData(true, "Full(flag) => flag", true, null, false)]
    [InlineData(true, "Full(true) => true\n    Full(false) => false", true, null, false)]
    [InlineData(true, "Full(flag) when flag && \"a\" == \"a\" => true\n    Full(flag) => flag", true, null, false)]
    [InlineData(true, "Full(true) => true", true, "Full", false)]
    [InlineData(true, "Full(flag) => flag", true, "Empty", false)]
    [InlineData(true, "Full(flag) when flag && \"a\" == \"a\" => true", true, "Full", true)]
    [InlineData(true, "Full(flag) => flag", false, null, false)]
    [InlineData(true, "Full(true) => true", false, "Full", false)]
    [InlineData(false, "Full(flag) => flag", false, null, false)]
    [InlineData(false, "Full(true) => true\n    Full(false) => false", false, null, false)]
    [InlineData(false, "Full(flag) when flag && \"a\" == \"a\" => true\n    Full(flag) => flag", false, null, false)]
    [InlineData(false, "Full(true) => true", false, "Full", false)]
    [InlineData(false, "Full(flag) => flag", false, "Empty", false)]
    [InlineData(false, "Full(flag) when flag && \"a\" == \"a\" => true", false, "Full", true)]
    public void UnionSuccessCoverage_AgreesWithAPlainMatch_AndChecksRejectionsSeparately(
        bool handling, string fullArms, bool hasBad, string? missingSuccess, bool hasGuard)
    {
        var host = handling
            ? """
              pure Host(s: String): Boolean
                verify "handles" {
                  ("on") == true
                  ("off") == false
                  ("empty") == true
                  ("bad") == false
                }
              """
            : """
              pure Host(s: Status): Boolean
                verify "matches" {
                  (Status.Full(true)) == true
                  (Status.Full(false)) == false
                  (Status.Empty) == true
                }
              """;
        var source = $$"""
            module Hf.Coverage

            error Fault {
              Bad
            }

            union Status {
              Full(Flag: Boolean)
              Empty
            }

            pure Risky(s: String): Status
              rejects Fault
              verify "risk" {
                ("on") == Status.Full(true)
                ("off") == Status.Full(false)
                ("empty") is Empty
                ("bad") rejects Bad
              }
            {
              if (s == "bad") { reject Bad; }
              if (s == "empty") { return Empty; }
              return Full(s == "on");
            }

            {{host}}
            {
              return match {{(handling ? "Risky(s)" : "s")}} {
                {{fullArms}}{{(missingSuccess == "Empty" ? "" : "\n    Empty => true")}}{{(hasBad ? "\n    Fault.Bad => false" : "")}}
              };
            }
            """;

        if (missingSuccess is null && (!handling || hasBad))
        {
            Assert.Equal(handling ? "run 8" : "run 7", Outcome(source));
            return;
        }

        var matchLine = Array.FindIndex(source.Split('\n'), line => line.Contains("return match", StringComparison.Ordinal)) + 1;
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        var expected = new List<(string, string, int, int)>();
        if (missingSuccess is not null)
        {
            var message = handling
                ? "Match on 'Risky(s)' does not cover its success value: add an arm that binds it "
                  + "(`v => …`) or an unguarded wildcard (_)"
                : $"Match on 'Status' does not cover variant '{missingSuccess}'";
            expected.Add(("TRULIC2077", message, matchLine, 10));
        }
        if (handling && !hasBad)
            expected.Add(("TRULIC2077", "Match on 'Fault' does not cover variant 'Bad'", matchLine, 10));
        Assert.Equal(expected.OrderBy(item => item.Item2, StringComparer.Ordinal),
            diagnostics.Where(d => d.Code != "TRULIC2097")
                .Select(d => (d.Code, d.Message, d.Location.Line, d.Location.Column))
                .OrderBy(item => item.Message, StringComparer.Ordinal));
        Assert.Equal(hasGuard ? [(matchLine + 1, 5)] : Array.Empty<(int, int)>(),
            diagnostics.Where(d => d.Code == "TRULIC2097").Select(d => (d.Location.Line, d.Location.Column)));
    }

    internal static readonly string[] Spellings =
        ["bare", "union", "module", "alias", "holder", "nested", "record", "nested record", "type case", "binding"];

    internal static readonly string[] Successes =
        ["union", "union with a type case", "generic union", "alias of a union", "error alias", "option of a union"];

    internal static readonly string[] Errors = ["local", "imported", "module namesake", "success error namesake"];

    internal static readonly string[] Orders = ["first", "after the error", "after the binding"];

    /// <summary>The spelling and the success type are the core; the error and
    /// the order are contexts.</summary>
    internal static readonly GridSample.Axes Axes = new([0, 1], 2, 3);

    internal static IEnumerable<object[]> AllCells() =>
        from spelling in Spellings
        from success in Successes
        from error in Errors
        from order in Orders
        where (spelling != "type case" || TypeOf(success).HasTypeCase)
              && (spelling != "nested record" || success == "generic union")
              && (spelling != "binding" || order == "first")
        select new object[] { spelling, success, error, order };

    public static IEnumerable<object[]> Cells() => GridSample.Of(AllCells(), Axes);

    [Fact]
    public void TheGrid_HasEveryCellLessTheOmittedSubCubes()
    {
        var full = Spellings.Length * Successes.Length * Errors.Length * Orders.Length;
        var typeCaseWithoutOne = (Successes.Length - 1) * Errors.Length * Orders.Length;
        var nestedRecordWithoutGenericPayload = (Successes.Length - 1) * Errors.Length * Orders.Length;
        var bindingOrders = Successes.Length * Errors.Length * (Orders.Length - 1);
        Assert.Equal(full - typeCaseWithoutOne - nestedRecordWithoutGenericPayload - bindingOrders, AllCells().Count());
    }

    /// <summary>
    /// Each cell's outcome, by rule: a refusal where the arm names the local
    /// namesake of the success error, and otherwise a run of every row, with the TRULIC2049
    /// warning of an arm after the binding.
    /// </summary>
    [Fact]
    public void TheOutcomes_AreTheseByKind()
    {
        var byKind = AllCells()
            .Select(cell => Expected((string)cell[0], (string)cell[1], (string)cell[2], (string)cell[3]).Split(' ')[0])
            .GroupBy(kind => kind)
            .ToDictionary(group => group.Key, group => group.Count());
        Assert.Equal(
            new Dictionary<string, int> { ["refused"] = 9, ["run"] = 543 }.OrderBy(p => p.Key),
            byKind.OrderBy(p => p.Key));
    }

    [Theory, MemberData(nameof(Cells))]
    public void EveryCell_HasItsOutcome(string spelling, string success, string error, string order)
    {
        var (library, app) = Program(spelling, success, error, order);
        Assert.Equal(Expected(spelling, success, error, order), Outcome(library, app));
    }

    public static IEnumerable<object[]> SuccessShapeCases() =>
        from handling in new[] { false, true }
        from head in new[] { "Pair", "L.Pair", "Gq.Lib.Pair" }
        from field in new[] { "Integer", "Rational" }
        from subject in new[] { "Pair", "Copy" }
        select new object[] { handling, head, field, subject };

    [Theory, MemberData(nameof(SuccessShapeCases))]
    public void ASuccessShapePattern_RunsMatchingAndFallbackRows(bool handling, string head, string field, string subject)
    {
        var (match, fallback) = field == "Rational" ? ("0.5", "1.5") : ("2", "3");
        string PairValue(string number, string value)
        {
            var pair = $"Pair {{ A: {number}, B: {value} }}";
            return subject == "Copy" ? $"Copy({pair})" : pair;
        }

        var library = $$"""
            module Gq.Lib

            /// A pair of a number and text.
            shape Pair {
              A: {{field}}
              B: String
            }

            type Copy: Pair

            /// A refusal for empty text.
            error Fault { Bad }

            /// Pairs text with a number.
            pure Paired(s: String): {{subject}}
              rejects Fault
              check s != "" rejects Fault.Bad
              verify "pair" {
                ("ab") == {{PairValue(match, "\"ab\"")}}
                ("abc") == {{PairValue(fallback, "\"abc\"")}}
                ("") rejects Fault.Bad
              }
            {
              if (s == "ab") { return {{PairValue(match, "s")}}; }
              return {{PairValue(fallback, "s")}};
            }
            """;
        var host = handling
            ? """
              pure Host(s: String): String
                verify "matches" {
                  ("ab") == "ab"
                  ("abc") == "other"
                  ("") == "bad"
                }
              """
            : $$"""
              pure Host(p: {{subject}}): String
                verify "matches" {
                  ({{PairValue(match, "\"ab\"")}}) == "ab"
                  ({{PairValue(fallback, "\"abc\"")}}) == "other"
                }
              """;
        var app = $$"""
            module Gq.App

            import Gq.Lib as L { Pair, Copy, Paired }

            {{host}}
            {
              return match {{(handling ? "Paired(s)" : "p")}} {
                {{head}} { A: {{match}}, B: b } => b{{(handling ? "\n    Bad => \"bad\"" : "")}}
                _ => "other"
              };
            }
            """;
        Assert.Equal(handling ? "run 6" : "run 5", Outcome(library, app));
    }

    public static IEnumerable<object[]> NestedAliasCases() =>
        from handling in new[] { false, true }
        from pattern in new[] { "Full(Tone.Loud)", "Full { V: Tone.Loud }" }
        from visibility in new[] { "imported", "hidden", "namesake" }
        select new object[] { handling, pattern, visibility };

    [Theory, MemberData(nameof(NestedAliasCases))]
    public void ANestedCase_MatchesTheAliasInTheInstantiatedPayload(
        bool handling, string pattern, string visibility)
    {
        const string library = """
            module Gq.Lib

            union Tone {
              Loud
              Soft
            }

            type Voice: Tone

            union Box<T> {
              Full(V: T)
              Empty
            }

            error Fault { Bad }

            pure Make(s: String): Box<Voice>
              verify "makes" {
                ("l") == Box.Full(Voice(Tone.Loud))
                ("s") == Box.Full(Voice(Tone.Soft))
              }
            {
              if (s == "l") { return Box.Full(Voice(Tone.Loud)); }
              return Box.Full(Voice(Tone.Soft));
            }

            pure Risky(s: String): Box<Voice>
              rejects Fault
              check s != "x" rejects Fault.Bad
              verify "rejects x" {
                ("l") == Make("l")
                ("x") rejects Fault.Bad
              }
            {
              return Make(s);
            }
            """;
        var import = visibility == "imported" ? ", Voice" : "";
        var local = visibility == "namesake" ? "type Voice: String\n" : "";
        var app = $$"""
            module Gq.App

            import Gq.Lib as L { Box, Tone, Make, Risky{{import}} }

            {{local}}
            pure Host(s: String): String
              verify "matches" {
                ("l") == "loud"
                ("s") == "other"{{(handling ? "\n    (\"x\") == \"bad\"" : "")}}
              }
            {
              return match {{(handling ? "Risky(s)" : "Make(s)")}} {
                {{pattern}} => "loud"{{(handling ? "\n    Bad => \"bad\"" : "")}}
                _ => "other"
              };
            }
            """;
        Assert.Equal(handling ? "run 7" : "run 6", Outcome(library, app));
    }

    [Theory]
    [InlineData(false, "Code.Low")]
    [InlineData(false, "MathError.Bad")]
    [InlineData(true, "Code.Low")]
    [InlineData(true, "MathError.Bad")]
    public void AForeignRejectionKind_IsRefusedAtItsWrittenArm(bool handling, string foreign)
    {
        var source = $$"""
            module Gq.App

            type Code: Integer
              check value > 0 rejects Low
            type Only: Integer
              check value < 100 rejects Big
            error MathError { Bad }

            pure Pick({{(handling ? "i: Integer" : "o: Option<Integer>")}}): Integer
              verify "pick" {
                {{(handling ? "(1) == 1\n    (100) == 2" : "(Some(1)) == 1\n    (None) == 2")}}
              }
            {
              return match {{(handling ? "Only(i)" : "o")}} {
                {{foreign}} => 1
                {{(handling ? "Only.Big => 2\n    value => value.Value" : "Some(value) => value\n    None => 2")}}
              };
            }
            """;
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;
        var diagnostic = Assert.Single(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.ForeignUnionVariantPattern, diagnostic.Code);
        Assert.Equal((16, 5), (diagnostic.Location.Line, diagnostic.Location.Column));
        Assert.Equal(
            $"Pattern '{foreign}' names a rejection that this match does not handle. The arm can never match.",
            diagnostic.Message);
    }

    /// <summary>
    /// A success value whose type renames an error through two aliases in two
    /// modules, beside a callee's own error of the same name: each spelling
    /// of its case compiles and runs (the PR #1501 review's two-hop cell).
    /// </summary>
    [Theory]
    [InlineData("L.Alias2.Other")]
    [InlineData("Alias2.Other")]
    [InlineData("Other")]
    public void ACaseOfAnErrorTwoAliasesAway_RunsAsASuccessArm(string arm)
    {
        const string far = """
            module Gq.Three

            /// A far fault.
            error Fault {
              Other
            }

            /// The far fault under another name.
            type Alias1: Fault
            """;
        const string library = """
            module Gq.Lib

            import Gq.Three { Alias1 }

            /// A refusal.
            error Fault {
              Bad
            }

            /// The far fault under a second name.
            type Alias2: Alias1

            /// Parses, refusing a b.
            pure Parse(s: String): Alias2
              rejects Fault
              check s != "b" rejects Fault.Bad
              verify "parses" {
                ("a") == Alias2(Alias1.Other)
                ("b") rejects Fault.Bad
              }
            {
              return Alias2(Alias1.Other);
            }
            """;
        var app = $$"""
            module Gq.App

            import Gq.Lib as L { Parse, Alias2 }

            /// Answers for each outcome of the parse.
            pure Host(s: String): String
              verify "answers" {
                ("a") == "ok"
                ("b") == "bad"
              }
            {
              return match Parse(s) {
                {{arm}} => "ok"
                L.Fault.Bad => "bad"
                _ => "other"
              };
            }
            """;
        Assert.Equal("run 4", Outcome(far, library, app));
    }

    public static TheoryData<string, string, string> PayloadOwnerCells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var visibility in new[] { "hidden", "hidden beside a local namesake", "imported" })
            foreach (var spelling in new[] { "bare", "union", "module", "record" })
                foreach (var form in new[] { "handling form", "plain match" })
                    data.Add(visibility, spelling, form);
        return data;
    }

    /// <summary>
    /// A payload binder of a success case holds the type its union declares,
    /// read in the module that declares it: a <c>match</c> on the binder
    /// compiles and runs where the import list hides that type and where a
    /// local type takes its name, as over a plain <c>match</c> (the round-one
    /// review's payload-owner cell). An import that names the type beside a
    /// local namesake is TRULIC2003 at the import, so that cell is left out.
    /// </summary>
    [Theory]
    [MemberData(nameof(PayloadOwnerCells))]
    public void APayloadBinderOfTheSuccessValue_KeepsItsDeclaringModule(string visibility, string spelling, string form)
    {
        var handling = form == "handling form";
        var rejects = handling ? "\n  rejects Fault\n  check s != \"x\" rejects Fault.Bad" : "";
        var library = $$"""
            module Gq.Lib

            /// A tone.
            union Tone {
              Loud
              Soft
            }

            /// A status.
            union Status {
              Full(T: Tone)
              Empty
            }

            /// A refusal.
            error Fault {
              Bad
            }

            /// Builds a status.
            pure Risky(s: String): Status{{rejects}}
              verify "builds" {
                ("l") == Status.Full(Tone.Loud)
                ("s") == Status.Full(Tone.Soft)
                ("") == Status.Empty{{(handling ? "\n    (\"x\") rejects Fault.Bad" : "")}}
              }
            {
              if (s == "") {
                return Status.Empty;
              }
              if (s == "l") {
                return Status.Full(Tone.Loud);
              }
              return Status.Full(Tone.Soft);
            }
            """;
        var arm = spelling switch
        {
            "bare" => "Full(t)",
            "union" => "Status.Full(t)",
            "module" => "L.Status.Full(t)",
            _ => "Status.Full { T: t }",
        };
        var import = visibility == "imported" ? "Risky, Status, Tone" : "Risky, Status";
        var namesake = visibility == "hidden beside a local namesake"
            ? "/// A local tone.\nunion Tone {\n  Loud\n  Soft\n}\n\n"
            : "";
        var app = $$"""
            module Gq.App

            import Gq.Lib as L { {{import}} }

            {{namesake}}/// Answers for each outcome of the call.
            pure Host(s: String): String
              verify "answers" {
                ("l") == "loud"
                ("s") == "soft"
                ("") == "empty"{{(handling ? "\n    (\"x\") == \"bad\"" : "")}}
              }
            {
              return match Risky(s) {
                {{arm}} => match t {
                  Loud => "loud"
                  Soft => "soft"
                }{{(handling ? "\n    L.Fault.Bad => \"bad\"" : "")}}
                _ => "empty"
              };
            }
            """;
        Assert.Equal(handling ? "run 8" : "run 6", Outcome(library, app));
    }

    /// <summary>
    /// A case bound whole (<c>Full f</c>) and matched again keeps its payload's
    /// declaring module in any <c>match</c>: beside a local namesake of the
    /// payload type, the payload binder fills a library function's slot and
    /// a nested <c>match</c> compiles and runs. Over a plain <c>match</c> and
    /// over the handling form alike, the slot drew a false TRULIC2147 and the
    /// nested <c>match</c> failed in the host (CS0029).
    /// </summary>
    [Theory]
    [InlineData("plain match", "library function")]
    [InlineData("plain match", "nested match")]
    [InlineData("handling form", "library function")]
    [InlineData("handling form", "nested match")]
    public void ACaseBoundWholeAndMatchedAgain_KeepsItsPayloadModule(string form, string use)
    {
        var handling = form == "handling form";
        var rejects = handling ? "\n  rejects Fault\n  check s != \"x\" rejects Fault.Bad" : "";
        var library = $$"""
            module Gq.Lib

            /// A tone.
            union Tone {
              Loud
              Soft
            }

            /// A status.
            union Status {
              Full(T: Tone)
              Empty
            }

            /// A refusal.
            error Fault {
              Bad
            }

            /// Names a tone.
            pure Name(t: Tone): String
              verify "names" {
                (Tone.Loud) == "loud"
                (Tone.Soft) == "soft"
              }
            {
              return match t {
                Loud => "loud"
                Soft => "soft"
              };
            }

            /// Builds a status.
            pure Risky(s: String): Status{{rejects}}
              verify "builds" {
                ("l") == Status.Full(Tone.Loud)
                ("s") == Status.Full(Tone.Soft)
                ("") == Status.Empty{{(handling ? "\n    (\"x\") rejects Fault.Bad" : "")}}
              }
            {
              if (s == "") {
                return Status.Empty;
              }
              if (s == "l") {
                return Status.Full(Tone.Loud);
              }
              return Status.Full(Tone.Soft);
            }
            """;
        var body = use == "library function"
            ? "Name(t)"
            : "match t {\n        Loud => \"loud\"\n        Soft => \"soft\"\n      }";
        var app = $$"""
            module Gq.App

            import Gq.Lib as L { Risky, Name, Status }

            /// A local tone.
            union Tone {
              Loud
              Soft
            }

            /// Answers for each outcome of the call.
            pure Host(s: String): String
              verify "answers" {
                ("l") == "loud"
                ("s") == "soft"
                ("") == "empty"{{(handling ? "\n    (\"x\") == \"bad\"" : "")}}
              }
            {
              return match Risky(s) {
                Full f => match f {
                  Full(t) => {{body}}
                  Empty => "?"
                }{{(handling ? "\n    L.Fault.Bad => \"bad\"" : "")}}
                _ => "empty"
              };
            }
            """;
        Assert.Equal(handling ? "run 10" : "run 8", Outcome(library, app));
    }

    /// <summary>
    /// Where the error union declares a kind of the success case's name, the
    /// bare name is that kind, and the case qualified by the success type, with
    /// or without the module qualifier, is TRULIC2098 (language reference §4.2).
    /// </summary>
    [Theory]
    [InlineData("Empty")]
    [InlineData("Status.Empty")]
    [InlineData("L.Status.Empty")]
    public void ACaseNamedLikeAKind_IsTheKindBare_AndRefusedQualified(string arm)
    {
        const string library = """
            module Gq.Lib

            /// A tone.
            union Tone {
              Loud
              Soft
            }

            /// A status.
            union Status {
              Full(T: Tone)
              Empty
            }

            /// A refusal that shares a case name with the status.
            error Fault {
              Empty
              Bad
            }

            /// Builds a status, refusing an x or a y.
            pure Risky(s: String): Status
              rejects Fault
              check s != "x" rejects Fault.Bad
              check s != "y" rejects Fault.Empty
              verify "builds" {
                ("") == Status.Empty
                ("l") == Status.Full(Tone.Loud)
                ("x") rejects Fault.Bad
                ("y") rejects Fault.Empty
              }
            {
              if (s == "") {
                return Status.Empty;
              }
              return Status.Full(Tone.Loud);
            }
            """;
        var app = $$"""
            module Gq.App

            import Gq.Lib as L { Status, Tone, Fault, Risky }

            /// Answers for each outcome of the call.
            pure Host(s: String): String
              verify "answers" {
                ("") == "v"
                ("l") == "v"
                ("x") == "bad"
                ("y") == "kind"
              }
            {
              return match Risky(s) {
                {{arm}} => "kind"
                Fault.Bad => "bad"
                v => "v"
              };
            }
            """;
        Assert.Equal(
            arm == "Empty"
                ? "run 8"
                : "refused TRULIC2098@15:5: Pattern 'Empty' is a variant of 'Status', not of 'Fault' — the declared "
                  + "union of match subject 'Risky(s)'. The arm can never match; qualify it with 'Fault' or remove it.",
            Outcome(library, app));
    }

    /// <summary>
    /// A member of an enum success type is a success arm in every spelling: bare
    /// and under the module qualifier it failed in the host before the rewrite
    /// qualified success arms against the success type.
    /// </summary>
    [Theory]
    [InlineData("Web")]
    [InlineData("Channel.Web")]
    [InlineData("L.Channel.Web")]
    public void AnEnumMember_RunsAsASuccessArm(string arm)
    {
        const string library = """
            module Gq.Lib

            /// A channel.
            enum Channel {
              Web
              Store
            }

            /// A refusal.
            error Fault {
              Bad
            }

            /// Picks a channel, refusing an x.
            pure Pick(s: String): Channel
              rejects Fault
              check s != "x" rejects Fault.Bad
              verify "picks" {
                ("") == Channel.Web
                ("s") == Channel.Store
                ("x") rejects Fault.Bad
              }
            {
              if (s == "") {
                return Channel.Web;
              }
              return Channel.Store;
            }
            """;
        var app = $$"""
            module Gq.App

            import Gq.Lib as L { Pick, Channel }

            /// Answers for each outcome of the call.
            pure Host(s: String): String
              verify "answers" {
                ("") == "web"
                ("s") == "other"
                ("x") == "bad"
              }
            {
              return match Pick(s) {
                {{arm}} => "web"
                L.Fault.Bad => "bad"
                v => "other"
              };
            }
            """;
        Assert.Equal("run 6", Outcome(library, app));
    }

    private sealed record SuccessType(
        string Written, string Union, string Alias, string Field, bool HasTypeCase, bool InOption = false);

    private static SuccessType TypeOf(string success) => success switch
    {
        "union" => new("Status", "Status", "LS", "T", false),
        "union with a type case" => new("Mixed", "Mixed", "LM", "T", true),
        "generic union" => new("Box<Tone>", "Box", "LB", "V", false),
        "alias of a union" => new("LS", "Status", "LS", "T", false),
        "error alias" => new("Alias", "Fault", "Alias", "T", false),
        _ => new("Option<Status>", "Status", "LS", "T", false, InOption: true),
    };

    /// <summary>The success arm a spelling writes, the inputs it takes, and
    /// what it answers; null for the binding, which writes none.</summary>
    private static (string Arm, string[] Inputs, string Answer)? SuccessArm(string spelling, SuccessType type)
    {
        (string Case, string[] Inputs, string Answer)? arm = spelling switch
        {
            "bare" => ("Empty", [""], "-"),
            "union" => ($"{type.Union}.Empty", [""], "-"),
            "module" => ($"L.{type.Union}.Empty", [""], "-"),
            "alias" => ($"{type.Alias}.Empty", [""], "-"),
            "holder" => ($"{type.Union}.Variants.Empty", [""], "-"),
            "nested" => ("Full(Tone.Loud)", ["l"], "loud"),
            "record" => ($"{type.Union}.Full {{ {type.Field}: t }}", ["l", "s"], "full"),
            "nested record" => ($"Full {{ {type.Field}: Tone.Loud }}", ["l"], "loud"),
            "type case" => ("Note n", ["n"], "n"),
            _ => null,
        };
        return arm is { } written
            ? (type.InOption ? $"Some({written.Case})" : written.Case, written.Inputs, written.Answer)
            : null;
    }

    private static string ErrorArm(string error) => error switch
    {
        "local" => "E.Bad",
        "imported" => "L.E.Bad",
        "module namesake" => "L.Bad",
        _ => "Fault.Bad",
    };

    private static string Expected(string spelling, string success, string error, string order)
    {
        var type = TypeOf(success);
        var arm = SuccessArm(spelling, type);
        var (_, app) = Program(spelling, success, error, order);
        var lines = app.Split('\n');
        if (arm is { } refused && error == "success error namesake" && success == "error alias"
            && spelling is "union" or "holder" or "record")
        {
            var (line, column) = Position(lines, refused.Arm);
            var named = spelling == "record" ? "Full" : "Empty";
            return $"refused TRULIC2100@{line}:{column}: Pattern '{named}' is not a variant of 'Fault' — the declared "
                       + "union of match subject 'Risky(s)'. The arm can never match; check the spelling or name a "
                       + "variant of 'Fault'.";
        }
        var inputs = Values(success).Count;
        // The maker, the callee's two rows, and the host's inputs plus its rejection.
        var rows = inputs + 2 + inputs + 1;
        if (arm is { } unreachable && order == "after the binding")
        {
            var (line, column) = Position(lines, unreachable.Arm);
            return $"run {rows} TRULIC2049@{line}:{column}: Match arm 3 is unreachable because arm 2 binds the "
                       + "success value of 'Risky(s)', so it matches every value the call returns";
        }
        return $"run {rows}";
    }

    private static (int Line, int Column) Position(string[] lines, string arm)
    {
        var index = Array.FindIndex(lines, l => l.TrimStart().StartsWith(arm + " =>", StringComparison.Ordinal));
        return (index + 1, lines[index].IndexOf(arm, StringComparison.Ordinal) + 1);
    }

    /// <summary>Each input the maker answers, with the value it builds.</summary>
    private static List<(string Input, string Value)> Values(string success)
    {
        var type = TypeOf(success);
        string Case(string spelled) => success switch
        {
            "alias of a union" => $"LS(Status.{spelled})",
            "error alias" => $"Alias(Fault.{spelled})",
            "option of a union" => $"Some(Status.{spelled})",
            _ => $"{type.Union}.{spelled}",
        };
        var values = new List<(string, string)> { ("", Case("Empty")), ("l", Case("Full(Tone.Loud)")) };
        if (type.HasTypeCase)
            values.Add(("n", Case("Note(Note(\"n\"))")));
        if (type.InOption)
            values.Add(("o", "None"));
        values.Add(("s", Case("Full(Tone.Soft)")));
        return values;
    }

    private static (string Library, string App) Program(string spelling, string success, string error, string order)
    {
        var type = TypeOf(success);
        var values = Values(success);
        var makerRows = string.Concat(values.Select(v => $"    (\"{v.Input}\") == {v.Value}\n"));
        var makerBody = string.Concat(values.SkipLast(1).Select(v =>
            $"  if (s == \"{v.Input}\") {{\n    return {v.Value.Replace("\"n\"", "s", StringComparison.Ordinal)};\n  }}\n"))
            + $"  return {values[^1].Value};\n";
        var errorName = error switch
        {
            "module namesake" => "L",
            "success error namesake" => "Fault",
            _ => "E",
        };
        var callee = $$"""
            /// Builds a value, refusing an x.
            pure Risky(s: String): {{type.Written}}
              rejects {{errorName}}
              check s != "x" rejects {{errorName}}.Bad
              verify "risky" {
                ("") == Make("")
                ("x") rejects {{errorName}}.Bad
              }
            {
              return Make(s);
            }

            """;
        var errorDecl = $$"""
            /// A refusal.
            error {{errorName}} {
              Bad
            }

            """;
        var imported = error == "imported";
        var library = $$"""
            module Gq.Lib

            /// A tone.
            union Tone {
              Loud
              Soft
            }

            /// A note.
            type Note: String

            /// A status.
            union Status {
              Full(T: Tone)
              Empty
            }

            /// The status under another name.
            type LS: Status

            /// A status or a note.
            union Mixed(Note) {
              Full(T: Tone)
              Empty
            }

            /// The mixed status under another name.
            type LM: Mixed

            /// A box of any value.
            union Box<T> {
              Full(V: T)
              Empty
            }

            /// A box of a tone under another name.
            type LB: Box<Tone>

            /// A fault, which a function may also return as a value.
            error Fault {
              Full(T: Tone)
              Empty
            }

            /// The fault under another name.
            type Alias: Fault

            /// Builds a value for each input.
            pure Make(s: String): {{type.Written}}
              verify "makes" {
            {{makerRows}}  }
            {
            {{makerBody}}}

            {{(imported ? errorDecl + callee : "")}}
            """;
        var faultImport = error == "success error namesake" ? "" : "Fault, ";
        var import = $"import Gq.Lib as L {{ Tone, Note, Status, LS, Mixed, LM, Box, LB, {faultImport}Alias, {(imported ? "Risky" : "Make")} }}";
        var arm = SuccessArm(spelling, type);
        var successArms = arm is { } a ? new[] { $"{a.Arm} => \"{a.Answer}\"" } : [];
        var errorArm = $"{ErrorArm(error)} => \"bad\"";
        const string binding = "v => \"v\"";
        string[] arms = order switch
        {
            "first" => [.. successArms, errorArm, binding],
            "after the error" => [errorArm, .. successArms, binding],
            _ => [errorArm, binding, .. successArms],
        };
        var reached = order == "after the binding" ? null : arm;
        var hostRows = string.Concat(values.Select(v =>
            $"    (\"{v.Input}\") == \"{(reached is { } r && r.Inputs.Contains(v.Input) ? r.Answer : "v")}\"\n"))
            + "    (\"x\") == \"bad\"\n";
        var app = $$"""
            module Gq.App

            {{import}}

            {{(imported ? "" : errorDecl + callee)}}/// Answers for each outcome of the call.
            pure Host(s: String): String
              verify "answers" {
            {{hostRows}}  }
            {
              return match Risky(s) {
            {{string.Concat(arms.Select(line => $"    {line}\n"))}}  };
            }

            """;
        return (library.Replace("\r\n", "\n", StringComparison.Ordinal), app.Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    private static string Outcome(params string[] sources)
    {
        var analysis = SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}@{d.Location.Line}:{d.Location.Column}: {d.Message}")
            .OrderBy(e => e, StringComparer.Ordinal)
            .ToList();
        if (errors.Count > 0)
            return "refused " + string.Join(" | ", errors);
        var warnings = analysis.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Warning)
            .Select(d => $" {d.Code}@{d.Location.Line}:{d.Location.Column}: {d.Message}")
            .OrderBy(w => w, StringComparer.Ordinal);
        var emitted = CodeGenPipeline.EmitProject(
            analysis.Modules, [.. sources.Select((_, i) => $"M{i}.trulic")], config: null).ToList();
        var compilation = RoslynReferences.CreateCompilation(
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)));
        var host = compilation.GetDiagnostics()
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .Select(d => d.Id)
            .Distinct()
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();
        if (host.Count > 0)
            return "host " + string.Join(" ", host);
        using var pe = new MemoryStream();
        Assert.True(compilation.Emit(pe).Success);
        var failed = EmittedManifest.EntriesIn(Assembly.Load(pe.ToArray()))
            .Select(entry =>
            {
                var context = new RecordingRunContext();
                entry.Run(context);
                return (entry.Name, context.Outcome, context.Message);
            })
            .ToList();
        var notPassed = failed.Where(row => row.Outcome != VerifyOutcome.Pass)
            .Select(row => $"{row.Name}:{row.Outcome} {row.Message}")
            .ToList();
        return notPassed.Count == 0
            ? $"run {failed.Count}{string.Concat(warnings)}"
            : "rows " + string.Join(" | ", notPassed);
    }
}
