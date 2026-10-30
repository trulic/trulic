using System;
using System.Linq;
using System.Reflection;
using Trulic.Runtime;
using Xunit;
using static Trulic.Compiler.Tests.E2E.AliasLandingE2ETests;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A record literal or a <c>with</c> of a shape or an entity that has checks
/// lands like an alias value (#751): under a clause that carries the failed
/// check's rejection the function returns it instead of throwing, at a
/// <c>let</c>, a <c>return</c>, an argument and a field of another record.
/// A check the clause does not carry throws as before, and so does one in a
/// lambda, which may run after the function returns. A callee's throw is
/// never the caller's rejection.
/// </summary>
public class RecordLandingE2ETests
{
    private const string Source = """
        module Rl.Records

        shape Account {
          Balance: Integer
          Limit: Integer

          check Balance >= 0 rejects Negative("a balance is not negative")
          check Balance <= Limit rejects OverLimit
        }

        shape Holder {
          Held: Account
        }

        pure Keep(a: Account): Integer
          verify "rows" { (Account { Balance: 1, Limit: 1 }) == 1 }
        {
          return a.Balance;
        }

        pure Opened(n: Integer): Account
          verify "rows" { (1) == Account { Balance: 1, Limit: 10 } }
        {
          return Account { Balance: n, Limit: 10 };
        }

        pure ReturnCarried(n: Integer): Account
          rejects Account.Negative | Account.OverLimit
          verify "rows" {
            (1) == Account { Balance: 1, Limit: 10 }
            (-1) rejects Account.Negative
            (11) rejects Account.OverLimit
          }
        {
          return Account { Balance: n, Limit: 10 };
        }

        pure LetCarried(n: Integer): Integer
          rejects Account.Negative
          verify "rows" {
            (1) == 1
            (-1) rejects Account.Negative
          }
        {
          let a = Account { Balance: n, Limit: 10 };
          return a.Balance;
        }

        pure ArgumentCarried(n: Integer): Integer
          rejects Account.Negative
          verify "rows" {
            (1) == 1
            (-1) rejects Account.Negative
          }
        {
          return Keep(Account { Balance: n, Limit: 10 });
        }

        pure FieldCarried(n: Integer): Integer
          rejects Account.Negative
          verify "rows" {
            (1) == 1
            (-1) rejects Account.Negative
          }
        {
          let h = Holder { Held: Account { Balance: n, Limit: 10 } };
          return h.Held.Balance;
        }

        pure SpendCarried(a: Account, n: Integer): Account
          rejects Account.Negative
          verify "rows" {
            (Account { Balance: 5, Limit: 10 }, 1) == Account { Balance: 4, Limit: 10 }
            (Account { Balance: 5, Limit: 10 }, 6) rejects Account.Negative
          }
        {
          return a with { Balance: a.Balance - n };
        }

        pure PartlyCarried(n: Integer): Account
          rejects Account.Negative
          verify "rows" {
            (1) == Account { Balance: 1, Limit: 10 }
            (-1) rejects Account.Negative
          }
        {
          return Account { Balance: n, Limit: 10 };
        }

        pure CalleeCarried(n: Integer): Account
          rejects Account.Negative
          verify "rows" {
            (1) == Account { Balance: 1, Limit: 10 }
            (-1) rejects Account.Negative
          }
        {
          if (n < 0) {
            reject Account.Negative;
          }
          return Opened(n - 100);
        }
        """;

    private static readonly Lazy<Assembly> Loaded = new(() => CompileAndLoad(Source));

    private static object? Call(string function, params object[] arguments) => CallIn(Loaded.Value, function, arguments);

    private static object Account(long balance, long limit) =>
        Activator.CreateInstance(Loaded.Value.GetTypes().Single(t => t.Name == "Account" && t.DeclaringType is null), balance, limit)!;

    private static void AssertRejected(object? result, string name)
    {
        var outcome = Outcome(result);
        Assert.False(outcome.IsOk);
        Assert.Equal(name, outcome.Payload!.GetType().Name);
    }

    [Theory]
    [InlineData("ReturnCarried")]
    [InlineData("LetCarried")]
    [InlineData("ArgumentCarried")]
    [InlineData("FieldCarried")]
    public void ARecordLiteral_UnderACarryingClause_ReturnsItsRejection(string function)
    {
        Assert.True(Outcome(Call(function, 1L)).IsOk);
        AssertRejected(Call(function, -1L), "Negative");
    }

    [Fact]
    public void EachCarriedCheck_ReturnsItsOwnRejection() =>
        AssertRejected(Call("ReturnCarried", 11L), "OverLimit");

    [Fact]
    public void AWith_UnderACarryingClause_ReturnsItsRejection()
    {
        Assert.True(Outcome(Call("SpendCarried", Account(5, 10), 1L)).IsOk);
        AssertRejected(Call("SpendCarried", Account(5, 10), 6L), "Negative");
    }

    [Fact]
    public void ACheckTheClauseDoesNotCarry_Throws()
    {
        var thrown = Assert.Throws<RecordValidationException>(() => Call("PartlyCarried", 11L));
        Assert.Equal("OverLimit", thrown.Rejection!.GetType().Name);
    }

    [Fact]
    public void ACalleesFailure_IsNotTheCallersRejection()
    {
        var thrown = Assert.Throws<RecordValidationException>(() => Call("CalleeCarried", 1L));
        Assert.Equal("Negative", thrown.Rejection!.GetType().Name);
    }
}
