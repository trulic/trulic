using System.ComponentModel;
using System.Globalization;
using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Cli.Session;

namespace Trulic.Cli.Commands;

public sealed class SessionStatusCommand : AsyncCommand<SessionStatusCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
    }

    protected override async Task<int> ExecuteAsync(
        CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var endpoint = SessionEndpoint.ResolveCurrent();
        var status = await CheckSessionClient.TryQueryStatusAsync(
            endpoint, CommandInput.StartDirectory, cancellationToken).ConfigureAwait(false);

        if (SessionEndpoint.IsSessionDisabledByEnvironment())
            AnsiConsole.MarkupLine("[yellow]Note:[/] TRULIC_NO_SESSION is set in this environment; 'trulic check' runs directly in-process.");

        if (status is null)
        {
            AnsiConsole.MarkupLine("Verification session: [dim]not running[/].");
            return 0;
        }

        var uptime = DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeMilliseconds(status.StartedAtUnixMs);
        var wsMb = status.WorkingSetBytes / (1024.0 * 1024.0);
        var heapMb = status.GcHeapBytes / (1024.0 * 1024.0);
        AnsiConsole.MarkupLine($"Verification session: [green]running[/] (pid {status.Pid}, toolchain {Markup.Escape(status.ToolchainVersion)})");
        AnsiConsole.WriteLine(
            $"  Uptime: {FormatDuration(uptime)} | Idle timeout: {status.IdleTimeoutSeconds}s | Active requests: {status.ActiveRequests}");
        AnsiConsole.WriteLine(
            string.Create(CultureInfo.InvariantCulture, $"  Memory: {wsMb:F1} MB working set ({heapMb:F1} MB managed heap)"));
        if (status.Projects.Count == 0)
        {
            AnsiConsole.WriteLine("  Loaded projects: none");
        }
        else
        {
            AnsiConsole.WriteLine($"  Loaded projects ({status.Projects.Count}):");
            foreach (var p in status.Projects)
            {
                var currentTag = p.IsCurrent ? " (current)" : "";
                AnsiConsole.WriteLine(
                    $"    {p.RootDirectory}{currentTag} ({p.CachedEntryCount} cached example(s), {p.CachedFileCount} parsed file(s))");
            }
        }
        return 0;
    }

    private static string FormatDuration(TimeSpan elapsed)
    {
        if (elapsed.TotalSeconds < 60)
            return $"{Math.Max(0, (int)elapsed.TotalSeconds)}s";
        if (elapsed.TotalMinutes < 60)
            return $"{(int)elapsed.TotalMinutes}m {elapsed.Seconds}s";
        return $"{(int)elapsed.TotalHours}h {elapsed.Minutes}m";
    }
}

public sealed class SessionStopCommand : AsyncCommand<SessionStopCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--all")]
        [Description("Stop the background session process for all projects, not only the current root")]
        public bool All { get; init; }
    }

    protected override async Task<int> ExecuteAsync(
        CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var endpoint = SessionEndpoint.ResolveCurrent();
        var stop = await CheckSessionClient.TryStopAsync(
            endpoint, CommandInput.StartDirectory, settings.All, cancellationToken).ConfigureAwait(false);

        if (stop is null)
        {
            AnsiConsole.MarkupLine("Verification session is not running.");
            return 0;
        }

        AnsiConsole.WriteLine(stop.Message);
        return 0;
    }
}
