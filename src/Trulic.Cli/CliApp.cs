using Spectre.Console.Cli;
using Spectre.Console.Cli.Help;
using Spectre.Console.Rendering;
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
/// <param name="Path">The command path, e.g. <c>["compile", "fix"]</c>.</param>
/// <param name="CommandType">The concrete command type behind that path.</param>
public sealed record CommandRegistration(IReadOnlyList<string> Path, Type CommandType)
{
    /// <summary>The path as a user would type it, e.g. <c>compile fix</c>.</summary>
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
    internal static string[] PrepareArguments(string[] arguments) => Arguments(arguments);

    private const string CompileBranch = "compile";
    private const string CompileFix = "fix";

    /// <summary>
    /// Spectre's internal name for a branch's default command. Spectre 0.55 finds
    /// <c>compile</c>'s default by inserting this name into the arguments, and
    /// misplaces it after a repeated option: <c>compile --report a --report b</c>
    /// fails with <c>Unknown command 'a'</c>. <c>CompileArgumentsTests</c> fails
    /// if Spectre renames it.
    /// </summary>
    private const string SpectreDefaultCommand = "__default_command";

    private static readonly string[] HelpOptions = ["-h", "--help", "-?"];

    /// <summary>
    /// The command line Spectre parses: a build (<c>compile</c> without
    /// <c>fix</c>) names <c>compile</c>'s default command explicitly, so Spectre
    /// never inserts it itself. A help request stays unchanged, so it renders
    /// the branch page.
    /// </summary>
    public static string[] Arguments(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        var isBuild = args.Count > 0 && args[0] == CompileBranch
            && (args.Count == 1 || (args[1] != CompileFix && args[1] != SpectreDefaultCommand))
            && !args.Any(HelpOptions.Contains);
        return isBuild ? [CompileBranch, SpectreDefaultCommand, .. args.Skip(1)] : [.. args];
    }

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
        config.SetHelpProvider(new BranchDefaultHelpProvider(config.Settings));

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

        // `trulic init` (#342): scaffold a buildable, toolchain-wired project.
        AddRoot<InitCommand>("init")
            .WithDescription("Scaffold a Trulic project: csproj + source generator, tool manifest, trulic.json, starter module")
            .WithExample("init")
            .WithExample("init", "my-domain", "--name", "Acme.Billing");

        string[] compilePath = [CompileBranch];

        config.AddBranch(CompileBranch, compile =>
        {
            compile.SetDescription("Build the system the root trulic.json holds: verify every claim and render its docs");

            // A bare `trulic compile` is the build (#922).
            registrations?.Add(new CommandRegistration(compilePath, typeof(CompileCommand)));
            compile.SetDefaultCommand<CompileCommand>();
            compile.AddExample("compile");
            compile.AddExample("compile", "--report", "junit=results.xml", "--report", "cobertura=coverage.xml");

            AddUnder<CompileFixCommand>(compile, compilePath, CompileFix)
                .WithDescription("Apply the automatic fixes and reprint every source in the canonical format")
                .WithExample("compile", "fix")
                .WithExample("compile", "fix", "--check");
        });

        AddRoot<LspCommand>("lsp")
            .WithDescription("Start the Trulic language server over stdio");
    }
}

/// <summary>
/// Help that lists a branch's default-command options on the branch's own
/// page. <c>trulic compile</c> is both the build and the branch that holds
/// <c>fix</c>, and Spectre otherwise lists the branch's empty settings there,
/// which would hide every option the build takes.
/// </summary>
internal sealed class BranchDefaultHelpProvider(ICommandAppSettings settings) : HelpProvider(settings)
{
    public override IEnumerable<IRenderable> GetOptions(ICommandModel model, ICommandInfo? command) =>
        base.GetOptions(model, command is { IsBranch: true, DefaultCommand: { } build } ? build : command);
}
