using Spectre.Console.Cli;
using Trulic.Cli.Commands;
using Trulic.Cli.Output;
using Trulic.Verification;

// Configure plain/rich output before the command app parses args, so help
// text and argument-parse errors — which render before (and bypass) the
// per-command interceptor — also stay readable when stdout is redirected or
// NO_COLOR is set (#325). The interceptor refines this per command for an
// explicit --plain flag.
CliOutput.Configure(CliOutput.IsPlain(plainFlag: false));

var app = new CommandApp();

app.Configure(config =>
{
    config.SetApplicationName("trulic");
    // Fall back to plain text when stdout is not a TTY (pipe, redirect, CI
    // log) or NO_COLOR is set, so diagnostics stay readable (#325). An
    // explicit --plain forces it on any command that exposes the flag.
    config.SetInterceptor(new OutputModeInterceptor());
    // Derived from the assembly's informational version (stamped by MinVer
    // from the release git tag), so `trulic --version` can never drift.
    config.SetApplicationVersion(TrulicVersion.Current);

    config.AddBranch("compile", compile =>
    {
        compile.SetDescription("Compile and verify .trulic source files");

        compile.AddCommand<CompileVerifyCommand>("verify")
            .WithDescription("Run the unified verification runtime over the .trulic source tree (ADR-0002)")
            .WithExample("compile", "verify", "--input", "./domain");

        compile.AddCommand<CompileCheckCommand>("check")
            .WithDescription("Parse and analyze without executing verifications")
            .WithExample("compile", "check", "--input", "./domain");

        compile.AddCommand<CompileDocsCommand>("docs")
            .WithDescription("Render living documentation (JSON + Markdown + Mermaid) from .trulic sources")
            .WithExample("compile", "docs", "--input", "./domain", "--output", "./docs-out");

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

    config.AddCommand<InitCommand>("init")
        .WithDescription("Initialize a new Trulic project in the current directory")
        .WithExample("init", "--name", "MyDomain");

    config.AddCommand<LspCommand>("lsp")
        .WithDescription("Start the Trulic language server over stdio");
});

return await app.RunAsync(args).ConfigureAwait(false);
