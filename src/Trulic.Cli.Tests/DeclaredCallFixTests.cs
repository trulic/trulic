using Trulic.Cli.Commands;
using Trulic.Compiler.Formatting;
using Xunit;

namespace Trulic.Cli.Tests;

[Collection("CliConsole")]
public sealed class DeclaredCallFixTests : IDisposable
{
    private readonly string _root = CliCommandHarness.MakeRoot(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()));

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TransitionPassesAFieldButCannotPassTheHost(bool host)
    {
        var source = $$"""
            module App
            union St { Draft, Cancelled(Reason: String) }
            private pure Summarize({{(host ? "o: Order" : "note: String")}}): String {
              return {{(host ? "o.Note" : "note")}}
            }
            shape Order {
              Status: St
              Note: String
              example Main { Status: St.Draft, Note: "rush" }
              transitions on Status {
                Cancel: Draft => Cancelled({{(host ? "self" : "self.Note")}}.Summarize())
                verify "cancel" { Cancel(Order.Main) is { Status: St.Cancelled("rush") } }
              }
            }
            """;
        CheckFix(source, host ? source : source.Replace("self.Note.Summarize()", "Summarize(self.Note)"), host);
    }

    [Fact]
    public void AChainKeepsTheFirstRejectionAndComments()
    {
        const string source = """
            module App
            error Bad { Left, Right }
            private pure Left(n: Integer): Integer rejects Bad.Left
              check n != 0 rejects Bad.Left
            {
              return n
            }
            private pure Right(n: Integer): Integer rejects Bad.Right
              check n != 0 rejects Bad.Right
            {
              return n
            }
            private pure Less(a: Integer, b: Integer): Integer { return a - b }
            pure Net(a: Integer, b: Integer): Integer rejects Bad {
              return a.Left().Less(/* cost */ b.Right())
              verify "net" {
                (a: 7, b: 3) == 4
                (a: 0, b: 0) rejects Bad.Left
                (a: 7, b: 0) rejects Bad.Right
              }
            }
            """;
        CheckFix(source, source.Replace("a.Left().Less(/* cost */ b.Right())", "Less(Left(a), /* cost */ Right(b))"), false);
    }

    private void CheckFix(string source, string expected, bool manual)
    {
        var path = Path.Combine(_root, "App.trulic");
        File.WriteAllText(path, source);
        var before = CliCommandHarness.RunIn<CompileCommand>(_root, "compile", "--no-explore");
        Assert.Equal(1, before.ExitCode);
        Assert.Contains("TRULIC2230", before.Output);
        var first = CliCommandHarness.RunIn<CompileFixCommand>(_root, "fix");
        Assert.True(first.ExitCode == 0, first.Output);
        Assert.Equal(Formatter.Format(expected).Output, File.ReadAllText(path));
        Assert.Equal((0, "Nothing to fix across 1 file(s).\n"), CliCommandHarness.RunIn<CompileFixCommand>(_root, "fix"));
        var result = CliCommandHarness.RunIn<CompileCommand>(_root, "compile", "--no-explore");
        Assert.True(result.ExitCode == (manual ? 1 : 0), result.Output);
        if (manual) Assert.Contains("TRULIC2230", result.Output);
    }
}
