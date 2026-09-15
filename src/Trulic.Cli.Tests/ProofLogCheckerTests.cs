using Trulic.Cli.ProofChecking;
using Xunit;

namespace Trulic.Cli.Tests;

public sealed class ProofLogCheckerTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"trulic-proof-check-tests-{Guid.NewGuid():N}");

    public ProofLogCheckerTests() => Directory.CreateDirectory(directory);

    [Fact]
    public async Task CheckAsync_RequiresThePrivateCompletionArtifact()
    {
        var (query, proof) = FixturePair("invalid");
        var checker = new ProofLogChecker(ProofWorkerProcessFactory.ForAssembly(typeof(CliApp).Assembly.Location));

        var result = await checker.CheckAsync(query, proof, CancellationToken.None, CancellationToken.None);

        Assert.Equal(ProofLogCheckStatus.CheckerRejected, result.Status);
    }

    [Theory]
    [InlineData("integer")]
    [InlineData("decimal")]
    [InlineData("rows")]
    public async Task CheckAsync_AcceptsCanonicalProofAfterTheWorkerReturns(string fixture)
    {
        var (query, proof) = FixturePair(fixture);
        var checker = new ProofLogChecker(ProofWorkerProcessFactory.ForAssembly(typeof(CliApp).Assembly.Location));

        var result = await checker.CheckAsync(query, proof, CancellationToken.None, CancellationToken.None);

        Assert.Equal(ProofLogCheckStatus.Checked, result.Status);
    }

    [Fact]
    public async Task CheckAsync_RejectsACompletionArtifactWithTheWrongToken()
    {
        var (query, proof) = WritePair(ValidQuery, ValidProof);
        var checker = new ProofLogChecker(new RecordingProcessFactory(request => new WrongTokenProcess(request)));

        var result = await checker.CheckAsync(query, proof, CancellationToken.None, CancellationToken.None);

        Assert.Equal(ProofLogCheckStatus.CheckerRejected, result.Status);
    }

    [Fact]
    public async Task CheckAsync_RejectsAnUnsafeLogBeforeItStartsAWorker()
    {
        var (query, proof) = WritePair(ValidQuery, "(set-option :solver.proof.check false)\n");
        var factory = new RecordingProcessFactory(static _ => new CompletedProcess());
        var checker = new ProofLogChecker(factory);

        var result = await checker.CheckAsync(query, proof, CancellationToken.None, CancellationToken.None);

        Assert.Equal(ProofLogCheckStatus.InspectionRejected, result.Status);
        Assert.Empty(factory.Requests);
    }

    [Fact]
    public async Task CheckAsync_KillsTheWorkerWhenTheDeadlineExpires()
    {
        var (query, proof) = WritePair(ValidQuery, ValidProof);
        var process = new GatedProcess();
        var checker = new ProofLogChecker(new RecordingProcessFactory(_ => process));
        using var deadline = new CancellationTokenSource();

        var check = checker.CheckAsync(query, proof, deadline.Token, CancellationToken.None);
        await process.Started;
        await deadline.CancelAsync();
        var result = await check.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ProofLogCheckStatus.TimedOut, result.Status);
        Assert.True(process.WasKilled);
    }

    [Fact]
    public async Task CheckAsync_KillsTheWorkerWhenTheCallerCancels()
    {
        var (query, proof) = WritePair(ValidQuery, ValidProof);
        var process = new GatedProcess();
        var checker = new ProofLogChecker(new RecordingProcessFactory(_ => process));
        using var cancellation = new CancellationTokenSource();

        var check = checker.CheckAsync(query, proof, CancellationToken.None, cancellation.Token);
        await process.Started;
        await cancellation.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => check.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(process.WasKilled);
    }

    [Fact]
    public async Task CheckAsync_UsesAUniqueCompletionPathForEachObligation()
    {
        var (query, proof) = WritePair(ValidQuery, ValidProof);
        var factory = new RecordingProcessFactory(request => new CompletingProcess(request));
        var checker = new ProofLogChecker(factory);

        var first = checker.CheckAsync(query, proof, CancellationToken.None, CancellationToken.None);
        var second = checker.CheckAsync(query, proof, CancellationToken.None, CancellationToken.None);
        await Task.WhenAll(first, second);

        Assert.Equal(2, factory.Requests.Select(request => request.CompletionPath).Distinct(StringComparer.Ordinal).Count());
        Assert.All(new[] { await first, await second }, result => Assert.Equal(ProofLogCheckStatus.Checked, result.Status));
    }

    public void Dispose() => Directory.Delete(directory, recursive: true);

    private (string Query, string Proof) WritePair(string query, string proof)
    {
        var name = Guid.NewGuid().ToString("N");
        var queryPath = Path.Combine(directory, $"{name}.query.smt2");
        var proofPath = Path.Combine(directory, $"{name}.proof.smt2");
        File.WriteAllText(queryPath, query);
        File.WriteAllText(proofPath, proof);
        return (queryPath, proofPath);
    }

    private static (string Query, string Proof) FixturePair(string name)
    {
        var root = Path.Combine(AppContext.BaseDirectory, "TestData", "ProofLogs");
        return (Path.Combine(root, $"{name}-query.smt2"), Path.Combine(root, $"{name}-proof.smt2"));
    }

    private sealed class RecordingProcessFactory(Func<ProofCheckWorkerRequest, IProofWorkerProcess> create)
        : IProofWorkerProcessFactory
    {
        public List<ProofCheckWorkerRequest> Requests { get; } = [];

        public IProofWorkerProcess StartCheck(ProofCheckWorkerRequest request)
        {
            Requests.Add(request);
            return create(request);
        }

        public IProofWorkerProcess StartGeneration(ProofGenerationWorkerRequest request) =>
            throw new InvalidOperationException("This test factory supports only proof checking.");
    }

    private class CompletedProcess : IProofWorkerProcess
    {
        public virtual Task WaitForExitAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public virtual void Kill() => throw new InvalidOperationException("A completed worker must not be killed.");
        public void Dispose() { }
    }

    private sealed class CompletingProcess(ProofCheckWorkerRequest request) : CompletedProcess
    {
        public override Task WaitForExitAsync(CancellationToken cancellationToken)
        {
            File.WriteAllText(request.CompletionPath, request.CompletionToken);
            return Task.CompletedTask;
        }
    }

    private sealed class WrongTokenProcess(ProofCheckWorkerRequest request) : CompletedProcess
    {
        public override Task WaitForExitAsync(CancellationToken cancellationToken)
        {
            File.WriteAllText(request.CompletionPath, "wrong-token");
            return Task.CompletedTask;
        }
    }

    private sealed class GatedProcess : IProofWorkerProcess
    {
        private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started => started.Task;
        public bool WasKilled { get; private set; }

        public async Task WaitForExitAsync(CancellationToken cancellationToken)
        {
            started.TrySetResult();
            if (WasKilled)
                return;

            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }

        public void Kill() => WasKilled = true;
        public void Dispose() { }
    }

    private const string ValidQuery = """
        (declare-const y Int)
        (assert (and (> y 1) (< y 0)))
        """;

    private const string ValidProof = """
        (declare-fun y () Int)
        (assume (> y 1))
        (assume (< y 0))
        (declare-fun rup () Proof)
        (infer rup)
        """;

}
