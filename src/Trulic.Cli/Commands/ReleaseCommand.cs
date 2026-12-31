using System.ComponentModel;
using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Cli.Build;
using Trulic.Cli.Output;
using Trulic.Cli.Packages;
using Trulic.Cli.ReleasePolicy;
using Trulic.Compiler.Config;
using Trulic.Compiler.Docs;
using Trulic.Verification;

namespace Trulic.Cli.Commands;

public sealed class ReleaseCommand : Command<ReleaseCommand.Settings>
{
    private const int ShownFailures = 10;

    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<PACKAGE>")]
        [Description("The .nupkg file that `dotnet pack` wrote")]
        public required string Package { get; init; }

        [CommandOption("--docs <FOLDER>")]
        [Description("The docs folder of the same build (default docs/generated of the project)")]
        public string? Docs { get; init; }

        [CommandOption("--check")]
        [Description("Compare the package and the docs with the release record beside the package, and write nothing")]
        public bool Check { get; init; }
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var packagePath = Path.GetFullPath(settings.Package, CommandInput.StartDirectory);
        var recordPath = ReleaseRecord.PathFor(packagePath);
        var docsFolder = settings.Docs is { } stated ? Path.GetFullPath(stated, CommandInput.StartDirectory)
            : TrulicRoot.Find(CommandInput.StartDirectory) is { } root ? Path.Combine(root.Directory, DocsOutput.DefaultOutput) : null;
        if (docsFolder is null)
            return Refuse("no trulic.json here or in a parent folder. Name the docs folder with --docs.");

        var package = Read(settings.Package, () => PackageFile.Read(packagePath));
        if (package is null) return 1;
        if (settings.Check)
            return Check(settings, package, docsFolder, recordPath);

        // A record of an earlier package with this name must not stay beside this one.
        if (File.Exists(recordPath)) File.Delete(recordPath);
        var docsPath = Path.Combine(docsFolder, ReleaseDocs.FileName);
        if (Read(docsPath, () => ReleaseDocs.Read(docsFolder)) is not { } docs) return 1;
        if (package.Libraries.Count == 0)
        {
            return Refuse($"{settings.Package} holds no library that names its rules. Set the package reference of Trulic.SourceGenerator to {TrulicVersion.Current}, "
                + "and pack a domain library in the Release configuration. A project with \"layout\": \"in-host\" gets no release record.");
        }

        var changed = ReleaseDocs.FirstChanged(docsFolder, docs.Files);
        var libraries = new List<ReleaseLibrary>();
        foreach (var library in package.Libraries)
        {
            var project = docs.Projects.FirstOrDefault(project => project.SourceDigest == library.Stamp.SourceDigest);
            var verdict = ReleasePolicyFunctions.VerdictOf(
                new Evidence(docs.Passed, docs.HasEvidence, changed is null),
                new Shared(
                    Toolchain: library.Stamp.Toolchain == TrulicVersion.Current && docs.Toolchain == TrulicVersion.Current,
                    Sources: project is not null,
                    Settings: project is not null && EffectiveSetting.DigestOf(project.Settings) == library.Stamp.SettingsDigest,
                    Implementation: project?.ImplDigest == library.Stamp.ImplDigest));
            if (verdict is not Verdict.Accepted)
                return Refuse(Reason(verdict, library, project, docs, docsFolder, changed));
            libraries.Add(new ReleaseLibrary(library.Path, library.Sha256, project!.SourceDigest,
                [.. project.Settings.Select(setting => new ReleaseSetting(setting.Name, setting.Value))], project.ImplDigest, project.Folder, library.Documentation));
        }

