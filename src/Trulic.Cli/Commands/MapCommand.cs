using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Spectre.Console.Cli;
using Trulic.Cli.CommandPolicy;
using Trulic.Cli.Inspection;
using Trulic.Compiler.Config;
using Trulic.Compiler.Docs;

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

    [CommandOption("--host-report <FILE>"), Description("Compare an explicit host test report with the selected application and rules. Repeat for each file")]
    public string[] HostReports { get; init; } = [];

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
            var missing = CommandPolicyFunctions.Inspect(options.App is not null, options.Assemblies.Length > 0,
                options.Entries.Length > 0, options.HostReports.Length > 0, options.Tests.Length > 0, options.TestEntries.Length > 0);
            if (missing == Missing.Application)
                throw new InvalidDataException("Select the application with --app.");
            if (missing == Missing.Tests)
                throw new InvalidDataException("Select a test assembly with --test.");
            var root = TrulicRoot.Find(CommandInput.StartDirectory) ?? throw new InvalidDataException("No trulic.json found.");
            var map = SourceMap.Read(root, options is ShowOptions || options.HostReports.Length > 0, token);
            using var calls = new HostCalls();
            var host = options.App is null ? null : calls.Inspect(options, map.Declarations, token);
            var selected = options is ShowOptions single ? map.Select(single.Target) : null;
            if (host is not null)
                host = host with { Observations = HostObservations.Read(options.HostReports, host, calls, map, root, selected?.Target) };
            if (options is ShowOptions show)
            {
                var view = RuleView.Read(root, map, selected!, show, host);
                if (options.Json) Console.WriteLine(JsonSerializer.Serialize(view, Options));
                else WriteView(view, show);
            }
            else if (options.Json)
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

    private static void WriteView(RuleView view, ShowOptions options)
    {
        static void Checks(Check[] checks)
        {
            foreach (var check in checks) Console.WriteLine($"    check {check.Condition} rejects {check.Rejects}");
        }

        var contract = view.Contract;
        Console.WriteLine(contract.Signature);
        if (contract.Description is not null) Console.WriteLine(contract.Description);
        foreach (var member in contract.Members) Console.WriteLine($"  {member}");
        Checks(contract.Checks);
        foreach (var line in contract.Body) Console.WriteLine($"  {line}");
        foreach (var fact in contract.Facts)
        {
            Console.WriteLine($"  handles {fact.Name}  {fact.Arrow}");
            Checks(fact.Checks);
        }
        foreach (var route in contract.Routes)
        {
            Console.WriteLine($"  {route.From} => {route.To}" + (route.When is null ? "" : $" when {route.When}"));
            Checks(route.Checks);
            foreach (var emission in route.Emits) Console.WriteLine($"    emits {emission}");
        }
        foreach (var other in contract.Otherwise) Console.WriteLine($"  {other}");
        Console.WriteLine($"Guide — {view.Guide.State} {view.Guide.Reason ?? view.Guide.Link}".TrimEnd());
        if (view.Host is { } host) WriteScope(host);
        if (view.Callers is { } callers)
        {
            Console.WriteLine("Trulic callers — " + (callers.Length == 0 ? "none found" : string.Join(", ", callers.Select(t => t.Selector))));
            if (view.Paths is { } paths)
            {
                WritePath("Production", paths.Production);
                if (paths.Tests is { } tests) WritePath("Tests", tests);
            }
        }
        if (view.Examples is { } examples)
        {
            static string Protected(int count, ResultCount[]? results) => $"{count} protected" +
                (results is not { Length: > 0 } ? "" : " · " + string.Join(" · ", results.Select(r => $"{r.Count} {r.Result}")));
            Console.WriteLine("Authored examples — " + (view.ProtectedExamples is { } count
                ? Protected(count, view.ProtectedResults?.Examples) : examples.Length));
            if (view.ProtectedClaims is > 0)
                Console.WriteLine("Claims — " + Protected(view.ProtectedClaims.Value, view.ProtectedResults?.Claims));
            foreach (var example in examples)
                Console.WriteLine($"  {example.Name} ({example.Row})  {example.Input} {example.Expected}" +
                    (example.Result is null ? "" : $" — {example.Result}"));
        }
        foreach (var claim in view.Claims ?? [])
        {
            Console.WriteLine($"Claim — {claim.Name}  {claim.Scope}" + (claim.Result is null ? "" : $" — {claim.Result}"));
            foreach (var assertion in claim.Assertions)
            {
                Console.WriteLine($"  {assertion.Text}");
                foreach (var call in assertion.ExcludesRejectionsFrom)
                    Console.WriteLine($"    Excludes inputs that {call} rejects.");
            }
        }
        if (view.Obligations is { } obligations)
        {
            if (obligations.Authored is { } authored)
                Console.WriteLine("Obligations — " + (authored.IsMet ? "examples cover the required cases" : authored.Summary));
            foreach (var route in obligations.Required) Console.WriteLine($"Requires evidence — {route}");
            foreach (var missing in obligations.Missing ?? []) Console.WriteLine($"Missing evidence — {missing}");
            Console.WriteLine("Coverage — " + (obligations.Coverage?.Summary ?? "unavailable"));
        }
        if ((options.Mutation || options.Review) && view.Target.Kind != "module") Console.WriteLine("Mutation — " + DocMutationCounts.Describe(view.Mutation));
        if (view.Reach is { } reach)
        {
            Console.WriteLine("States — " + DocReach.Plain(reach.Summary()));
            foreach (var state in reach.States) Console.WriteLine($"  {state.State} — {DocReach.Plain(state.Phrase())}");
        }
        foreach (var decision in view.Decisions ?? [])
        {
            Console.WriteLine($"Decision {decision.Id} ({decision.Status}) — {decision.Question}");
            if (decision.Answer is not null) Console.WriteLine($"  Answer — {decision.Answer}");
            if (decision.Review is not null) Console.WriteLine($"  Review — {decision.Review} {string.Join(" ", decision.Reasons)}".TrimEnd());
            if (decision.MissingExpectation == true) Console.WriteLine("  No linked expectation.");
            foreach (var lost in decision.LostApprovals) Console.WriteLine($"  Approval lost — {lost.Reason} {lost.Text}".TrimEnd());
            foreach (var example in decision.Expectations)
            {
                Console.WriteLine($"  Expectation — {example.Text ?? "withheld"} ({example.Approval})");
                if (example.ApprovedText is not null) Console.WriteLine($"  Approved — {example.ApprovedText}");
                Console.WriteLine($"  Observation — {example.Execution} {example.Observed}");
            }
        }
        foreach (var question in view.Questions ?? [])
        {
            Console.WriteLine($"Generated question — {question.QuestionText}");
            Console.WriteLine($"  Replay — {question.Input} → {question.Execution} {question.Observed}");
            if (question.Link is not null) Console.WriteLine($"  {question.Link}");
        }
    }

    private static void WriteScope(HostScope host)
    {
        Console.WriteLine(HostScope.Limit);
        Console.WriteLine($"Application {host.ApplicationRevision}");
        Write("Production", host.Production);
        if (host.Tests is { } tests) Write("Tests", tests);
        if (host.Observations is { } observations) WriteObservations(observations);

        static void Write(string label, SearchScope scope)
        {
            Console.WriteLine(label);
            foreach (var file in scope.Assemblies) Console.WriteLine($"  {file.Name}  {file.Sha256}");
            foreach (var root in scope.Roots) Console.WriteLine($"  Entry {root}");
            foreach (var reason in scope.Unknown) Console.WriteLine($"  Unknown — {reason}");
        }
    }

    private static void WriteObservations(HostObservations observations)
    {
        static string Phrase(string status) => status switch
        {
            "noVerdict" => "no verdict",
            "notRun" => "not run",
            "staleApplication" => "application revision differs",
            "staleRule" => "rule revision differs",
            _ => status,
        };

        Console.WriteLine(observations.Scope);
        foreach (var report in observations.Reports)
        {
            Console.WriteLine($"Host test{(report.Test is null ? "" : " " + report.Test)} — {Phrase(report.Status)}");
            if (report.ApplicationRevision is not null)
                Console.WriteLine($"  Application {report.ApplicationRevision}  Domain {report.DomainRevision}");
            foreach (var item in report.Cases ?? [])
            {
                Console.WriteLine($"  Case {item.Number} — {Phrase(item.Result)}");
                foreach (var (index, step) in item.Steps.Index())
                {
                    Console.WriteLine($"    {index + 1}. {step.Rule ?? "Unresolved command"} — {Phrase(step.Result)}");
                    if (step.Difference is not null) Console.WriteLine($"      First difference — {step.Difference}");
                    if (step.Compared is { } parts) Console.WriteLine($"      Compared — {string.Join(", ", parts)}");
                    if (step.Ignored is { Length: > 0 } ignored) Console.WriteLine($"      Ignored — {string.Join(", ", ignored)}");
                    if (step.Compared is not null) Console.WriteLine($"      Guide — {step.Guide ?? "unavailable"}");
                }
            }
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
