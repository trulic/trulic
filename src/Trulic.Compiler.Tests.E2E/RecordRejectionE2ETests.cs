using System;
using System.Linq;
using System.Reflection;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A shape's or an entity's check may name a rejection of its own, as an
/// alias's may (#751, ADR-0041): <c>check Balance &gt;= 0 rejects
/// Negative("…")</c> declares <c>Account.Negative</c>, a member of
/// <c>Account.Rejection</c> that carries the check's message. A function
/// names it in its <c>rejects</c> clause, rejects with it and rows expect it;
/// in the host it is the same value as in Trulic. A generic record's
/// rejections live on its non-generic companion, where <c>Box.Empty</c>
/// resolves.
/// </summary>
public class RecordRejectionE2ETests
{
    private const string Source = """
        module Rr.Run

        shape Account {
          Balance: Integer

          check Balance >= 0 rejects Negative("a balance is never negative")
          check Balance <= 1000 rejects TooLarge("a balance stays at most 1000")
        }

        entity Ledger {
          Id: String
          Total: Integer

          check Total >= 0 rejects Overdrawn("a ledger is never overdrawn")
        }

        shape Box<T> {
          Items: List<T>
          Count: Integer

          check Count >= 0 rejects Empty("a box counts from zero")
        }

        pure Open(balance: Integer): Integer
          rejects Account.Negative | Account.TooLarge
          verify "opens or rejects" {
            (5) == 5
            (-1) rejects Account.Negative
            (1001) rejects Account.TooLarge
          }
        {
          if (balance < 0) {
            reject Account.Negative;
          }
          if (balance > 1000) {
            reject Account.TooLarge;
          }
          return balance;
        }

        pure Post(total: Integer): Integer
          rejects Ledger.Overdrawn
          verify "posts or rejects" {
            (3) == 3
            (-3) rejects Ledger.Overdrawn
          }
        {
          if (total < 0) {
            reject Overdrawn;
          }
          return total;
        }

        pure Fill(count: Integer): Integer
          rejects Box.Empty
          verify "fills or rejects" {
            (2) == 2
            (-2) rejects Box.Empty
          }
        {
          if (count < 0) {
            reject Box.Empty;
          }
          return count;
        }
        """;

    private static readonly Lazy<Assembly> Loaded = new(() => AliasLandingE2ETests.CompileAndLoad(Source));

    private static Type TypeNamed(string name) =>
        Loaded.Value.GetTypes().Single(t => t.Name == name && t.DeclaringType is null);

    private static object? Call(string function, params object[] arguments) =>
        AliasLandingE2ETests.CallIn(Loaded.Value, function, arguments);

    /// <summary>The rejection's own record, its <c>Variants</c> class and the
    /// type that declares both.</summary>
    private static void AssertRejectionOf(object? payload, string owner, string name, string message)
    {
        Assert.NotNull(payload);
        var type = payload!.GetType();
        Assert.Equal(name, type.Name);
        Assert.Equal("Variants", type.DeclaringType!.Name);
        Assert.Equal(owner, type.DeclaringType.DeclaringType!.Name);
        Assert.Equal("Rejection", type.BaseType!.Name);
        Assert.Equal(message, type.GetProperty("Message")!.GetValue(payload));
        Assert.Equal(name, payload.ToString());
    }

    [Fact]
    public void AnAliasDeclarationMessage_SurvivesAFunctionCheck()
    {
        const string source = "module Test.AliasMessage\n"
            + "type Code: Integer check value > 0 rejects Worse(\"a code is positive\")\n"
            + "verify \"code\" { (1) == 1\n(0) rejects Worse }\n"
            + "pure F(n: Integer): Integer rejects Code.Worse\ncheck n != 7 rejects Code.Worse\n"
            + "verify \"f\" { (1) == 1\n(7) rejects Code.Worse } { return n; }";
        var assembly = AliasLandingE2ETests.CompileAndLoad(source);
        var success = AliasLandingE2ETests.Outcome(AliasLandingE2ETests.CallIn(assembly, "F", 1L));
        Assert.True(success.IsOk);
        Assert.Equal(1L, success.Payload);
        var rejection = AliasLandingE2ETests.Outcome(AliasLandingE2ETests.CallIn(assembly, "F", 7L));
        Assert.False(rejection.IsOk);
        AssertRejectionOf(rejection.Payload, "Code", "Worse", "a code is positive");
    }

    [Fact]
    public void AShapesInlineRejection_IsAnErrorMemberOfTheShape()
    {
        var accepted = AliasLandingE2ETests.Outcome(Call("Open", 5L));
        Assert.True(accepted.IsOk);
        Assert.Equal(5L, accepted.Payload);

        var negative = AliasLandingE2ETests.Outcome(Call("Open", -1L));
        Assert.False(negative.IsOk);
        AssertRejectionOf(negative.Payload, "Account", "Negative", "a balance is never negative");

        var large = AliasLandingE2ETests.Outcome(Call("Open", 1001L));
        Assert.False(large.IsOk);
        AssertRejectionOf(large.Payload, "Account", "TooLarge", "a balance stays at most 1000");
    }

    [Fact]
    public void AShapesInlineRejection_IsTheSameValueInTheHost()
    {
        var negative = AliasLandingE2ETests.Outcome(Call("Open", -1L)).Payload;
        var member = TypeNamed("Account").GetField("Negative", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(member);
        Assert.Equal(member!.GetValue(null), negative);
    }

    [Fact]
    public void AnEntitysInlineRejection_IsNamedBareWhereTheClauseCarriesIt()
    {
        Assert.True(AliasLandingE2ETests.Outcome(Call("Post", 3L)).IsOk);

        var overdrawn = AliasLandingE2ETests.Outcome(Call("Post", -3L));
        Assert.False(overdrawn.IsOk);
        AssertRejectionOf(overdrawn.Payload, "Ledger", "Overdrawn", "a ledger is never overdrawn");
    }

    [Fact]
    public void AGenericShapesInlineRejection_LivesOnItsCompanion()
    {
        Assert.True(AliasLandingE2ETests.Outcome(Call("Fill", 2L)).IsOk);

        var empty = AliasLandingE2ETests.Outcome(Call("Fill", -2L));
        Assert.False(empty.IsOk);
        AssertRejectionOf(empty.Payload, "Box", "Empty", "a box counts from zero");
        Assert.False(empty.Payload!.GetType().DeclaringType!.DeclaringType!.IsGenericTypeDefinition);
    }
}
