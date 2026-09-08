using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for <see cref="IntrinsicReceiverAnalyzer"/> (#810, #979): an intrinsic
/// member written on a receiver whose type does not carry it is
/// <c>TRULIC2119</c>, not a C# error on a program <c>compile check</c>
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
    /// The probe this fix retires: <c>probes/979-map-contains-passes-check</c>.
    /// A map's key test is <c>containsKey</c>; <c>contains</c> reached Roslyn as
    /// CS1929 on a program analysis accepted.
    /// </summary>
    [Fact]
    public void ContainsOnAMap_IsRefused_NamingTheReceiverTheMemberAndTheAlternative()
    {
        var refusal = Assert.Single(Refusals("""
            module Probe.MapContains

            pure Has(m: Map<String, Integer>, k: String): Boolean {
              return m.contains(k);
            }
            """));

        Assert.Equal(DiagnosticCodes.IntrinsicMemberReceiver, refusal.Code);
        Assert.Equal(
            "'contains' is not a member of 'Map'. 'Map' carries containsKey, get, "
            + "keys, length, set, values. Did you mean 'containsKey'?",
            refusal.Message);
        Assert.Equal(4, refusal.Location.Line);
        Assert.Equal(10, refusal.Location.Column);
    }

    /// <summary>#810's own spelling. A string is not a sequence a rule maps
    /// over: the emitted LINQ binds against <c>IEnumerable&lt;char&gt;</c> and
    /// yields a list of a type Trulic cannot name.</summary>
    [Fact]
    public void MapOnAString_IsRefused()
    {
        var refusal = Assert.Single(Refusals("""
            module Probe.StringMap

            pure F(s: String): Integer {
              let x = s.map(c => c);
              return 0;
            }
            """));

        Assert.Equal(
            "'map' is not a member of 'String'. 'String' carries contains, length, "
            + "split, toLower, toUpper.",
            refusal.Message);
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
              let x = m.head;
              return 0;
            }
            """));

        Assert.Contains("'head' is not a member of 'Map'", refusal.Message, StringComparison.Ordinal);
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
              let x = n.head;
              return 0;
            }
            """));

        Assert.Contains("is not a member of 'String'", refusal.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("xs: List<Integer>", "xs.map(x => x + 1)")]
    [InlineData("xs: List<Integer>", "xs.contains(1)")]
    [InlineData("xs: List<Integer>", "xs.head")]
    [InlineData("xs: List<Integer>", "xs.length")]
    [InlineData("m: Map<String, Integer>", "m.containsKey(\"a\")")]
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
            "A built-in type name TRULIC2119 neither judges nor declines with a "
            + $"reason: {string.Join(", ", unaccounted)}");
    }

    /// <summary>
    /// The seven built-ins with no host mapping are declined, and the reference
    /// and <c>examples/Governance.trulic</c> are why: both write
    /// <c>email.split("@")</c> over an <c>Email</c>. What the name lowers to is
    /// undecided, so what it carries cannot be stated, and a hard error over it
    /// would turn away the tree's own shipped example.
    /// </summary>
    [Fact]
    public void AnUnmappedBuiltInReceiver_IsNotJudged()
    {
        Assert.Empty(Refusals("""
            module Probe.Unmapped

            pure Domain(email: Email): String {
              return email.split("@")[1];
            }
            """));
    }

    /// <summary>
    /// A module may declare a type whose name is a built-in's. The declaration
    /// wins, so the receiver is that declaration's and this table says nothing
    /// about it (#908).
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
