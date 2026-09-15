using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using Trulic.Verification.Smt;

namespace Trulic.Cli.ProofChecking;

internal sealed record ProofArtifactFailure(string Claim, ProofLogGenerationStatus Status);

internal sealed record ProofArtifactWriteResult(
    int CheckedCount,
    IReadOnlyList<ProofArtifactFailure> Failures);

internal sealed record ProofCheckArtifact(
    string SchemaVersion,
    string Status,
    string Module,
    string Function,
    string Proof,
    string QueryFile,
    string? ProofLogFile,
    long ProofLogBytes);

internal static class ProofArtifactWriter
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "The deadline source is disposed by its using block after each awaited worker operation.")]
    public static async Task<ProofArtifactWriteResult> WriteAsync(
        string artifactDirectory,
        IReadOnlyList<VerifiedProofQuery> queries,
        CancellationToken cancellationToken)
    {
        var root = Path.GetFullPath(artifactDirectory);
        Directory.CreateDirectory(root);
        var generator = new ProofLogGenerator(
            ProofWorkerProcessFactory.ForAssembly(typeof(CliApp).Assembly.Location));
        var failures = new List<ProofArtifactFailure>();
        var checkedCount = 0;

        foreach (var query in queries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var claim = $"{query.ModuleName}.{query.FunctionName}/{query.ProofName}";
            var obligationDirectory = CreateObligationDirectory(root, query);
            var queryPath = Path.Combine(obligationDirectory, "query.smt2");
            var proofLogPath = Path.Combine(obligationDirectory, "proof.smt2");
            File.WriteAllText(queryPath, query.SmtQuery, Utf8NoBom);

            ProofLogGenerationResult result;
            using (var deadline = CreateDeadline())
            {
                result = await generator.GenerateAndCheckAsync(
                    queryPath,
                    proofLogPath,
                    deadline.Token,
                    cancellationToken).ConfigureAwait(false);
            }
            var checkedProof = CliPolicyAdapter.ProofArtifactIsChecked(result.Status);
            if (checkedProof)
                checkedCount++;
            else
                failures.Add(new(claim, result.Status));

            var artifact = new ProofCheckArtifact(
                SchemaVersion: "0.1",
                Status: checkedProof ? "Checked" : result.Status.ToString(),
                Module: query.ModuleName,
                Function: query.FunctionName,
                Proof: query.ProofName,
                QueryFile: "query.smt2",
                ProofLogFile: checkedProof ? "proof.smt2" : null,
                ProofLogBytes: checkedProof ? result.ProofLogBytes : 0);
            File.WriteAllText(
                Path.Combine(obligationDirectory, "check-result.json"),
                JsonSerializer.Serialize(artifact, JsonOptions) + Environment.NewLine,
                Utf8NoBom);
        }

        if (queries.Count == 0)
            failures.Add(new("verification run", ProofLogGenerationStatus.GenerationRejected));

        return new(checkedCount, failures);
    }

    private static CancellationTokenSource CreateDeadline()
    {
        var source = new CancellationTokenSource();
        source.CancelAfter(TimeSpan.FromMilliseconds(SolverBounds.BackstopTimeoutMs));
        return source;
    }

    private static string CreateObligationDirectory(string root, VerifiedProofQuery query)
    {
        var stem = string.Concat($"{query.ModuleName}-{query.FunctionName}-{query.ProofName}"
            .Select(character => char.IsLetterOrDigit(character) ? character : '-'));
        var directory = Path.Combine(root, $"{stem}-{query.ClaimKey:x16}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }
}