        var record = new ReleaseRecord(
            ReleaseRecord.CurrentVersion,
            new ReleasePackage(Path.GetFileName(packagePath), package.Id, package.Version, package.Sha256, package.ContentSha256, package.Dependencies),
            libraries,
            new ReleaseTools(TrulicVersion.Current, typeof(Microsoft.Z3.Context).Assembly.GetName().Version!.ToString()),
            new ReleaseChecks("passed", "not tested by Trulic"),
            docs.Files);
        File.WriteAllText(recordPath, record.ToJson());
        AnsiConsole.MarkupLine($"[green]{Markup.Escape(package.Id)} {Markup.Escape(package.Version)}[/] holds the rules that {Markup.Escape(Shown(docsFolder))} gives evidence for.");
        AnsiConsole.MarkupLine($"Release record written to [blue]{Markup.Escape(Shown(recordPath))}[/].");
        if (package.Dependencies.Any(dependency => dependency.Id.Equals("Trulic.SourceGenerator", StringComparison.OrdinalIgnoreCase)))
        {
            AnsiConsole.MarkupLine("[yellow]Note:[/] each application that installs the package also installs Trulic.SourceGenerator. "
                + "To ship the runtime alone, set PrivateAssets=\"all\" on that package reference and add one to Trulic.Runtime.");
        }
        AnsiConsole.MarkupLine("The checks ran on the verification build. Test this package in a host before you publish it.");
        return 0;
    }

    private static int Check(Settings settings, PackageFile package, string docsFolder, string recordPath)
    {
        if (Read(recordPath, () => ReleaseRecord.Read(recordPath)) is not { } record) return 1;
        if (package.ContentSha256 != record.Package.ContentSha256)
            return Refuse($"{settings.Package} is not the package in its release record, which names {record.Package.Id} {record.Package.Version}.");
        if (ReleaseDocs.FirstChanged(docsFolder, record.Docs) is { } changed)
            return Refuse(Changed(docsFolder, changed, "the release record names"));
        AnsiConsole.MarkupLine($"[green]{Markup.Escape(package.Id)} {Markup.Escape(package.Version)}[/] and {Markup.Escape(Shown(docsFolder))} match their release record.");
        return 0;
    }

    private static string Reason(Verdict verdict, PackagedLibrary library, DocumentedProject? project, ReleaseDocs docs, string docsFolder, (string Path, FileChange Change)? changed)
    {
        const string again = "Run `trulic compile` and `dotnet pack -c Release` on the same files.";
        return verdict switch
        {
            Verdict.FailedBuild => $"the build that wrote {Shown(docsFolder)} failed.\n"
                + string.Concat(docs.Failures.Take(ShownFailures).Select(failure => $"  {failure}\n"))
                + (docs.Failures.Count > ShownFailures ? $"  {docs.Failures.Count - ShownFailures} more in {Shown(docsFolder)}\n" : "")
                + "Correct the build, then run `trulic compile` and `dotnet pack -c Release` again.",
            Verdict.NoEvidence => (docs.EvidenceRevision is null ? $"{Shown(docsFolder)} holds no evidence, because the build that wrote it ran no claims."
                : $"the evidence in {Shown(docsFolder)} belongs to another source revision.") + " Run `trulic compile`.",
            Verdict.ChangedDocs => Changed(docsFolder, changed!.Value, "`trulic compile` wrote") + " Run `trulic compile`.",
            Verdict.OtherToolchain => docs.Toolchain != TrulicVersion.Current
                ? $"Trulic {docs.Toolchain} wrote {Shown(docsFolder)}, and this is Trulic {TrulicVersion.Current}. Run `trulic compile` and `dotnet pack -c Release` with one version."
                : $"Trulic {library.Stamp.Toolchain} generated {library.Path}, and this is Trulic {TrulicVersion.Current}. Use one version for the package reference of Trulic.SourceGenerator and for this tool.",
            Verdict.OtherSources => $"{library.Path} was built from other .trulic files than {Shown(docsFolder)}. {again}",
            Verdict.OtherSettings => $"{library.Path} was built with other settings than {Shown(docsFolder)}, "
                + (project!.Settings.Count == 0 ? "which used the default settings" : $"which used {string.Join(", ", project.Settings.Select(setting => $"{setting.Name} = {setting.Value}"))}")
                + $". {again} An option of `trulic compile`, such as --no-explore or --no-discover, also changes a setting.",
            Verdict.OtherImplementation => $"{library.Path} holds or uses other C# code behind an `impl` clause than the build of {Shown(docsFolder)}. {again}",
            _ => throw new ArgumentOutOfRangeException(nameof(verdict), verdict, null),
        };
    }

    private static string Changed(string docsFolder, (string Path, FileChange Change) file, string origin) => Shown(Path.Combine(docsFolder, file.Path)) + file.Change switch
    {
        FileChange.Missing => " is missing.",
        FileChange.Added => $" is not one of the files that {origin}.",
        _ => $" is not the file that {origin}.",
    };

    private static string Shown(string path) => Path.GetRelativePath(CommandInput.StartDirectory, path).Replace('\\', '/');

    private static int Refuse(string reason)
    {
        AnsiConsole.Markup("[red]Error:[/] ");
        CliOutput.WriteUnwrapped(AnsiConsole.Console, reason);
        return 1;
    }

    private static T? Read<T>(string shown, Func<T> read) where T : class
    {
        try
        {
            return read();
        }
        catch (UnusableReleaseException e)
        {
            Refuse($"{Shown(Path.GetFullPath(shown, CommandInput.StartDirectory))}: {e.Message}");
            return null;
        }
    }
}
