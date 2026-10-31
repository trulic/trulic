using System;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A <c>with</c> copies a shape or an entity. An alias over a record emits as
/// a value that holds the record, with no fields of its own, so
/// <c>a with { … }</c> over <c>a: Acc</c> (<c>type Acc: Account</c>) failed
/// the host compile, and no landing or guard read it (review N4). It is
/// <c>TRULIC2010</c> at the <c>with</c>, naming the record to copy; binding
/// the value as the record first copies it as any record is copied.
/// </summary>
public class WithOverAliasOfRecordTests
{
    private const string Source = """
        module P3.AliasWith

        shape Account {
          Balance: Integer
          Limit: Integer

          check Balance <= Limit rejects Over("a balance stays under its limit")
        }

        type Acc: Account

        pure Bump(a: Acc): Acc
          verify "b" {
            (Account { Balance: 1, Limit: 3 }) is { Balance: 1001 }
          }
        {
          return a with { Balance: 1001 };
        }

        pure Bump2(a: Acc, n: Integer): Account
          verify "b" {
            (Account { Balance: 1, Limit: 3 }, 5) is { Balance: 5 }
          }
        {
          let b: Account = a;
          return b with { Balance: n };
        }
        """;

    private static int LineOf(string text) =>
        Array.FindIndex(Source.Replace("\r\n", "\n").Split('\n'), l => l.Contains(text, StringComparison.Ordinal)) + 1;

    [Fact]
    public void AWithOverAnAliasOfARecord_IsRefused_NamingTheRecord()
    {
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(Source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        var refused = Assert.Single(errors, d => d.Code == "TRULIC2010");
        Assert.Equal(LineOf("return a with { Balance: 1001 };"), refused.Location.Line);
        Assert.Contains("`a` is a `Acc`, an alias over the shape `Account`", refused.Message, StringComparison.Ordinal);
        Assert.Contains("let", refused.Help, StringComparison.Ordinal);
        // The record bound as itself copies as any record does.
        Assert.DoesNotContain(errors, d => d.Location.Line == LineOf("return b with { Balance: n };"));
    }
}
