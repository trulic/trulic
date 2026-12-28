using ReportKind = Trulic.Cli.CliPolicy.ReportKind;

namespace Trulic.Cli.Build;

internal sealed record ReportRequest(ReportKind Kind, string Name, string Path);

internal sealed class ReportRequests
{
    private ReportRequests(IReadOnlyList<ReportRequest> requests)
    {
        All = requests;
        var files = requests.Where(r => r.Kind is ReportKind.Variants.Trx or ReportKind.Variants.Junit or ReportKind.Variants.Diagnostics).ToList();
        if (files.Count > 0) Results = new BuildReports(files);
    }

    public BuildReports? Results { get; }

    public IReadOnlyList<ReportRequest> All { get; }

    public static ReportRequests None { get; } = new([]);

    public string? PathOf(Func<ReportKind, bool> kind) =>
        All.FirstOrDefault(r => kind(r.Kind))?.Path;

    public static bool TryParse(
        IReadOnlyList<string> specs, string baseDirectory, out ReportRequests requests, out string error)
    {
        var parsed = new List<ReportRequest>();
        requests = None;
        error = "";
        foreach (var spec in specs)
        {
            var split = spec.IndexOf('=', StringComparison.Ordinal);
            if (split <= 0 || split == spec.Length - 1)
            {
                error = $"--report takes <kind>=<path>, such as junit=results.xml; got '{spec}'.";
                return false;
            }

            var name = spec[..split];
            var kind = CliPolicy.CliPolicyFunctions.ReportKindOf(name);
            if (kind is ReportKind.Variants.Unknown)
            {
                error = $"Unknown --report kind '{name}'. Valid: junit, trx, cobertura, proofs, diagnostics.";
                return false;
            }

            if (parsed.Any(r => r.Name == name))
            {
                error = $"--report names {name} twice. Give each kind once.";
                return false;
            }

            var path = System.IO.Path.GetFullPath(spec[(split + 1)..], baseDirectory);
            if (parsed.FirstOrDefault(r => string.Equals(r.Path, path, StringComparison.Ordinal)) is { } clash)
            {
                error = $"--report {clash.Name} and {name} name the same path '{path}'.";
                return false;
            }

            parsed.Add(new ReportRequest(kind, name, path));
        }

        requests = new ReportRequests(parsed);
        return true;
    }
}
