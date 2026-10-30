using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Trulic.Runtime;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A shape's or an entity's checks run at run time, fail-fast (§3.6): the
/// constructor throws <c>RecordValidationException</c> with the first failing
/// check's typed rejection, <c>Create</c> returns it, Trulic's <c>with</c> and
/// a transition's <c>with</c> re-run every check, <c>ParseDraft</c> still
/// builds a draft the checks refuse, and the accumulating <c>Validate()</c>
/// is gone. A host C# <c>with</c> runs no check (Q1 = B).
/// </summary>
public class RecordGuardE2ETests
{
    private const string Source = """
        module Rg.Run

        error AccountError {
          Frozen
        }

        shape Account {
          Balance: Integer
          Limit: Integer

          check Balance >= 0 - Limit rejects Overdrawn("a balance stays above the limit")
          check Limit <= 1000 rejects AccountError.Frozen

          example Opened {
            Balance: 10
            Limit: 5
          }
        }

        entity Ledger {
          Id: String
          Total: Integer

          check Total >= 0 rejects Negative("a ledger is never negative")
        }

        shape Box<T> {
          Items: List<T>
          Count: Integer

          check Count >= 0 rejects Empty("a box counts from zero")
        }

        union Phase {
          Open
          Closed
        }

        shape Wallet {
          State: Phase
          Funds: Integer

          check Funds >= 0 rejects Short("a wallet holds no debt")

          example Full {
            State: Phase.Open
            Funds: 10
          }

          transitions on State {
            Spend(n: Integer) {
              Open => Open
                with { Funds: Funds - n }
            }

            verify "spends" {
              Spend(Wallet.Full, 4) is { Funds: 6 }
            }
          }
        }

        pure Drain(a: Account, n: Integer): Integer
          verify "drains" {
            (Account { Balance: 10, Limit: 0 }, 5) == 5
          }
        {
          let drained = a with { Balance: a.Balance - n };
          return drained.Balance;
        }
        """;

    private static readonly Lazy<Assembly> Loaded = new(() => AliasLandingE2ETests.CompileAndLoad(Source));

    private static Type Record(string name) =>
        Loaded.Value.GetTypes().Single(t => t.Name == name && t.DeclaringType is null && !(t.IsAbstract && t.IsSealed));

