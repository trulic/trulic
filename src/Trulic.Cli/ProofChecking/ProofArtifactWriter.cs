using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text.Json;
using Trulic.Cli.CliPolicy;
using Trulic.Compiler.Docs;
using Trulic.Verification;
using Trulic.Verification.Smt;

namespace Trulic.Cli.ProofChecking;

internal sealed record ProofArtifactFailure(string Claim, ProofArtifactStatus Status);

internal sealed record ProofCheckArtifact(
    string SchemaVersion,
    string Status,
    string Module,
    string Function,
    string Proof,
    string QueryFile,
    string? ProofLogFile,
    long ProofLogBytes);

internal sealed record ProofFiles(string Directory, QueryAssumptions Assumptions, Dictionary<string, string> Sha256);

internal sealed record ProofManifestClaim(
    string Module, string Function, string Proof, string ClaimKey, int Line, int Column,
    ClaimResult Outcome, ProofFiles? Artifact);

internal sealed record ProofManifest(
    string Format, string SchemaVersion, string BuildId, string BuildStatus, string SourceDigest,
    string Toolchain, string Z3Version, string Scope, IReadOnlyList<ProofManifestClaim> Claims);

internal sealed class ProofArtifactWriter : IDisposable
{
    private const string Format = "trulic-proofs";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly FileStream _lock;
    private readonly string _staging;
    private readonly List<ProofManifestClaim> _manifest = [];
    private readonly List<string> _digests = [];
    private bool _canPublish;

    public string BuildId { get; } = Guid.NewGuid().ToString("N");
    public string Root { get; }
    public string Current => Path.Combine(Root, "current.json");
    public List<ProofExportClaim> Claims { get; } = [];

    internal static string RootOf(string directory) => Path.Combine(directory, Format);

    public ProofArtifactWriter(string directory)
    {
        Root = RootOf(directory);
        Directory.CreateDirectory(Root);
        _staging = Path.Combine(Root, ".pending-" + BuildId);
        _lock = File.Open(Path.Combine(Root, "writer.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        try
        {
            // Invalidate before project discovery. A cancelled build must leave no current proof.
            if (File.Exists(Current))
            {
                if (!IsProofManifest(Current))
                    throw new IOException($"Unrelated file at {Current}.");
                File.Delete(Current);
            }
        }
        catch
        {
            _lock.Dispose();
            throw;
        }
    }

    private static bool IsProofManifest(string path)
    {
        try
        {
            using var previous = JsonDocument.Parse(File.ReadAllBytes(path));
            return previous.RootElement.ValueKind == JsonValueKind.Object
                && previous.RootElement.TryGetProperty("format", out var format)
                && format.ValueKind == JsonValueKind.String && format.ValueEquals(Format);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public void Dispose() => _lock.Dispose();

    public void AddProject(VerifyRun run) => _digests.Add(DocSystemBuilder.SourceDigest(run.Modules));

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "The deadline source is disposed by its using block after each awaited worker operation.")]
    public async Task<List<ProofArtifactFailure>> PrepareAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_staging);
        var generator = new ProofLogGenerator(
            ProofWorkerProcessFactory.ForAssembly(typeof(CliApp).Assembly.Location));
        var failures = new List<ProofArtifactFailure>();
        foreach (var claim in Claims.OrderBy(c => c.ModuleName, StringComparer.Ordinal).ThenBy(c => c.Line).ThenBy(c => c.Column))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (claim.Outcome is ClaimResult.Proven && claim.Query is null)
            {
                failures.Add(new($"{claim.ModuleName}.{claim.FunctionName}/{claim.ProofName}", ProofArtifactStatus.GenerationRejected));
                continue;
            }

            ProofFiles? files = null;
            if (claim.Query is { } query)
            {
                var name = $"{_manifest.Count:D4}-{claim.ClaimKey:x16}";
                var folder = Path.Combine(_staging, name);
                Directory.CreateDirectory(folder);
                var input = Path.Combine(folder, "query.smt2");
                var log = Path.Combine(folder, "proof.smt2");
                File.WriteAllText(input, query.SmtQuery);

                using var deadline = CreateDeadline();
                var result = await generator.GenerateAndCheckAsync(input, log, deadline.Token, cancellationToken)
                    .ConfigureAwait(false);
                if (!CliPolicyFunctions.ProofArtifactIsChecked(result.Status))
                {
                    failures.Add(new($"{claim.ModuleName}.{claim.FunctionName}/{claim.ProofName}", result.Status));
                    continue;
                }

                var check = new ProofCheckArtifact("0.1", "Checked", claim.ModuleName, claim.FunctionName,
                    claim.ProofName, "query.smt2", "proof.smt2", result.ProofLogBytes);
                var output = Path.Combine(folder, "check-result.json");
                WriteJson(output, check);
                files = new ProofFiles(name, query.Assumptions, new(StringComparer.Ordinal)
                {
                    ["query.smt2"] = Digest(input),
                    ["proof.smt2"] = Digest(log),
                    ["check-result.json"] = Digest(output),
                });
            }
            _manifest.Add(new(claim.ModuleName, claim.FunctionName, claim.ProofName, $"{claim.ClaimKey:x16}",
                claim.Line, claim.Column, claim.Outcome, files));
        }

        var publication = ProofCheckingFunctions.Manifest(failures.Count > 0, Claims.Any(c => c.Query is not null));
        _canPublish = publication != Publication.Blocked;
        if (publication == Publication.Empty)
            failures.Add(new("verification run", ProofArtifactStatus.GenerationRejected));
        return failures;
    }

    public bool Publish(bool workspace, bool passed, CancellationToken cancellationToken)
    {
        if (!_canPublish) return false;

        var manifest = new ProofManifest(Format, "1.0", BuildId, passed ? "passed" : "failed",
            workspace ? DocSystemBuilder.WorkspaceSourceDigest(_digests) : _digests.Single(),
            TrulicVersion.ProofCacheKey, typeof(Microsoft.Z3.Context).Assembly.GetName().Version!.ToString(),
            "primaryQuery", _manifest);
        var history = Path.Combine(_staging, "manifest.json");
        WriteJson(history, manifest);
        File.Copy(history, Path.Combine(_staging, "pending.json"));
        cancellationToken.ThrowIfCancellationRequested();
        var run = Path.Combine(Root, BuildId);
        Directory.Move(_staging, run);
        cancellationToken.ThrowIfCancellationRequested();
        File.Move(Path.Combine(run, "pending.json"), Current);
        return true;
    }

    private static void WriteJson<T>(string path, T value) =>
        File.WriteAllText(path, JsonSerializer.Serialize(value, JsonOptions) + Environment.NewLine);

    private static string Digest(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static CancellationTokenSource CreateDeadline()
    {
        var source = new CancellationTokenSource();
        source.CancelAfter(TimeSpan.FromMilliseconds(SolverBounds.BackstopTimeoutMs));
        return source;
    }
}
