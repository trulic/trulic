using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// A row input that fails the alias of the parameter it binds is <c>TRULIC2173</c> at that input, also when the row
/// expects a rejection: the input fails before the function or the transition runs (ADR-0042). The build reports a
/// constant input and the run a computed one. A parameter whose tag redacts, or a protected value passed in, keeps the
/// value out of the diagnostic, the row's failure, the docs and the reports.
/// </summary>
[Collection("CliConsole")]
public sealed class RowInputLandingTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trulic-row-input-" + Guid.NewGuid().ToString("N"));

    private const string Common = """
        module Billing.Access

        import Billing.Keys as K

        tag Secret

        error Size {
            Short(Got: String)
        }

        type Token: String
            check value.Length > 3 rejects Size.Short(value)
            verify "boundary" {
                ("abc") rejects Size.Short
                ("abcd") == "abcd"
            }

        pure Copy(s: String): String {
            return s

            verify "copy" { ("ok") == "ok" }
        }


        """;

    private const string Keys = """
        module Billing.Keys

        tag Secret

        @Secret
        const ImportedKey: String = "X7K"

        """;

    // The second row is the subject's own rejection: a valid Token that its check refuses.
    private const string Function = """
        pure TakeToken(token: TAGToken): Integer
            rejects Size.Short
            check token.Length > 4 rejects Size.Short(token.Value)
        {
            return token.Length

            verify "entry" {
                (INPUT) rejects Size.Short
                ("K4P1") rejects Size.Short
                ("K5P12") == 5
            }
        }

        """;

    private const string Transition = """
        union Gate {
            Shut
            Open
            transitions {
                Unlock(token: TAGToken): Shut => Open
                    check token.Length > 4 rejects Size.Short(token.Value)
                verify "entry" {
                    Unlock(Shut, INPUT) rejects Size.Short
                    Unlock(Shut, "K4P1") rejects Size.Short
                    Unlock(Shut, "K5P12") == Gate.Open
                }
            }
        }

        """;

    public RowInputLandingTests()
    {
        CliCommandHarness.MakeRoot(_root);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{ "docs": { "formats": ["markdown", "json", "html"] } }""");
        File.WriteAllText(Path.Combine(_root, "Keys.trulic"), Keys);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private const string Literal = "\"X7K\" is not a valid Token: it fails `value.Length > 3` (Size.Short). ";
    private const string Hidden = "This input is not a valid Token: it fails `value.Length > 3` (Size.Short). ";
    private const string Computed = ", which is not a valid Token: Value 'X7K' is not a valid Token (Parameter 'value'). ";

    public static TheoryData<bool, string, bool, string[]> InvalidInputs => new()
    {
        { false, "\"X7K\"", false, [
            $"  ERR TRULIC2173 Access.trulic(31,10): {Literal}The input fails before `TakeToken` runs, so no rejection of `TakeToken` can answer it.",
            "Build aborted due to compilation errors."] },
        { false, "\"X7K\"", true, [
            $"  ERR TRULIC2173 Access.trulic(31,10): {Hidden}The input fails before `TakeToken` runs, so no rejection of `TakeToken` can answer it.",
            "Build aborted due to compilation errors."] },
        { false, "Copy(\"X7K\")", false, [
            $"  ERR TRULIC2173 Access.trulic(31,10): `TakeToken_entry_Case1` passes `Copy(\"X7K\")` as `token`{Computed}"
                + "The row's own input fails on every run, before the function does anything.",
            "Build failed."] },
        { false, "Copy(\"X7K\")", true, [
            "  ERR TRULIC2173 Access.trulic(31,10): `TakeToken_entry_Case1` passes an input as `token`, which is not a valid Token. "
                + "The row's own input fails on every run, before the function does anything.",
            "Build failed."] },
        { true, "\"X7K\"", false, [
            $"  ERR TRULIC2173 Access.trulic(31,26): {Literal}The input fails before `Unlock` runs, so no rejection of `Unlock` can answer it.",
            "Build aborted due to compilation errors."] },
        { true, "\"X7K\"", true, [
            $"  ERR TRULIC2173 Access.trulic(31,26): {Hidden}The input fails before `Unlock` runs, so no rejection of `Unlock` can answer it.",
            "Build aborted due to compilation errors."] },
        { true, "Copy(\"X7K\")", false, [
            $"  ERR TRULIC2173 Access.trulic(31,26): `Gate_entry_Case1` passes `Copy(\"X7K\")` as `token`{Computed}"
                + "The row's own input fails on every run, before the transition does anything.",
            "Build failed."] },
        { true, "Copy(\"X7K\")", true, [
            "  ERR TRULIC2173 Access.trulic(31,26): `Gate_entry_Case1` passes an input as `token`, which is not a valid Token. "
                + "The row's own input fails on every run, before the transition does anything.",
            "Build failed."] },
        // A call over a constant is judged as its constant, and the row still names the function it calls.
        { false, "Token(\"X7K\")", false, [
            $"  ERR TRULIC2173 Access.trulic(31,16): {Literal}The input fails before `TakeToken` runs, so no rejection of `TakeToken` can answer it.",
            "Build aborted due to compilation errors."] },
        // A protected constant, also one an imported module declares, stays hidden at a public parameter.
        { false, "SigningKey", false, [
            $"  ERR TRULIC2173 Access.trulic(31,10): {Hidden}The input fails before `TakeToken` runs, so no rejection of `TakeToken` can answer it.",
            "Build aborted due to compilation errors."] },
        { false, "Copy(SigningKey)", false, [
            "  ERR TRULIC2173 Access.trulic(31,10): `TakeToken_entry_Case1` passes an input as `token`, which is not a valid Token. "
                + "The row's own input fails on every run, before the function does anything.",
            "Build failed."] },
        { true, "SigningKey", false, [
            $"  ERR TRULIC2173 Access.trulic(31,26): {Hidden}The input fails before `Unlock` runs, so no rejection of `Unlock` can answer it.",
            "Build aborted due to compilation errors."] },
        { false, "K.ImportedKey", false, [
            $"  ERR TRULIC2173 Access.trulic(31,10): {Hidden}The input fails before `TakeToken` runs, so no rejection of `TakeToken` can answer it.",
            "Build aborted due to compilation errors."] },
        { false, "Copy(K.ImportedKey)", false, [
            "  ERR TRULIC2173 Access.trulic(31,10): `TakeToken_entry_Case1` passes an input as `token`, which is not a valid Token. "
                + "The row's own input fails on every run, before the function does anything.",
            "Build failed."] },
    };

    [Theory]
    [MemberData(nameof(InvalidInputs))]
    public void AnInvalidRowInput_IsTheRowsOwnFailure_AtTheInput(bool transition, string input, bool secret, string[] expected)
    {
        Write(transition, input, secret);

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile", "--report", "junit=cases.xml", "--report", "trx=cases.trx");

        Assert.Equal(1, exit);
        Assert.Equal(expected, CliCommandHarness.DiagnosticsAndVerdict(output));
        // The row gets no credit: the build stops before rows run, or the run leaves the row unverified.
        var (line, column) = transition ? (31, 13) : (31, 9);
        var row = transition ? "Gate_entry_Case1" : "TakeToken_entry_Case1";
        Assert.Equal(input.StartsWith("Copy", StringComparison.Ordinal), output.Contains($"  UNV  Access.trulic({line},{column}) {row}\n", StringComparison.Ordinal));
        Assert.DoesNotContain($"PASS  Access.trulic({line},{column})", output, StringComparison.Ordinal);
        var surfaces = Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)
            .Where(file => !file.EndsWith(".trulic", StringComparison.Ordinal))
            .Select(file => (Path.GetFileName(file), File.ReadAllText(file)))
            .Append(("output", output))
            .ToList();
        if (secret || input.Contains("Key", StringComparison.Ordinal))
            Assert.All(surfaces, surface => Assert.False(surface.Item2.Contains("X7K", StringComparison.Ordinal), $"{surface.Item1} shows X7K"));
        else
            Assert.Contains("X7K", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, "\"K4P3\"")]
    [InlineData(false, "Copy(\"K4P3\")")]
    [InlineData(true, "\"K4P3\"")]
    [InlineData(true, "Copy(\"K4P3\")")]
    public void AValidInputTheSubjectRejects_IsVerified(bool transition, string input)
    {
        Write(transition, input, secret: true);

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");

        Assert.Equal(0, exit);
        Assert.Equal(["Build passed."], CliCommandHarness.DiagnosticsAndVerdict(output));
        Assert.Matches(@"│ Verified │ +7 │\n│ Total +│ +7 │", output.ReplaceLineEndings("\n"));
    }

    // The module declares its own protected constant only for a row that reads it, so an imported one is the only
    // protected value of the other rows.
    private void Write(bool transition, string input, bool secret) =>
        File.WriteAllText(
            Path.Combine(_root, "Access.trulic"),
            Common + (transition ? Transition : Function).Replace("TAG", secret ? "@Secret " : "", StringComparison.Ordinal)
                .Replace("INPUT", input, StringComparison.Ordinal)
                + (input.Contains("SigningKey", StringComparison.Ordinal) ? "\n@Secret\nconst SigningKey: String = \"X7K\"\n" : ""));
}
