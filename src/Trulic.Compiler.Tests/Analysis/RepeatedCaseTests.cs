using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A union or an error declares each case once (TRULIC2003): a second case of
/// one name would declare its record in <c>Variants</c> and its member on the
/// type twice, which failed in the host. Each later case is refused at its own
/// line, naming the first.
/// </summary>
public class RepeatedCaseTests
{
    private static List<Diagnostic> Errors(string body) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse("module Test.Cases\n\n" + body)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)];

    [Theory]
    [InlineData("union", "Union")]
    [InlineData("error", "Error")]
    public void EachLaterCaseOfOneName_IsRefusedAtItsLine(string kind, string spelled)
    {
        var errors = Errors($"{kind} Pick {{\n  A(X: Integer)\n  B\n  A\n  A(Y: Integer)\n}}\n");

        Assert.Equal(2, errors.Count);
        Assert.All(errors, error => Assert.Equal(DiagnosticCodes.DuplicateDeclaration, error.Code));
        Assert.Equal([(6, 3), (7, 3)], errors.Select(e => (e.Location.Line, e.Location.Column)));
        Assert.All(errors, error => Assert.Equal(
            $"{spelled} 'Pick' declares the case 'A' more than once; the first is at line 4.", error.Message));
    }

    [Fact]
    public void ACaseOfAnotherUnionsName_IsNoRepeat()
    {
        Assert.Empty(Errors("union Pick {\n  A\n  B\n}\n\nunion Other {\n  A\n  C\n}\n"));
    }
}
