using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Trulic.Runtime;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A host's C# <c>with</c> copies a record without running its checks (Q1 =
/// B), so every generated entry point re-checks the records its arguments
/// hold before it runs, fail-fast, at any depth: the argument itself, a field,
/// an <c>Option</c>, a list item, a union case's payload, a generic record's
/// items (§3.6). An entry whose clause carries the failing check's rejection
/// returns it; any other throws <c>RecordValidationException</c>. A call from
/// Trulic runs the body directly (<c>F__Body</c>, internal), so a pass that
/// hands its list to a function for each item walks the list once, not once
/// per item; a call site the routing misses still reaches the guarded entry
/// and gives the same result.
/// </summary>
public class RecordEntryCheckE2ETests
{
    private const string Source = """
        module Ec.Run

        error AccountError {
          Frozen
        }

        shape Account {
          Balance: Integer
          Limit: Integer

          check Balance >= 0 - Limit rejects Overdrawn("a balance stays above the limit")
          check Limit <= 1000 rejects AccountError.Frozen
        }

        shape Holder {
          Main: Account
          Spare: Option<Account>
        }

        union Slot {
          Held(Item: Account)
          Vacant
        }

        shape Box<T> {
          Items: List<T>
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

            Deposit(a: Account) {
              Open => Open
                with { Funds: Funds + a.Balance }
            }

            Close {
              Open => Closed
            }

            verify "moves" {
              Spend(Wallet.Full, 4) is { Funds: 6 }
              Deposit(Wallet.Full, Account { Balance: 2, Limit: 0 }) is { Funds: 12 }
              Close(Wallet.Full) is { State: Phase.Closed }
            }
          }
        }

        pure Balance(a: Account): Integer
          verify "reads" {
            (Account { Balance: 3, Limit: 0 }) == 3
          }
        {
          return a.Balance;
        }

        pure Guarded(a: Account): Integer
          rejects Account.Overdrawn
          verify "reads" {
            (Account { Balance: 3, Limit: 0 }) == 3
          }
        {
          return a.Balance;
        }

        pure Either(a: Account): Integer
          rejects Account.Overdrawn | AccountError.Frozen
          verify "reads" {
            (Account { Balance: 3, Limit: 0 }) == 3
          }
        {
          return a.Balance;
        }

        pure Main(h: Holder): Integer
          verify "reads" {
            (Holder { Main: Account { Balance: 3, Limit: 0 }, Spare: None }) == 3
          }
        {
          return h.Main.Balance;
        }

        pure Size(xs: List<Account>): Integer
          verify "counts" {
            ([Account { Balance: 3, Limit: 0 }]) == 1
          }
        {
          return xs.Length;
        }

        pure InSlot(s: Slot): Integer
          verify "reads" {
            (Slot.Vacant) == 0
          }
        {
          return match s {
            Held(item) => item.Balance
            Vacant => 0
          };
        }

        pure Boxed(b: Box<Account>): Integer
          verify "counts" {
            (Box { Items: [Account { Balance: 3, Limit: 0 }] }) == 1
          }
        {
          return b.Items.Length;
        }

        pure Rank(xs: List<Account>, a: Account): Integer
          verify "ranks" {
            ([Account { Balance: 3, Limit: 0 }], Account { Balance: 3, Limit: 0 }) == 1
            ([], Account { Balance: 3, Limit: 0 }) == 0
          }
        {
          if (xs.Length == 0) {
            return 0;
          }
          return a.Balance - 2;
        }

        pure Ranks(xs: List<Account>): Integer
          verify "ranks" {
            ([Account { Balance: 3, Limit: 0 }]) == 1
          }
        {
          return xs.map(a => Rank(xs, a)).Length;
        }

        type Pile: Map<Account, Pile>

        pure Depth(p: Pile): Integer
          verify "counts" {
            (Map { }) == 0
          }
        {
          return p.Length;
        }

        contextual Peek(a: Account): Integer
          using [Moment]
          verify "peeks" {
            (Account { Balance: 3, Limit: 0 }, moment: "2026-01-01T00:00:00Z") == 3
          }
        {
          return a.Balance;
        }

        contextual ViaMember(a: Account): Integer
          using [Moment]
          verify "peeks" {
            (Account { Balance: 3, Limit: 0 }, moment: "2026-01-01T00:00:00Z") == 3
          }
        {
          return a.Peek();
        }
        """;

