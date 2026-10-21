using Spectre.Console.Cli;
using Trulic.Cli.Commands;
using Trulic.Verification;

namespace Trulic.Cli;

/// <summary>
/// One command registration: the path a user types to reach it, and the
/// <see cref="ICommand"/> type that runs. Recorded by
/// <see cref="CliApp.Configure(IConfigurator, ICollection{CommandRegistration})"/>
/// so a test can compare the tree against the assembly's shipped command types
/// by TYPE rather than by count.
/// </summary>
/// <param name="Path">The command path, e.g. <c>["compile", "proof", "status"]</c>.</param>
/// <param name="CommandType">The concrete command type behind that path.</param>
public sealed record CommandRegistration(IReadOnlyList<string> Path, Type CommandType)
{
    /// <summary>The path as a user would type it, e.g. <c>compile proof status</c>.</summary>
    public string Spelling => string.Join(' ', Path);
}

/// <summary>
/// The CLI's command tree, in one place so the shipped program and the tests
/// configure the SAME app. <c>CliCommandHarness</c> builds a fresh
/// single-command app, so it exercises none of the registrations themselves;
/// a description that crashes help rendering for a whole branch only shows up
/// against this tree.
/// </summary>
public static class CliApp
{
    /// <summary>Registers every command and branch on <paramref name="config"/>.</summary>
    public static void Configure(IConfigurator config) => Configure(config, null);

    /// <summary>
    /// Registers every command and branch on <paramref name="config"/>, also
    /// appending a <see cref="CommandRegistration"/> per command to
    /// <paramref name="registrations"/> when it is non-null.
    /// <para>
    /// The record is produced by the SAME call that registers, via the local
    /// <c>AddRoot</c>/<c>AddUnder</c> helpers — the path and the command type
    /// are each written once, so the record cannot drift from the tree. A
    /// command added by calling <c>AddCommand</c> directly instead is absent
    /// from the record, and <c>HelpRenderingTests</c> fails on the resulting
    /// set difference rather than silently accepting it.
    /// </para>
    /// </summary>
    public static void Configure(IConfigurator config, ICollection<CommandRegistration>? registrations)
    {
        ArgumentNullException.ThrowIfNull(config);

        config.SetApplicationName("trulic");
        // Derived from the assembly's informational version (stamped by MinVer
        // from the release git tag), so `trulic --version` can never drift.
        config.SetApplicationVersion(TrulicVersion.Current);

        ICommandConfigurator AddRoot<TCommand>(string name)
            where TCommand : class, ICommand
        {
            registrations?.Add(new CommandRegistration([name], typeof(TCommand)));
            return config.AddCommand<TCommand>(name);
        }

        ICommandConfigurator AddUnder<TCommand>(
            IConfigurator<CommandSettings> branch, IReadOnlyList<string> branchPath, string name)
            where TCommand : class, ICommandLimiter<CommandSettings>
        {
            registrations?.Add(new CommandRegistration([.. branchPath, name], typeof(TCommand)));
            return branch.AddCommand<TCommand>(name);
        }

        // `trulic init` (#342): scaffold a buildable, toolchain-wired project —
        // host csproj + generator reference, pinned tool manifest, starter
        // trulic.json, and the CI verify gate (ADR-0016).
        AddRoot<InitCommand>("init")
            .WithDescription("Scaffold a Trulic project: csproj + source generator, tool manifest, trulic.json, CI verify gate")
            .WithExample("init")
            .WithExample("init", "my-domain", "--name", "Acme.Billing");

        const string CompileBranch = "compile";
        string[] compilePath = [CompileBranch];

        config.AddBranch(CompileBranch, compile =>
        {
            compile.SetDescription("Compile and verify .trulic source files");

            // A bare `trulic compile` builds the project in trulic.json's
            // `docs` section, docs included (#922).
            registrations?.Add(new CommandRegistration(compilePath, typeof(CompileCommand)));
            compile.SetDefaultCommand<CompileCommand>();
            compile.AddExample("compile");
            compile.AddExample("compile", "--output", "/tmp/docs-check", "--deterministic");

            AddUnder<CompileVerifyCommand>(compile, compilePath, "verify")
                .WithDescription("Run the unified verification runtime over the .trulic source tree (ADR-0002)")
                .WithExample("compile", "verify", "--input", "./domain");

            AddUnder<CompileMutateCommand>(compile, compilePath, "mutate")
                .WithDescription("Measure the verify surface's distinguishing power: derive variants of the executable logic and report which ones no oracle row separates from the original (ADR-0019)")
                .WithExample("compile", "mutate", "--input", "./domain")
                .WithExample("compile", "mutate", "--input", "./domain", "--fail-on-new", "mutation-baseline.json");

            AddUnder<CompileCheckCommand>(compile, compilePath, "check")
                .WithDescription("Parse and analyze without executing verifications")
                .WithExample("compile", "check", "--input", "./domain");

            AddUnder<CompileEmitCommand>(compile, compilePath, "emit")
                .WithDescription("Write the generated C# for a .trulic source tree to a directory (source-based codegen, ADR-0018)")
                .WithExample("compile", "emit", "--input", "./domain", "--output", "./Generated");

            AddUnder<CompileDocsCommand>(compile, compilePath, "docs")
                .WithDescription("Render living documentation (JSON + Markdown + Mermaid) from .trulic sources")
                .WithExample("compile", "docs", "--input", "./domain", "--output", "./docs-out");

            AddUnder<CompileFormatCommand>(compile, compilePath, "format")
                .WithDescription("Rewrite .trulic sources into Trulic's canonical format")
                .WithExample("compile", "format", "--input", "./domain");

            AddUnder<CompileFixCommand>(compile, compilePath, "fix")
                .WithDescription("Apply auto-applicable refactoring suggestions (if-reject -> check preconditions, #209)")
                .WithExample("compile", "fix", "--input", "./domain");

            // `compile run` was removed in v0.2; keep the slot wired to a
            // stub command that prints a friendly redirect so users running
            // the old command get a clear next step rather than an
            // unknown-command error.
            AddUnder<CompileRunCommand>(compile, compilePath, "run")
                // Spectre renders descriptions as MARKUP, so a bare `[deprecated]`
                // is parsed as a style tag and there is no style by that name:
                // `trulic compile --help` threw before rendering a single row.
                // The brackets must be escaped to reach the user as literal text.
                .WithDescription("[[deprecated]] Use 'compile verify' instead");

            // `compile proof *` (#207): proof-cache inspection and the committable
            // verification-claim sidecar. Discharge itself folds into `verify`.
            const string ProofBranch = "proof";
            string[] proofPath = [.. compilePath, ProofBranch];

            compile.AddBranch(ProofBranch, proof =>
            {
                proof.SetDescription("Inspect and export the proof/conjecture discharge cache (#207)");

                AddUnder<CompileProofStatusCommand>(proof, proofPath, "status")
                    .WithDescription("Show cached proof/conjecture state per claim (--stale for drifted entries)")
                    .WithExample("compile", "proof", "status", "--input", "./domain");

                AddUnder<CompileProofExportCacheCommand>(proof, proofPath, "export-cache")
                    .WithDescription("Write the committable proof-status.json sidecar for CI gating")
                    .WithExample("compile", "proof", "export-cache", "--input", "./domain");
            });
        });

        AddRoot<LspCommand>("lsp")
            .WithDescription("Start the Trulic language server over stdio");
    }
}
