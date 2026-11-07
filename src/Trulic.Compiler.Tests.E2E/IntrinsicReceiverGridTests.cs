using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Runtime.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The intrinsic vocabulary crossed against the receiver vocabulary, with
/// emit → Roslyn as the oracle (#810).
///
/// <para>Both axes are DERIVED from their owners. The member axis is
/// <see cref="IntrinsicMemberCalls.All"/>; the receiver axis is
/// <see cref="IntrinsicReceivers"/>'s own kinds. A name added to the vocabulary,
/// or a kind added to the table, crosses this grid with no edit here.</para>
///
/// <para>The two halves are the fire corpus and the silence corpus of
/// <c>TRULIC2122</c>. The refused half asks for the code, the message, the
/// location and the COUNT. The carried half asks that the member is silent AND
/// that its emitted C# compiles in a TYPED slot — which is what makes the table
/// gated against the emitter rather than merely beside it: a row the emitter
/// cannot lower for that receiver fails here.</para>
///
/// <para>Two cells belong to a neighbouring owner and are crossed there: a
/// <c>Bytes</c> receiver in <see cref="BytesReceiverGridTests"/>
/// (<c>TRULIC2118</c>) and a call-spelled time member in
/// <c>TemporalMemberTableTests</c> (<c>TRULIC2111</c>). This grid pins the
/// PARTITION between the three rather than restating their cells.</para>
/// </summary>
public sealed class IntrinsicReceiverGridTests
{
    /// <summary>How a receiver of each judged kind is declared, and the value a
    /// carried member is applied to. A kind with no entry is not crossed by the
    /// refusal theory, and <see cref="TheGrid_CoversEveryJudgedReceiverKind"/>
    /// is what says which ones those are.</summary>
    private static readonly IReadOnlyDictionary<string, string> Declared =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["String"] = "String",
            ["List"] = "List<Integer>",
            ["Map"] = "Map<String, Integer>",
            ["Option"] = "Option<Integer>",
            ["Integer"] = "Integer",
            ["Decimal"] = "Decimal",
            ["Rational"] = "Rational",
            ["Boolean"] = "Boolean",
            ["Uuid"] = "Uuid",
            ["Instant"] = "Instant",
            ["Duration"] = "Duration",
            ["Date"] = "Date",
            ["LocalDateTime"] = "LocalDateTime",
            ["Time"] = "Time",
            ["Locale"] = "Locale",
            ["Zone"] = "Zone",
            ["DayOfWeek"] = "DayOfWeek",
            ["CalendarDuration"] = "CalendarDuration",
        };

    /// <summary>The receiver kinds this grid actually crosses, so the gate
    /// provenance audit reads them rather than trusting the class name.</summary>
    internal static IReadOnlyCollection<string> CrossedKinds => Declared.Keys.ToList();

    /// <summary>
    /// The judged kinds this grid declares no receiver of, each with the reason
    /// no function can take one as a parameter. Stated rather than derived,
    /// because the reason is what a reader needs; the sum below is what keeps
    /// the list from growing silently.
    /// </summary>
    private static readonly Dictionary<string, string> NotDeclarable =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Result"] = "an explicit `Result` slot is extern-only (TRULIC2044)",
            ["Entry"] = "a map's entry is a type no declaration can write (§3.12); "
                + "CallbackElementGridTests crosses members on one",
        };

    /// <summary>
    /// Every carried member of a kind this grid crosses: the Trulic type the
    /// result goes into, and the expression that produces it. The slot is
    /// DECLARED, because a member whose lowering produces a value no Trulic
    /// type names is the half an untyped <c>let</c> cannot see.
    /// <para>
    /// A cell whose result no Trulic type names takes <see cref="Unslotted"/>
    /// and MUST name a reason in <see cref="UnslottedBecause"/>. Weakening the
    /// oracle is then a decision with a sentence beside it, the shape
    /// <see cref="NotDeclarable"/> already has, and
    /// <see cref="EveryUnslottedCell_SaysWhy"/> is what keeps a second one from
    /// arriving quietly.
    /// </para>
    /// </summary>
    private const string Unslotted = "";

    /// <summary>Why a carried cell binds to a <c>let</c> instead of a declared
    /// slot. One entry per <see cref="Unslotted"/> cell, asserted.</summary>
    private static readonly Dictionary<(string Kind, string Member), string> UnslottedBecause =
        new()
        {
            [("Map", "filter")] = EntryResult,
            [("Map", "sort")] = EntryResult,
            [("Map", "reduce")] = EntryResult,
            [("Map", "take")] = EntryResult,
            [("Map", "drop")] = EntryResult,
            [("Map", "min")] = EntryResult,
            [("Map", "max")] = EntryResult,
        };

    /// <summary>The reason these cells share: what the member gives back is,
    /// or holds, a map's <c>Entry&lt;K, V&gt;</c>, which the binder types and no
    /// declaration can write. §3.12 says so beside the table.</summary>
    private const string EntryResult =
        "the result is or holds an `Entry<K, V>`, which no declaration can write";

    private static readonly IReadOnlyDictionary<(string Kind, string Member), (string Result, string Apply)> Carried =
        new Dictionary<(string, string), (string, string)>()
        {
            [("String", "startsWith")] = ("Boolean", "r.startsWith(\"a\")"),
            [("String", "endsWith")] = ("Boolean", "r.endsWith(\"a\")"),
            [("String", "slice")] = ("String", "r.slice(0, 1)"),
            [("String", "Trim")] = ("String", "r.Trim"),
            [("String", "replace")] = ("String", "r.replace(\"a\", \"b\")"),
            [("String", "equalsIgnoringCase")] = ("Boolean", "r.equalsIgnoringCase(\"a\")"),
            [("String", "contains")] = ("Boolean", "r.contains(\"a\")"),
            [("String", "Length")] = ("Integer", "r.Length"),
            [("String", "split")] = ("List<String>", "r.split(\",\")"),
            [("String", "toLower")] = ("String", "r.toLower(Locale.Invariant)"),
            [("String", "toUpper")] = ("String", "r.toUpper(Locale.Invariant)"),
            [("String", "fold")] = ("Integer", "r.fold(0, acc => c => acc)"),
            [("String", "reduce")] = ("String", "r.reduce(acc => c => acc)"),
            [("String", "any")] = ("Boolean", "r.any(c => true)"),
            [("String", "exists")] = ("Boolean", "r.exists(c => true)"),
            [("String", "some")] = ("Boolean", "r.some(c => true)"),
            [("String", "all")] = ("Boolean", "r.all(c => true)"),
            [("String", "forall")] = ("Boolean", "r.forall(c => true)"),
            [("String", "every")] = ("Boolean", "r.every(c => true)"),
            [("String", "take")] = ("String", "r.take(1)"),
            [("String", "drop")] = ("String", "r.drop(1)"),
            [("String", "Reverse")] = ("String", "r.Reverse"),
            [("String", "sum")] = ("Integer", "r.sum(c => 1)"),
            [("String", "count")] = ("Integer", "r.count(c => true)"),

            [("Map", "map")] = ("List<Integer>", "r.map(kv => kv.Value)"),
            [("Map", "filter")] = (Unslotted, "r.filter(kv => true)"),
            [("Map", "sort")] = (Unslotted, "r.sort(kv => 1)"),
            [("Map", "fold")] = ("Integer", "r.fold(0, acc => kv => acc)"),
            [("Map", "reduce")] = (Unslotted, "r.reduce(acc => kv => acc)"),
            [("Map", "any")] = ("Boolean", "r.any(kv => true)"),
            [("Map", "exists")] = ("Boolean", "r.exists(kv => true)"),
            [("Map", "some")] = ("Boolean", "r.some(kv => true)"),
            [("Map", "all")] = ("Boolean", "r.all(kv => true)"),
            [("Map", "forall")] = ("Boolean", "r.forall(kv => true)"),
            [("Map", "every")] = ("Boolean", "r.every(kv => true)"),
            [("Map", "take")] = (Unslotted, "r.take(1)"),
            [("Map", "drop")] = (Unslotted, "r.drop(1)"),
            [("Map", "sum")] = ("Integer", "r.sum(kv => 1)"),
            [("Map", "count")] = ("Integer", "r.count(kv => true)"),
            [("Map", "min")] = (Unslotted, "r.min(kv => 1)"),
            [("Map", "max")] = (Unslotted, "r.max(kv => 1)"),

            [("List", "Last")] = ("Option<Integer>", "r.Last"),
            [("List", "Distinct")] = ("List<Integer>", "r.Distinct"),
            [("List", "Flatten")] = ("List<Integer>", "[r].Flatten"),
            // `join` takes a `List<String>`, and this grid's list holds `Integer`.
            [("List", "join")] = ("String", "r.map(x => x.Text).join(\",\")"),
            [("List", "add")] = ("List<Integer>", "r.add(1)"),
            [("List", "contains")] = ("Boolean", "r.contains(1)"),
            [("List", "get")] = ("Option<Integer>", "r.get(0)"),
            [("List", "set")] = ("List<Integer>", "r.set(0, 1)"),
            [("List", "map")] = ("List<Integer>", "r.map(x => x + 1)"),
            [("List", "filter")] = ("List<Integer>", "r.filter(x => x > 0)"),
            [("List", "sort")] = ("List<Integer>", "r.sort(x => x)"),
            [("List", "fold")] = ("Integer", "r.fold(0, acc => x => acc + x)"),
            [("List", "reduce")] = ("Integer", "r.reduce(acc => x => acc + x)"),
            [("List", "any")] = ("Boolean", "r.any(x => x > 0)"),
            [("List", "exists")] = ("Boolean", "r.exists(x => x > 0)"),
            [("List", "some")] = ("Boolean", "r.some(x => x > 0)"),
            [("List", "all")] = ("Boolean", "r.all(x => x > 0)"),
            [("List", "forall")] = ("Boolean", "r.forall(x => x > 0)"),
            [("List", "every")] = ("Boolean", "r.every(x => x > 0)"),
            [("List", "Head")] = ("Option<Integer>", "r.Head"),
            [("List", "FirstOrNone")] = ("Option<Integer>", "r.FirstOrNone"),
            [("List", "Length")] = ("Integer", "r.Length"),
            [("List", "take")] = ("List<Integer>", "r.take(1)"),
            [("List", "drop")] = ("List<Integer>", "r.drop(1)"),
            [("List", "Reverse")] = ("List<Integer>", "r.Reverse"),
            [("List", "sum")] = ("Integer", "r.sum(x => x)"),
            [("List", "count")] = ("Integer", "r.count(x => x > 0)"),
            [("List", "min")] = ("Option<Integer>", "r.min(x => x)"),
            [("List", "max")] = ("Option<Integer>", "r.max(x => x)"),

            [("Map", "remove")] = ("Map<String, Integer>", "r.remove(\"a\")"),
            [("Map", "containsKey")] = ("Boolean", "r.containsKey(\"a\")"),
            [("Map", "get")] = ("Option<Integer>", "r.get(\"a\")"),
            [("Map", "set")] = ("Map<String, Integer>", "r.set(\"a\", 1)"),
            [("Map", "Keys")] = ("List<String>", "r.Keys"),
            [("Map", "Values")] = ("List<Integer>", "r.Values"),
            [("Map", "Length")] = ("Integer", "r.Length"),

            [("Integer", "toDecimalExact")] = ("Decimal", "r.toDecimalExact()"),
            [("Integer", "toIntegerExact")] = ("Integer", "r.toIntegerExact()"),
            [("Decimal", "toDecimalExact")] = ("Decimal", "r.toDecimalExact()"),
            [("Decimal", "toIntegerExact")] = ("Integer", "r.toIntegerExact()"),
            [("Rational", "toDecimalExact")] = ("Decimal", "r.toDecimalExact()"),
            [("Rational", "toIntegerExact")] = ("Integer", "r.toIntegerExact()"),

            [("Instant", "add")] = ("Instant", "r.add(dur)"),
            [("LocalDateTime", "add")] = ("LocalDateTime", "r.add(dur)"),
            [("Time", "add")] = ("Time", "r.add(dur)"),
            [("Duration", "add")] = ("Duration", "r.add(dur)"),
        };

    /// <summary>
    /// Every receiver kind the rule judges is crossed here, or it is one no
    /// function can take as a parameter and the reason is written down. Without
    /// this sum a built-in added to the language would join no theory here and
    /// the grid would stay green over a receiver it never measured.
    /// </summary>
    [Fact]
    public void TheGrid_CoversEveryJudgedReceiverKind()
    {
        var uncrossed = IntrinsicReceivers.JudgedKinds
            .Where(kind => !Declared.ContainsKey(kind))
            .Where(kind => !NotDeclarable.ContainsKey(kind))
            .OrderBy(kind => kind, StringComparer.Ordinal)
            .ToList();

        Assert.True(uncrossed.Count == 0,
            "TRULIC2122 judges a receiver kind no cell in this grid declares a "
            + $"receiver of: {string.Join(", ", uncrossed)}");
    }

    /// <summary>
    /// Every carried cell is silent, and its emitted C# compiles into a slot
    /// declared with the member's result type. This is the receiver axis's
    /// oracle: the emitter dispatches on the member NAME over the emitted text
    /// and reads no receiver type, so only the host can say whether a row the
    /// table admits actually lowers.
    /// </summary>
    public static TheoryData<string, string> CarriedCells()
    {
        var data = new TheoryData<string, string>();
        foreach (var (kind, member) in Carried.Keys.OrderBy(k => k.Kind + k.Member, StringComparer.Ordinal))
            data.Add(kind, member);
        return data;
    }

    [Theory]
    [MemberData(nameof(CarriedCells))]
    public void AMemberTheReceiverCarries_IsSilentAndCompiles(string kind, string member)
    {
        var (result, apply) = Carried[(kind, member)];
        var body = result == Unslotted
            ? $"  let x = {apply};\n  return 0;"
            : $"  return {apply};";
        var module = TrulicParser.Parse($$"""
            module Probe.IntrinsicSilence

            pure F(r: {{Declared[kind]}}, dur: Duration): {{(result == Unslotted ? "Integer" : result)}} {
            {{body}}
            }
            """);

        // Zero diagnostics, not merely zero of this rule's: a carried pair is a
        // legal program, and a neighbour firing on one is the same defect one
        // rule over. The contract rule is the one exclusion — these fixtures
        // carry no verify block, which is a property of the harness and not of
        // the pair under test.
        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error
                 && d.Code != DiagnosticCodes.MissingHappyPathVerification);
        CompileOrFail(module, $"`{apply}` on a `{kind}` does not compile");
    }

    /// <summary>
    /// Every intrinsic whose result is an <c>Integer</c>, each as a receiver
    /// type, the member's spelling, and the type of a second operand where it
    /// takes one: every carried collection or string cell whose declared slot
    /// is an <c>Integer</c>, and the <c>Integer</c> rows of
    /// <see cref="BytesMembers"/> and <see cref="TemporalMembers"/>.
    /// <see cref="TheIntegerResults_IncludeEveryCellTheBinderTypesAsAnInteger"/>
    /// holds the carried half to the binder.
    /// </summary>
    internal static IReadOnlyList<(string Cell, string Receiver, string Apply, string Other)> IntegerResults() =>
    [
        .. Carried.Keys
            .Where(cell => Carried[cell].Result == "Integer")
            .Select(cell => ($"{cell.Kind}.{cell.Member}", Declared[cell.Kind], Carried[cell].Apply, "Duration")),
        .. BytesMembers.Names
            .Select(BytesMembers.Of)
            .Where(member => member is { Result: "Integer" })
            .Select(member => member!.Value)
            .Select(member => ($"Bytes.{member.Name}", "Bytes",
                member.Arity == 0 ? $"r.{member.Name}" : $"r.{member.Name}(1)", "Duration")),
        .. TemporalMembers.All
            .Where(member => member.Result == "Integer")
            .Select(member => ($"{member.Receiver}.{member.Name}", member.Receiver,
                member.Arity == 0 ? $"r.{member.Name}" : $"r.{member.Name}(other)",
                member.Argument ?? "Duration")),
    ];

    /// <summary>The bound result of a carried cell's application.</summary>
    private static BoundType? BinderResult((string Kind, string Member) cell)
    {
        var module = TrulicParser.Parse($$"""
            module Probe.IntegerResultType

            pure F(r: {{Declared[cell.Kind]}}, dur: Duration): Integer {
              return {{Carried[cell].Apply}};
            }
            """);
        var analysis = ModuleAnalysis.Build(module, [module]);
        var function = module.Declarations.OfType<Trulic.Compiler.Ast.FunctionDecl>().Single();
        var returned = (Trulic.Compiler.Ast.ReturnStatement)function.Body!.Statements[^1];
        var types = function.Params.ToDictionary(p => p.Name, p => p.Type);
        var scope = types.ToDictionary(pair => pair.Key, pair => pair.Value.Name);
        var bound = types.ToDictionary(pair => pair.Key, pair => analysis.BindType(pair.Value)!);
        var result = Trulic.Compiler.Analysis.Binding.ExpressionTypes.Synthesize(
            returned.Value, scope, types, bound, analysis);
        return result;
    }

    public static TheoryData<string> IntegerResultCells()
    {
        var data = new TheoryData<string>();
        foreach (var (cell, _, _, _) in IntegerResults()) data.Add(cell);
        return data;
    }

    /// <summary>
    /// An intrinsic whose result is an <c>Integer</c> lowers to the C# type of
    /// <c>Integer</c>, a <c>long</c> (#1083). A slot declared <c>Integer</c>
    /// cannot see an <c>int</c>, because C# widens it on assignment. A list a
    /// lambda builds can: the host infers the element type from the lambda's
    /// result, and a list of <c>int</c> is no <c>List&lt;Integer&gt;</c>
    /// (CS0029).
    /// </summary>
    [Theory]
    [MemberData(nameof(IntegerResultCells))]
    public void AnIntegerResult_LowersToTheCSharpTypeOfInteger(string cell)
    {
        var (_, receiver, apply, other) = IntegerResults().Single(entry => entry.Cell == cell);
        var module = TrulicParser.Parse($$"""
            module Probe.IntegerResultLowering

            pure F(xs: List<{{receiver}}>, dur: Duration, other: {{other}}): List<Integer> {
              return xs.map(r => {{apply}});
            }
            """);

        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error
                 && d.Code != DiagnosticCodes.MissingHappyPathVerification);
        CompileOrFail(module, $"`{apply}` over a `{receiver}` in a lambda does not build a `List<Integer>`");
    }


    /// <summary>
    /// Every carried cell the binder types as an <c>Integer</c> is in the
    /// population, so a member the signature tables give an <c>Integer</c>
    /// result cannot leave the theory by a slot written otherwise. The binder
    /// types fewer cells than the slots name: a sequence member over a
    /// <c>String</c> or a <c>Map</c> reads a <c>List</c> receiver contract.
    /// The exact count holds the population.
    /// </summary>
    [Fact]
    public void TheIntegerResults_IncludeEveryCellTheBinderTypesAsAnInteger()
    {
        var population = IntegerResults().Select(entry => entry.Cell).ToHashSet(StringComparer.Ordinal);
        foreach (var cell in Carried.Keys.Where(cell => BinderResult(cell)?.Identity is BoundTypeIdentity.BuiltIn { Name: "Integer" }))
            Assert.Contains($"{cell.Kind}.{cell.Member}", population);
        Assert.Equal(26, IntegerResults().Count);
    }

    /// <summary>
    /// The carried cells and the refused ones together account for the whole
    /// vocabulary on every kind this grid declares. So a name added to the
    /// vocabulary lands in one of the two halves, and the sum is what says it
    /// landed in neither.
    /// </summary>
    [Fact]
    public void EveryCrossedKind_HasEveryMemberInOneHalf()
    {
        foreach (var kind in Declared.Keys)
        {
            foreach (var member in IntrinsicMemberCalls.All)
            {
                var carried = IntrinsicReceivers.Carries(kind, member);
                Assert.True(
                    carried == Carried.ContainsKey((kind, member))
                    || IntrinsicMemberCalls.UniversalProjection(member)
                    || TemporalMembers.CallNames.Contains(member),
                    $"`{member}` on a `{kind}` is {(carried ? "carried" : "refused")} by the "
                    + "table and the grid's carried corpus says otherwise.");
            }
        }
    }

    /// <summary>How the member is SPELLED. A member the receiver does not carry
    /// names no operation on it in either spelling, and the emitter writes the
    /// Trulic name into C# for both.</summary>
    private static readonly string[] SpellingAxis = ["call", "parenless"];

    public static TheoryData<string, string, string> RefusedCells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var kind in Declared.Keys.OrderBy(k => k, StringComparer.Ordinal))
            foreach (var member in IntrinsicMemberCalls.All.OrderBy(m => m, StringComparer.Ordinal))
            {
                if (IntrinsicReceivers.Carries(kind, member)) continue;
                foreach (var spelling in SpellingAxis)
                {
                    // The CALL spelling of a time member is TRULIC2111's on
                    // every receiver, and that rule names where the member does
                    // live. The parenless spelling is this rule's, because the
                    // temporal analyzer takes a call and nothing else; skipping
                    // both spellings leaves `xs.at` with no owner.
                    if (spelling == "call" && TemporalMembers.CallNames.Contains(member))
                        continue;
                    data.Add(kind, member, spelling);
                }
            }
        return data;
    }

    /// <summary>
    /// The refused cells whose emitted C# names a HOST operation, so Roslyn's
    /// answer is about the receiver rather than about the emitter's spelling
    /// fallthrough. <see cref="UnloweredSpelling"/> states the subtraction and
    /// why it is not a narrowing of the rule — every cell here is still refused
    /// by TRULIC2122 and still pinned by
    /// <see cref="AMemberTheReceiverDoesNotCarry_IsRefusedOnce"/>.
    /// </summary>
    public static TheoryData<string, string, string> RefusedCellsTheEmitterLowers()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var cell in RefusedCells())
        {
            var (kind, member, spelling) =
                ((string)cell[0], (string)cell[1], (string)cell[2]);
            if (UnloweredSpelling(member, spelling) is null && !ValueCall(member, spelling))
                data.Add(kind, member, spelling);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(RefusedCells))]
    public void AMemberTheReceiverDoesNotCarry_IsRefusedOnce(
        string kind, string member, string spelling)
    {
        var applied = spelling == "call" ? $"{member}()" : member;
        var diagnostics = Analyze($$"""
            module Probe.IntrinsicRefusal

            pure F(r: {{Declared[kind]}}): Integer {
              let x = r.{{applied}};
              return 0;
            }
            """);

        // Every diagnostic AT THE SITE, not only this rule's. One mistake earns
        // one report: a second rule firing at the same line is two errors for
        // one fault, and the narrower observable cannot see it.
        var atSite = diagnostics
            .Where(d => d.Location.Line == 4 && d.Severity == DiagnosticSeverity.Error)
            .ToList();

        var refusal = Assert.Single(atSite);
        Assert.Equal(DiagnosticCodes.IntrinsicMemberReceiver, refusal.Code);
        // The whole message but its optional tail. What the receiver carries is
        // pinned here exactly, for every cell, from a clause written down rather
        // than composed from the accessor under test; the "did you mean" that
        // follows depends on the two names, and
        // `IntrinsicReceiverAnalyzerTests` pins that whole message on the cells
        // it matters for.
        Assert.StartsWith(
            $"'{member}' is not a member of '{kind}'. {Carries(kind)}",
            refusal.Message, StringComparison.Ordinal);
        Assert.True(refusal.Location.Column > 0);
    }

    /// <summary>
    /// The tail of the message, WRITTEN DOWN rather than read from the accessor
    /// the message is built from: composing it there would make both sides of
    /// the correspondence one subject, and the assertion would hold whatever
    /// that accessor said. These strings come from §3.1's temporal table and
    /// §3.12's intrinsic table, read by a person;
    /// <see cref="EveryCrossedKind_HasACarriesClause"/> keeps the two sets in
    /// step.
    /// </summary>
    private static readonly Dictionary<string, string> CarriesClause =
        new(StringComparer.Ordinal)
        {
            ["String"] = "'String' carries Length, Reverse, Trim, all, any, contains "
                + "and 18 more (the reference lists them).",
            ["List"] = "'List' carries Distinct, FirstOrNone, Flatten, Head, Last, Length "
                + "and 23 more (the reference lists them).",
            ["Map"] = "'Map' carries Keys, Length, Values, all, any, containsKey "
                + "and 18 more (the reference lists them).",
            ["Date"] = "'Date' carries Day, DayOfWeek, DayOfYear, DaysInMonth, EndOfMonth, Month "
                + "and 6 more (the reference lists them).",
            ["LocalDateTime"] = "'LocalDateTime' carries Date, StartOfDay, Time, add, at, atEarlier "
                + "and 4 more (the reference lists them).",
            ["Instant"] = "'Instant' carries add, in.",
            ["Time"] = "'Time' carries Hour, Minute, Second, add.",
            ["Duration"] = "'Duration' carries add.",
            ["Boolean"] = null!,
            ["CalendarDuration"] = null!,
            ["DayOfWeek"] = null!,
            ["Decimal"] = "'Decimal' carries toDecimalExact, toIntegerExact.",
            ["Rational"] = "'Rational' carries toDecimalExact, toIntegerExact.",
            ["Integer"] = "'Integer' carries toDecimalExact, toIntegerExact.",
            ["Locale"] = null!,
            ["Option"] = null!,
            ["Uuid"] = null!,
            ["Zone"] = null!,
        };

    /// <summary>
    /// Every crossed kind has a written clause, and every clause names a crossed
    /// kind. Without this the independent side above could silently lose an
    /// entry and fall back on nothing.
    /// </summary>
    [Fact]
    public void EveryCrossedKind_HasACarriesClause()
    {
        Assert.Equal(
            Declared.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList(),
            CarriesClause.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList());
    }

    /// <summary>Every cell that leaves the typed-slot oracle names its
    /// reason.</summary>
    [Fact]
    public void EveryUnslottedCell_SaysWhy()
    {
        var unslotted = Carried
            .Where(cell => cell.Value.Result == Unslotted)
            .Select(cell => cell.Key)
            .OrderBy(k => k.Kind + k.Member, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(
            unslotted,
            UnslottedBecause.Keys.OrderBy(k => k.Kind + k.Member, StringComparer.Ordinal).ToList());
        Assert.All(unslotted, cell => Assert.False(string.IsNullOrWhiteSpace(UnslottedBecause[cell])));
    }

    [Fact]
    public void EveryUnslottedCell_HasAnEntryResult()
    {
        foreach (var cell in Carried.Where(cell => cell.Value.Result == Unslotted))
        {
            var result = BinderResult(cell.Key);
            Assert.NotNull(result);
            Assert.True(MapEntry.Describe(result) is not null,
                $"{cell.Key.Kind}.{cell.Key.Member} has a declarable result; give its cell a typed slot.");
        }
    }

    private static string Carries(string kind) =>
        CarriesClause[kind]
        ?? $"'{kind}' carries no intrinsic member; every value carries 'Text'.";

    /// <summary>
    /// The partition between the three owners, on the receivers where two of
    /// them could both speak. Each cell earns exactly one diagnostic, and it is
    /// the one whose rule can say what the other cannot.
    /// </summary>
    [Theory]
    [InlineData("List<Integer>", "in(Zone.Of(\"UTC\"))", DiagnosticCodes.TemporalMemberReceiver)]
    [InlineData("Bytes", "map(b => b)", DiagnosticCodes.BytesMemberReceiver)]
    [InlineData("Map<String, Integer>", "split(\",\")", DiagnosticCodes.IntrinsicMemberReceiver)]
    public void ACellTwoOwnersCouldClaim_EarnsOneDiagnostic(
        string declared, string applied, string expected)
    {
        var atSite = Analyze($$"""
            module Probe.Partition

            pure F(r: {{declared}}): Integer {
              let x = r.{{applied}};
              return 0;
            }
            """)
            .Where(d => d.Location.Line == 4 && d.Severity == DiagnosticSeverity.Error)
            .ToList();

        Assert.Equal(expected, Assert.Single(atSite).Code);
    }

    /// <summary>
    /// The universal projection is on every receiver this grid judges, and it
    /// is the one member the refusal axis must never reach. Crossed rather than
    /// argued, because it is the silence corpus's smallest complete row.
    /// </summary>
    [Theory]
    [MemberData(nameof(JudgedDeclarations))]
    public void TheUniversalProjection_IsSilentOnEveryCrossedReceiver(string declared)
    {
        Assert.DoesNotContain(
            Analyze($$"""
                module Probe.Universal

                pure F(r: {{declared}}): String {
                  return r.Text;
                }
                """),
            d => d.Code == DiagnosticCodes.IntrinsicMemberReceiver);
    }

    public static TheoryData<string> JudgedDeclarations()
    {
        var data = new TheoryData<string>();
        foreach (var declared in Declared.Values.OrderBy(v => v, StringComparer.Ordinal))
            data.Add(declared);
        return data;
    }

    /// <summary>
    /// Every member's arguments come from the vocabulary, not from this file,
    /// and every member the grid crosses has them. Without this the gate below
    /// silently reverts to the vacuous form the moment a name is added.
    /// </summary>
    [Fact]
    public void EveryIntrinsic_HasACompletionWhoseArityItsOwnerAgreesWith()
    {
        var missing = IntrinsicMemberCalls.All
            .Where(name => IntrinsicReceivers.CompletionsFor(name).Count == 0)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();
        Assert.True(missing.Count == 0,
            "Intrinsics with no argument template, so a refused cell of one is emitted "
            + $"with no arguments and fails on arity: {string.Join(", ", missing)}");

        foreach (var name in IntrinsicMemberCalls.All)
        foreach (var way in IntrinsicReceivers.CompletionsFor(name))
        {
            // The PARSER counts the arguments, so a separator inside a string
            // literal — `split(",")` — counts as the text it is.
            Assert.Equal(way.Arity, ParsedArgumentCount(way.Arguments));
            if (BytesMembers.Of(name) is { } bytes) Assert.Equal(bytes.Arity, way.Arity);
            if (TemporalMembers.ArityOf(name) is { } temporal) Assert.Equal(temporal, way.Arity);
        }
    }

    /// <summary>How many arguments a template passes, read off the parsed call
    /// rather than counted over its text.</summary>
    private static int ParsedArgumentCount(string arguments)
    {
        var module = TrulicParser.Parse($$"""
            module Probe.Arity

            pure F(r: String): Integer {
              let x = r.m{{arguments}};
              return 0;
            }
            """);
        // The parser folds `r.m(…)` into either spelling, so both are accepted.
        var call = Trulic.Compiler.Analysis.Binding.ExpressionRootEnumerator.Enumerate(module)
            .SelectMany(root => Descendants(root.Node).Prepend(root.Node))
            .OfType<Trulic.Compiler.Ast.CallExpr>()
            .FirstOrDefault(c => c.Target is Trulic.Compiler.Ast.MemberAccessExpr { MemberName: "m" }
                or Trulic.Compiler.Ast.QualifiedIdentifierExpr { Parts: ["r", "m"] });
        Assert.NotNull(call);
        return call.Arguments.Count;
    }

    private static IEnumerable<Trulic.Compiler.Ast.AstNode> Descendants(
        Trulic.Compiler.Ast.AstNode node)
    {
        foreach (var child in AstWalk.Children(node))
        {
            yield return child;
            foreach (var deeper in Descendants(child)) yield return deeper;
        }
    }

    /// <summary>
    /// Every template is exercised on a receiver that HAS the member, so a
    /// template that does not type goes red on its own row rather than making
    /// the refusal gate below pass for the wrong reason. The arity cross above
    /// reaches only the names a second table states an arity for; this reaches
    /// every one.
    /// </summary>
    public static TheoryData<string, string, string> TemplatePositiveControls()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var member in IntrinsicMemberCalls.All.OrderBy(m => m, StringComparer.Ordinal))
        {
            if (!Carriers(member).Any()) continue;
            foreach (var spelling in SpellingAxis.Where(spelling => !ValueCall(member, spelling)))
                foreach (var applied in WaysOfWriting(member, spelling))
                    data.Add(member, spelling, applied);
        }
        return data;
    }

    private static IEnumerable<string> Carriers(string member) =>
        Declared.Keys
            .Where(kind => IntrinsicReceivers.Carries(kind, member))
            .OrderBy(kind => kind, StringComparer.Ordinal);

    [Theory]
    [MemberData(nameof(TemplatePositiveControls))]
    public void EveryTemplate_TypesOnAReceiverThatCarriesTheMember(
        string member, string spelling, string applied)
    {
        // EACH way, not any way. A name that is two operations carries a way
        // for each, and asking only whether SOME way types lets the other one
        // rot: `contains(1)` types on a `List`, and a `contains("a")` that
        // types nowhere would still certify every refusal it produces.
        var owner = UnloweredSpelling(member, spelling);
        var home = Carriers(member).FirstOrDefault(kind => owner is null
            ? Compiles(Probe(kind, applied))
            : CompilesUnlessRefused(Probe(kind, applied)));

        if (owner is not null)
        {
            Assert.True(home is null,
                $"`r.{applied}` over a `{home}` now COMPILES, so {owner} no longer "
                + "describes it. Let the refusal gate assert this spelling for real.");
            return;
        }

        Assert.True(home is not null,
            $"`r.{applied}` types on no receiver that carries `{member}` — so every failure "
            + $"the refusal gate sees for this template is the template's rather than the "
            + $"table's. Carriers tried: {string.Join(", ", Carriers(member))}.");
    }

    /// <summary>
    /// The spellings no receiver can write, carrier or not: an intrinsic that
    /// takes an argument, written without parentheses. The call-form rule
    /// refuses it on every receiver (TRULIC2120, #834), so the emitter never
    /// lowers it, and a host error for it proves nothing about this table.
    /// <see cref="TheParenlessSpellingOfAnArgumentTakingMember_IsRefusedOnEveryCarrier"/>
    /// asserts the refusal over every carrier.
    /// </summary>
    private static string? UnloweredSpelling(string member, string spelling) =>
        spelling != "parenless" || IntrinsicMemberCalls.ZeroArgument(member)
            ? null
            : "the call-form refusal (TRULIC2120)";

    /// <summary>
    /// A value member written as a call (#1249). Analysis refuses it on every
    /// receiver: TRULIC2175 where the receiver carries the member and
    /// TRULIC2122 where it does not, which
    /// <see cref="TheCallForm_IsTheParenlessFormAndOneSpellingReport"/> and
    /// <see cref="AMemberTheReceiverDoesNotCarry_IsRefusedOnce"/> assert. No
    /// program spells it, so what the host makes of its emitted text says
    /// nothing about this table, and neither host gate asks.
    /// </summary>
    private static bool ValueCall(string member, string spelling) =>
        spelling == "call" && IntrinsicMemberCalls.ZeroArgument(member);

    /// <summary>
    /// A value of each judged kind written as a Trulic literal, so an
    /// <c>example</c> can hold one and a path can start at a declaration name.
    /// <see cref="EveryJudgedKind_HasAnExampleValue"/> holds the coverage.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> ExampleValue =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["String"] = "\"abc\"",
            ["List"] = "[1]",
            ["Map"] = "Map<String, Integer> {}",
            ["Option"] = "None",
            ["Integer"] = "1",
            ["Decimal"] = "1.0",
            ["Rational"] = "1.0",
            ["Boolean"] = "true",
            ["Uuid"] = "\"6f9619ff-8b86-d011-b42d-00cf4fc964ff\"",
            ["Instant"] = "\"2026-01-01T00:00:00Z\"",
            ["Duration"] = "\"PT1H\"",
            ["Date"] = "\"2026-01-01\"",
            ["LocalDateTime"] = "\"2026-01-01T00:00:00\"",
            ["Time"] = "\"12:00:00\"",
            ["Locale"] = "Locale.Invariant",
            ["Zone"] = "Zone.Utc",
            ["DayOfWeek"] = "DayOfWeek.Monday",
            ["CalendarDuration"] = "CalendarDuration.Months(1)",
        };

    [Fact]
    public void EveryJudgedKind_HasAnExampleValue() =>
        Assert.Equal(
            Declared.Keys.OrderBy(k => k, StringComparer.Ordinal),
            ExampleValue.Keys.OrderBy(k => k, StringComparer.Ordinal));

    /// <summary>
    /// The spellings a path adds to the value spelling (#1036 U4):
    /// <list type="bullet">
    /// <item><c>member</c> — the member at the end of the path, parenless when
    /// it takes no argument and called with its completion when it does;</item>
    /// <item><c>call</c> — a zero-argument member in its call form;</item>
    /// <item><c>then-text</c> — a zero-argument member as an intermediate
    /// segment, rendered after it. <c>TrulicText.Of</c> takes any value, so this
    /// tail sees a MISSING lowering and not a WRONG one;</item>
    /// <item><c>then-length</c> — the same, with a tail whose host overloads
    /// take only a string or a byte string, so a wrong lowering of the
    /// segment before it fails too;</item>
    /// <item><c>then-keys</c> — a second hop the result of most members does
    /// not carry, so the refusal of a second hop is crossed as well;</item>
    /// <item><c>then-value</c> — a DECLARED member after the zero-argument
    /// member: <c>.Value</c>, which an <c>Option</c> result carries and most
    /// other results do not, so both its reading and its refusal are crossed
    /// (#1085);</item>
    /// <item><c>parenless</c> — a member that takes an argument, written
    /// without one. Analysis refuses it on a value (TRULIC2120), so a path
    /// that analysis passes instead reaches the emitter, which refuses to
    /// write an intrinsic verbatim;</item>
    /// <item><c>then-call</c> — the member, parenless, before a called
    /// <c>take(1)</c>: a segment of a CALL target, which is judged like any
    /// other segment (#1036);</item>
    /// <item><c>call-then-keys</c> — the member CALLED, then <c>.Keys</c>: a
    /// receiver produced by an intrinsic call, which the rules type through
    /// the binder as they type a parenless one (#1102).</item>
    /// </list>
    /// </summary>
    private static readonly string[] PathSpellingAxis =
        ["member", "call", "then-text", "then-length", "then-keys", "then-value", "parenless", "then-call",
         "call-then-keys"];

    /// <summary>Whether <paramref name="spelling"/> is crossed for
    /// <paramref name="member"/>: the tails and the empty call need a member
    /// that takes no argument, and the parenless spelling one that takes
    /// one.</summary>
    private static bool Crossed(string member, string spelling) => spelling switch
    {
        "member" or "then-call" or "call-then-keys" => true,
        "parenless" => !IntrinsicMemberCalls.ZeroArgument(member),
        _ => IntrinsicMemberCalls.ZeroArgument(member),
    };

    /// <summary>The receiver kinds the path theory crosses: every kind the
    /// receiver table judges, and the byte string, whose members
    /// <see cref="BytesMembers"/> owns (TRULIC2118).</summary>
    private static IEnumerable<string> PathKinds =>
        Declared.Keys.Append("Bytes").OrderBy(k => k, StringComparer.Ordinal);

    private static string PathDeclared(string kind, string member) =>
        kind == "Bytes" ? "Bytes"
        : kind == "List" && member == "Flatten" ? "List<List<Integer>>"
        : kind == "List" && member == "join" ? "List<String>"
        : Declared[kind];

    private static string PathExample(string kind, string member) =>
        kind == "Bytes" ? "Bytes.FromHex(\"0102\")"
        : kind == "List" && member == "Flatten" ? "[[1]]"
        : kind == "List" && member == "join" ? "[\"a\"]"
        : ExampleValue[kind];

    /// <summary>The member as the spelling writes it, with its tail.</summary>
    private static string Spelling(string member, string spelling)
    {
        var way = IntrinsicMemberCalls.ZeroArgument(member)
            ? member
            : member + (IntrinsicReceivers.CompletionsFor(member) is [var first, ..] ? first.Arguments : "()");
        return spelling switch
        {
            "member" => way,
            "call" => member + "()",
            "then-text" => member + ".Text",
            "then-length" => member + ".Length",
            "then-keys" => member + ".Keys",
            "then-value" => member + ".Value",
            "parenless" => member,
            "then-call" => member + ".take(1)",
            "call-then-keys" => (IntrinsicMemberCalls.ZeroArgument(member) ? member + "()" : way) + ".Keys",
            _ => throw new ArgumentOutOfRangeException(nameof(spelling)),
        };
    }

    /// <summary>
    /// The <c>call-then-keys</c> spelling crosses every member on every kind:
    /// a call result is judged on every receiver, whether or not the policy
    /// states a signature for it (#1105).
    /// </summary>
    /// <para>The counts are pinned as numbers too, so a vocabulary change or a
    /// filter that drops cells fails here.</para>
    [Fact]
    public void TheCallThenKeysAxis_CrossesEveryMemberOnEveryKind()
    {
        var cells = PathSpellingCells().Count(cell => (string)cell[2] == "call-then-keys");
        Assert.Equal(PathKinds.Count() * IntrinsicMemberCalls.All.Count, cells);
        Assert.Equal((19, CallThenKeysMembers, 19 * CallThenKeysMembers),
            (PathKinds.Count(), IntrinsicMemberCalls.All.Count, cells));
    }

    /// <summary>The size of the intrinsic vocabulary that the
    /// <c>call-then-keys</c> spelling crosses on each kind.</summary>
    private const int CallThenKeysMembers = 53;

    /// <summary>The call-form axis: each kind × each zero-argument member ×
    /// the value and the path, pinned as numbers.</summary>
    [Fact]
    public void TheCallFormAxis_HasEveryCell() =>
        Assert.Equal(
            (19, 11, 19 * 11 * 2),
            (PathKinds.Count(), IntrinsicMemberCalls.All.Count(IntrinsicMemberCalls.ZeroArgument),
                CallFormCells().Count));

    /// <summary>
    /// The call form of each zero-argument member and its parenless form, on
    /// every receiver kind, on a value and on a path from a declaration's
    /// example (#1105, #1106). The members come from
    /// <see cref="IntrinsicMemberCalls.ZeroArgument"/>.
    /// </summary>
    public static TheoryData<string, string, string> CallFormCells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var kind in PathKinds)
            foreach (var member in IntrinsicMemberCalls.All
                         .Where(IntrinsicMemberCalls.ZeroArgument)
                         .OrderBy(m => m, StringComparer.Ordinal))
                foreach (var root in new[] { "value", "path" })
                    data.Add(kind, member, root);
        return data;
    }

    /// <summary>
    /// The call form of a zero-argument member is its parenless form plus one
    /// report (#1249): the member is a value, so its parentheses are
    /// TRULIC2175 wherever the receiver carries it, and every other
    /// diagnostic is the parenless form's, whole message and all (#1105). A
    /// receiver that does not carry the member keeps its one refusal.
    /// </summary>
    [Theory]
    [MemberData(nameof(CallFormCells))]
    public void TheCallForm_IsTheParenlessFormAndOneSpellingReport(string kind, string member, string root)
    {
        var declared = PathDeclared(kind, member);
        var example = PathExample(kind, member);
        var receiver = root == "value" ? "r" : "Holder.Sample.Value";
        AssertTheCallFormReadsAsTheValue(
            kind, member,
            PathProgram(declared, example, $"{receiver}.{member}().Keys"),
            PathProgram(declared, example, $"{receiver}.{member}.Keys"));
    }

    /// <summary>
    /// The same with a legal tail. Where the parenless form is clean, it
    /// compiles, and the call form's only report is its spelling (#1105).
    /// </summary>
    [Theory]
    [MemberData(nameof(CallFormCells))]
    public void TheCallForm_WithALegalTail_IsTheParenlessFormAndOneSpellingReport(string kind, string member, string root)
    {
        var declared = PathDeclared(kind, member);
        var example = PathExample(kind, member);
        var receiver = root == "value" ? "r" : "Holder.Sample.Value";
        var parenless = PathProgram(declared, example, $"{receiver}.{member}.Text.Length");
        AssertTheCallFormReadsAsTheValue(
            kind, member,
            PathProgram(declared, example, $"{receiver}.{member}().Text.Length"),
            parenless);
        if (Messages(parenless).Count == 0)
            Assert.Equal("", string.Join(" ", HostRefusals(TrulicParser.Parse(parenless))));
    }

    private static void AssertTheCallFormReadsAsTheValue(string kind, string member, string called, string parenless)
    {
        var calledMessages = Messages(called);
        var spelling = calledMessages
            .Where(message => message.StartsWith(DiagnosticCodes.MemberSpelling, StringComparison.Ordinal))
            .ToList();
        Assert.Equal(
            Messages(parenless),
            calledMessages
                .Where(message => !message.StartsWith(DiagnosticCodes.MemberSpelling, StringComparison.Ordinal))
                .ToList());
        Assert.Equal(IntrinsicReceivers.Carries(kind, member) ? 1 : 0, spelling.Count);
    }

    /// <summary>The legal-tail theory reaches its clean branch: a member a kind
    /// carries is clean in both spellings.</summary>
    [Fact]
    public void TheLegalTail_IsCleanOnACarriedMember() =>
        Assert.Empty(Messages(PathProgram("String", "\"abc\"", "Holder.Sample.Value.Length.Text.Length")));

    /// <summary>
    /// The rows of the policy's keyed results (<c>ResultOf</c>): each kind the
    /// path theory crosses × each member the row states a result for × the
    /// value and the path. The population is every pair of a kind and a
    /// member, so a new row adds its cells.
    /// </summary>
    public static TheoryData<string, string, string> KeyedResultCells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var kind in PathKinds)
            foreach (var member in IntrinsicMemberCalls.All.OrderBy(m => m, StringComparer.Ordinal))
            {
                if (KeyedRow(kind, member) is null) continue;
                foreach (var root in new[] { "value", "path" })
                    data.Add(kind, member, root);
            }
        return data;
    }

    private static Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultContract? KeyedRow(string kind, string member) =>
        Trulic.Compiler.Analysis.IntrinsicCallPolicy.IntrinsicCallPolicyFunctions.ResultOf(kind, member)
            is Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultLookup.Variants.Found found
            ? found.Value
            : null;

    [Fact]
    public void TheKeyedResultAxis_HasEveryRow() =>
        Assert.Equal(
            "Decimal.toDecimalExact Decimal.toIntegerExact Duration.add Instant.add Integer.toDecimalExact Integer.toIntegerExact List.contains List.get LocalDateTime.add Map.containsKey Map.get Rational.toDecimalExact Rational.toIntegerExact String.contains String.toLower String.toUpper Time.add",
            string.Join(" ", KeyedResultCells().Where(cell => (string)cell[2] == "value")
                .Select(cell => $"{cell[0]}.{cell[1]}")));

    /// <summary>
    /// A member after a keyed call gets the message it gets on a value of the
    /// type the row states, on the value and on the path (#1105).
    /// </summary>
    [Theory]
    [MemberData(nameof(KeyedResultCells))]
    public void AKeyedCallResult_IsJudgedAsItsStatedType(string kind, string member, string root)
    {
        var declared = Declared[kind];
        var arguments = string.Join(", ", IntrinsicCallSignatures.ArgumentsOf(kind, member)!.Select(argument =>
            argument.Kind switch
            {
                IntrinsicArgumentKind.Exact => ExampleValue[argument.Type!],
                IntrinsicArgumentKind.MapKey => "\"a\"",
                IntrinsicArgumentKind.Element or IntrinsicArgumentKind.MapValue => "1",
                _ => throw new ArgumentOutOfRangeException(nameof(member)),
            }));
        var (stated, statedExample) = KeyedRow(kind, member) switch
        {
            Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultContract.Variants.Exact exact =>
                (exact.TypeName, ExampleValue[exact.TypeName]),
            Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultContract.Variants.OptionOfElement
                or Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultContract.Variants.OptionOfMapValue =>
                ("Option<Integer>", "None"),
            var other => throw new ArgumentOutOfRangeException(nameof(member), other, null),
        };
        var receiver = root == "value" ? "r" : "Holder.Sample.Value";

        var expected = Messages(PathProgram(stated, statedExample, "r.Keys"));
        Assert.NotEmpty(expected);
        Assert.Equal(expected,
            Messages(PathProgram(declared, ExampleValue[kind], $"{receiver}.{member}({arguments}).Keys")));
    }

    /// <summary>Every parenless member of the time table, on its receiver,
    /// from <see cref="TemporalMembers.All"/>.</summary>
    public static TheoryData<string, string> TimeComponentCells()
    {
        var data = new TheoryData<string, string>();
        foreach (var member in TemporalMembers.All.Where(m => m.Arity == 0)
                     .OrderBy(m => m.Receiver + "." + m.Name, StringComparer.Ordinal))
            data.Add(member.Receiver, member.Name);
        return data;
    }

    /// <summary>
    /// A component of a time value read on a path from a declaration's example
    /// reads like the same component on a value: the member after it gets the
    /// same diagnostics, whole message and all (#1106).
    /// </summary>
    [Theory]
    [MemberData(nameof(TimeComponentCells))]
    public void ATimeComponentOnAPath_ReadsLikeAValue(string kind, string member)
    {
        var onValue = PathProgram(Declared[kind], ExampleValue[kind], $"r.{member}.Keys");
        var onPath = PathProgram(Declared[kind], ExampleValue[kind], $"Holder.Sample.Value.{member}.Keys");

        var messages = Messages(onValue);
        Assert.NotEmpty(messages);
        Assert.Equal(messages, Messages(onPath));
    }

    /// <summary>Each error as its code and its whole message, in order.</summary>
    private static List<string> Messages(string source) =>
        Analyze(source)
            .Where(d => d.Severity == DiagnosticSeverity.Error
                && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => $"{d.Code} {d.Message}")
            .OrderBy(m => m, StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Every intrinsic × every receiver kind × every path spelling (#1036 U4).
    /// Both vocabularies are derived: the members from
    /// <see cref="IntrinsicMemberCalls.All"/> and the kinds from the tables'
    /// own rows. <see cref="Crossed"/> says which spellings each member
    /// takes.
    /// </summary>
    public static TheoryData<string, string, string> PathSpellingCells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var kind in PathKinds)
            foreach (var member in IntrinsicMemberCalls.All.OrderBy(m => m, StringComparer.Ordinal))
                foreach (var spelling in PathSpellingAxis)
                {
                    if (!Crossed(member, spelling)) continue;
                    data.Add(kind, member, spelling);
                }
        return data;
    }

    [Fact]
    public void TheBytesRow_CoversEveryMemberAByteStringCarries() =>
        Assert.Empty(BytesMembers.Names.Except(IntrinsicMemberCalls.All, StringComparer.Ordinal));

    /// <summary>
    /// A path from a declaration name reads like a value (#823, #809). The
    /// path spelling gets the same Trulic diagnostics as the value spelling.
    /// Where analysis is clean, BOTH spellings must compile: an emitter that
    /// throws fails the cell, and a host error fails it unless
    /// <see cref="KnownRed"/> names it, with its issue and the exact host
    /// errors, which the cell asserts are still there.
    /// <para>
    /// The same cell then reads the path through each of
    /// <see cref="QualifiedRoots"/> (#1138), against the path it already
    /// analysed and compiled. One row per cell, not one per qualifier: the
    /// qualified rows used to repeat the path's analysis and compile once per
    /// qualifier.
    /// </para>
    /// </summary>
    internal static void APathFromADeclaration_ReadsLikeAValue(string kind, string member, string spelling)
    {
        var declared = PathDeclared(kind, member);
        var example = PathExample(kind, member);
        var written = Spelling(member, spelling);

        var asValue = PathProgram(declared, example, $"r.{written}");
        var asPath = PathProgram(declared, example, $"Holder.Sample.Value.{written}");

        var pathRefusals = AgreesAndCompiles(("path", kind, member, spelling), asValue, asPath,
            $"`{written}` over a `{kind}`");

        var pathMessages = Messages(asPath);
        var failures = QualifiedRoots()
            .Select(qualifier => AQualifiedPathFailure(kind, member, spelling, qualifier, pathMessages, pathRefusals))
            .OfType<string>()
            .ToList();
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    /// <summary>
    /// The import the qualified roots go through: the declaring module and an
    /// alias. Its qualifiers are the roots (#1138).
    /// </summary>
    private const string RootImport = "import Probe.PathLib as L";

    /// <summary>
    /// The qualified roots of a path from a declaration's example, derived
    /// from <see cref="ImportBindings.QualifiersOf"/>: the alias, the last
    /// segment of the module path and the full module path, each before
    /// <c>Holder.Sample.Value</c>.
    /// </summary>
    internal static IReadOnlyList<string> QualifiedRoots() =>
        ImportBindings.QualifiersOf(TrulicParser.Parse($"module Probe.Root\n\n{RootImport}\n").Imports[0]);

    [Fact]
    public void TheQualifiedRoots_AreTheAliasTheLastSegmentAndTheModulePath() =>
        Assert.Equal(["L", "PathLib", "Probe.PathLib"], QualifiedRoots());

    /// <summary>The qualified half of a path cell: one cell per path cell
    /// and qualifier, which <see cref="APathFromADeclaration_ReadsLikeAValue"/>
    /// runs inside the path cell.</summary>
    public static TheoryData<string, string, string, string> QualifiedPathCells()
    {
        var data = new TheoryData<string, string, string, string>();
        foreach (var row in PathSpellingCells())
            foreach (var qualifier in QualifiedRoots())
                data.Add((string)row[0], (string)row[1], (string)row[2], qualifier);
        return data;
    }

    [Fact]
    public void TheQualifiedPathAxis_IsEveryPathCellOnEveryQualifier() =>
        Assert.Equal(PathSpellingCells().Count * 3, QualifiedPathCells().Count);

    /// <summary>
    /// A path whose root goes through an import qualifier or an import alias
    /// reads like the unqualified path (#1138): the same Trulic diagnostics,
    /// whole message and all, with the root spelled as the unqualified path
    /// spells it. Where analysis is clean both spellings compile, unless
    /// <see cref="KnownRed"/> names the cell on the <c>qualified:</c> axis.
    /// Returns why the cell fails, or null when it holds.
    /// </summary>
    private static string? AQualifiedPathFailure(
        string kind, string member, string spelling, string qualifier,
        IReadOnlyList<string> pathMessages, string? pathRefusals)
    {
        var declared = PathDeclared(kind, member);
        var example = PathExample(kind, member);
        var written = Spelling(member, spelling);
        var described = $"`{qualifier}.Holder.Sample.Value.{written}` over a `{kind}`";

        var qualified = QualifiedProgram(declared, example, $"{qualifier}.Holder.Sample.Value.{written}");
        var qualifiedMessages = QualifiedMessages(qualified)
            .Select(m => m.Replace($"{qualifier}.Holder.", "Holder.", StringComparison.Ordinal))
            .OrderBy(m => m, StringComparer.Ordinal)
            .ToList();
        if (!pathMessages.SequenceEqual(qualifiedMessages))
            return $"{described}: the path gives\n  {string.Join("\n  ", pathMessages)}\n"
                + $"and the qualified path gives\n  {string.Join("\n  ", qualifiedMessages)}";
        var cell = ("qualified:" + qualifier, kind, member, spelling);
        if (qualifiedMessages.Count > 0)
            return KnownRed.ContainsKey(cell) ? $"{described} is refused in analysis; remove it from KnownRed." : null;
        // The path's messages equal these, so analysis passed it too and
        // the path cell compiled it.
        var path = pathRefusals!;
        var refusals = string.Join(" ", HostRefusals(qualified));
        if (KnownRed.TryGetValue(cell, out var known))
            return known.Value == path && known.Path == refusals
                ? null
                : $"{described} is known red ({known.Issue}) with path [{known.Value}] and qualified path "
                    + $"[{known.Path}], and now gives [{path}] and [{refusals}]. Move the entry.";
        return path.Length == 0 && refusals.Length == 0
            ? null
            : $"{described} passes analysis, and the host refuses it: path [{path}], qualified [{refusals}].";
    }

    /// <summary>
    /// The rewriter types a qualified path too: as the receiver of a user
    /// function called on it, as a chain of user functions, and as a
    /// <c>match</c> subject over a union field. The roots are the bare root,
    /// the three qualified roots and a parameter. Each cell runs, and gives
    /// the value the expression computes over the sample.
    /// <para>
    /// A chain lowers each call to a call of the function, and every call in
    /// it starts where the chain starts. Without each call's own end, two of
    /// them had one span, and analysis crashed on a duplicate site key (#1152
    /// review).
    /// </para>
    /// </summary>
    public static TheoryData<string, string> UfcsCells()
    {
        var data = new TheoryData<string, string>();
        foreach (var root in new[] { "Holder.Sample", "L.Holder.Sample", "PathLib.Holder.Sample",
                     "Probe.PathLib.Holder.Sample", "h" })
            foreach (var shape in UfcsShapes.Keys.Order(StringComparer.Ordinal))
                data.Add(root, shape);
        return data;
    }

    /// <summary>The expressions over the root, and the length of the text
    /// each gives over the sample's <c>"ab"</c>.</summary>
    private static readonly Dictionary<string, (string Expression, long Length)> UfcsShapes =
        new(StringComparer.Ordinal)
        {
            ["member-then-function"] = ("R.Name.Twice()", 4),
            ["function-then-function"] = ("R.NameOf().Twice()", 4),
            ["member-then-two-functions"] = ("R.Name.Twice().Twice()", 8),
        };

    [Theory]
    [MemberData(nameof(UfcsCells))]
    public void AQualifiedPath_IsAUfcsReceiverAndAMatchSubject(string root, string shape)
    {
        var (expression, length) = UfcsShapes[shape];
        var modules = new[]
        {
            TrulicParser.Parse($$"""
                module Probe.PathRoot

                {{RootImport}}

                pure Twice(s: String): String {
                  return s + s;
                }

                pure NameOf(h: Holder): String {
                  return h.Name;
                }

                pure F(h: Holder): Integer {
                  let rendered = {{expression.Replace("R", root, StringComparison.Ordinal)}};
                  return match {{root}}.State {
                    Online => rendered.Length
                    Offline => 0
                  };
                }

                pure Run(): Integer {
                  return F(Holder.Sample);
                }
                """),
            TrulicParser.Parse("""
                module Probe.PathLib

                union State {
                  Online
                  Offline
                }

                shape Holder {
                  Name: String
                  State: State

                  example Sample {
                    Name: "ab"
                    State: State.Online
                  }
                }
                """),
        };
        Assert.Empty(QualifiedMessages(modules));
        Assert.Equal(length, RunOf(modules));
    }

    /// <summary>Compiles the modules and runs <c>Run</c> of the first.</summary>
    private static long RunOf(IReadOnlyList<Trulic.Compiler.Ast.ModuleDecl> modules)
    {
        using var telemetry = CompilationTelemetry.Begin("IntrinsicReceiver.compile");
        var emitted = modules.SelectMany(module => CSharpEmitter.Emit(module, modules)).ToList();
        var compilation = CSharpCompilation.Create(
            "IntrinsicGrid_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(
                Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted, "the program does not compile");
        return (long)System.Reflection.Assembly.Load(peStream.ToArray())
            .GetType("Probe.PathRoot.PathRootFunctions")!
            .GetMethod("Run", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)!
            .Invoke(null, [])!;
    }

    /// <summary>The program of <see cref="PathProgram"/> with the holder in
    /// an imported module: the importing module first.</summary>
    private static IReadOnlyList<Trulic.Compiler.Ast.ModuleDecl> QualifiedProgram(
        string declared, string example, string expression) =>
    [
        TrulicParser.Parse($$"""
            module Probe.PathRoot

            {{RootImport}}

            pure F(r: {{declared}}, other: {{declared}}, dur: Duration): Integer {
              let x = {{expression}};
              return 0;
            }
            """),
        TrulicParser.Parse($$"""
            module Probe.PathLib

            shape Holder {
              Value: {{declared}}

              example Sample {
                Value: {{example}}
              }
            }
            """),
    ];

    private static List<string> QualifiedMessages(IReadOnlyList<Trulic.Compiler.Ast.ModuleDecl> modules) =>
        SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error
                && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => $"{d.Code} {d.Message}")
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToList();

    private static List<string> HostRefusals(IReadOnlyList<Trulic.Compiler.Ast.ModuleDecl> modules)
    {
        using var telemetry = CompilationTelemetry.Begin("IntrinsicReceiver.compile");
        var emitted = modules.SelectMany(module => CSharpEmitter.Emit(module, modules)).ToList();
        var compilation = CSharpCompilation.Create(
            "IntrinsicGrid_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(
                Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using var peStream = new MemoryStream();
        return compilation.Emit(peStream).Diagnostics
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .Select(d => d.Id)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// The roots a built-in constructor writes, derived from
    /// <see cref="BuiltInConstructors.All"/>: a value (<c>Zone.Utc</c>) and a
    /// call (<c>Zone.Of("UTC")</c>). A member read after the RENDERING of one
    /// is a member of that <c>String</c> (#809), so the root is crossed through
    /// <c>.Text</c>. The arguments are a string literal for <c>Zone.Of</c>,
    /// which reads a zone name at compile time, and a count everywhere else.
    /// </summary>
    private static IEnumerable<(string Owner, string Root)> ConstructorRoots() =>
        BuiltInConstructors.All.SelectMany(owner => owner.Constructors.Select(constructor =>
            (owner.Name, constructor.IsValue
                ? $"{owner.Name}.{constructor.Name}"
                : $"{owner.Name}.{constructor.Name}("
                    + (owner.Name == "Zone" && constructor.Name == "Of"
                        ? "\"UTC\""
                        : string.Join(", ", Enumerable.Repeat("1", constructor.Arity)))
                    + ")")));

    public static TheoryData<string, string, string> ConstructorRootCells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var (_, root) in ConstructorRoots())
            foreach (var member in IntrinsicMemberCalls.All.OrderBy(m => m, StringComparer.Ordinal))
                foreach (var spelling in PathSpellingAxis)
                {
                    if (!Crossed(member, spelling)) continue;
                    data.Add(root, member, spelling);
                }
        return data;
    }

    [Fact]
    public void TheConstructorRootAxis_CoversEveryConstructor() =>
        Assert.Equal(
            BuiltInConstructors.All.Sum(owner => owner.Constructors.Count),
            ConstructorRoots().Select(r => r.Root).Distinct(StringComparer.Ordinal).Count());

    /// <summary>
    /// A member after the rendering of a built-in constructor reads like the
    /// same member after the rendering of a value of that type (#809, #1036):
    /// the same Trulic diagnostics, and a clean program compiles.
    /// </summary>
    [Theory]
    [MemberData(nameof(ConstructorRootCells))]
    public void AMemberPastAConstructorRendering_ReadsLikeAValue(string root, string member, string spelling)
    {
        var owner = ConstructorRoots().First(r => r.Root == root).Owner;
        var written = Spelling(member, spelling);
        var program = (string expression) => $$"""
            module Probe.RenderedRoot

            pure F(r: {{owner}}, other: String, dur: Duration): Integer {
              let x = {{expression}};
              return 0;
            }
            """;

        AgreesAndCompiles(("rendered", root, member, spelling),
            program($"r.Text.{written}"), program($"{root}.Text.{written}"),
            $"`{root}.Text.{written}`");
    }

    /// <summary>
    /// The clean cells whose C# the host still refuses, each with the probe
    /// that records its defect and the exact host errors of the value and the
    /// path spelling. A cell here must stay red with those errors, so a fix
    /// moves it out of the list.
    /// <para>
    /// The list is empty. An entry is a cell that analysis passes and the host
    /// refuses on the VALUE spelling and on the path spelling with the same
    /// error, so no entry is a path defect.
    /// </para>
    /// </summary>
    private static readonly Dictionary<(string Axis, string Kind, string Member, string Spelling), (string Value, string Path, string Issue)> KnownRed =
        new();

    /// <summary>
    /// The path cells whose vocabulary spelling passes an argument that does
    /// not fit its slot: the completion argument <c>1</c> at a <c>String</c>,
    /// a <c>String</c> key or a <c>Duration</c>. Analysis refuses each on both
    /// spellings with the mismatch code alone, so none reaches the host.
    /// </summary>
    public static TheoryData<string, string, string> TheMismatchedSpellingCells() => new()
    {
        { "String", "contains", "member" },
        { "Map", "get", "member" },
        { "Map", "set", "member" },
        { "Map", "set", "call-then-keys" },
        { "LocalDateTime", "add", "member" },
        { "Duration", "add", "member" },
        { "Instant", "add", "member" },
        { "Time", "add", "member" },
    };

    [Theory]
    [MemberData(nameof(TheMismatchedSpellingCells))]
    public void AMismatchedSpellingCell_IsRefusedWithTheMismatchCode(string kind, string member, string spelling)
    {
        Assert.Contains(PathSpellingCells(), row =>
            (string)row[0] == kind && (string)row[1] == member && (string)row[2] == spelling);
        var written = Spelling(member, spelling);
        var declared = PathDeclared(kind, member);
        var example = PathExample(kind, member);

        Assert.Equal([DiagnosticCodes.IntrinsicArgumentType],
            Codes(PathProgram(declared, example, $"r.{written}")));
        Assert.Equal([DiagnosticCodes.IntrinsicArgumentType],
            Codes(PathProgram(declared, example, $"Holder.Sample.Value.{written}")));
    }

    /// <summary>
    /// The rendered axis of the same mismatch: <c>contains(1)</c> after the
    /// rendering of each built-in constructor root is a <c>String</c> member
    /// with an <c>Integer</c> argument, on the value and on the root.
    /// </summary>
    public static TheoryData<string> TheMismatchedRenderedRoots()
    {
        var data = new TheoryData<string>();
        foreach (var (_, root) in ConstructorRoots()) data.Add(root);
        return data;
    }

    [Theory]
    [MemberData(nameof(TheMismatchedRenderedRoots))]
    public void AMismatchedRenderedCell_IsRefusedWithTheMismatchCode(string root)
    {
        Assert.Contains(ConstructorRootCells(), row =>
            (string)row[0] == root && (string)row[1] == "contains" && (string)row[2] == "member");
        var owner = ConstructorRoots().First(r => r.Root == root).Owner;
        var written = Spelling("contains", "member");
        var program = (string expression) => $$"""
            module Probe.RenderedRoot

            pure F(r: {{owner}}, other: String, dur: Duration): Integer {
              let x = {{expression}};
              return 0;
            }
            """;

        Assert.Equal([DiagnosticCodes.IntrinsicArgumentType], Codes(program($"r.Text.{written}")));
        Assert.Equal([DiagnosticCodes.IntrinsicArgumentType], Codes(program($"{root}.Text.{written}")));
    }

    /// <summary>
    /// Every known-red entry names a cell one of the two path theories runs,
    /// and a committed probe that records its defect. An entry no cell reads
    /// would otherwise excuse nothing and go stale unseen.
    /// </summary>
    [Fact]
    public void EveryKnownRedEntry_IsACellWithAProbe()
    {
        var cells = PathSpellingCells().Select(row => ("path", (string)row[0], (string)row[1], (string)row[2]))
            .Concat(ConstructorRootCells().Select(row => ("rendered", (string)row[0], (string)row[1], (string)row[2])))
            .Concat(QualifiedPathCells().Select(row =>
                ("qualified:" + (string)row[3], (string)row[0], (string)row[1], (string)row[2])))
            .ToHashSet();
        var probes = Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests.E2E", "probes");
        Assert.All(KnownRed, entry =>
        {
            Assert.Contains(entry.Key, cells);
            Assert.True(Directory.Exists(Path.Combine(probes, entry.Value.Issue)),
                $"{entry.Key} cites probes/{entry.Value.Issue}, which does not exist.");
        });
    }

    /// <summary>The value and path spellings agree in analysis and, where it
    /// is clean, compile. Returns the path's host errors, or null when
    /// analysis refuses it.</summary>
    private static string? AgreesAndCompiles(
        (string Axis, string Kind, string Member, string Spelling) cell,
        string asValue, string asPath, string described)
    {
        var valueCodes = Codes(asValue);
        var pathCodes = Codes(asPath);
        Assert.True(valueCodes.SequenceEqual(pathCodes),
            $"{described}: the value spelling gives [{string.Join(", ", valueCodes)}], "
            + $"the path spelling gives [{string.Join(", ", pathCodes)}].");
        if (pathCodes.Count > 0)
        {
            Assert.False(KnownRed.ContainsKey(cell), $"{described} is refused in analysis; remove it from KnownRed.");
            return null;
        }
        // Analysis is clean, so the emitter must lower both spellings. An
        // `UnlowerableMemberException` here is a compiler crash, and it fails
        // the cell rather than reading as "does not compile".
        var value = string.Join(" ", HostRefusals(TrulicParser.Parse(asValue)));
        var path = string.Join(" ", HostRefusals(TrulicParser.Parse(asPath)));
        if (KnownRed.TryGetValue(cell, out var known))
        {
            Assert.True(known.Value == value && known.Path == path,
                $"{described} is known red ({known.Issue}) with value [{known.Value}] and path "
                + $"[{known.Path}], and now gives value [{value}] and path [{path}]. Move the entry.");
            return path;
        }
        Assert.True(value.Length == 0 && path.Length == 0,
            $"{described} passes analysis, and the host refuses it: value [{value}], path [{path}].");
        return path;
    }

    private static string PathProgram(string declared, string example, string expression) => $$"""
        module Probe.PathRoot

        shape Holder {
          Value: {{declared}}

          example Sample {
            Value: {{example}}
          }
        }

        pure F(r: {{declared}}, other: {{declared}}, dur: Duration): Integer {
          let x = {{expression}};
          return 0;
        }
        """;

    private static List<string> Codes(string source) =>
        Analyze(source)
            .Where(d => d.Severity == DiagnosticSeverity.Error
                && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => d.Code)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToList();

    public static TheoryData<string, string> ParenlessCarriedCells()
    {
        var data = new TheoryData<string, string>();
        foreach (var kind in Declared.Keys.OrderBy(k => k, StringComparer.Ordinal))
            foreach (var member in IntrinsicMemberCalls.All.OrderBy(m => m, StringComparer.Ordinal))
            {
                if (IntrinsicReceivers.Carries(kind, member)
                    && UnloweredSpelling(member, "parenless") is not null)
                {
                    data.Add(kind, member);
                }
            }
        return data;
    }

    /// <summary>
    /// The parenless spelling of an argument-taking member, on a receiver that
    /// CARRIES it, is refused once, by the call-form rule, and the message
    /// names the member (#834, #830). Both axes are derived: the members from
    /// <see cref="IntrinsicMemberCalls.All"/> and the carriers from
    /// <see cref="IntrinsicReceivers"/>.
    /// </summary>
    [Theory]
    [MemberData(nameof(ParenlessCarriedCells))]
    public void TheParenlessSpellingOfAnArgumentTakingMember_IsRefusedOnEveryCarrier(
        string kind, string member)
    {
        var declared = kind == "List" && member == "Flatten" ? "List<List<Integer>>"
            : kind == "List" && member == "join" ? "List<String>"
            : Declared[kind];
        var diagnostics = Analyze($$"""
            module Probe.Parenless

            pure F(r: {{declared}}): Integer {
              let x = r.{{member}};
              return 0;
            }
            """).Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != "TRULIC3001").ToList();

        var refusal = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.IntrinsicCallTypeMismatch, refusal.Code);
        Assert.StartsWith($"`{member}` must be called with parentheses", refusal.Message, StringComparison.Ordinal);
        Assert.Equal(4, refusal.Location.Line);
    }

    [Fact]
    public void NoKind_IsBothARowAndABlank()
    {
        var both = IntrinsicReceivers.KindsCarryingNothing
            .Where(kind => IntrinsicReceivers.AdmittedIntrinsicsOf(kind).Count > 0)
            .OrderBy(kind => kind, StringComparer.Ordinal)
            .ToList();

        Assert.True(both.Count == 0,
            $"{string.Join(", ", both)} answer 'no intrinsic member' AND carry one. Only "
            + "the row is read, so the blank is a claim with nothing behind it.");
    }

    /// <summary>
    /// EVERY refusal must be a program the host refuses BECAUSE THE MEMBER IS
    /// NOT THERE.
    /// <para>
    /// This is the constraint the table's rows exist under: #810's acceptance
    /// asks both that <c>"abc".map</c> be refused and that every
    /// currently-compiling pair still compiles, and where the two disagree the
    /// second wins. A cell this rule refuses whose emitted C# COMPILES is a
    /// working program turned away, and it fails here rather than in an
    /// adopter's build.
    /// </para>
    /// <para>
    /// "Does not compile" is not enough on its own. One argument shape lets the
    /// assertion pass on the ARGUMENT — <c>r.add(1)</c> over an <c>Instant</c>
    /// is CS1503 because <c>Add</c> takes a <c>Duration</c>, and the member is
    /// present. So every way the vocabulary gives the member must fail, and
    /// each failure must stand for absence (<see cref="StandsForAbsence"/>).
    /// </para>
    /// <para>
    /// The emitter reads no diagnostics, so a refused program still lowers and
    /// Roslyn can be asked about it. That is what makes the constraint
    /// mechanical instead of a promise in the body.
    /// </para>
    /// <para>
    /// It reaches the cells the emitter LOWERS, and no further. Roslyn is asked
    /// about emitted text, so it cannot tell "this receiver has no such
    /// operation" from "the emitter wrote the Trulic name verbatim" — and
    /// <see cref="UnloweredSpelling"/> names the spellings where the second is
    /// what happens. Those are baselined there rather than counted here, which
    /// is why this theory's cell count is smaller than
    /// <see cref="RefusedCells"/>'s.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(RefusedCellsTheEmitterLowers))]
    public void ARefusedCell_IsAProgramTheHostRefusesToo(
        string kind, string member, string spelling)
    {
        // Decision #1099 refuses a map's `contains` on purpose: the host binds
        // `Enumerable.Contains` over the entries, and no writing in the
        // vocabulary is an entry, so the host cannot infer the element (CS0411).
        // That code is an argument code, so it is pinned here and not counted
        // as absence (StandsForAbsence).
        if ((kind, member) is ("Map", "contains"))
        {
            foreach (var applied in WaysOfWriting(member, spelling))
                Assert.Equal([StaticLinqInference], HostRefusals(Probe(kind, applied)));
            return;
        }
        // Decision #1098 refuses these on purpose: the host binds them, and no
        // Trulic type names their result or their callback element.
        if (IntrinsicReceivers.UntypedSequenceMembers.TryGetValue(kind, out var untyped)
            && untyped.Contains(member))
        {
            // The refusal is on purpose: the host compiles these. A host that
            // refuses one makes the exception unneeded, and this fails.
            foreach (var applied in WaysOfWriting(member, spelling))
                Assert.Empty(HostRefusals(Probe(kind, applied)));
            return;
        }
        foreach (var applied in WaysOfWriting(member, spelling))
        {
            var refusals = HostRefusals(Probe(kind, applied));
            if (ArgumentCodeStandsForAbsence.ContainsKey((kind, member)))
            {
                Assert.NotEmpty(refusals);
                continue;
            }
            Assert.True(refusals.Count > 0,
                $"`r.{applied}` over a `{kind}` is refused by TRULIC2122 and its emitted C# "
                + "COMPILES, so the rule turns away a working program. The row belongs in "
                + "`IntrinsicReceivers.Owned` — the table admits what the host accepts, except "
                + "`IntrinsicReceivers.UntypedSequenceMembers`.");
            Assert.True(refusals.All(code => StandsForAbsence(code, member)),
                $"`r.{applied}` over a `{kind}` is refused by TRULIC2122, and the host's "
                + $"objection is {string.Join(", ", refusals)} rather than a missing member. "
                + "An argument or arity code means the member IS there and this template is "
                + "wrong for this receiver, so the refusal is not proven.");
        }
    }

    /// <summary>
    /// The host codes that mean THIS RECEIVER HAS NO SUCH OPERATION: no member
    /// and no extension method (CS1061), an extension whose receiver does not
    /// fit (CS1929), and no static overload the receiver can reach (CS1503 —
    /// over the helper lowerings the "member" IS an overload set keyed on the
    /// receiver). CS0030 joins them because three members lower by CASTING the
    /// receiver to <c>string</c>; a receiver that cannot be one has no string
    /// operation, and the failed cast is how the host says so. CS0411 joins
    /// them for the members in
    /// <see cref="ExpressionEmitter.LoweredBeforeTheirSignature"/> only
    /// (<see cref="StandsForAbsence"/>): over a receiver that the binder does
    /// not type, they lower to a STATIC generic LINQ call
    /// (<c>Enumerable.First(seq)</c>, #1102), and over a receiver that is no
    /// sequence the host cannot infer the element type. For any other member,
    /// CS0411 is an argument mismatch on a member that exists.
    /// <para>
    /// CS8917 joins them for a value member only (#1249): a member written
    /// without parentheses that no receiver lowering takes is written into C#
    /// as it is spelled, and where LINQ has a method of that name
    /// (<c>r.Last</c>) the host finds the method group and no value. The
    /// receiver has no member of that name that is a value.
    /// </para>
    /// <para>
    /// CS7036 is deliberately ABSENT: a missing required argument means the
    /// member was found. So is CS0029, which means it was found and returned.
    /// </para>
    /// <para>
    /// Every code here is drawn by a cell and none is spare —
    /// <see cref="TheAbsenceSetAndItsExemptions_AreHeldToACell"/> holds that,
    /// so the set cannot widen quietly. The parenless spellings are not here:
    /// <see cref="UnloweredSpelling"/> subtracts them.
    /// </para>
    /// </summary>
    private static readonly HashSet<string> MemberAbsence =
        new(StringComparer.Ordinal) { "CS1061", "CS1929", "CS1503", "CS0030" };

    private const string StaticLinqInference = "CS0411";

    private const string MethodGroupWithNoValue = "CS8917";

    private static bool StandsForAbsence(string code, string member) =>
        MemberAbsence.Contains(code)
        || code == StaticLinqInference && ExpressionEmitter.LoweredBeforeTheirSignature.Contains(member)
        || code == MethodGroupWithNoValue && IntrinsicMemberCalls.ZeroArgument(member);

    /// <summary>
    /// The cells where the host's objection names an ARGUMENT and the member is
    /// absent anyway, each with the reason. Asserted and exhaustive, so a second
    /// one cannot arrive quietly: this is the escape hatch the rule above exists
    /// to close, and it is only honest with a sentence beside it.
    /// </summary>
    private static readonly Dictionary<(string Kind, string Member), string> ArgumentCodeStandsForAbsence =
        new()
        {
            [("Decimal", "add")] =
                "a `decimal` carries a STATIC two-argument `Add`, so the host reports the "
                + "missing second argument before it reports that the name cannot be reached "
                + "through an instance. The operation a Decimal has is `+`.",
        };

    /// <summary>
    /// Both halves of the two sets above are held to a CELL. A code in
    /// <see cref="MemberAbsence"/> that no cell draws widens the gate for free,
    /// and an exemption in <see cref="ArgumentCodeStandsForAbsence"/> that no
    /// cell needs is a hole that closed and stayed open. Each is measured over
    /// the same cells and the same emit → Roslyn call the theory above makes,
    /// so neither is a second oracle.
    /// </summary>
    [Fact]
    public void TheAbsenceSetAndItsExemptions_AreHeldToACell()
    {
        var drawn = new HashSet<string>(StringComparer.Ordinal);
        var exemptionsUsed = new HashSet<(string, string)>();

        foreach (var cell in RefusedCellsTheEmitterLowers())
        {
            var (kind, member) = ((string)cell[0], (string)cell[1]);
            foreach (var applied in WaysOfWriting(member, (string)cell[2]))
            {
                var refusals = HostRefusals(Probe(kind, applied));
                if (refusals.All(code => StandsForAbsence(code, member))) drawn.UnionWith(refusals);
                else exemptionsUsed.Add((kind, member));
            }
        }

        var unusedCodes = MemberAbsence.Append(StaticLinqInference).Append(MethodGroupWithNoValue).Except(drawn)
            .OrderBy(c => c, StringComparer.Ordinal);
        Assert.True(!unusedCodes.Any(),
            $"{string.Join(", ", unusedCodes)} stand for a missing member here and no cell "
            + "draws one. A code nothing reaches widens what counts as a proven refusal "
            + "without ever being read: drop it, or add the cell that needs it.");

        var unusedExemptions = ArgumentCodeStandsForAbsence.Keys
            .Where(cell => !exemptionsUsed.Contains(cell))
            .OrderBy(cell => cell.Kind, StringComparer.Ordinal);
        Assert.True(!unusedExemptions.Any(),
            $"{string.Join(", ", unusedExemptions.Select(c => $"{c.Kind}.{c.Member}"))} are "
            + "exempted from the absence set and draw an absence code anyway. The hole "
            + "closed; delete the exemption so the cell is asserted like the rest.");
    }

    /// <summary>How the member is written, over every way the vocabulary gives
    /// it. The parenless spelling has one form whatever the arity.</summary>
    private static IEnumerable<string> WaysOfWriting(string member, string spelling) =>
        spelling == "call"
            ? IntrinsicReceivers.CompletionsFor(member).Select(way => member + way.Arguments)
            : [member];

    private static Trulic.Compiler.Ast.ModuleDecl Probe(string kind, string applied)
    {
        // `Flatten` is a `List` member whose shape is nested: `List<Integer>`
        // is the grid's List receiver, and the call analyzer refuses that
        // shape. A completion that is asked to type must stand on a carrier
        // that actually accepts it.
        var declared = kind == "List" && applied.StartsWith("Flatten", StringComparison.Ordinal)
            ? "List<List<Integer>>"
            : kind == "List" && applied.StartsWith("join", StringComparison.Ordinal) ? "List<String>"
            : Declared[kind];
        // A rejecting time member propagates through a function that declares
        // its channel, so its value is the member's success (#1241).
        var rejects = TemporalMembers.Of(kind, applied.Split('(')[0])?.Rejects is { } channel
            ? $"\n  rejects {channel}"
            : "";
        return TrulicParser.Parse($$"""
            module Probe.RefusedCompiles

            pure F(r: {{declared}}, other: {{declared}}, dur: Duration): Integer{{rejects}} {
              let x = r.{{applied}};
              return 0;
            }
            """);
    }
    public static TheoryData<string, string, string> AliasCells() => new()
    {
        { "type A: Integer", "A", "r.toDecimalExact()" },
        { "type A: Decimal", "A", "r.toIntegerExact()" },
        { "type A: Rational", "A", "r.toDecimalExact()" },
        { "type A: String", "A", "r.Length" },
        { "type A: String", "A", "r.toLower(Locale.Invariant)" },
        { "type A: String", "A", "r.split(\",\")" },
        { "type A: String", "A", "r.contains(\"a\")" },
        { "type A: String\ntype B: A", "B", "r.Length" },
        { "type A: String\ntype B: A", "B", "r.contains(\"a\")" },
        { "type A: List<Integer>", "A", "r.Length" },
        { "type A: List<Integer>", "A", "r.map(x => x + 1)" },
        { "type A: List<Integer>", "A", "r.get(0)" },
        { "type A: Map<String, Integer>", "A", "r.containsKey(\"a\")" },
        { "type A: Map<String, Integer>", "A", "r.Keys" },
        { "type A: Bytes", "A", "r.Length" },
        { "type A: Bytes\ntype B: A", "B", "r.take(1)" },
        { "type A: Instant", "A", "r.in(Zone.Of(\"UTC\"))" },
        { "type A: Date", "A", "r.daysUntil(other)" },
        { "type A: LocalDateTime", "A", "r.atEarlier(Zone.Of(\"UTC\"))" },
        { "type A: Time\ntype B: A", "B", "r.Text" },
        { "type A: Duration", "A", "r.add(dur)" },
    };

    /// <summary>
    /// The alias axis reaches every kind that carries something. A kind left out
    /// has alias cells that pass analysis and cannot be built, with no
    /// gate over them — which is the state this axis exists to end.
    /// </summary>
    [Fact]
    public void TheAliasAxis_CoversEveryCarryingKind()
    {
        var crossed = AliasCells()
            .Select(cell => (string)cell[0])
            .Select(aliases => aliases[(aliases.IndexOf(": ", StringComparison.Ordinal) + 2)..])
            .Select(name => name.Split('\n')[0])
            .Select(name => name.Contains('<', StringComparison.Ordinal)
                ? name[..name.IndexOf('<', StringComparison.Ordinal)]
                : name)
            .Distinct(StringComparer.Ordinal)
            .ToHashSet(StringComparer.Ordinal);

        var uncrossed = IntrinsicReceivers.Kinds
            .Where(kind => !crossed.Contains(kind))
            .OrderBy(kind => kind, StringComparer.Ordinal)
            .ToList();

        Assert.True(uncrossed.Count == 0,
            "A receiver kind carries intrinsic members and no alias cell declares an alias "
            + $"over it, so its alias sites have no gate: {string.Join(", ", uncrossed)}");
    }

    [Theory]
    [MemberData(nameof(AliasCells))]
    public void AnAliasTypedReceiver_IsSilentAndCompiles(string aliases, string declared, string apply)
    {
        var module = TrulicParser.Parse($$"""
            module Probe.AliasAxis

            {{aliases}}

            pure F(r: {{declared}}, other: {{declared}}, dur: Duration): Integer {
              let x = {{apply}};
              return 0;
            }
            """);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics, d =>
            d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification);
        CompileOrFail(module, $"{apply} over {declared}");
    }

    /// <summary>One refused member per declarable kind × alias depth × receiver root × declaration route.
    /// Other refused names stay in the base-receiver grid; invalid arguments are outside this cube.</summary>
    public static TheoryData<string, int, string, string> AliasRefusalCells()
    {
        var data = new TheoryData<string, int, string, string>();
        foreach (var kind in Declared.Keys)
        foreach (var depth in new[] { 1, 2 })
        foreach (var root in new[] { "value", "call-result", "example-path" })
        foreach (var route in new[] { "local", "imported" })
            data.Add(kind, depth, root, route);
        return data;
    }

    [Theory]
    [MemberData(nameof(AliasRefusalCells))]
    public void AnAliasReceiver_KeepsItsBaseRefusal(string kind, int depth, string root, string route)
    {
        var alias = depth == 1 ? "A" : "B";
        var receiver = root switch
        {
            "value" => "r",
            "call-result" => "Make()",
            "example-path" => "Holder.Sample.Value",
            _ => throw new ArgumentOutOfRangeException(nameof(root)),
        };
        var applied = kind == "Map" ? "add(1)" : "Keys";
        var aliases = $"type A: {Declared[kind]}" + (depth == 2 ? "\ntype B: A" : "");
        string Source(string declared, string declarations) => $$"""
            module Probe.AliasRefusal
            {{(route == "imported" ? "import Probe.AliasLibrary" : declarations)}}
            shape Holder {
              Value: {{declared}}
              example Sample { Value: {{ExampleValue[kind]}} }
            }
            pure Make(): {{declared}} { return {{ExampleValue[kind]}}; }
            pure F(r: {{declared}}): Integer {
              let x = {{receiver}}.{{applied}};
              return 0;
            }
            """;
        List<Diagnostic> Errors(string source, string declarations) =>
            SemanticAnalyzer.Analyze(AliasModules(TrulicParser.Parse(source), declarations, route)).Diagnostics.Where(d =>
            d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification).ToList();
        var control = Assert.Single(Errors(Source(Declared[kind], ""), ""));
        Assert.Equal(DiagnosticCodes.IntrinsicMemberReceiver, control.Code);
        var source = Source(alias, aliases);
        var refusal = Assert.Single(Errors(source, aliases));
        Assert.Equal(control.Code, refusal.Code);
        Assert.Equal(control.Message.Replace(
            $"not a member of '{kind}'", $"not a member of '{alias}', an alias over '{kind}'", StringComparison.Ordinal),
            refusal.Message);
        Assert.Equal(Array.FindIndex(source.Split('\n'), line => line.Contains("let x", StringComparison.Ordinal)) + 1,
            refusal.Location.Line);
        Assert.Equal(control.Location.Column, refusal.Location.Column);
    }

    private static IEnumerable<(string Kind, string Member, string Apply)> AliasApplications() =>
        Carried.Select(cell => (cell.Key.Kind, cell.Key.Member, cell.Value.Apply))
            .Concat(TemporalMembers.All.Where(member => member.Rejects is null).Select(member =>
                (member.Receiver, member.Name, member.Arity == 0
                    ? $"r.{member.Name}"
                    : $"r.{member.Name}(other)")));

    /// <summary>
    /// The alias-lowering cube's sample on a pull request (<see cref="GridSample"/>). The
    /// core is the kind, the member and the application, crossed in full: what a member
    /// lowers to is a function of those. Alias depth, receiver root, argument alias depth,
    /// route and emission context are contexts, each met with every application.
    /// </summary>
    internal static readonly GridSample.Axes AliasLoweringAxes = new([0, 1, 2], 3, 4, 5, 6, 7);

    /// <summary>Carried applications and non-rejecting time members × alias depth × receiver root × temporal argument alias depth × declaration route × emission context.
    /// Rejecting time calls use the rejection harness; this cube does not cover invalid arguments.
    /// A value member has no call form (#1249), so the cube writes it once, without parentheses.</summary>
    public static TheoryData<string, string, string, int, string, int, string, string> AliasLoweringCells()
    {
        var data = new TheoryData<string, string, string, int, string, int, string, string>();
        foreach (var (kind, member, application) in AliasApplications())
        foreach (var depth in new[] { 1, 2 })
        foreach (var root in new[] { "value", "call-result", "example-path" })
        foreach (var argumentDepth in TemporalMembers.Of(kind, member)?.Argument is not null
                     ? new[] { 0, 1, 2 } : new[] { 0 })
        foreach (var route in new[] { "local", "imported" })
        foreach (var context in new[] { "body", "result-field-predicate", "generic-result-field-predicate" })
        {
            data.Add(kind, member, application, depth, root, argumentDepth, route, context);
        }
        return data;
    }

    [Fact]
    public void TheAliasLoweringCube_HasEveryCell()
    {
        var cells = AliasLoweringCells();
        Assert.Equal(4500, cells.Count);
        Assert.Equal(216, AliasRefusalCells().Count);
        foreach (var route in new[] { "local", "imported" })
        {
            Assert.Equal(2250, cells.Count(cell => (string)cell[6] == route));
            Assert.Equal(108, AliasRefusalCells().Count(cell => (string)cell[3] == route));
        }
        foreach (var context in new[] { "body", "result-field-predicate", "generic-result-field-predicate" })
            Assert.Equal(1500, cells.Count(cell => (string)cell[7] == context));
        foreach (var route in new[] { "local", "imported" })
        foreach (var context in new[] { "body", "result-field-predicate", "generic-result-field-predicate" })
            Assert.Equal(750, cells.Count(cell => (string)cell[6] == route && (string)cell[7] == context));
        Assert.Equal(cells.Count, cells.Select(cell => string.Join("/", cell)).Distinct(StringComparer.Ordinal).Count());
    }

    internal static void AnAliasIntrinsic_RunsLikeItsBase(
        string kind, string member, string application, int depth, string root, int argumentDepth, string route,
        string emissionContext)
    {
        var declared = Declared[kind];
        var value = kind == "Map" ? "Map<String, Integer> { \"a\": 1 }" : ExampleValue[kind];
        var alias = depth == 1 ? "A" : "B";
        var aliases = $"type A: {declared}" + (depth == 2 ? "\ntype B: A" : "");
        var receiver = (root, emissionContext) switch
        {
            ("value", "body") => "r",
            ("value", "result-field-predicate" or "generic-result-field-predicate") => "Receiver",
            ("call-result", _) => "Make()",
            ("example-path", _) => "Holder.Sample.Value",
            _ => throw new ArgumentOutOfRangeException(nameof(root)),
        };
        var argumentType = TemporalMembers.Of(kind, member)?.Argument;
        var otherType = argumentType ?? declared;
        var aliasOtherType = argumentDepth switch { 1 => "Other", 2 => "Other2", _ => otherType };
        if (argumentDepth > 0) aliases += $"\ntype Other: {otherType}";
        if (argumentDepth > 1) aliases += "\ntype Other2: Other";
        var otherValue = argumentType is null ? value : ExampleValue[argumentType];
        var applied = System.Text.RegularExpressions.Regex.Replace(application, @"\br\b", receiver);
        if (emissionContext is "result-field-predicate" or "generic-result-field-predicate")
        {
            applied = System.Text.RegularExpressions.Regex.Replace(applied, @"\bother\b", "Other");
            applied = System.Text.RegularExpressions.Regex.Replace(applied, @"\bdur\b", "DurationValue");
        }
        var body = emissionContext switch
        {
            "body" => $$"""
                pure F(): Boolean {
                  let r: {{alias}} = {{value}};
                  let dur: Duration = "PT1H";
                  let other: {{aliasOtherType}} = {{otherValue}};
                  return ({{applied}}).Text == Base({{value}}, {{otherValue}}, dur);
                }
                """,
            "result-field-predicate" => $$"""
                shape PredicateResult {
                  Receiver: {{alias}}
                  Other: {{aliasOtherType}}
                  DurationValue: Duration
                }
                pure F(): PredicateResult
                  verify "the result field intrinsic matches its base" {
                    () is { !(({{applied}}).Text != Base({{value}}, {{otherValue}}, Duration("PT1H"))) }
                  }
                {
                  return PredicateResult {
                    Receiver: {{value}},
                    Other: {{otherValue}},
                    DurationValue: "PT1H"
                  };
                }
                """,
            "generic-result-field-predicate" => $$"""
                shape PredicateResult<T, U> {
                  Receiver: T
                  Other: U
                  DurationValue: Duration
                }
                pure F(): PredicateResult<{{alias}}, {{aliasOtherType}}>
                  verify "the generic result field intrinsic matches its base" {
                    () is { !(({{applied}}).Text != Base({{value}}, {{otherValue}}, Duration("PT1H"))) }
                  }
                {
                  return PredicateResult<{{alias}}, {{aliasOtherType}}> {
                    Receiver: {{value}},
                    Other: {{otherValue}},
                    DurationValue: "PT1H"
                  };
                }
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(emissionContext)),
        };
        var module = TrulicParser.Parse($$"""
            module Probe.AliasLowering

            {{(route == "imported" ? "import Probe.AliasLibrary" : aliases)}}
            shape Holder {
              Value: {{alias}}
              example Sample { Value: {{value}} }
            }
            pure Make(): {{alias}} { return {{value}}; }
            pure Base(r: {{declared}}, other: {{otherType}}, dur: Duration): String { return ({{application}}).Text; }
            {{body}}
            """);
        var modules = AliasModules(module, aliases, route);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze(modules).Diagnostics, d =>
            d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification);
        using var telemetry = CompilationTelemetry.Begin("IntrinsicReceiver.compile");
        var emitted = modules.SelectMany(item => CSharpEmitter.Emit(item, allModules: modules))
            .Concat(emissionContext is "result-field-predicate" or "generic-result-field-predicate"
                ? modules.SelectMany(item => ManifestEmitter.Emit(item, modules))
                : [])
            .ToList();
        var compilation = CSharpCompilation.Create(
            "AliasLowering_" + Guid.NewGuid().ToString("N"),
            emitted.Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(
            compilation, stream, emitted, $"{kind}.{member}/{depth}/{root}/{route}/{emissionContext}");
        var loadContext = new System.Runtime.Loader.AssemblyLoadContext("AliasLowering", isCollectible: true);
        try
        {
            stream.Position = 0;
            var assembly = loadContext.LoadFromStream(stream);
            if (emissionContext == "body")
            {
                Assert.Equal(true, assembly.GetType("Probe.AliasLowering.AliasLoweringFunctions")!
                    .GetMethod("F")!.Invoke(null, null));
            }
            else
            {
                var entries = Assert.IsAssignableFrom<IReadOnlyList<VerifyEntry>>(
                    assembly.GetType("Probe.AliasLowering.Verification.__TrulicVerificationManifest")!
                        .GetField("VerifyEntries")!.GetValue(null));
                var entry = Assert.Single(entries);
                var run = new RecordingRunContext();
                entry.Run(run);
                Assert.Equal(VerifyOutcome.Pass, run.Outcome);
            }
        }
        finally
        {
            loadContext.Unload();
        }
    }

    private static IReadOnlyList<Trulic.Compiler.Ast.ModuleDecl> AliasModules(
        Trulic.Compiler.Ast.ModuleDecl module, string aliases, string route) => route switch
    {
        "local" => [module],
        "imported" => [TrulicParser.Parse($"module Probe.AliasLibrary\n{aliases}\n"), module],
        _ => throw new ArgumentOutOfRangeException(nameof(route)),
    };

    /// <summary>
    /// Which built-ins the table declines is measured, not asserted. A name the
    /// host has no type for is CS0246 wherever it appears, whatever member is
    /// written, so refusing the MEMBER on one would name the wrong fault. The
    /// oracle is Roslyn, and the declined set must be exactly what it cannot
    /// name.
    /// </summary>
    [Fact]
    public void TheDeclinedBuiltIns_AreExactlyTheOnesTheHostCannotName()
    {
        var unnameable = new List<string>();
        foreach (var name in SymbolTable.AllBuiltInTypeNames().OrderBy(n => n, StringComparer.Ordinal))
        {
            var module = TrulicParser.Parse($$"""
                module Probe.HostName

                pure F(r: {{Spelled(name)}}): String {
                  return r.Text;
                }
                """);
            if (SemanticAnalyzer.Analyze([module]).Diagnostics
                .Any(d => d.Severity == DiagnosticSeverity.Error
                          && d.Code != DiagnosticCodes.MissingHappyPathVerification))
            {
                continue;
            }
            if (!Compiles(module)) unnameable.Add(name);
        }

        var declinedForThatReason = SymbolTable.AllBuiltInTypeNames()
            .Where(name => IntrinsicReceivers.NotJudgedBecause(name) is { } why
                           && why.Contains("CsType", StringComparison.Ordinal))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(unnameable, declinedForThatReason);
    }

    /// <summary>A generic built-in needs its arguments to stand in a parameter
    /// slot; every other built-in stands alone.</summary>
    private static string Spelled(string name) => name switch
    {
        "List" or "Option" => $"{name}<Integer>",
        "Map" => "Map<String, Integer>",
        "Result" => "Result<Integer, ExternFault>",
        _ => name,
    };

    /// <summary>The distinct host error ids the module's emitted C# draws,
    /// empty when it builds.</summary>
    private static List<string> HostRefusals(Trulic.Compiler.Ast.ModuleDecl module)
    {
        using var telemetry = CompilationTelemetry.Begin("IntrinsicReceiver.compile");
        var emitted = CSharpEmitter.Emit(module).ToList();
        var compilation = CSharpCompilation.Create(
            "IntrinsicGrid_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(
                Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using var peStream = new MemoryStream();
        return compilation.Emit(peStream).Diagnostics
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .Select(d => d.Id)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();
    }

    private static bool Compiles(Trulic.Compiler.Ast.ModuleDecl module)
    {
        // The emitter refuses to write an intrinsic as a host member (#1036
        // U2). Every caller passes an analysis-clean program, so that refusal
        // is a compiler crash, and it propagates.
        using var telemetry = CompilationTelemetry.Begin("IntrinsicReceiver.compile");
        var emitted = CSharpEmitter.Emit(module).ToList();
        var compilation = CSharpCompilation.Create(
            "IntrinsicGrid_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(
                Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using var peStream = new MemoryStream();
        return compilation.Emit(peStream).Success;
    }

    /// <summary>
    /// <see cref="Compiles"/> for a program analysis REFUSES. The emitter is
    /// not required to lower a refused program, so its refusal to write an
    /// intrinsic as a host member reads as "does not compile" here, and only
    /// here.
    /// </summary>
    private static bool CompilesUnlessRefused(Trulic.Compiler.Ast.ModuleDecl module)
    {
        try
        {
            return Compiles(module);
        }
        catch (UnlowerableMemberException)
        {
            return false;
        }
    }

    private static IReadOnlyList<Diagnostic> Analyze(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;

    private static void CompileOrFail(Trulic.Compiler.Ast.ModuleDecl module, string because)
    {
        using var telemetry = CompilationTelemetry.Begin("IntrinsicReceiver.compile");
        var emitted = CSharpEmitter.Emit(module).ToList();
        var compilation = CSharpCompilation.Create(
            "IntrinsicGrid_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(
                Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted, because);
    }

    [GridPart]
    public sealed class AnAliasIntrinsic_RunsLikeItsBase_Part0
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(GridSample.Of(IntrinsicReceiverGridTests.AliasLoweringCells(), IntrinsicReceiverGridTests.AliasLoweringAxes), 0);

        [Theory]
        [MemberData(nameof(Cells))]
        public void AnAliasIntrinsic_RunsLikeItsBase(string kind, string member, string application, int depth, string root, int argumentDepth, string route,
        string emissionContext) =>
            IntrinsicReceiverGridTests.AnAliasIntrinsic_RunsLikeItsBase(kind, member, application, depth, root, argumentDepth, route, emissionContext);
    }

    [GridPart]
    public sealed class AnAliasIntrinsic_RunsLikeItsBase_Part1
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(GridSample.Of(IntrinsicReceiverGridTests.AliasLoweringCells(), IntrinsicReceiverGridTests.AliasLoweringAxes), 1);

        [Theory]
        [MemberData(nameof(Cells))]
        public void AnAliasIntrinsic_RunsLikeItsBase(string kind, string member, string application, int depth, string root, int argumentDepth, string route,
        string emissionContext) =>
            IntrinsicReceiverGridTests.AnAliasIntrinsic_RunsLikeItsBase(kind, member, application, depth, root, argumentDepth, route, emissionContext);
    }

    [GridPart]
    public sealed class AnAliasIntrinsic_RunsLikeItsBase_Part2
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(GridSample.Of(IntrinsicReceiverGridTests.AliasLoweringCells(), IntrinsicReceiverGridTests.AliasLoweringAxes), 2);

        [Theory]
        [MemberData(nameof(Cells))]
        public void AnAliasIntrinsic_RunsLikeItsBase(string kind, string member, string application, int depth, string root, int argumentDepth, string route,
        string emissionContext) =>
            IntrinsicReceiverGridTests.AnAliasIntrinsic_RunsLikeItsBase(kind, member, application, depth, root, argumentDepth, route, emissionContext);
    }

    [GridPart]
    public sealed class AnAliasIntrinsic_RunsLikeItsBase_Part3
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(GridSample.Of(IntrinsicReceiverGridTests.AliasLoweringCells(), IntrinsicReceiverGridTests.AliasLoweringAxes), 3);

        [Theory]
        [MemberData(nameof(Cells))]
        public void AnAliasIntrinsic_RunsLikeItsBase(string kind, string member, string application, int depth, string root, int argumentDepth, string route,
        string emissionContext) =>
            IntrinsicReceiverGridTests.AnAliasIntrinsic_RunsLikeItsBase(kind, member, application, depth, root, argumentDepth, route, emissionContext);
    }

    [GridPart]
    public sealed class APathFromADeclaration_ReadsLikeAValue_Part0
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(IntrinsicReceiverGridTests.PathSpellingCells(), 0);

        [Theory]
        [MemberData(nameof(Cells))]
        public void APathFromADeclaration_ReadsLikeAValue(string kind, string member, string spelling) =>
            IntrinsicReceiverGridTests.APathFromADeclaration_ReadsLikeAValue(kind, member, spelling);
    }

    [GridPart]
    public sealed class APathFromADeclaration_ReadsLikeAValue_Part1
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(IntrinsicReceiverGridTests.PathSpellingCells(), 1);

        [Theory]
        [MemberData(nameof(Cells))]
        public void APathFromADeclaration_ReadsLikeAValue(string kind, string member, string spelling) =>
            IntrinsicReceiverGridTests.APathFromADeclaration_ReadsLikeAValue(kind, member, spelling);
    }

    [GridPart]
    public sealed class APathFromADeclaration_ReadsLikeAValue_Part2
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(IntrinsicReceiverGridTests.PathSpellingCells(), 2);

        [Theory]
        [MemberData(nameof(Cells))]
        public void APathFromADeclaration_ReadsLikeAValue(string kind, string member, string spelling) =>
            IntrinsicReceiverGridTests.APathFromADeclaration_ReadsLikeAValue(kind, member, spelling);
    }

    [GridPart]
    public sealed class APathFromADeclaration_ReadsLikeAValue_Part3
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(IntrinsicReceiverGridTests.PathSpellingCells(), 3);

        [Theory]
        [MemberData(nameof(Cells))]
        public void APathFromADeclaration_ReadsLikeAValue(string kind, string member, string spelling) =>
            IntrinsicReceiverGridTests.APathFromADeclaration_ReadsLikeAValue(kind, member, spelling);
    }
}
