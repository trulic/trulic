using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A member that takes no argument is a value, spelled in PascalCase and
/// written without parentheses (#1249). Its old spelling and its call form are
/// <see cref="DiagnosticCodes.MemberSpelling"/>, once, at the member's name,
/// and <see cref="MemberSpellingRewriter"/> fixes exactly what is reported.
/// The axes come from the owners: every renamed member from
/// <see cref="MemberSpellings.All"/>, every value member from
/// <see cref="IntrinsicMemberCalls.ZeroArgument"/> and
/// <see cref="TemporalMembers"/>.
/// </summary>
public sealed class MemberSpellingTests
{
    /// <summary>A receiver type that carries <paramref name="member"/>.</summary>
    private static string Carrier(string member) => member switch
    {
        "Keys" or "Values" => "Map<String, Integer>",
        "Flatten" => "List<List<Integer>>",
        "Trim" => "String",
        "StartOfMonth" or "EndOfMonth" or "DaysInMonth" or "Year" or "Month" or "Day" or "DayOfWeek"
            or "DayOfYear" => "Date",
        "StartOfDay" or "Date" or "Time" => "LocalDateTime",
        "Hour" or "Minute" or "Second" => "Time",
        _ => "List<Integer>",
    };

    private static List<Diagnostic> Errors(string receiverType, string expression) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Probe.Spelling

            pure F(r: {{receiverType}}): Integer {
              let x = {{expression}};
              return 0;
            }
            """)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification)];

    public static TheoryData<string, string> OldSpellings()
    {
        var data = new TheoryData<string, string>();
        foreach (var old in MemberSpellings.All.Keys.Order(StringComparer.Ordinal))
            foreach (var form in new[] { "", "()" })
                data.Add(old, form);
        return data;
    }

    /// <summary>The old spelling of every renamed member, with and without
    /// parentheses, is one report at the name, which names the new spelling
    /// and the fix.</summary>
    [Theory]
    [MemberData(nameof(OldSpellings))]
    public void AnOldSpelling_IsOneReportAtTheName_NamingTheNewOne(string old, string form)
    {
        var current = MemberSpellings.CurrentOf(old)!;

        var refusal = Assert.Single(Errors(Carrier(current), $"r.{old}{form}"));

        Assert.Equal(DiagnosticCodes.MemberSpelling, refusal.Code);
        Assert.Equal(
            $"`{old}` is now spelled `{current}`, a value written without parentheses. "
            + "`trulic compile fix` renames it.",
            refusal.Message);
        Assert.Equal((4, 13, old.Length), (refusal.Location.Line, refusal.Location.Column, refusal.Length));
        Assert.Equal(old, refusal.Found);
    }

    /// <summary>Every value member: the intrinsic ones and the time
    /// components.</summary>
    public static TheoryData<string> ValueMembers()
    {
        var data = new TheoryData<string>();
        foreach (var member in IntrinsicMemberCalls.All.Where(IntrinsicMemberCalls.ZeroArgument)
                     .Concat(TemporalMembers.All.Where(row => row.Arity == 0 && row.Rejects is null).Select(row => row.Name))
                     .Distinct(StringComparer.Ordinal)
                     .Order(StringComparer.Ordinal))
            data.Add(member);
        return data;
    }

    /// <summary>A value member written as a call is one report at the name,
    /// whose fix drops the parentheses; the parenless spelling is
    /// clean.</summary>
    [Theory]
    [MemberData(nameof(ValueMembers))]
    public void AValueWrittenAsACall_IsOneReport_AndItsValueSpellingIsClean(string member)
    {
        var receiver = Carrier(member);
        Assert.Empty(Errors(receiver, $"r.{member}"));

        var refusal = Assert.Single(Errors(receiver, $"r.{member}()"));

        Assert.Equal(DiagnosticCodes.MemberSpelling, refusal.Code);
        Assert.Equal(
            $"`{member}` is a value, not a call: write `.{member}` without parentheses. "
            + "`trulic compile fix` drops them.",
            refusal.Message);
        Assert.Equal((4, 13, member.Length), (refusal.Location.Line, refusal.Location.Column, refusal.Length));
        Assert.Equal(member, refusal.Found);
    }

    /// <summary>A value given an argument keeps its report and carries no
    /// fix: what the argument was for is the author's to say.</summary>
    [Fact]
    public void AValueGivenAnArgument_HasNoFix()
    {
        var refusal = Assert.Single(Errors("List<Integer>", "r.Last(1)"));

        Assert.Equal(DiagnosticCodes.MemberSpelling, refusal.Code);
        Assert.Equal(
            "`Last` is a value, not a call: write `.Last` without parentheses. It takes no argument.",
            refusal.Message);
        Assert.Null(refusal.Found);
    }

    /// <summary>A time component given an argument carries no fix
    /// either.</summary>
    [Fact]
    public void ATimeComponentGivenAnArgument_HasNoFix()
    {
        var refusal = Assert.Single(Errors("Date", "r.Year(1)"));

        Assert.Equal(DiagnosticCodes.MemberSpelling, refusal.Code);
        Assert.Equal(
            "`Year` is a value, not a call: write `.Year` without parentheses. It takes no argument.",
            refusal.Message);
        Assert.Null(refusal.Found);
    }

    /// <summary>What a path reads after a reported member is no second
    /// mistake: one report, the spelling rule's.</summary>
    [Theory]
    [InlineData("List<Integer>", "r.head().Value")]
    [InlineData("List<Integer>", "r.Head().Value")]
    [InlineData("List<Integer>", "r.Last(1).Value")]
    [InlineData("Date", "r.startOfMonth().Day")]
    public void AMemberAfterAReportedOne_IsNotReportedAgain(string receiverType, string expression)
    {
        var refusal = Assert.Single(Errors(receiverType, expression));

        Assert.Equal(DiagnosticCodes.MemberSpelling, refusal.Code);
    }

    /// <summary>A case or an imported function named like a value member is
    /// no spelling report, so a member read after it keeps its own
    /// report.</summary>
    [Fact]
    public void AMemberAfterACaseOrAFunctionNamedLikeAValue_KeepsItsReport()
    {
        const string library = """
            module Probe.Lib

