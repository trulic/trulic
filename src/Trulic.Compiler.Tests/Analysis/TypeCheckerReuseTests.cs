using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A <see cref="TypeChecker"/> the public constructors build may check one
/// module after another: what it holds for one module answers nothing about
/// the next.
/// </summary>
public class TypeCheckerReuseTests
{
    private static string Module(string head) => $$"""
        module Test.Reuse

        type Code: Integer
          check value > 0 rejects Worse

        pure Pick(n: Integer): Integer
          rejects Code.Worse
          check n != 7 rejects {{head}}
          verify "p" {
            (1) == 1
            (7) rejects Code.Worse
          }
        {
          return n;
        }
        """;

    /// <summary>The braced heads found in the first module, where TRULIC2172
    /// stands in for TRULIC2001, are not the second module's: its braced head
    /// at the same place names no type, and is TRULIC2001 there.</summary>
    [Fact]
    public void ACheckerReused_ForAnotherModule_ReadsThatModulesBracedHeads()
    {
        var first = TrulicParser.Parse(Module("Code.Worse { Foo: 1 }"));
        var second = TrulicParser.Parse(Module("Nopes { Foo: 1 }"));
        var symbols = new SymbolTable(first.Name);
        symbols.Register(first);
        var checker = new TypeChecker(symbols);

        // The checker's list grows across checks, so the second check's own
        // findings are what it adds.
        var afterFirst = checker.Check(first).ToList();
        var added = checker.Check(second).Skip(afterFirst.Count).ToList();

        Assert.Contains(afterFirst, d => d.Code == DiagnosticCodes.RejectionMessageAsPayload);
        Assert.Contains(added, d => d.Code == DiagnosticCodes.UndefinedType && d.Location.Line == 8 && d.Location.Column == 24);
    }
}
