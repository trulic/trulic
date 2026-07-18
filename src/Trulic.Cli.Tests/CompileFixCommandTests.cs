using System;
using System.IO;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// Tests for <c>compile fix</c> (#209): <c>--check</c> reports without writing,
/// the default rewrites in place and is idempotent, a parse error bails, and a
/// tree with nothing to fix exits zero.
/// </summary>
[Collection("CliConsole")]
public sealed class CompileFixCommandTests : IDisposable
{
    private readonly string _dir;

    public CompileFixCommandTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "trulic-fix-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }

    private string Write(string name, string content)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, content);
        return path;
    }

    private (int ExitCode, string Output) RunFix(params string[] args) =>
        CliCommandHarness.Run<CompileFixCommand>("fix", args);

    private const string Guarded = """
        module M

        pure Add(a: MoneyValue, b: MoneyValue): MoneyValue
            rejects MoneyError
        {
            if (a.Currency != b.Currency) {
                reject MoneyError.CurrencyMismatch(a.Currency, b.Currency);
            }
            return a;
        }
        """;

    [Fact]
    public void Check_OnGuardedSource_ExitsOne_AndDoesNotWrite()
    {
        var path = Write("a.trulic", Guarded);
        var (exit, output) = RunFix("--input", _dir, "--check");

        Assert.Equal(1, exit);
        Assert.Contains("would fix", output);
        Assert.Equal(Guarded, File.ReadAllText(path)); // untouched
    }

    [Fact]
    public void Default_RewritesInPlace_AndIsIdempotent()
    {
        var path = Write("a.trulic", Guarded);
        var (exit, output) = RunFix("--input", _dir);

        Assert.Equal(0, exit);
        Assert.Contains("fixed", output);
        var written = File.ReadAllText(path);
        Assert.Contains("check a.Currency == b.Currency rejects MoneyError.CurrencyMismatch(a.Currency, b.Currency)", written);
        Assert.DoesNotContain("if (", written);

        // Re-running finds nothing to fix and leaves the file byte-identical.
        var (exit2, _) = RunFix("--input", _dir);
        Assert.Equal(0, exit2);
        Assert.Equal(written, File.ReadAllText(path));
    }

    [Fact]
    public void NoGuards_ExitsZero_AndDoesNotWrite()
    {
        const string clean = """
            module M

            pure Add(a: MoneyValue, b: MoneyValue): MoneyValue
                rejects MoneyError
                check a.Currency == b.Currency rejects MoneyError.CurrencyMismatch(a.Currency, b.Currency)
            {
                return a;
            }
            """;
        var path = Write("a.trulic", clean);
        var (exit, output) = RunFix("--input", _dir);

        Assert.Equal(0, exit);
        Assert.Contains("Nothing to fix", output);
        Assert.Equal(clean, File.ReadAllText(path)); // untouched
    }

    [Fact]
    public void ParseError_ExitsOne_AndDoesNotWrite()
    {
        var path = Write("bad.trulic", "module M\ntrait {{{ broken");
        var (exit, _) = RunFix("--input", _dir);

        Assert.Equal(1, exit);
        Assert.Equal("module M\ntrait {{{ broken", File.ReadAllText(path)); // untouched
    }

    [Fact]
    public void EmptyDir_ExitsZero()
    {
        var (exit, _) = RunFix("--input", _dir);
        Assert.Equal(0, exit);
    }

    // ADR-0014: `compile fix` strips a removed `namespace` clause, which is
    // otherwise a fatal parse error the parse-dependent rewriters can't touch.

    [Fact]
    public void StripsRemovedNamespaceClause_InPlace()
    {
        var path = Write("m.trulic", "module M\nnamespace Acme.Billing\n\nshape S {\n  Id: String\n}\n");
        var (exit, output) = RunFix("--input", _dir);

        Assert.Equal(0, exit);
        Assert.Contains("fixed", output);
        var result = File.ReadAllText(path);
        Assert.DoesNotContain("namespace Acme.Billing", result);
        Assert.Contains("module M", result);
        Assert.Contains("shape S", result);
    }

    [Fact]
    public void StripsNamespaceClause_Check_ExitsOne_AndDoesNotWrite()
    {
        var original = "module M\nnamespace Acme\n\nshape S {\n  Id: String\n}\n";
        var path = Write("m.trulic", original);
        var (exit, output) = RunFix("--input", _dir, "--check");

        Assert.Equal(1, exit);
        Assert.Contains("would fix", output);
        Assert.Equal(original, File.ReadAllText(path)); // untouched
    }

    [Fact]
    public void StripsNamespaceClause_ThenAppliesIfRejectRewrite()
    {
        // Both fixes apply in one pass: the clause is removed and the guard
        // below it becomes a precondition check.
        var path = Write("m.trulic", """
            module M
            namespace Acme

            pure Add(a: MoneyValue, b: MoneyValue): MoneyValue
                rejects MoneyError
            {
                if (a.Currency != b.Currency) {
                    reject MoneyError.CurrencyMismatch(a.Currency, b.Currency);
                }
                return a;
            }
            """);
        var (exit, _) = RunFix("--input", _dir);

        Assert.Equal(0, exit);
        var result = File.ReadAllText(path);
        Assert.DoesNotContain("namespace Acme", result);
        Assert.Contains("check", result);
    }
}
