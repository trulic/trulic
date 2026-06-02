using System.Reflection;
using Spectre.Console.Cli;
using Trulic.Cli.Commands;

var app = new CommandApp();

// The displayed version comes from <Version> in src/Directory.Build.props
// (overridden from the git tag by the release workflow), so `trulic --version`
// can never drift from the packaged version. The "+<commit>" informational
// suffix, when present, is stripped.
var informationalVersion = typeof(Program).Assembly
    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
var applicationVersion = informationalVersion?.Split('+')[0] ?? "0.0.0";

app.Configure(config =>
{
    config.SetApplicationName("trulic");
    config.SetApplicationVersion(applicationVersion);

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
