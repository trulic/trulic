using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Cli.Build;
using Trulic.Cli.CommandPolicy;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Verification;
using Trulic.Verification.ExplorationPolicy;
using Trulic.Verification.Smt;

namespace Trulic.Cli.Commands;

public sealed class CompileReplayCommand : Command<CompileReplayCommand.Settings>
{
    public sealed class Settings : DiagnosticSettings
    {
        [CommandArgument(0, "<FILE>")]
        [Description("The local case file from an exploration failure")]
        public required string FileName { get; init; }
    }

    private const int MaximumBytes = 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new()
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    internal static string? Save(TrulicRoot project, ReplayRecord record)
    {
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(record, Options);
            if (bytes.Length > MaximumBytes)
            {
                AnsiConsole.WriteLine("Replay unavailable. The case exceeds 1 MiB.");
                return null;
            }
            var directory = Directory.CreateDirectory(Path.Combine(project.Directory, ".trulic", "replays"));
            var path = Path.Combine(directory.FullName, ReplayRecord.Digest(record) + ".json");
            var temporary = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllBytes(temporary, bytes);
                File.Move(temporary, path, overwrite: true);
            }
            finally
            {
                File.Delete(temporary);
            }
            var file = Path.GetRelativePath(CommandInput.StartDirectory, path);
            AnsiConsole.WriteLine($"Replay with trulic compile replay \"{file}\"");
            return file;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            AnsiConsole.WriteLine("Replay unavailable. The build could not save the case.");
            return null;
        }
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        using var output = settings.Begin("compile replay");
        var exit = Run(settings, cancellationToken);
        return output?.Write(exit) ?? exit;
    }

    private static int Run(Settings settings, CancellationToken cancellationToken)
    {
        if (CommandInput.FindSystem(out var noRoot) is not { } system) return noRoot;
        try
        {
            var path = Path.GetFullPath(settings.FileName, CommandInput.StartDirectory);
            using var stream = File.OpenRead(path);
            if (stream.Length > MaximumBytes || JsonSerializer.Deserialize<ReplayRecord>(stream, Options) is not { } saved)
                return Report(settings.Output, new(Reproduction.Incomplete));

            // A workspace can have several members with the same module. A copied case has no owner path.
            var project = !system.IsWorkspace ? system
                : system.Members.FirstOrDefault(m => ProjectFolders.SamePath(
                    Path.Combine(m.Directory, ".trulic", "replays"), Path.GetDirectoryName(path)!))
                    ?? ExplorationOutput.Owner(system.Members, saved.Target, cancellationToken);
            if (project is null) return Report(settings.Output, new(Reproduction.Stale));
            if (project.HasErrors || system.HasErrors) return Report(settings.Output, new(Reproduction.Incomplete));
            var projects = ProjectBoundaries.For(project);
            var sources = project.Sources.Concat(projects?.ReferenceFiles ?? []).Select(file =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return ParsedSource.Parse(file, File.ReadAllText(file));
            }).ToArray();
            var run = VerifyRunner.RunParsed(sources, null, project.Config, project.Directory, null, cancellationToken,
                execute: false, projects, project.ClaimedSubdirectories);
            var result = ProjectExploration.Replay(run, saved, cancellationToken);
            return Report(settings.Output, result, saved);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            AnsiConsole.WriteLine("Replay cancelled.");
            return CompileCommand.CancelledExitCode;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException
            or ArgumentException or ArithmeticException)
        {
            return Report(settings.Output, new(Reproduction.Incomplete));
        }
    }

    private static int Report(CompactReport? output, ReplayedCase result, ReplayRecord? saved = null)
    {
        var status = CommandPolicyFunctions.Replay(result.Status);
        var label = ReplayOutcomeBoundary.Format(status);
        if (status == ReplayOutcome.Reproduced && saved is not null && result.Best is { } best)
        {
            output?.Replayed(label, saved.Target);
            AnsiConsole.WriteLine($"Replay confirmed {saved.Target}, {saved.Observation.Failure}, case {saved.Case}.");
            AnsiConsole.WriteLine("Original input: " + ReplayValue.Display(ReplayValue.Unpack(saved.Input)));
            AnsiConsole.WriteLine($"Best input after {result.Attempts} attempts: " + ReplayValue.Display(best.Values));
            return 0;
        }
        output?.Replayed(label, null);
        AnsiConsole.WriteLine(status switch
        {
            ReplayOutcome.Stale => "Replay stale. The project or toolchain has changed.",
            ReplayOutcome.Irreproducible => "Replay irreproducible. The original failure did not recur.",
            _ => "Replay incomplete. The case could not be checked.",
        });
        return 1;
    }
}