    private static object Construct(Type type, params object[] arguments)
    {
        try
        {
            return Activator.CreateInstance(type, arguments)!;
        }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            throw e.InnerException;
        }
    }

    private static object? Invoke(MethodInfo method, object? target, params object?[] arguments)
    {
        try
        {
            return method.Invoke(target, arguments);
        }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            throw e.InnerException;
        }
    }

    [Fact]
    public void TheConstructor_ThrowsTheFirstFailingChecksRejection()
    {
        var account = Record("Account");
        Assert.NotNull(Construct(account, 10L, 5L));

        var thrown = Assert.Throws<RecordValidationException>(() => Construct(account, -10L, 5L));
        Assert.Equal("Overdrawn", thrown.Rejection!.GetType().Name);
        Assert.Equal("Account", thrown.Rejection.GetType().DeclaringType!.DeclaringType!.Name);
        Assert.Equal("Rg.Run.Account.Overdrawn", thrown.RejectionKind);
        Assert.Contains("a balance stays above the limit", thrown.Message, StringComparison.Ordinal);

        // Both checks fail: the first one decides.
        var first = Assert.Throws<RecordValidationException>(() => Construct(account, -5000L, 2000L));
        Assert.Equal("Overdrawn", first.Rejection!.GetType().Name);

        var declared = Assert.Throws<RecordValidationException>(() => Construct(account, 10L, 2000L));
        Assert.Equal("Frozen", declared.Rejection!.GetType().Name);
        Assert.Equal("AccountError", declared.Rejection.GetType().BaseType!.Name);
    }

    [Fact]
    public void Create_ReturnsTheRecordOrTheFirstFailingChecksRejection()
    {
        var create = Record("Account").GetMethod("Create", BindingFlags.Public | BindingFlags.Static)!;

        var made = AliasLandingE2ETests.Outcome(create.Invoke(null, [10L, 5L]));
        Assert.True(made.IsOk);

        var refused = AliasLandingE2ETests.Outcome(create.Invoke(null, [-10L, 5L]));
        Assert.False(refused.IsOk);
        Assert.Equal("CreateRejection", refused.Payload!.GetType().BaseType!.Name);
        Assert.Contains("Overdrawn", refused.Payload.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void AnEntityAndAGenericRecord_GuardTheirConstructors()
    {
        var ledger = Record("Ledger");
        Assert.NotNull(Construct(ledger, "a", 1L));
        var thrown = Assert.Throws<RecordValidationException>(() => Construct(ledger, "a", -1L));
        Assert.Equal("Negative", thrown.Rejection!.GetType().Name);

        var box = Loaded.Value.GetTypes().Single(t => t.Name == "Box`1").MakeGenericType(typeof(long));
        var items = TrulicList.Empty<long>();
        var empty = Assert.Throws<RecordValidationException>(() => Construct(box, items, -1L));
        Assert.Equal("Empty", empty.Rejection!.GetType().Name);
    }

    [Fact]
    public void TrulicsWith_ReRunsEveryCheck()
    {
        Assert.Equal(5L, AliasLandingE2ETests.CallIn(Loaded.Value, "Drain", Construct(Record("Account"), 10L, 0L), 5L));

        var thrown = Assert.Throws<RecordValidationException>(
            () => AliasLandingE2ETests.CallIn(Loaded.Value, "Drain", Construct(Record("Account"), 10L, 0L), 50L));
        Assert.Equal("Overdrawn", thrown.Rejection!.GetType().Name);
    }

    [Fact]
    public void ATransitionsWith_ReRunsEveryCheck()
    {
        var wallet = Record("Wallet");
        var phase = Loaded.Value.GetTypes().Single(t => t.Name == "Phase" && t.DeclaringType is null);
        var open = phase.GetProperty("Open", BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
            ?? phase.GetField("Open", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        var spend = Loaded.Value.GetTypes().Single(t => t.Name == "WalletTransitions")
            .GetMethod("Spend", BindingFlags.Public | BindingFlags.Static)!;
        var funded = Construct(wallet, open, 10L);

        Assert.True(AliasLandingE2ETests.Outcome(Invoke(spend, null, funded, 4L)).IsOk);
        var thrown = Assert.Throws<RecordValidationException>(() => Invoke(spend, null, funded, 40L));
        Assert.Equal("Short", thrown.Rejection!.GetType().Name);
    }

    [Fact]
    public void ParseDraft_BuildsADraftTheChecksRefuse_AndParseRefusesIt()
    {
        var account = Record("Account");
        var input = new Dictionary<string, object?> { ["Balance"] = -10L, ["Limit"] = 5L };

        var parse = account.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static)!;
        var parsed = parse.Invoke(null, [input])!;
        Assert.False((bool)parsed.GetType().GetProperty("IsSuccess")!.GetValue(parsed)!);

        var draft = account.GetMethod("ParseDraft", BindingFlags.Public | BindingFlags.Static)!;
        var drafted = draft.Invoke(null, [input])!;
        Assert.True((bool)drafted.GetType().GetProperty("IsSuccess")!.GetValue(drafted)!);
    }

    [Fact]
    public void ARecordWithChecks_HasNoValidate_AndItsExamplesHold()
    {
        var account = Record("Account");
        Assert.Null(account.GetMethod("Validate", BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static));
        Assert.NotNull(account.GetField("Opened", BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
            ?? account.GetProperty("Opened", BindingFlags.Public | BindingFlags.Static)!.GetValue(null));
    }
}
