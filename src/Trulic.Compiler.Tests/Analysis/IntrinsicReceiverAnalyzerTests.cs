using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for <see cref="IntrinsicReceiverAnalyzer"/> (#810, #979): an intrinsic
/// member written on a receiver whose type does not carry it is
/// <c>TRULIC2122</c>, not a C# error on a program <c>compile check</c>
/// accepted.
/// <para>
/// The fire cases pin the code, the message, the location and the COUNT — one
/// mistake earns one report, and a second rule firing at the same position is
/// the failure this rule's subtractions exist to prevent. The silence cases
/// pin the receivers it declines to judge, which is where a membership rule's
/// cost lands: a false refusal is a legal program turned away.
/// </para>
/// </summary>
public class IntrinsicReceiverAnalyzerTests
{
    private static List<Diagnostic> Analyze(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

    private static List<Diagnostic> Refusals(string source) =>
        Analyze(source)
            .Where(d => d.Code == DiagnosticCodes.IntrinsicMemberReceiver)
            .ToList();

    /// <summary>
    /// <c>head</c> and <c>firstOrNone</c> over a <c>List</c> give an
    /// <c>Option</c> of the element (#1081), so the member after one is judged
    /// over that <c>Option</c>, on a value and on a path.
    /// </summary>
    [Theory]
    [InlineData("head", "xs.head.keys", 11)]
    [InlineData("firstOrNone", "xs.firstOrNone.keys", 11)]
    [InlineData("head", "Box.Full.Items.head.keys", 11)]
    [InlineData("firstOrNone", "Box.Full.Items.firstOrNone.keys", 11)]
    public void AMemberAfterHeadOverAList_IsJudgedOverTheOption(string member, string expression, int column)
    {
        var refusal = Assert.Single(Refusals($$"""
            module Probe.HeadKeys

            shape Box {
              Items: List<Map<String, Integer>>

              example Full {
                Items: [Map<String, Integer> { "a": 1 }]
              }
            }

            pure FirstKeys(xs: List<Map<String, Integer>>): Integer {
              let k = {{expression}};
              return 0;
            }
            """));

        Assert.Equal(DiagnosticCodes.IntrinsicMemberReceiver, refusal.Code);
        Assert.Equal(
            "'keys' is not a member of 'Option'. 'Option' carries no intrinsic member; "
            + "every value carries 'text'.",
            refusal.Message);
        Assert.Equal(12, refusal.Location.Line);
        Assert.Equal(column, refusal.Location.Column);
        // The missing `verify` block is the only other finding.
        Assert.Equal(
            [DiagnosticCodes.IntrinsicMemberReceiver, DiagnosticCodes.MissingHappyPathVerification],
            Analyze($"module Probe.HeadKeys\npure F(xs: List<Map<String, Integer>>): Integer {{\n  let k = xs.{member}.keys;\n  return 0;\n}}\n")
                .Select(d => d.Code).Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// A map carries no <c>add</c>: <c>TrulicMap</c> has none and a map's
    /// insert is <c>set</c>. The message names the receiver, the member and
    /// what the receiver does carry.
    /// </summary>
    [Fact]
    public void AddOnAMap_IsRefused_NamingTheReceiverTheMemberAndWhatItCarries()
    {
        var refusal = Assert.Single(Refusals("""
            module Probe.MapAdd

            pure Grow(m: Map<String, Integer>): Integer {
              let x = m.add(1);
              return 0;
            }
            """));

        Assert.Equal(DiagnosticCodes.IntrinsicMemberReceiver, refusal.Code);
        Assert.Equal(
            "'add' is not a member of 'Map'. 'Map' carries all, any, contains, containsKey, "
            + "count, drop and 19 more (the reference lists them).",
            refusal.Message);
        Assert.Equal(4, refusal.Location.Line);
        Assert.Equal(11, refusal.Location.Column);
    }

    /// <summary>
    /// The neighbouring case this rule does NOT take, and the reason it cannot.
    /// A map's ELEMENT is an entry, so the host resolves <c>contains</c> over
    /// one and <c>m.any(kv =&gt; m.contains(kv))</c> runs
    /// (<c>probes/995-map-entry-contains</c>). Separating that from a KEY-shaped
    /// argument reads the ARGUMENT, which a receiver-typed rule does not, so
    /// <c>m.contains(key)</c> stays the host's — CS1929,
    /// <c>probes/979-map-contains-passes-check</c>.
    /// </summary>
    [Fact]
    public void ContainsOnAMap_IsNotRefused()
    {
        Assert.Empty(Refusals("""
            module Probe.MapContains

            pure Has(m: Map<String, Integer>, k: String): Boolean {
              return m.contains(k);
            }
            """));
    }

    /// <summary>
    /// A receiver an intrinsic CALL produces is typed as the parenless one is
    /// (#1102): <c>slice</c> gives a <c>String</c>, which carries no
    /// <c>filter</c>, and <c>head()</c> gives an <c>Option</c>. The call forms
    /// <c>toLower(l)</c>, <c>toUpper(l)</c> and <c>text()</c> give a
    /// <c>String</c>, so a refused <c>head</c> after them is refused here and
    /// does not reach the emitter's fallback for an untyped receiver.
    /// </summary>
    [Theory]
    [InlineData("s: String", "s.slice(0, 1).filter(c => true)",
        "'filter' is not a member of 'String'. " + StringCarries)]
    [InlineData("xs: List<Map<String, Integer>>", "xs.head().keys",
        "'keys' is not a member of 'Option'. 'Option' carries no intrinsic member; every value carries 'text'.")]
    [InlineData("s: String", "s.toLower(Locale.Invariant).head.text == \"a\"",
        "'head' is not a member of 'String'. " + StringCarries)]
    [InlineData("s: String", "s.toUpper(Locale.Invariant).firstOrNone",
        "'firstOrNone' is not a member of 'String'. " + StringCarries)]
    [InlineData("n: Integer", "n.text().head()",
        "'head' is not a member of 'String'. " + StringCarries)]
    public void AReceiverAnIntrinsicCallProduces_IsJudged(string parameter, string expression, string message)
    {
        var refusal = Assert.Single(Analyze($$"""
            module Probe.CallResult

            pure F({{parameter}}): Integer {
              let x = {{expression}};
              return 0;
            }
            """), d => d.Code != DiagnosticCodes.MissingHappyPathVerification);
        Assert.Equal(DiagnosticCodes.IntrinsicMemberReceiver, refusal.Code);
        Assert.Equal(message, refusal.Message);
        Assert.Equal(4, refusal.Location.Line);
        Assert.Equal(11, refusal.Location.Column);
    }

    /// <summary>
    /// The other side of the cells above: a member that a <c>String</c>
    /// carries stays legal after <c>toLower(l)</c>, <c>toUpper(l)</c> and
    /// <c>text()</c>. The analysis gives no error at all.
    /// </summary>
    [Theory]
    [InlineData("s: String", "s.toLower(Locale.Invariant).length")]
    [InlineData("s: String", "s.toLower(Locale.Invariant).take(1)")]
    [InlineData("s: String", "s.toUpper(Locale.Invariant).slice(0, 1)")]
    [InlineData("s: String", "s.toUpper(Locale.Invariant).startsWith(\"A\")")]
    [InlineData("n: Integer", "n.text().length")]
    [InlineData("n: Integer", "n.text().toLower(Locale.Invariant).reverse()")]
    public void AStringACallProduces_KeepsTheStringMembers(string parameter, string expression)
    {
        var errors = Analyze($$"""
            module Probe.CallResult

            pure F({{parameter}}): Integer {
              let x = {{expression}};
              return 0;
            }
            """).Where(d => d.Code != DiagnosticCodes.MissingHappyPathVerification).ToList();
        Assert.Empty(errors);
    }

    private const string StringCarries =
        "'String' carries all, any, contains, count, drop, endsWith and 15 more (the reference lists them).";

    /// <summary>
    /// A sequence member whose result or callback element no Trulic type names
    /// is refused on a <c>String</c> and a <c>Map</c> (Decision #1098): a
    /// character, an entry, or a host sequence of them. The cells come from
    /// the receiver table; the population is pinned to the decision.
    /// </summary>
    [Theory]
    [MemberData(nameof(UntypedSequenceCells))]
    public void AnUntypedSequenceMember_IsRefused(string kind, string member)
    {
        var parameter = kind == "String" ? "s: String" : "s: Map<String, Integer>";
        var written = IntrinsicReceivers.CompletionsFor(member) is [var first, ..] && first.Arity > 0
            ? member + first.Arguments.Replace("e =>", "x =>").Replace("acc =>", "y =>")
            : member;
        var refusal = Assert.Single(Refusals($$"""
            module Probe.Untyped

            pure F({{parameter}}): Integer {
              let x = s.{{written}};
              return 0;
            }
            """));
        var carries = kind == "String"
            ? "all, any, contains, count, drop, endsWith and 15 more"
            : "all, any, contains, containsKey, count, drop and 19 more";
        Assert.Equal(
            $"'{member}' is not a member of '{kind}'. '{kind}' carries {carries} (the reference lists them)."
                + (kind == "String" && member == "sort" ? " Did you mean 'some'?" : ""),
            refusal.Message);
        Assert.Equal(4, refusal.Location.Line);
        Assert.Equal(11, refusal.Location.Column);
    }

    public static TheoryData<string, string> UntypedSequenceCells()
    {
        var data = new TheoryData<string, string>();
        foreach (var (kind, members) in IntrinsicReceivers.UntypedSequenceMembers)
            foreach (var member in members)
                data.Add(kind, member);
        return data;
    }

    [Fact]
    public void TheUntypedSequenceMembers_AreTheDecidedOnes()
    {
        Assert.Equal(
            ["Map.firstOrNone", "Map.head", "Map.reverse", "String.filter", "String.firstOrNone",
             "String.head", "String.map", "String.max", "String.min", "String.sort"],
            IntrinsicReceivers.UntypedSequenceMembers
                .SelectMany(row => row.Value.Select(member => $"{row.Key}.{member}"))
                .Order(StringComparer.Ordinal));
    }

    /// <summary>A member only a map carries. The key-shaped members are the
    /// ones a string genuinely does not have.</summary>
    [Fact]
    public void AKeyMemberOnAString_IsRefused()
    {
        var refusal = Assert.Single(Refusals("""
            module Probe.StringKeys

            pure F(s: String): Integer {
              let x = s.keys;
              return 0;
            }
            """));

        Assert.Equal(
            "'keys' is not a member of 'String'. 'String' carries all, any, contains, count, "
            + "drop, endsWith and 15 more (the reference lists them).",
            refusal.Message);
    }

    /// <summary>
    /// The pointer runs both ways. <c>m.contains</c> reaches <c>containsKey</c>
    /// through the shared stem, and so must its mirror — a list carries no
    /// <c>containsKey</c>, and edit distance alone offers nothing.
    /// </summary>
    [Fact]
    public void ContainsKeyOnAList_PointsBackAtContains()
    {
        var refusal = Assert.Single(Refusals("""
            module Probe.ListKey

            pure F(xs: List<Integer>): Integer {
              let x = xs.containsKey(1);
              return 0;
            }
            """));

        Assert.EndsWith("Did you mean 'contains'?", refusal.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The parenless spelling of a time member had no owner at all:
    /// <c>TemporalMemberAnalyzer</c> takes calls only, and this rule subtracted
    /// the name whatever the spelling. `xs.at` passed check and named a host
    /// member that does not exist.
    /// </summary>
    [Fact]
    public void AParenlessTimeMemberOnACollection_IsRefusedHere()
    {
        var refusal = Assert.Single(Refusals("""
            module Probe.ParenlessTime

            pure F(xs: List<Integer>): Integer {
              let x = xs.at;
              return 0;
            }
            """));

        Assert.StartsWith(
            "'at' is not a member of 'List'.", refusal.Message, StringComparison.Ordinal);
    }

    /// <summary>One mistake, one report. A second error at the same position
    /// is what the subtractions against the two neighbouring owners
    /// (TRULIC2111, TRULIC2118) prevent.</summary>
    [Fact]
    public void AMemberTheReceiverDoesNotCarry_IsReportedOnce()
    {
        var atSite = Analyze("""
            module Probe.Once

            pure F(m: Map<String, Integer>): Integer {
              let x = m.keys();
              let y = m.add(1);
              return 0;
            }
            """).Where(d => d.Location.Line == 5).ToList();

        var refusal = Assert.Single(atSite);
        Assert.Equal(DiagnosticCodes.IntrinsicMemberReceiver, refusal.Code);
    }

    /// <summary>The parenless spelling names the same member. A name the
    /// receiver does not carry names no operation on it either way, and the
    /// emitter writes the Trulic name into C# for both.</summary>
    [Fact]
    public void TheParenlessSpelling_IsRefusedToo()
    {
        var refusal = Assert.Single(Refusals("""
            module Probe.Parenless

            pure F(m: Map<String, Integer>): Integer {
              let x = m.add;
              return 0;
            }
            """));

        Assert.Contains("'add' is not a member of 'Map'", refusal.Message, StringComparison.Ordinal);
    }

    /// <summary>An alias resolves to the type it refines, so a domain name
    /// carries what its base carries — the same depth the emitter lowers
    /// against.</summary>
    [Fact]
    public void AnAliasOverAString_CarriesWhatAStringCarries()
    {
        var refusal = Assert.Single(Refusals("""
            module Probe.Alias

            type Label: String

            pure F(n: Label): Integer {
              let x = n.keys;
              return 0;
            }
            """));

        Assert.StartsWith(
            "'keys' is not a member of 'Label', an alias over 'String'.",
            refusal.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("xs: List<Integer>", "xs.map(x => x + 1)")]
    [InlineData("xs: List<Integer>", "xs.contains(1)")]
    [InlineData("xs: List<Integer>", "xs.head")]
    [InlineData("xs: List<Integer>", "xs.length")]
    [InlineData("m: Map<String, Integer>", "m.containsKey(\"a\")")]
    [InlineData("m: Map<String, Integer>", "m.map(kv => kv)")]
    [InlineData("s: String", "s.any(c => true)")]
    [InlineData("s: String", "s.reverse")]
    [InlineData("m: Map<String, Integer>", "m.keys")]
    [InlineData("m: Map<String, Integer>", "m.values")]
    [InlineData("m: Map<String, Integer>", "m.length")]
    [InlineData("s: String", "s.contains(\"a\")")]
    [InlineData("s: String", "s.split(\",\")")]
    [InlineData("s: String", "s.length")]
    [InlineData("d: Bytes", "d.take(1)")]
    [InlineData("n: Integer", "n.text")]
    [InlineData("u: Uuid", "u.text")]
    public void AMemberTheReceiverCarries_IsSilent(string parameter, string apply)
    {
        Assert.Empty(Refusals($$"""
            module Probe.Silence

            pure F({{parameter}}): Integer {
              let x = {{apply}};
              return 0;
            }
            """));
    }

    /// <summary>
    /// Positive determination on the RECEIVER. A receiver whose type the binder
    /// does not resolve to a built-in yields no site, because over-fire is the
    /// expensive failure for a hard error: a shape's own member, an unresolved
    /// name and a type parameter are all silence here.
    /// </summary>
    [Theory]
    [InlineData("shape Thing {\n  Id: Uuid\n}\n", "t: Thing", "t.map(x => x)")]
    [InlineData("union Kind {\n  A\n  B\n}\n", "k: Kind", "k.map(x => x)")]
    public void AReceiverThatIsNotABuiltIn_IsNotJudged(
        string prelude, string parameter, string apply)
    {
        Assert.Empty(Refusals($$"""
            module Probe.Declined

            {{prelude}}
            pure F({{parameter}}): Integer {
              let x = {{apply}};
              return 0;
            }
            """));
    }

    /// <summary>
    /// Every built-in name is judged by the table or declined with a reason.
    /// An allow-list written by hand is complete only by accident: a built-in
    /// that reached the rule by falling past every row would be refused — or
    /// spared — by nobody's decision. The axis comes from the accessor the
    /// compiler resolves types through, so the two sides come from different
    /// places.
    /// </summary>
    [Fact]
    public void EveryBuiltInName_IsJudgedOrDeclinedWithAReason()
    {
        var judged = IntrinsicReceivers.JudgedKinds.ToHashSet(StringComparer.Ordinal);

        var unaccounted = SymbolTable.AllBuiltInTypeNames(includeErrorTypes: true)
            .Where(name => !judged.Contains(name))
            .Where(name => string.IsNullOrEmpty(IntrinsicReceivers.NotJudgedBecause(name)))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.True(unaccounted.Count == 0,
            "A built-in type name TRULIC2122 neither judges nor declines with a "
            + $"reason: {string.Join(", ", unaccounted)}");
    }

    /// <summary>
    /// <c>Collation</c> is a capability, not domain data
    /// (<see cref="Capabilities.IsCapabilityOnlyType"/>). No expression has
    /// one as a receiver, so this table declines it rather than refusing
    /// members on a type the author cannot declare.
    /// </summary>
    [Fact]
    public void Collation_IsDeclinedAsACapabilityNotAValueReceiver()
    {
        Assert.True(Capabilities.IsCapabilityOnlyType("Collation"));
        Assert.Equal(
            "a capability, not a value receiver",
            IntrinsicReceivers.NotJudgedBecause("Collation"));
    }

    /// <summary>
    /// The domain names an author writes are aliases, not the built-ins. The
    /// reference and <c>examples/Governance.trulic</c> both declare
    /// <c>type Email: String</c> and import it, so the receiver resolves to
    /// <c>String</c> and the built-in row is never reached — which is why the
    /// decline above is not what keeps `email.split("@")` legal.
    /// </summary>
    [Fact]
    public void AnImportedAliasOverAString_ResolvesThroughToTheString()
    {
        var shared = TrulicParser.Parse("""
            module Probe.Shared

            type Email: String
            """);
        var consumer = TrulicParser.Parse("""
            module Probe.Consumer

            import Probe.Shared { Email }

            pure Domain(email: Email): String {
              return email.split("@")[1];
            }

            pure Wrong(email: Email): Integer {
              let x = email.containsKey("a");
              return 0;
            }
            """);

        var refusals = SemanticAnalyzer.Analyze([shared, consumer]).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.IntrinsicMemberReceiver)
            .ToList();

        var refusal = Assert.Single(refusals);
        Assert.Equal(
            "'containsKey' is not a member of 'Email', an alias over 'String'. 'String' carries all, any, "
            + "contains, count, drop, endsWith and 15 more (the reference lists them). "
            + "Did you mean 'contains'?",
            refusal.Message);
    }

    /// <summary>
    /// The renumber is the edit that moves a code out of its band unnoticed, so
    /// the band is pinned through the dogfooded policy function rather than left
    /// as a sentence in the code's own doc comment.
    /// </summary>
    [Fact]
    public void TheCode_IsBand2NonOverridable() =>
        Assert.False(
            Trulic.Compiler.Config.ConfigSeverityPolicy.ConfigSeverityPolicyFunctions.IsOverridable(
                2, DiagnosticCodes.IntrinsicMemberReceiver));

    /// <summary>
    /// TRULIC2003 rejects a type whose name is a built-in's. The retained
    /// declaration still owns downstream receiver analysis, so this table says
    /// nothing about it (#908).
    /// </summary>
    [Fact]
    public void AReboundBuiltInName_IsNotJudged()
    {
        Assert.Empty(Refusals("""
            module Probe.Rebound

            shape Bytes {
              Id: Uuid
            }

            pure F(d: Bytes): Integer {
              let x = d.map(b => b);
              return 0;
            }
            """));
    }

    /// <summary>
    /// A time member on a collection receiver is <c>TRULIC2111</c>'s, and a
    /// collection member on a byte string is <c>TRULIC2118</c>'s. Each rule
    /// names what the other cannot, so this one subtracts both rather than
    /// reporting a second fault at one position.
    /// </summary>
    [Theory]
    [InlineData("xs: List<Integer>", "xs.in(Zone.Of(\"UTC\"))", DiagnosticCodes.TemporalMemberReceiver)]
    [InlineData("d: Bytes", "d.map(b => b)", DiagnosticCodes.BytesMemberReceiver)]
    public void ACellANeighbouringOwnerClaims_StaysWithThatOwner(
        string parameter, string apply, string expected)
    {
        var diagnostics = Analyze($$"""
            module Probe.Neighbour

            pure F({{parameter}}): Integer {
              let x = {{apply}};
              return 0;
            }
            """).Where(d => d.Location.Line == 4).ToList();

        var refusal = Assert.Single(diagnostics);
        Assert.Equal(expected, refusal.Code);
    }
}