    private static readonly Lazy<Assembly> Loaded = new(() => AliasLandingE2ETests.CompileAndLoad(Source));

    private static Type TypeNamed(string name) =>
        Loaded.Value.GetTypes().Single(t => t.Name == name && t.DeclaringType is null && !(t.IsAbstract && t.IsSealed));

    private static Type Functions => Loaded.Value.GetTypes().Single(t => t.Name.EndsWith("Functions", StringComparison.Ordinal)
        && t.GetMethod("Rank", BindingFlags.Public | BindingFlags.Static) is not null);

    private static object? Call(string function, params object?[] arguments) =>
        AliasLandingE2ETests.CallIn(Loaded.Value, function, arguments!);

    private static object Account(long balance, long limit) =>
        Activator.CreateInstance(TypeNamed("Account"), balance, limit)!;

    /// <summary>What a host's <c>account with { Balance = balance }</c> builds:
    /// the copy constructor and the init setter, no check.</summary>
    private static object HostWith(object record, string property, object value)
    {
        var type = record.GetType();
        var copy = type.GetMethod("<Clone>$")!.Invoke(record, null)!;
        type.GetProperty(property)!.SetValue(copy, value);
        return copy;
    }

    private static object Overdrawn() => HostWith(Account(5, 0), "Balance", -5L);

    private static object Frozen() => HostWith(Account(5, 0), "Limit", 2000L);

    private static object ListOf(params object[] accounts)
    {
        var account = TypeNamed("Account");
        var array = Array.CreateInstance(account, accounts.Length);
        for (var i = 0; i < accounts.Length; i++)
            array.SetValue(accounts[i], i);
        return typeof(TrulicList).GetMethod("Of")!.MakeGenericMethod(account).Invoke(null, [array])!;
    }

    [Fact]
    public void AHostWith_ThatBreaksACheck_IsThrownAtTheEntry()
    {
        Assert.Equal(5L, Call("Balance", Account(5, 0)));

        var thrown = Assert.Throws<RecordValidationException>(() => Call("Balance", Overdrawn()));
        Assert.Equal("Overdrawn", thrown.Rejection!.GetType().Name);
        Assert.Equal("Ec.Run.Account.Overdrawn", thrown.RejectionKind);
    }

    [Fact]
    public void AResultEntry_ReturnsTheRejectionItsClauseCarries_AndThrowsAnyOther()
    {
        Assert.True(AliasLandingE2ETests.Outcome(Call("Guarded", Account(5, 0))).IsOk);

        var refused = AliasLandingE2ETests.Outcome(Call("Guarded", Overdrawn()));
        Assert.False(refused.IsOk);
        Assert.Equal("Overdrawn", refused.Payload!.GetType().Name);

        var frozen = Assert.Throws<RecordValidationException>(() => Call("Guarded", Frozen()));
        Assert.Equal("Frozen", frozen.Rejection!.GetType().Name);

        var either = AliasLandingE2ETests.Outcome(Call("Either", Frozen()));
        Assert.False(either.IsOk);
        Assert.Equal("Frozen", ((IRejectionUnion)either.Payload!).Kind.GetType().Name);
    }

    [Fact]
    public void ARecordInAFieldAnOptionAListAUnionCaseOrAGenericRecord_IsReChecked()
    {
        var holder = TypeNamed("Holder");
        var none = typeof(Option).GetMethod("None")!.MakeGenericMethod(TypeNamed("Account")).Invoke(null, null)!;
        var some = typeof(Option).GetMethod("Some")!.MakeGenericMethod(TypeNamed("Account")).Invoke(null, [Overdrawn()])!;
        Assert.Equal(5L, Call("Main", Activator.CreateInstance(holder, Account(5, 0), none)));
        Assert.Throws<RecordValidationException>(() => Call("Main", Activator.CreateInstance(holder, Overdrawn(), none)));
        Assert.Throws<RecordValidationException>(() => Call("Main", Activator.CreateInstance(holder, Account(5, 0), some)));

        Assert.Equal(2L, Call("Size", ListOf(Account(1, 0), Account(2, 0))));
        Assert.Throws<RecordValidationException>(() => Call("Size", ListOf(Account(1, 0), Overdrawn())));

        var held = TypeNamed("Slot").GetMethod("Held", BindingFlags.Public | BindingFlags.Static)!;
        Assert.Equal(5L, Call("InSlot", held.Invoke(null, [Account(5, 0)])));
        Assert.Throws<RecordValidationException>(() => Call("InSlot", held.Invoke(null, [Overdrawn()])));

        var box = Loaded.Value.GetTypes().Single(t => t.Name == "Box`1").MakeGenericType(TypeNamed("Account"));
        Assert.Equal(1L, Call("Boxed", Activator.CreateInstance(box, ListOf(Account(1, 0)))));
        Assert.Throws<RecordValidationException>(() => Call("Boxed", Activator.CreateInstance(box, ListOf(Frozen()))));
    }

