using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Cli.Commands;
using Trulic.Cli.Output;
using Trulic.Verification;

// Spectre (≥ 0.55) disables color/ANSI itself when stdout is redirected, but
// can't detect a terminal width there and collapses tables and help grids to
// the overflow ellipsis (#325). Pin a wide profile before the app parses args
// so help text and parse errors render in full too.
CliOutput.ConfigureRedirectedWidth(AnsiConsole.Console, System.Console.IsOutputRedirected);

var app = new CommandApp();

app.Configure(config =>
{
    config.SetApplicationName("trulic");
    // Derived from the assembly's informational version (stamped by MinVer
    // from the release git tag), so `trulic --version` can never drift.
    config.SetApplicationVersion(TrulicVersion.Current);

    // `trulic init` (#342): scaffold a buildable, toolchain-wired project —
    // host csproj + generator reference, pinned tool manifest, starter
    // trulic.json, and the CI verify gate (ADR-0016).
    config.AddCommand<InitCommand>("init")
        .WithDescription("Scaffold a Trulic project: csproj + source generator, tool manifest, trulic.json, CI verify gate")
        .WithExample("init")
        .WithExample("init", "my-domain", "--name", "Acme.Billing");

    config.AddBranch("compile", compile =>
    {
        compile.SetDescription("Compile and verify .trulic source files");

        compile.AddCommand<CompileVerifyCommand>("verify")
            .WithDescription("Run the unified verification runtime over the .trulic source tree (ADR-0002)")
            .WithExample("compile", "verify", "--input", "./domain");

        compile.AddCommand<CompileMutateCommand>("mutate")
            .WithDescription("Measure the verify surface's distinguishing power: derive variants of the executable logic and report which ones no oracle row separates from the original (ADR-0019)")
            .WithExample("compile", "mutate", "--input", "./domain")
            .WithExample("compile", "mutate", "--input", "./domain", "--fail-on-new", "mutation-baseline.json");

        compile.AddCommand<CompileCheckCommand>("check")
            .WithDescription("Parse and analyze without executing verifications")
            .WithExample("compile", "check", "--input", "./domain");

        compile.AddCommand<CompileEmitCommand>("emit")
            .WithDescription("Write the generated C# for a .trulic source tree to a directory (source-based codegen, ADR-0018)")
            .WithExample("compile", "emit", "--input", "./domain", "--output", "./Generated");

        compile.AddCommand<CompileDocsCommand>("docs")
            .WithDescription("Render living documentation (JSON + Markdown + Mermaid) from .trulic sources")
            .WithExample("compile", "docs", "--input", "./domain", "--output", "./docs-out");

        compile.AddCommand<CompileFormatCommand>("format")
            .WithDescription("Rewrite .trulic sources into Trulic's canonical format")
            .WithExample("compile", "format", "--input", "./domain");

        compile.AddCommand<CompileFixCommand>("fix")
            .WithDescription("Apply auto-applicable refactoring suggestions (if-reject -> check preconditions, #209)")
            .WithExample("compile", "fix", "--input", "./domain");

        // `compile run` was removed in v0.2; keep the slot wired to a
        // stub command that prints a friendly redirect so users running
        // the old command get a clear next step rather than an
        // unknown-command error.
        compile.AddCommand<CompileRunCommand>("run")
            .WithDescription("[deprecated] Use 'compile verify' instead");

        // `compile proof *` (#207): proof-cache inspection and the committable
        // verification-claim sidecar. Discharge itself folds into `verify`.
        compile.AddBranch("proof", proof =>
        {
            proof.SetDescription("Inspect and export the proof/conjecture discharge cache (#207)");

            proof.AddCommand<CompileProofStatusCommand>("status")
                .WithDescription("Show cached proof/conjecture state per claim (--stale for drifted entries)")
                .WithExample("compile", "proof", "status", "--input", "./domain");

            proof.AddCommand<CompileProofExportCacheCommand>("export-cache")
                .WithDescription("Write the committable proof-status.json sidecar for CI gating")
                .WithExample("compile", "proof", "export-cache", "--input", "./domain");
        });
    });

    config.AddCommand<LspCommand>("lsp")
        .WithDescription("Start the Trulic language server over stdio");
});

return await app.RunAsync(args).ConfigureAwait(false);
