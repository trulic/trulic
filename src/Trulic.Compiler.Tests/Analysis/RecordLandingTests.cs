using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A record literal or a <c>with</c> of a shape or an entity that has checks
/// builds the record and runs its checks, so it lands as a value at an alias
/// does (#751): the contract obligations count the rejections it can raise,
/// a clause that carries them is used, and a row must show each one. A
/// record with no check lands nowhere. A record is built wherever its literal
/// stands, so one compared with another lands too.
/// </summary>
public class RecordLandingTests
{
    // The codes are spelled out, not read from DiagnosticCodes, so the file
    // states the contract on its own.
    private const string NeverRaised = "TRULIC3003";
    private const string MissingRow = "TRULIC3002";

    private const string Header = """
        module Rl.Sites

        shape Account {
          Balance: Integer
          Limit: Integer

          check Balance >= 0 rejects Negative("a balance is not negative")
          check Balance <= Limit rejects OverLimit
        }

        entity Ledger {
          Id: String
          Total: Integer

          check Total >= 0 rejects Overdrawn
        }

        shape Plain {
          N: Integer
        }

        """;

    private const string Sites = """
        pure Sites(n: Integer, a: Account): Integer
          verify "rows" { (1, Account { Balance: 1, Limit: 1 }) == 1 }
        {
          let built = Account { Balance: n, Limit: 10 };
          let copied = a with { Balance: n };
          let ledger = Ledger { Id: "a", Total: n };
          let plain = Plain { N: n };
          let compared = a == Account { Balance: n, Limit: n };
          let mapped = [n].map(x => Account { Balance: x, Limit: x });
          return n;
        }
        """;

    private static (ModuleDecl Module, ModuleAnalysis Analysis) Build(string body)
    {
        var module = TrulicParser.Parse(Header + body);
        return (module, ModuleAnalysis.Build(module, [module]));
    }

    private static List<Diagnostic> Errors(string body, string code) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(Header + body)]).Diagnostics
            .Where(d => d.Code == code)
            .ToList();

    private static (int Line, int Column) At(string body, string line, string literal)
    {
        var lines = (Header + body).ReplaceLineEndings("\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
            if (lines[i].IndexOf(line, StringComparison.Ordinal) is var start and >= 0)
                return (i + 1, lines[i].IndexOf(literal, start, StringComparison.Ordinal) + 1);
        throw new InvalidOperationException($"`{line}` is not in the source");
    }

    private static IReadOnlyList<LandingSites.Landing> LandingsOfSites()
    {
        var (module, analysis) = Build(Sites);
        var function = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Sites");
        return LandingSites.InFunction(function, analysis);
    }

    [Theory]
    [InlineData("let built = Account { Balance: n, Limit: 10 };", "Account {", "Account")]
    [InlineData("let copied = a with { Balance: n };", "a with", "Account")]
    [InlineData("let ledger = Ledger { Id: \"a\", Total: n };", "Ledger {", "Ledger")]
    [InlineData("let compared = a == Account { Balance: n, Limit: n };", "Account {", "Account")]
    public void ARecordWithChecks_LandsWhereItIsBuilt(string line, string literal, string record)
    {
        var at = At(Sites, line, literal);
        var landing = Assert.Single(LandingsOfSites(), l => (l.Node.Location.Line, l.Node.Location.Column) == at);
        Assert.Equal(record, landing.Type.Name);
    }

    [Theory]
    // A record with no check runs none.
    [InlineData("let plain = Plain { N: n };")]
    // A record a lambda builds lands whenever the lambda runs, not in the body.
    [InlineData("let mapped = [n].map(x => Account { Balance: x, Limit: x });")]
    public void ARecordThatLandsNowhereInTheBody_IsNoLanding(string line)
    {
        var at = At(Sites, line, line).Line;
        Assert.DoesNotContain(LandingsOfSites(), l => l.Node.Location.Line == at && l.Type.Name is "Account" or "Plain");
    }

    [Fact]
    public void ARecordsLanding_RaisesTheRejectionsItsChecksName()
    {
        const string body = """
            pure Open(n: Integer): Account
              rejects Account.Negative | Account.OverLimit
              verify "rows" {
                (1) == Account { Balance: 1, Limit: 10 }
                (-1) rejects Account.Negative
                (11) rejects Account.OverLimit
              }
            {
              return Account { Balance: n, Limit: 10 };
            }

            pure Spend(a: Account, n: Integer): Account
              rejects Account.Negative
              verify "rows" {
                (Account { Balance: 5, Limit: 10 }, 1) == Account { Balance: 4, Limit: 10 }
                (Account { Balance: 5, Limit: 10 }, 6) rejects Account.Negative
              }
            {
              return a with { Balance: a.Balance - n };
            }
            """;

        Assert.Empty(Errors(body, NeverRaised));
        Assert.Empty(Errors(body, MissingRow));
    }

    [Fact]
    public void ACarriedRecordRejection_NeedsItsRow()
    {
        const string body = """
            pure Open(n: Integer): Account
              rejects Account.Negative
              verify "rows" { (1) == Account { Balance: 1, Limit: 10 } }
            {
              return Account { Balance: n, Limit: 10 };
            }
            """;

        var missing = Assert.Single(Errors(body, MissingRow));
        Assert.Contains("Account.Negative", missing.Message, StringComparison.Ordinal);
    }
}
