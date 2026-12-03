using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// An extern's result is a host entry (#751, review B1). The host builds the
/// value an extern returns, and its C# <c>with</c> copies a record without
/// running a check, so the wrapper re-checks every record the result holds,
/// at any depth, before Trulic reads it: a bare result, an <c>Option</c>'s
/// value and a <c>Result</c>'s success. A failed check is the extern's
/// <c>Unexpected</c>, on the channel every caller already carries, so the
/// facts the landing gate takes from a record's checks hold of an extern's
/// result too.
/// </summary>
public class ExternRecordResultE2ETests
{
    private const string Types = """
        module Xr.Types

        shape Account {
          Balance: Integer
          Limit: Integer

          check Balance <= Limit rejects Over("a balance stays under its limit")
        }

        type Positive: Integer
          check value > 0 rejects NonPositive("must be positive")
        """;

    private const string Host = """
        extern module Xr.Host impl "Host.impl.cs"

        import Xr.Types

        error FetchError {
          Missing
        }

        /// Fetches an account.
        public extern Fetch(id: Integer): Account

        /// Finds an account.
        public extern Find(id: Integer): Option<Account>

        /// Looks an account up.
        public extern Lookup(id: Integer): Result<Account, FetchError>

        public extern FetchPositive(id: Integer): Positive

        public extern LookupPositive(id: Integer): Result<Positive, FetchError>

        /// Counts in the host.
        public extern Count(id: Integer): Integer

        """;

    /// <summary>The host builds each account with C# <c>with</c>, which runs
    /// no check: <c>id</c> above 10 breaks <c>Balance &lt;= Limit</c>.</summary>
    private const string Implementation = """
        using Trulic.Runtime;
        namespace Xr.Host;
        public static partial class HostFunctions
        {
            private static Xr.Types.Account Make(long id) => new Xr.Types.Account(0, 10) with { Balance = id };

            private static partial Xr.Types.Account Fetch__Impl(long id) => Make(id);

            private static partial Option<Xr.Types.Account> Find__Impl(long id) => Option.Some(Make(id));

            private static partial Result<Xr.Types.Account, FetchError> Lookup__Impl(long id) =>
                Result.Ok<Xr.Types.Account, FetchError>(Make(id));

            private static Xr.Types.Positive Positive(long id) => id == 0 ? default : new Xr.Types.Positive(id);

            private static partial Xr.Types.Positive FetchPositive__Impl(long id) => Positive(id);

            private static partial Result<Xr.Types.Positive, FetchError> LookupPositive__Impl(long id) =>
                Result.Ok<Xr.Types.Positive, FetchError>(Positive(id));

            private static partial long Count__Impl(long id) => id;

        }
        """;

    private const string App = """
        module Xr.App

        import Xr.Types
        import Xr.Host

        pure Room(id: Integer): Integer
          rejects ExternFault
          verify "room" {
            (1) == 9
          }
        {
          let a = Fetch(id);
          return a.Limit - a.Balance;
        }

        """;

    private static readonly Lazy<Assembly> Loaded = new(Load);

    private static Assembly Load()
    {
        var modules = new[] { Types, Host, App }.Select(TrulicParser.Parse).ToList();
        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0, "semantic analysis reported errors:\n" + string.Join(
            Environment.NewLine, errors.Select(d => $"  {d.Code} {d.Location}: {d.Message}")));

        var emitted = CodeGenPipeline.EmitProject(modules, ["Types.trulic", "Host.trulic", "App.trulic"], config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "ExternRecordResult_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
                .Append(CSharpSyntaxTree.ParseText(Implementation, path: "Host.impl.cs")),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        var result = compilation.Emit(pe);
        Assert.True(result.Success, "the emitted project does not compile:\n" + string.Join(
            Environment.NewLine,
            result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => $"  {d.Id} {d.Location}: {d.GetMessage()}")));
        return Assembly.Load(pe.ToArray());
    }

    private static object Call(string type, string name, long id) =>
        (Loaded.Value.GetType(type) ?? throw new InvalidOperationException($"no {type}"))
            .GetMethod(name, BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [id])!;

    private static object Read(object value, string member) =>
        value.GetType().GetProperty(member)!.GetValue(value)!;

    /// <summary>The <c>Unexpected</c> a result holds, read through its
    /// error: the extern, the exception type and the detail.</summary>
    private static (string Extern, string ExceptionType, string Detail) Unexpected(object result)
    {
        Assert.True((bool)Read(result, "IsError"), "the result is no error");
        var error = Read(result, "Error");
        return ((string)Read(error, "Extern"), (string)Read(error, "ExceptionType"), (string)Read(error, "Detail"));
    }

    [Theory]
    [InlineData("Fetch")]
    [InlineData("Find")]
    [InlineData("Lookup")]
    public void ARecordTheHostBrokeWithWith_IsTheExternsUnexpected(string name)
    {
        var (externName, kind, detail) = Unexpected(Call("Xr.Host.HostFunctions", name, 50));
        Assert.Equal($"Xr.Host.{name}", externName);
        Assert.Equal("Trulic.Runtime.RecordValidationException", kind);
        Assert.Contains("a balance stays under its limit", detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Fetch")]
    [InlineData("Find")]
    [InlineData("Lookup")]
    public void AValidRecord_PassesThrough(string name)
    {
        var result = Call("Xr.Host.HostFunctions", name, 3);
        Assert.True((bool)Read(result, "IsOk"), $"{name}(3) is not Ok");
    }

    [Theory]
    [InlineData("FetchPositive")]
    [InlineData("LookupPositive")]
    public void AnUncheckedAliasTheHostReturns_UsesTheExternsFaultChannel(string name)
    {
        var passed = Call("Xr.Host.HostFunctions", name, 1);
        Assert.True((bool)Read(passed, "IsOk"));
        Assert.Equal(1L, Read(Read(passed, "Value"), "Value"));

        var (externName, kind, detail) = Unexpected(Call("Xr.Host.HostFunctions", name, 0));
        Assert.Equal($"Xr.Host.{name}", externName);
        Assert.Equal("Trulic.Runtime.AliasValidationException", kind);
        Assert.Contains("must be positive", detail, StringComparison.Ordinal);
    }

    [Fact]
    public void AResultWithNoRecord_IsNotWalked()
    {
        var result = Call("Xr.Host.HostFunctions", "Count", 50);
        Assert.Equal(50L, Read(result, "Value"));
    }

    [Fact]
    public void ATrulicCaller_ReadsTheBrokenRecordAsTheFault_NeverAsAnAccount()
    {
        // `Room` reads `a.Limit - a.Balance`, which the gate may prove from
        // `Balance <= Limit`: the broken record never reaches it.
        Assert.True((bool)Read(Call("Xr.App.AppFunctions", "Room", 3), "IsOk"));
        var (_, kind, _) = Unexpected(Call("Xr.App.AppFunctions", "Room", 50));
        Assert.Equal("Trulic.Runtime.RecordValidationException", kind);
    }
}
