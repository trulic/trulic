using ReportKind = Trulic.Cli.CliPolicy.ReportKind;

namespace Trulic.Cli.Build;

/// <summary>One <c>--report &lt;kind&gt;=&lt;path&gt;</c> of <c>trulic compile</c>, with the path made full.</summary>
internal sealed record ReportRequest(ReportKind Kind, string Name, string Path);

/// <summary>
/// The <c>--report</c> options of <c>trulic compile</c>: which artifacts a
/// run writes and where. CI tools read files at paths they choose, so the
/// path is the caller's; the kind is one of four.
/// </summary>
internal sealed class ReportRequests
{
    private ReportRequests(IReadOnlyList<ReportRequest> requests) => All = requests;

    public IReadOnlyList<ReportRequest> All { get; }

    public static ReportRequests None { get; } = new([]);

    /// <summary>The path of the report of <paramref name="kind"/>, or null when none was asked for.</summary>
    public string? PathOf(Func<ReportKind, bool> kind) =>
        All.FirstOrDefault(r => kind(r.Kind))?.Path;

    /// <summary>
    /// Parses <paramref name="specs"/>, resolving a relative path against
    /// <paramref name="baseDirectory"/>. A malformed spec, an unknown kind, a
    /// kind named twice and two reports on one path are errors: each would
    /// leave a CI job without the artifact it asked for, or with one report
    /// overwritten by another.
    /// </summary>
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
                error = $"Unknown --report kind '{name}'. Valid: junit, trx, cobertura, proofs.";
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
