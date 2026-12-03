using System;
using System.Linq;
using System.Reflection;
using Trulic.Runtime;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A generic transition owner's entries re-check the records its type
/// argument holds (Q1 = B; Codex P2 on #1286). The host names the
/// instantiation (<c>BoxTransitions.Clear&lt;Account&gt;</c>), so the walk
/// of <c>T</c> is resolved at run time from the type argument: a record a
/// host's C# <c>with</c> broke throws <c>RecordValidationException</c> at the
/// entry, in the state and in a command's argument alike, and an
/// instantiation over a value with no checks walks nothing.
/// </summary>
public class GenericEntryCheckE2ETests
{
    private const string Source = """
        module Ge.Run

        shape Account {
          Balance: Integer
          Limit: Integer

          check Balance <= Limit rejects Over("a balance stays under its limit")
        }

        type Positive: Integer
          check value > 0 rejects NonPositive("must be positive")

        shape Mixed<T> {
          Known: Positive
          Item: T
        }

        union Box<T> {
          Empty
          Full(V: T)

          transitions {
            Make: init => Empty
            Fill(v: T): Empty => Full(v)
            FillMixed(v: Mixed<T>): Empty => Full(v.Item)
            Clear: Full => Empty
          }
        }

        union Phase {
          Open
          Sealed
        }

        shape Crate<T> {
          Item: T
          State: Phase

          transitions on State {
            Seal {
              Open => Sealed
            }
          }
        }
        """;

    private static readonly Lazy<Assembly> Loaded = new(() => AliasLandingE2ETests.CompileAndLoad(Source));

    private static Type TypeNamed(string name) =>
        Loaded.Value.GetTypes().Single(t => t.Name == name && t.DeclaringType is null && !(t.IsAbstract && t.IsSealed));

    private static object Account(long balance, long limit) =>
        Activator.CreateInstance(TypeNamed("Account"), balance, limit)!;

    /// <summary>What a host's <c>account with { Balance = 50 }</c> builds:
    /// the copy constructor and the init setter, no check.</summary>
    private static object Broken()
    {
        var account = Account(1, 10);
        var copy = account.GetType().GetMethod("<Clone>$")!.Invoke(account, null)!;
        account.GetType().GetProperty("Balance")!.SetValue(copy, 50L);
        return copy;
    }

    private static object Entry(string block, string entry, Type argument, params object?[] arguments)
    {
        var transitions = Loaded.Value.GetTypes().Single(t => t.Name == block);
        var method = transitions.GetMethod(entry, BindingFlags.Public | BindingFlags.Static)!.MakeGenericMethod(argument);
        try
        {
            return method.Invoke(null, arguments)!;
        }
        catch (TargetInvocationException thrown) when (thrown.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(thrown.InnerException).Throw();
            throw;
        }
    }

    private static Type BoxOf(Type argument) =>
        Loaded.Value.GetTypes().Single(t => t.Name == "Box`1" && t.DeclaringType is null).MakeGenericType(argument);

    private static object Full(Type argument, object value) =>
        BoxOf(argument).GetMethod("Full", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [value])!;

    private static object Empty(Type argument) =>
        BoxOf(argument).GetProperty("Empty", BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
        ?? BoxOf(argument).GetField("Empty", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;

    private static bool IsOk(object result) => (bool)result.GetType().GetProperty("IsOk")!.GetValue(result)!;

    [Fact]
    public void AStateWhoseTypeArgumentAHostBroke_IsThrownAtTheEntry()
    {
        var account = TypeNamed("Account");
        Assert.True(IsOk(Entry("BoxTransitions", "Clear", account, Full(account, Account(1, 10)))));

        var thrown = Assert.Throws<RecordValidationException>(() =>
            Entry("BoxTransitions", "Clear", account, Full(account, Broken())));
        Assert.Equal("Ge.Run.Account.Over", thrown.RejectionKind);
    }

    [Fact]
    public void ACommandsArgumentOfTheTypeParameter_IsReChecked()
    {
        var account = TypeNamed("Account");
        Assert.True(IsOk(Entry("BoxTransitions", "Fill", account, Empty(account), Account(1, 10))));
        Assert.Throws<RecordValidationException>(() =>
            Entry("BoxTransitions", "Fill", account, Empty(account), Broken()));
    }

    [Fact]
    public void ACheckedAliasBesideATypeParameter_PreservesBothChecks()
    {
        var account = TypeNamed("Account");
        var positive = TypeNamed("Positive");
        var mixed = TypeNamed("Mixed`1").MakeGenericType(account);
        var valid = Activator.CreateInstance(positive, 1L);
        var invalid = Activator.CreateInstance(positive);
        object Apply(object? known, object item) =>
            Entry("BoxTransitions", "FillMixed", account, Empty(account), Activator.CreateInstance(mixed, known, item));

        Assert.True(IsOk(Apply(valid, Account(1, 10))));
        Assert.Equal("Ge.Run.Account.Over", Assert.Throws<RecordValidationException>(() => Apply(valid, Broken())).RejectionKind);
        Assert.Equal("Ge.Run.Positive.NonPositive",
            Assert.Throws<AliasValidationException>(() => Apply(invalid, Account(1, 10))).RejectionKind);
    }

    [Fact]
    public void AGenericShapesFieldOfTheTypeParameter_IsReChecked()
    {
        var account = TypeNamed("Account");
        var crate = Loaded.Value.GetTypes().Single(t => t.Name == "Crate`1" && t.DeclaringType is null).MakeGenericType(account);
        var open = TypeNamed("Phase").GetProperty("Open", BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
            ?? TypeNamed("Phase").GetField("Open", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        Assert.True(IsOk(Entry("CrateTransitions", "Seal", account, Activator.CreateInstance(crate, Account(1, 10), open))));
        Assert.Throws<RecordValidationException>(() =>
            Entry("CrateTransitions", "Seal", account, Activator.CreateInstance(crate, Broken(), open)));
    }

    [Fact]
    public void AnInstantiationOverAValueWithNoChecks_RunsAsBefore()
    {
        Assert.True(IsOk(Entry("BoxTransitions", "Clear", typeof(long), Full(typeof(long), 7L))));
        Assert.True(IsOk(Entry("BoxTransitions", "Fill", typeof(long), Empty(typeof(long)), 7L)));
    }
}