    [Fact]
    public void AnAliasThatNamesItself_IsWalkedAtEveryLevel()
    {
        var pile = TypeNamed("Pile");
        var account = TypeNamed("Account");
        var map = typeof(TrulicMap<,>).MakeGenericType(account, pile);
        var empty = Activator.CreateInstance(pile,
            typeof(TrulicMap).GetMethod("Empty")!.MakeGenericMethod(account, pile).Invoke(null, null)!)!;
        // A pile of one key, the account, over the pile below it.
        object On(object key, object below) => Activator.CreateInstance(pile,
            map.GetMethod("Set")!.Invoke(pile.GetProperty("Value")!.GetValue(empty), [key, below])!)!;

        Assert.Equal(1L, Call("Depth", On(Account(1, 0), On(Account(2, 0), On(Account(3, 0), empty)))));

        // Three levels down, a host's `with` broke an account.
        var thrown = Assert.Throws<RecordValidationException>(() =>
            Call("Depth", On(Account(1, 0), On(Account(2, 0), On(Overdrawn(), empty)))));
        Assert.Equal("Overdrawn", thrown.Rejection!.GetType().Name);
    }

    [Fact]
    public void ACallFromTrulic_RunsTheInternalBody()
    {
        var rank = Functions.GetMethod("Rank", BindingFlags.Public | BindingFlags.Static)!;
        var body = Functions.GetMethod("Rank__Body", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.True(body.IsAssembly);
        Assert.Null(Functions.GetMethod("Rank__Body", BindingFlags.Public | BindingFlags.Static));
        Assert.Contains(body, CallsIn(rank));

        // The pass calls Rank from a lambda, which C# lowers to a method
        // named after the method that holds it: the call reaches the body,
        // never the entry.
        var lambdas = Loaded.Value.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(m => m.Name.Contains("Ranks__Body", StringComparison.Ordinal) && m.GetMethodBody() is not null)
            .ToList();
        Assert.Contains(lambdas, m => CallsIn(m).Contains(body));
        Assert.DoesNotContain(lambdas, m => CallsIn(m).Contains(rank));
        Assert.Equal(3L, Call("Ranks", ListOf(Account(1, 0), Account(2, 0), Account(3, 0))));
    }

    [Fact]
    public void AMissedCallSite_StillReachesTheGuardedEntry_WithTheSameResult()
    {
        var moment = DateTimeOffset.Parse("2026-01-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var peek = Functions.GetMethod("Peek", BindingFlags.Public | BindingFlags.Static)!;
        var viaBody = Functions.GetMethod("ViaMember__Body", BindingFlags.NonPublic | BindingFlags.Static)!;

        // The member-access spelling keeps the public entry.
        Assert.Contains(peek, CallsIn(viaBody));
        Assert.Equal(Call("Peek", Account(4, 0), moment), Invoke(viaBody, Account(4, 0), moment));
        Assert.Equal(4L, Call("ViaMember", Account(4, 0), moment));

        // Called past its own entry, the body's missed call still re-checks.
        var thrown = Assert.Throws<RecordValidationException>(() => Invoke(viaBody, Overdrawn(), moment));
        Assert.Equal("Overdrawn", thrown.Rejection!.GetType().Name);
    }

    [Fact]
    public void APassThatHandsItsListToAFunctionPerItem_WalksTheListOnce()
    {
        // Linear in the list: 8x the items costs about 8x, where a re-check
        // of the list at each item would cost about 64x.
        static object Build(int n) => ListOf(Enumerable.Range(0, n).Select(i => Account(i, 0)).ToArray());
        var small = Build(250);
        var large = Build(2000);
        Call("Ranks", small);
        Call("Ranks", large);

        static double Best(object list)
        {
            var best = double.MaxValue;
            for (var run = 0; run < 7; run++)
            {
                var watch = Stopwatch.StartNew();
                Call("Ranks", list);
                best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
            }
            return best;
        }

        var ratio = Best(large) / Math.Max(Best(small), 0.001);
        Assert.True(ratio < 24, $"2000 items cost {ratio:F1}x 250 items: the pass re-checks the list at each item");
    }

    [Fact]
    public void ATransitionsEntryApplyAndQuestion_ReCheckTheStateAndTheirArguments()
    {
        var wallet = TypeNamed("Wallet");
        var transitions = Loaded.Value.GetTypes().Single(t => t.Name == "WalletTransitions");
        var open = TypeNamed("Phase").GetField("Open", BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
            ?? TypeNamed("Phase").GetProperty("Open", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        var full = Activator.CreateInstance(wallet, open, 10L)!;
        var broken = HostWith(full, "Funds", -1L);
        var spend = transitions.GetMethod("Spend", BindingFlags.Public | BindingFlags.Static)!;
        var deposit = transitions.GetMethod("Deposit", BindingFlags.Public | BindingFlags.Static)!;
        var isTerminal = transitions.GetMethod("IsTerminal", BindingFlags.Public | BindingFlags.Static)!;
        var canClose = transitions.GetMethod("CanClose", BindingFlags.Public | BindingFlags.Static)!;
        var apply = transitions.GetMethods(BindingFlags.Public | BindingFlags.Static).Single(m => m.Name == "Apply");

        Assert.True(AliasLandingE2ETests.Outcome(Invoke(spend, full, 4L)).IsOk);
        Assert.Equal("Short", Assert.Throws<RecordValidationException>(() => Invoke(spend, broken, 1L)).Rejection!.GetType().Name);
        Assert.Throws<RecordValidationException>(() => Invoke(isTerminal, broken));
        Assert.Throws<RecordValidationException>(() => Invoke(canClose, broken));
        Assert.True(AliasLandingE2ETests.Outcome(Invoke(deposit, full, Account(2, 0))).IsOk);
        Assert.Equal("Overdrawn", Assert.Throws<RecordValidationException>(() => Invoke(deposit, full, Overdrawn())).Rejection!.GetType().Name);

        var command = wallet.GetNestedType("Command")!;
        var depositCommand = command.GetNestedType("Deposit")!;
        var closeCommand = command.GetNestedType("Close")!;
        Assert.True(AliasLandingE2ETests.Outcome(Invoke(apply, full, Activator.CreateInstance(closeCommand)!)).IsOk);
        Assert.Throws<RecordValidationException>(() => Invoke(apply, broken, Activator.CreateInstance(closeCommand)!));
        Assert.Equal("Overdrawn", Assert.Throws<RecordValidationException>(
            () => Invoke(apply, full, Activator.CreateInstance(depositCommand, Overdrawn())!)).Rejection!.GetType().Name);
    }

    private static object? Invoke(MethodInfo method, params object?[] arguments)
    {
        try
        {
            return method.Invoke(null, arguments);
        }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            throw e.InnerException;
        }
    }

    /// <summary>The methods <paramref name="method"/>'s IL calls.</summary>
    private static List<MethodBase> CallsIn(MethodInfo method)
    {
        var il = method.GetMethodBody()!.GetILAsByteArray()!;
        var calls = new List<MethodBase>();
        var opcodes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(f => (OpCode)f.GetValue(null)!)
            .ToDictionary(o => o.Value);
        for (var i = 0; i < il.Length;)
        {
            short value = il[i];
            if (value == 0xFE)
                value = unchecked((short)(0xFE00 | il[i + 1]));
            var opcode = opcodes[value];
            i += opcode.Size;
            var operand = opcode.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(il, i),
                _ => 4,
            };
            if (opcode == OpCodes.Call || opcode == OpCodes.Callvirt)
                calls.Add(method.Module.ResolveMethod(BitConverter.ToInt32(il, i))!);
            i += operand;
        }
        return calls;
    }
}
