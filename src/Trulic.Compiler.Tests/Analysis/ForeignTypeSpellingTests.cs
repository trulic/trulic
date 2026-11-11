using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Each built-in has exactly one spelling (ADR-0038). A known foreign spelling
/// in a type position is
/// <see cref="DiagnosticCodes.ForeignTypeSpelling"/> (TRULIC2159), and
/// its message names the Trulic type to write.
/// <para>
/// The expected table is written here from the decision in #1246, so the two
/// sides come from different places: the test fixes the spelling set and each
/// message, and <c>TypeSpellingPolicy.trulic</c> supplies the compiler's answer.
/// The policy's own arm population is read from its source and compared to the
/// table, so a spelling the policy gains or loses fails here.
/// </para>
/// </summary>
public class ForeignTypeSpellingTests
{
    private const string Whole = "write `Integer`; bound it with a `check` clause";

    /// <summary>Every foreign spelling and the advice its message carries.</summary>
    private static readonly IReadOnlyDictionary<string, string> Expected =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Int64"] = Whole,
            ["Int32"] = Whole,
            ["Byte"] = Whole,
            ["int"] = Whole,
            ["long"] = Whole,
            ["short"] = Whole,
            ["uint"] = Whole,
            ["ulong"] = Whole,
            ["DateTime"] = "it names no zone; write `LocalDateTime`, or `Instant` for a point in time",
            ["Guid"] = "write `Uuid`",
            ["string"] = "write `String`",
            ["bool"] = "write `Boolean`",
            ["decimal"] = "write `Decimal`",
            ["double"] = "Trulic has no floating point (ADR-0007); write `Rational` for exact arithmetic, or `Decimal` for bounded storage (ADR-0044)",
            ["float"] = "Trulic has no floating point (ADR-0007); write `Rational` for exact arithmetic, or `Decimal` for bounded storage (ADR-0044)",
        };

    public static TheoryData<string> Spellings() => [.. Expected.Keys];

    /// <summary>The diagnostics a module gives. A module here carries no
    /// <c>verify</c> block, so the coverage refusal
    /// (<see cref="DiagnosticCodes.MissingHappyPathVerification"/>) is not this
    /// rule's and is left out.</summary>
    private static List<Diagnostic> Analyze(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .ToList();

    private static string MessageFor(string spelling) =>
        $"Type '{spelling}' is not a Trulic type; {Expected[spelling]}";

    [Fact]
    public void TheTable_HasFifteenSpellingsInFourAdviceGroups()
    {
        Assert.Equal(15, Expected.Count);
        Assert.Equal(8, Expected.Values.Count(advice => advice == Whole));
        Assert.Equal(7, Expected.Values.Distinct(StringComparer.Ordinal).Count());
    }

    /// <summary>Every spelling in a parameter, a return and a field position
    /// gives exactly the pointing error with the table's message, at the type
    /// name, and nothing else.</summary>
    [Theory]
    [MemberData(nameof(Spellings))]
    public void ASpelling_InATypePosition_IsThePointingErrorWithTheTableMessage(string spelling)
    {
        var source = $$"""
            module M

            shape S {
              F: {{spelling}}
            }

            pure G(x: {{spelling}}): {{spelling}} {
              return x;
            }
            """;

        var diagnostics = Analyze(source);

        var rendered = diagnostics
            .Select(d => $"{d.Code}@{d.Location.Line}:{d.Location.Column} {d.Message}")
            .ToList();
        Assert.Equal(
            [
                $"TRULIC2159@4:6 {MessageFor(spelling)}",
                $"TRULIC2159@7:11 {MessageFor(spelling)}",
                $"TRULIC2159@7:{14 + spelling.Length} {MessageFor(spelling)}",
            ],
            rendered.OrderBy(r => r, StringComparer.Ordinal));
    }

    /// <summary>The whole mapping in one assertion: spelling to message, and
    /// the count of spellings that fire.</summary>
    [Fact]
    public void EverySpelling_MapsToItsMessage_AndTheCountMatches()
    {
        var actual = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var spelling in Expected.Keys)
        {
            var diagnostic = Assert.Single(Analyze($$"""
                module M

                pure G(x: {{spelling}}): Integer {
                  return 1;
                }
                """));
            Assert.Equal("TRULIC2159", diagnostic.Code);
            actual[spelling] = diagnostic.Message;
        }

        Assert.Equal(Expected.Keys.ToDictionary(k => k, MessageFor), actual);
        Assert.Equal(15, actual.Count);
    }

    /// <summary>A spelling as a type argument is in a type position too.</summary>
    [Theory]
    [InlineData("List<Int32>", "Int32")]
    [InlineData("Option<DateTime>", "DateTime")]
    [InlineData("Map<String, Byte>", "Byte")]
    [InlineData("Result<Integer, Guid>", "Guid")]
    public void ASpelling_AsATypeArgument_IsThePointingError(string type, string spelling)
    {
        // The error sits at the spelling: `pure G(x: ` is ten columns wide.
        var column = 11 + type.IndexOf(spelling, StringComparison.Ordinal);
        var diagnostic = Assert.Single(Analyze($$"""
            module M

            pure G(x: {{type}}): Integer {
              return 1;
            }
            """));

        Assert.Equal(
            $"TRULIC2159@3:{column} {MessageFor(spelling)}",
            $"{diagnostic.Code}@{diagnostic.Location.Line}:{diagnostic.Location.Column} {diagnostic.Message}");
    }

    /// <summary>A name the module declares is that declaration, not a foreign
    /// spelling: the table names built-ins of other languages, and a user
    /// type that happens to share one is no misspelling.</summary>
    [Theory]
    [InlineData("shape DateTime { At: Instant }")]
    [InlineData("shape Guid { Text: String }")]
    [InlineData("type Int32: Integer")]
    [InlineData("union Byte {\n  Low\n  High\n}")]
    public void ADeclaredName_SharingASpelling_IsThatDeclaration(string declaration)
    {
        var name = declaration.Split(' ')[1].TrimEnd(':');
        var errors = Analyze($$"""
            module M

            {{declaration}}

            pure G(x: {{name}}): {{name}} {
              return x;
            }
            """);

        Assert.Empty(errors);
    }

    /// <summary>The policy's arms are the table's spellings: a spelling added to
    /// or dropped from <c>TypeSpellingPolicy.trulic</c> fails here.</summary>
    [Fact]
    public void ThePolicyArms_AreExactlyTheTableSpellings()
    {
        var path = Path.Combine(
            GoldenFile.RepoRoot(), "src", "Trulic.Compiler", "Analysis", "TypeSpellingPolicy.trulic");
        var module = TrulicParser.Parse(File.ReadAllText(path));
        var advice = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "ForeignSpellingAdvice");
        var arms = Descendants(advice.Body!).OfType<MatchExpr>()
            .SelectMany(match => match.Arms)
            .Select(arm => arm.Pattern)
            .OfType<LiteralExpr>()
            .Select(literal => literal.RawValue.Trim('"'))
            .ToList();

        Assert.Equal(
            Expected.Keys.OrderBy(k => k, StringComparer.Ordinal),
            arms.OrderBy(k => k, StringComparer.Ordinal));
    }

    /// <summary>A foreign spelling as a literal constructor head is the
    /// pointing error too, not an undefined function with a near name.</summary>
    [Fact]
    public void ASpelling_AsALiteralConstructorHead_IsThePointingError()
    {
        var errors = Analyze("""
            module M

            pure Start(): LocalDateTime {
              return DateTime("2026-01-01T09:30");
            }
            """);

        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.ForeignTypeSpelling, error.Code);
        Assert.Equal(MessageFor("DateTime"), error.Message);
        Assert.Equal(new SourceLocation(4, 10), error.Location);
    }

    /// <summary>A function the module declares under a foreign spelling owns
    /// the call, as a declaration of a scalar's own name does.</summary>
    [Fact]
    public void ADeclaredFunction_SharingASpelling_OwnsTheCall()
    {
        var errors = Analyze("""
            module M

            pure DateTime(t: String): String {
              return t;
            }

            pure Use(): String {
              return DateTime("x");
            }
            """);

        Assert.Empty(errors);
    }

    // -------------------------------------------------------------------------
    // The `compile fix` rename: DateTime -> LocalDateTime only.
    // -------------------------------------------------------------------------

    [Fact]
    public void TheFix_RenamesDateTimeAtEveryTypePositionAndTheLiteralHead()
    {
        const string source = """
            module M

            // A DateTime in a comment stays.
            shape Booking {
              Local: DateTime
              Days: List<Option<DateTime>>
              DateTime: Integer
            }

            pure Start(b: Booking): DateTime {
              let n = b.DateTime;
              return DateTime("2026-01-01T09:30");
            }
            """;

        var result = ForeignSpellingRewriter.Rewrite(source);

        Assert.Equal(4, result.Applied);
        Assert.Equal("""
            module M

            // A DateTime in a comment stays.
            shape Booking {
              Local: LocalDateTime
              Days: List<Option<LocalDateTime>>
              DateTime: Integer
            }

            pure Start(b: Booking): LocalDateTime {
              let n = b.DateTime;
              return LocalDateTime("2026-01-01T09:30");
            }
            """, result.Output);
        Assert.DoesNotContain(Analyze(result.Output!), d => d.Code == DiagnosticCodes.ForeignTypeSpelling);
        Assert.Equal(0, ForeignSpellingRewriter.Rewrite(result.Output!).Applied);
    }

    [Theory]
    [MemberData(nameof(Spellings))]
    public void TheFix_RenamesOnlyTheSpellingThatWasATrulicNameWithTheSameMeaning(string spelling)
    {
        var source = $"module M\n\npure F(x: {spelling}): Integer {{\n  return 1;\n}}\n";

        var result = ForeignSpellingRewriter.Rewrite(source);

        Assert.Equal(spelling == "DateTime" ? 1 : 0, result.Applied);
    }

    /// <summary>A declaration of the name anywhere in the system owns it,
    /// whatever kind: the rename declines in every module, the declaring one
    /// and the one that uses it.</summary>
    [Theory]
    [InlineData("shape DateTime {\n  Ticks: Integer\n}\n")]
    [InlineData("union Column {\n  Text\n  DateTime\n}\n")]
    [InlineData("enum Precision {\n  Date\n  DateTime\n}\n")]
    [InlineData("pure DateTime(): Integer {\n  return 1;\n}\n")]
    public void TheFix_Declines_WhereTheSystemDeclaresTheName(string declaration)
    {
        var declaring = "module A\n\n" + declaration;
        const string using_ = "module B\n\nimport A\n\npure F(d: DateTime): Integer {\n  return 1;\n}\n";

        Assert.Equal(["DateTime"], ForeignSpellingRewriter.DeclaredFixableNames([TrulicParser.Parse(declaring)]));
        Assert.All(ForeignSpellingRewriter.Rewrite([declaring, using_]), result => Assert.Equal(0, result.Applied));
    }

    /// <summary>The control: with no such declaration, the same use in a
    /// second module of the system is renamed.</summary>
    [Fact]
    public void TheFix_RenamesAcrossTheSystem_WhenNoModuleDeclaresTheName()
    {
        const string other = "module A\n\nshape Ticks {\n  N: Integer\n}\n";
        const string using_ = "module B\n\nimport A\n\npure F(d: DateTime): Integer {\n  return 1;\n}\n";

        var results = ForeignSpellingRewriter.Rewrite([other, using_]);

        Assert.Equal(0, results[0].Applied);
        Assert.Equal(1, results[1].Applied);
        Assert.Contains("d: LocalDateTime", results[1].Output, StringComparison.Ordinal);
    }

    private static IEnumerable<AstNode> Descendants(AstNode node) =>
        AstWalk.Children(node).SelectMany(child => Descendants(child).Prepend(child));
}