            pure Values(xs: List<Integer>): List<Integer>
              verify "same" { ([1]) == [1] }
            {
              return xs;
            }
            """;
        const string app = """
            module Probe.App

            import Probe.Lib as L

            union Kind {
              Text(Body: String)
              Other
            }

            pure A(s: String, xs: List<Integer>): Integer {
              let a = Kind.Text(s).Bogus;
              let b = L.Values(xs).Lengthx;
              return 0;
            }
            """;

        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(library), TrulicParser.Parse(app)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => (d.Code, d.Location.Line))
            .Order()
            .ToList();

        Assert.Equal([(DiagnosticCodes.UndeclaredMember, 11), (DiagnosticCodes.UndeclaredMember, 12)], errors);
    }

    /// <summary>The report sits at the name on every receiver spelling: a
    /// parenthesised receiver, a chain, and a path that starts at a
    /// declaration's example.</summary>
    [Theory]
    [InlineData("(r).Head()", 15)]
    [InlineData("r.Reverse.Head()", 21)]
    [InlineData("r.Reverse().Head", 13)]
    [InlineData("Holder.Sample.Items.Head()", 31)]
    public void TheReport_IsAtTheName_OnEveryReceiverSpelling(string expression, int column)
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Probe.Spelling

            shape Holder {
              Items: List<Integer>
              example Sample { Items: [1] }
            }

            pure F(r: List<Integer>): Integer {
              let x = {{expression}};
              return 0;
            }
            """)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .ToList();

        var refusal = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.MemberSpelling, refusal.Code);
        Assert.Equal((9, column), (refusal.Location.Line, refusal.Location.Column));
    }

    /// <summary>
    /// A member a declaration names wins over the built-in one of the same
    /// name: a shape's field, a union's case, and an example. Each reads as
    /// the declaration, with no report.
    /// </summary>
    [Fact]
    public void ADeclaredMember_WinsOverTheBuiltInOfItsName()
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Probe.Declared

            shape Bag {
              Text: String
              Length: Integer
              Head: Integer
              Keys: List<String>

              example Last {
                Text: "a"
                Length: 2
                Head: 3
                Keys: ["k"]
              }
            }

            union Kind {
              Text(Value: String)
              Last
              Values
            }

            pure Read(b: Bag): Integer
              verify "fields" { (Bag.Last) == 6 }
            {
              return b.Text.Length + b.Length + b.Head + b.Keys.Length - 1;
            }

            pure Build(s: String): Kind
              verify "case" { ("a") == Kind.Text("a") }
            {
              return Kind.Text(s);
            }

            pure Name(k: Kind): String
              verify "cases" {
                (Kind.Last) == "last"
                (Kind.Values) == "values"
              }
            {
              return match k {
                Text(v) => v
                Last => "last"
                Values => "values"
              };
            }
            """)]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();

        Assert.Empty(diagnostics);
    }
}
