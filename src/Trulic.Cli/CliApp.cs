using Spectre.Console.Cli;
using Trulic.Cli.Commands;
using Trulic.Verification;

namespace Trulic.Cli;

/// <summary>
/// The CLI's command tree, in one place so the shipped program and the tests
/// configure the SAME app. <c>Program</c> used to register every command inline
/// in a top-level statement, which put the real tree out of reach of any test:
/// <c>CliCommandHarness</c> builds a fresh single-command app, so nothing
/// exercised the registrations themselves — and a description that crashed help
/// rendering for a whole branch shipped unnoticed.
/// </summary>
public static class CliApp
{
    /// <summary>Registers every command and branch on <paramref name="config"/>.</summary>
    public static void Configure(IConfigurator config)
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
                // Spectre renders descriptions as MARKUP, so a bare `[deprecated]`
                // is parsed as a style tag and there is no style by that name:
                // `trulic compile --help` threw before rendering a single row.
                // The brackets must be escaped to reach the user as literal text.
                .WithDescription("[[deprecated]] Use 'compile verify' instead");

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
    }
}
