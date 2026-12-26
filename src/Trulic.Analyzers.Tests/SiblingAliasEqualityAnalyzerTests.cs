using System.Globalization;
using System.Text.RegularExpressions;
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
                Email email, Code code, UserId? maybeUser, OrderId? maybeOrder, Loose loose, Slack slack, (OrderId, int) orderLine, (UserId, int)? maybeLine, bool pick)
                => {{expression}};
        }

        public readonly struct Loose { public static implicit operator long(Loose self) => 1; }

        public readonly struct Slack { public static implicit operator long(Slack self) => 1; }
        """;

    [Theory]
    [InlineData("user == order", "UserId", "OrderId", "==", "(long)user == (long)order")]
    [InlineData("user != order", "UserId", "OrderId", "!=", "(long)user != (long)order")]
    [InlineData("row == user", "Row", "UserId", "==", "(long)row == (long)user")]
    [InlineData("email == code", "Email", "Code", "==", "(string)email == (string)code")]
    [InlineData("row == weight", "Row", "Weight", "==", "(long)row == (decimal)weight")]
    [InlineData("admin == order", "AdminId", "OrderId", "==", "(long)admin == (long)order")]
    [InlineData("admin == guest", "AdminId", "GuestId", "==", "(long)admin == (long)guest")]
    [InlineData("root != guest", "RootId", "GuestId", "!=", "(long)root != (long)guest")]
    [InlineData("maybeUser == maybeOrder", "UserId", "OrderId", "==", "(long?)maybeUser == (long?)maybeOrder")]
    [InlineData("maybeUser == order", "UserId", "OrderId", "==", "(long?)maybeUser == (long)order")]
    [InlineData("(user) == (order)", "UserId", "OrderId", "==", "(long)(user) == (long)(order)")]
    [InlineData("(user, 1) == (order, 1)", "UserId", "OrderId", "==", "((long)user, 1) == ((long)order, 1)")]
    [InlineData("(pick ? user : other) == order", "UserId", "OrderId", "==", "(long)(pick ? user : other) == (long)order")]
    public void EqualityOfTwoDifferentAliases_IsAnErrorThatItsCastsAnswer(string comparison, string left, string right, string op, string cast)
    {
        var casts = Regex.Matches(cast, @"\((long\??|decimal|string)\)").Select(match => match.Groups[1].Value).ToList();
        foreach (var referenced in new[] { false, true })
        {
            var diagnostic = Assert.Single(HostCompilation.AnalyzeAliasEqualities(Host(comparison), Module, referenced));

            Assert.Equal(SiblingAliasEqualityAnalyzer.DiagnosticId, diagnostic.Id);
            Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
            Assert.Equal(comparison, diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
            Assert.Equal(
                $"'{left}' and '{right}' are different Trulic aliases, so '{op}' compares only their base values. "
                + $"Compare two values of one alias, or cast the sides to '{casts[0]}' and '{casts[1]}' to compare the base values.",
                diagnostic.GetMessage(CultureInfo.InvariantCulture));
            Assert.Empty(HostCompilation.AnalyzeAliasEqualities(Host(cast), Module, referenced));
        }
    }

    [Theory]
    [InlineData("orderLine == (user, 1)")]
    [InlineData("(user, null) == (order, \"x\")")]
    [InlineData("(user, default) == (order, 1)")]
    [InlineData("maybeLine != orderLine")]
    [InlineData("maybeLine == (order, 1)")]
    [InlineData("((user, 1), 2) == (orderLine, 2)")]
    [InlineData("(user, order) == (order, order)")]
    [InlineData("(user, other, 1) == (order, order, 1)")]
    [InlineData("(user, order) == (order, user)")]
    public void ATupleThatHoldsTwoDifferentAliasesAtOnePosition_IsAnError(string comparison)
    {
        foreach (var referenced in new[] { false, true })
        {
            var diagnostic = Assert.Single(HostCompilation.AnalyzeAliasEqualities(Host(comparison), Module, referenced));

            Assert.Equal(SiblingAliasEqualityAnalyzer.DiagnosticId, diagnostic.Id);
            Assert.Equal(comparison, diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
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
    [InlineData("(user, order) == (other, order)")]
    [InlineData("maybeLine == (user, 1)")]
    [InlineData("maybeLine == null")]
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
