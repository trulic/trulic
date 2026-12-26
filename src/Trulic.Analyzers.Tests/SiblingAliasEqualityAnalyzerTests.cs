using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Trulic.Analyzers.Tests;

/// <summary>Covers TRULICA005: C# compares the base values of two different aliases, which Trulic refuses (#1559).</summary>
public sealed class SiblingAliasEqualityAnalyzerTests
{
    private const string Module = """
        module Host.Ids

        type UserId: Integer
          check value > 0 rejects NotPositive("must be positive")

        type OrderId: Integer
          check value > 0 rejects NotPositive("must be positive")

        type Row: Integer

        type Weight: Decimal

        type AdminId: UserId

        type RootId: AdminId

        type GuestId: UserId

        type Email: String

        type Code: String
          check value.Length == 3 rejects BadCode("three chars")
        """;

    private static string Host(string expression) => $$"""
        using Host.Ids;

        public static class HostCode
        {
            public static object Check(
                UserId user, UserId other, OrderId order, Row row, Weight weight, AdminId admin, RootId root, GuestId guest,
                Email email, Code code, UserId? maybeUser, OrderId? maybeOrder, Loose loose, Slack slack, bool pick)
                => {{expression}};
        }

        public readonly struct Loose { public static implicit operator long(Loose self) => 1; }

        public readonly struct Slack { public static implicit operator long(Slack self) => 1; }
        """;

    [Theory]
    [InlineData("user == order", "UserId", "OrderId", "==")]
    [InlineData("user != order", "UserId", "OrderId", "!=")]
    [InlineData("row == user", "Row", "UserId", "==")]
    [InlineData("email == code", "Email", "Code", "==")]
    [InlineData("row == weight", "Row", "Weight", "==")]
    [InlineData("admin == order", "AdminId", "OrderId", "==")]
    [InlineData("admin == guest", "AdminId", "GuestId", "==")]
    [InlineData("root != guest", "RootId", "GuestId", "!=")]
    [InlineData("maybeUser == maybeOrder", "UserId", "OrderId", "==")]
    [InlineData("maybeUser == order", "UserId", "OrderId", "==")]
    [InlineData("(user) == (order)", "UserId", "OrderId", "==")]
    [InlineData("(pick ? user : other) == order", "UserId", "OrderId", "==")]
    public void EqualityOfTwoDifferentAliases_IsAnError(string comparison, string left, string right, string op)
    {
        foreach (var referenced in new[] { false, true })
        {
            var diagnostic = Assert.Single(HostCompilation.AnalyzeAliasEqualities(Host(comparison), Module, referenced));

            Assert.Equal(SiblingAliasEqualityAnalyzer.DiagnosticId, diagnostic.Id);
            Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
            Assert.Equal(comparison, diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
            Assert.Equal(
                $"'{left}' and '{right}' are different Trulic aliases, so '{op}' compares only their base values. "
                + "Compare two values of one alias, or write '.Value' on both sides to compare the base values.",
                diagnostic.GetMessage(CultureInfo.InvariantCulture));
        }
    }

    [Theory]
    [InlineData("user == other")]
    [InlineData("maybeUser == user")]
    [InlineData("maybeUser == null")]
    [InlineData("user == 5L")]
    [InlineData("weight == 5m")]
    [InlineData("email == \"a\"")]
    [InlineData("admin == user")]
    [InlineData("user != admin")]
    [InlineData("root == user")]
    [InlineData("root == admin")]
    [InlineData("user.Value == order.Value")]
    [InlineData("(long)user == (long)order")]
    [InlineData("user < order")]
    [InlineData("user + order")]
    [InlineData("loose == slack")]
    [InlineData("user == loose")]
    public void OneAliasOneChainAndStatedBaseValues_AreSilent(string expression)
    {
        foreach (var referenced in new[] { false, true })
            Assert.Empty(HostCompilation.AnalyzeAliasEqualities(Host(expression), Module, referenced));
    }
}
