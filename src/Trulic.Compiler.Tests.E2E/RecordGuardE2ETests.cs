using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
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

        shape Branch {
          Main: Account
        }

        shape Holding {
          Items: List<Account>
          Named: Map<String, Account>
          Branches: List<Branch>
        }

        pure DebitItem(h: Holding, n: Integer): Holding
          verify "debits an item" {
            (Holding { Items: [Account { Balance: 10, Limit: 0 }], Named: Map { "a": Account { Balance: 10, Limit: 0 } }, Branches: [] }, 5) is { Items: [Account { Balance: 5, Limit: 0 }] }
          }
        {
          return h with { Items[0].Balance: n };
        }

        pure DebitNamed(h: Holding, n: Integer): Holding
          verify "debits an entry" {
            (Holding { Items: [], Named: Map { "a": Account { Balance: 10, Limit: 0 } }, Branches: [] }, 5) is { Named: Map { "a": Account { Balance: 5, Limit: 0 } } }
          }
        {
          return h with { Named["a"].Balance: n };
        }

        pure DebitBranch(h: Holding, n: Integer): Holding
          verify "debits a branch" {
            (Holding { Items: [], Named: Map { "a": Account { Balance: 10, Limit: 0 } }, Branches: [Branch { Main: Account { Balance: 10, Limit: 0 } }] }, 5) is { Branches: [Branch { Main: Account { Balance: 5, Limit: 0 } }] }
          }
        {
          return h with { Branches[0].Main.Balance: n };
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

    /// <summary>
    /// A record an indexed path rebuilds re-runs its checks too (Codex round
    /// 3 on #1286): <c>h with { Items[0].Balance: n }</c> rebuilds the item, a
    /// map entry's update rebuilds the entry, and a field under an item
    /// rebuilds that field's record, each with C#'s <c>with</c>, which runs no
    /// check. Each is re-checked where it is built, as a nested path's record
    /// is, though <c>Holding</c> has no check of its own.
    /// </summary>
    [Fact]
    public void ARecordAnIndexedPathRebuilds_ReRunsItsChecks()
    {
        var account = Record("Account");
        var branch = Record("Branch");
        var holding = Record("Holding");
        var funded = Construct(account, 10L, 0L);
        var items = ListOf(account, funded);
        var named = MapOf(account, "a", funded);
        var branches = ListOf(branch, Construct(branch, funded));
        var held = Construct(holding, items, named, branches);

        foreach (var function in new[] { "DebitItem", "DebitNamed", "DebitBranch" })
        {
            Assert.NotNull(AliasLandingE2ETests.CallIn(Loaded.Value, function, held, 5L));
            var thrown = Assert.Throws<RecordValidationException>(
                () => AliasLandingE2ETests.CallIn(Loaded.Value, function, held, -50L));
            Assert.Equal("Overdrawn", thrown.Rejection!.GetType().Name);
        }
    }

    private static object ListOf(Type element, params object[] items)
    {
        var list = typeof(TrulicList).GetMethod("Empty")!.MakeGenericMethod(element).Invoke(null, null)!;
        foreach (var item in items)
            list = list.GetType().GetMethod("Add", [element])!.Invoke(list, [item])!;
        return list;
    }

    private static object MapOf(Type value, string key, object item)
    {
        var map = typeof(TrulicMap).GetMethod("Empty")!.MakeGenericMethod(typeof(string), value).Invoke(null, null)!;
        return map.GetType().GetMethod("Set")!.Invoke(map, [key, item])!;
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
    public void AHostCannotSaveADraftAsAnAccount()
    {
        const string host = """
            using System.Collections.Generic;
            using Rg.Run;

            static class Host
            {
                static void Save(Account account) { }

                static void Submit(IReadOnlyDictionary<string, object?> input)
                {
                    var draft = Account.ParseDraft(input).Value;
                    Save(draft);
                }
            }
            """;

        var module = TrulicParser.Parse(Source);
        var sources = CSharpEmitter.Emit(module)
            .Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName));
        var hostTree = CSharpSyntaxTree.ParseText(host, path: "Host.cs");
        var compilation = CSharpCompilation.Create("DraftHost", sources.Append(hostTree), RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var error = Assert.Single(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        Assert.Equal("CS1503", error.Id);
        Assert.Same(hostTree, error.Location.SourceTree);
        Assert.Equal("draft", hostTree.GetText().ToString(error.Location.SourceSpan));

        var validatedHost = CSharpSyntaxTree.ParseText(host.Replace("Save(draft);", """
            var validated = draft.Validate();
            if (validated.IsSuccess) Save(validated.Value);
            """, StringComparison.Ordinal), path: "Host.cs");
        using var pe = new MemoryStream();
        var emitted = compilation.ReplaceSyntaxTree(hostTree, validatedHost).Emit(pe);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
    }

    [Fact]
    public void AccountKeepsTheConstructorBypassOutOfItsPublicApi()
    {
        Assert.Null(Record("Account").GetMethod("__Unguarded", BindingFlags.Public | BindingFlags.Static));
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
