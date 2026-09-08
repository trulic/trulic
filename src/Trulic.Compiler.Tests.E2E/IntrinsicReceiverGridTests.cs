using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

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
/// <c>TRULIC2120</c>. The refused half asks for the code, the message, the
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
            ["Boolean"] = "Boolean",
            ["Uuid"] = "Uuid",
            ["Instant"] = "Instant",
            ["Duration"] = "Duration",
            ["Date"] = "Date",
            ["DateTime"] = "DateTime",
            ["Time"] = "Time",
            ["Int32"] = "Int32",
            ["Int64"] = "Int64",
            ["Byte"] = "Byte",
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
        };

    /// <summary>
    /// Every carried member of a kind this grid crosses: the Trulic type the
    /// result goes into, and the expression that produces it. The slot is
    /// DECLARED, because a member whose lowering produces a value no Trulic
    /// type names is the half an untyped <c>let</c> cannot see.
    /// <para>
    /// <see cref="Unslotted"/> is the one exception, and it records a measured
    /// limit rather than a preference: <c>split</c> lowers to a host
    /// <c>string[]</c>, which no <c>List&lt;String&gt;</c> slot accepts (CS0029)
    /// though §3.12 documents that result. The receiver is right and the result
    /// type is not, so the cell asks what this grid owns — that the member is
    /// carried and lowers — and the result type is an open question for the
    /// owner.
    /// </para>
    /// </summary>
    private const string Unslotted = "";

    private static readonly IReadOnlyDictionary<(string Kind, string Member), (string Result, string Apply)> Carried =
        new Dictionary<(string, string), (string, string)>()
        {
            [("String", "contains")] = ("Boolean", "r.contains(\"a\")"),
            [("String", "length")] = ("Integer", "r.length"),
            [("String", "split")] = (Unslotted, "r.split(\",\")"),
            [("String", "toLower")] = ("String", "r.toLower(Locale.Invariant)"),
            [("String", "toUpper")] = ("String", "r.toUpper(Locale.Invariant)"),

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
            [("List", "head")] = ("Option<Integer>", "r.head"),
            [("List", "firstOrNone")] = ("Option<Integer>", "r.firstOrNone"),
            [("List", "length")] = ("Integer", "r.length"),
            [("List", "take")] = ("List<Integer>", "r.take(1)"),
            [("List", "drop")] = ("List<Integer>", "r.drop(1)"),
            [("List", "reverse")] = ("List<Integer>", "r.reverse"),

            [("Map", "containsKey")] = ("Boolean", "r.containsKey(\"a\")"),
            [("Map", "get")] = ("Option<Integer>", "r.get(\"a\")"),
            [("Map", "set")] = ("Map<String, Integer>", "r.set(\"a\", 1)"),
            [("Map", "keys")] = ("List<String>", "r.keys"),
            [("Map", "values")] = ("List<Integer>", "r.values"),
            [("Map", "length")] = ("Integer", "r.length"),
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
            "TRULIC2120 judges a receiver kind no cell in this grid declares a "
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

            pure F(r: {{Declared[kind]}}): {{(result == Unslotted ? "Integer" : result)}} {
            {{body}}
            }
            """);

        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(
            analysis.Diagnostics,
            d => d.Code == DiagnosticCodes.IntrinsicMemberReceiver);
        CompileOrFail(module, $"`{apply}` on a `{kind}` does not compile");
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
    private static readonly string[] Spellings = ["call", "parenless"];

    public static TheoryData<string, string, string> RefusedCells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var kind in Declared.Keys.OrderBy(k => k, StringComparer.Ordinal))
            foreach (var member in IntrinsicMemberCalls.All.OrderBy(m => m, StringComparer.Ordinal))
            {
                if (IntrinsicReceivers.Carries(kind, member)) continue;
                // The call-spelled time members are TRULIC2111's on every
                // receiver, and that rule names where the member DOES live.
                if (TemporalMembers.CallNames.Contains(member)) continue;
                foreach (var spelling in Spellings) data.Add(kind, member, spelling);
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
        // pinned here exactly, for every cell; the "did you mean" that follows
        // it depends on the two names' edit distance, and
        // `IntrinsicReceiverAnalyzerTests` pins that whole message on the cells
        // it matters for.
        Assert.StartsWith(
            $"'{member}' is not a member of '{kind}'. {Carries(kind)}",
            refusal.Message, StringComparison.Ordinal);
        Assert.True(refusal.Location.Column > 0);
    }

    /// <summary>The tail of the message: what the receiver carries instead,
    /// composed from the table so this grid states no member list of its
    /// own.</summary>
    private static string Carries(string kind)
    {
        var carried = IntrinsicReceivers.MembersOf(kind);
        return carried.Count == 0
            ? $"'{kind}' carries no intrinsic member; every value carries 'text'."
            : $"'{kind}' carries {string.Join(", ", carried)}.";
    }

    /// <summary>
    /// The partition between the three owners, on the receivers where two of
    /// them could both speak. Each cell earns exactly one diagnostic, and it is
    /// the one whose rule can say what the other cannot.
    /// </summary>
    [Theory]
    [InlineData("List<Integer>", "in(Zone.Of(\"UTC\"))", DiagnosticCodes.TemporalMemberReceiver)]
    [InlineData("Bytes", "map(b => b)", DiagnosticCodes.BytesMemberReceiver)]
    [InlineData("Map<String, Integer>", "contains(\"a\")", DiagnosticCodes.IntrinsicMemberReceiver)]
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
                  return r.text;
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

    private static IReadOnlyList<Diagnostic> Analyze(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;

    private static void CompileOrFail(Trulic.Compiler.Ast.ModuleDecl module, string because)
    {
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
}
