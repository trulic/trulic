using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Spectre.Console.Cli;
using Trulic.Cli.Inspection;
using Trulic.Compiler.Config;

namespace Trulic.Cli.Commands;

public class MapOptions : CommandSettings
{
    [CommandOption("--json"), Description("Print versioned JSON")]
    public bool Json { get; init; }

    [CommandOption("--app <FILE>"), Description("Inspect a built .NET application or library")]
    public string? App { get; init; }

    [CommandOption("--assembly <FILE>"), Description("Include a domain library or helper assembly. Repeat for each file")]
    public string[] Assemblies { get; init; } = [];

    [CommandOption("--entry <METHOD>"), Description("Add a production entry point by Type.Method in the application. Repeat for each method")]
    public string[] Entries { get; init; } = [];

    [CommandOption("--test <FILE>"), Description("Inspect a test assembly separately. Repeat for each file")]
    public string[] Tests { get; init; } = [];

    [CommandOption("--test-entry <METHOD>"), Description("Add a test entry point by Type.Method. Repeat for each method")]
    public string[] TestEntries { get; init; } = [];
}

public sealed class MapCommand : Command<MapOptions>
{
    protected override int Execute(CommandContext context, MapOptions settings, CancellationToken cancellationToken) =>
        InspectionCommand.Run(settings, cancellationToken);
}

internal static class InspectionCommand
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
    };

    internal static int Run(MapOptions options, CancellationToken token)
    {
        try
        {
            if (options.App is null && (options.Assemblies.Length + options.Entries.Length + options.Tests.Length > 0))
                throw new InvalidDataException("Select the application with --app.");
            if (options.Tests.Length == 0 && options.TestEntries.Length > 0)
                throw new InvalidDataException("Select a test assembly with --test.");
            var root = TrulicRoot.Find(CommandInput.StartDirectory) ?? throw new InvalidDataException("No trulic.json found.");
            var map = SourceMap.Read(root, token);
            using var calls = new HostCalls();
            var host = options.App is null ? null : calls.Inspect(options, map.Declarations, token);
            if (options.Json)
                Console.WriteLine(JsonSerializer.Serialize(new { version = 1, host, map.Declarations }, Options));
            else
            {
                if (host is not null) WriteScope(host);
                foreach (var item in map.Declarations)
                {
                    Console.WriteLine(item.Signature);
                    if (item.Paths is { } paths)
                    {
                        Console.WriteLine($"  Rule {item.Target.Selector}  {item.Revision.SourceDigest}");
                        Console.WriteLine($"  Verification examples in source — {item.VerificationExamples}");
                        WritePath("Production", paths.Production);
                        if (paths.Tests is { } tests) WritePath("Tests", tests);
                    }
                }
            }
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or BadImageFormatException
            or ArgumentException or NotSupportedException or IndexOutOfRangeException or OverflowException)
        {
            var error = ex is InvalidDataException ? ex.Message : "Cannot read the project or a selected managed assembly.";
            Console.WriteLine(options.Json ? JsonSerializer.Serialize(new { version = 1, error }, Options) : $"Error: {error}");
            return 1;
        }
    }

    private static void WriteScope(HostScope host)
    {
        Console.WriteLine(HostScope.Limit);
        Console.WriteLine($"Application {host.ApplicationRevision}");
        Write("Production", host.Production);
        if (host.Tests is { } tests) Write("Tests", tests);

        static void Write(string label, SearchScope scope)
        {
            Console.WriteLine(label);
            foreach (var file in scope.Assemblies) Console.WriteLine($"  {file.Name}  {file.Sha256}");
            foreach (var root in scope.Roots) Console.WriteLine($"  Entry {root}");
            foreach (var reason in scope.Unknown) Console.WriteLine($"  Unknown — {reason}");
        }
    }

    private static void WritePath(string label, CallPath path)
    {
        Console.WriteLine($"  {label} — " + (path.Call is { } call ? string.Join(" → ", call) :
            path.Status == "unknown" ? "unknown" : "no call path found"));
        if (path.Reason is { } reason) Console.WriteLine($"    {reason}");
        if (path.Check is { } check) Console.WriteLine($"  {label} check — {string.Join(" → ", check)}");
    }
}
