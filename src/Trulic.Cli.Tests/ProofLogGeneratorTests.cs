using Trulic.Cli.ProofChecking;
using Xunit;

namespace Trulic.Cli.Tests;

public sealed class ProofLogGeneratorTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"trulic-proof-generation-tests-{Guid.NewGuid():N}");

    public ProofLogGeneratorTests() => Directory.CreateDirectory(directory);

    [Theory]
    [InlineData("integer")]
    [InlineData("decimal")]
    [InlineData("rows")]
    public async Task GenerateAndCheckAsync_ProducesACheckedCanonicalProof(string fixture)
    {
        var queryPath = FixtureQuery(fixture);
        var proofPath = Path.Combine(directory, $"{fixture}-{Guid.NewGuid():N}.proof.smt2");
        var generator = new ProofLogGenerator(ProofWorkerProcessFactory.ForAssembly(typeof(CliApp).Assembly.Location));

        var result = await generator.GenerateAndCheckAsync(
            queryPath,
            proofPath,
            CancellationToken.None,
            CancellationToken.None);

        Assert.Equal(ProofLogGenerationStatus.GeneratedAndChecked, result.Status);
        Assert.Equal(proofPath, result.ProofLogPath);
        Assert.True(new FileInfo(proofPath).Length > 0);
    }

    [Fact]
    public async Task GenerateAsync_ReportsTheUncheckedArtifactAndItsSize()
    {
        var proofPath = Path.Combine(directory, "generated-only.proof.smt2");
        var generator = new ProofLogGenerator(ProofWorkerProcessFactory.ForAssembly(typeof(CliApp).Assembly.Location));

        var result = await generator.GenerateAsync(
            FixtureQuery("integer"),
            proofPath,
            CancellationToken.None,
            CancellationToken.None);

        Assert.Equal(ProofLogGenerationStatus.Generated, result.Status);
        Assert.Equal(proofPath, result.ProofLogPath);
        Assert.Equal(new FileInfo(proofPath).Length, result.ProofLogBytes);
        Assert.True(result.ProofLogBytes > 0);
    }

    [Fact]
    public async Task GenerateAndCheckAsync_RejectsAQueryThatIsNotUnsatisfiable()
    {
        var queryPath = Path.Combine(directory, "satisfiable-query.smt2");
        var proofPath = Path.Combine(directory, "satisfiable-proof.smt2");
        File.WriteAllText(queryPath, "(declare-const x Int)\n(assert (> x 0))\n");
        var generator = new ProofLogGenerator(ProofWorkerProcessFactory.ForAssembly(typeof(CliApp).Assembly.Location));

        var result = await generator.GenerateAndCheckAsync(
            queryPath,
            proofPath,
            CancellationToken.None,
            CancellationToken.None);

        Assert.Equal(ProofLogGenerationStatus.GenerationRejected, result.Status);
        Assert.Null(result.ProofLogPath);
        Assert.False(File.Exists(proofPath));
    }

    [Fact]
    public async Task GenerateAndCheckAsync_DoesNotExposeAnArtifactWhenTheCheckerRejectsIt()
    {
        var queryPath = Path.Combine(directory, "invalid-query.smt2");
        var proofPath = Path.Combine(directory, "invalid-generated-proof.smt2");
        File.WriteAllText(queryPath, "(declare-const x Int)\n(assert (> x 0))\n");
        var generator = new ProofLogGenerator(new RejectedCheckProcessFactory());

        var result = await generator.GenerateAndCheckAsync(
            queryPath,
            proofPath,
            CancellationToken.None,
            CancellationToken.None);

        Assert.Equal(ProofLogGenerationStatus.ProofRejected, result.Status);
        Assert.Null(result.ProofLogPath);
        Assert.False(File.Exists(proofPath));
    }

    [Fact]
    public async Task GenerateAndCheckAsync_DoesNotOverwriteAnExistingArtifact()
    {
        var proofPath = Path.Combine(directory, "existing-proof.smt2");
        File.WriteAllText(proofPath, "sentinel");
        var generator = new ProofLogGenerator(ProofWorkerProcessFactory.ForAssembly(typeof(CliApp).Assembly.Location));

        var result = await generator.GenerateAndCheckAsync(
            FixtureQuery("integer"),
            proofPath,
            CancellationToken.None,
            CancellationToken.None);

        Assert.Equal(ProofLogGenerationStatus.ArtifactPathCollision, result.Status);
        Assert.Null(result.ProofLogPath);
        Assert.Equal("sentinel", File.ReadAllText(proofPath));
    }

    [Fact]
    public async Task GenerateAsync_KillsTheWorkerAndRemovesTheReservationAtTheDeadline()
    {
        var proofPath = Path.Combine(directory, "timed-out.proof.smt2");
        var process = new GatedProcess();
        var generator = new ProofLogGenerator(new GenerationProcessFactory(process));
        using var deadline = new CancellationTokenSource();

        var generation = generator.GenerateAsync(
            FixtureQuery("integer"),
            proofPath,
            deadline.Token,
            CancellationToken.None);
        await process.Started;
        await deadline.CancelAsync();
        var result = await generation.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ProofLogGenerationStatus.TimedOut, result.Status);
        Assert.True(process.WasKilled);
        Assert.False(File.Exists(proofPath));
    }

    public void Dispose() => Directory.Delete(directory, recursive: true);

    private static string FixtureQuery(string name) =>
        Path.Combine(AppContext.BaseDirectory, "TestData", "ProofLogs", $"{name}-query.smt2");

    private sealed class GenerationProcessFactory(IProofWorkerProcess process) : IProofWorkerProcessFactory
    {
        public IProofWorkerProcess StartCheck(ProofCheckWorkerRequest request) =>
            throw new InvalidOperationException("This test factory supports only proof generation.");

        public IProofWorkerProcess StartGeneration(ProofGenerationWorkerRequest request) => process;
    }

    private sealed class RejectedCheckProcessFactory : IProofWorkerProcessFactory
    {
        public IProofWorkerProcess StartCheck(ProofCheckWorkerRequest request) => new CompletedProcess();

        public IProofWorkerProcess StartGeneration(ProofGenerationWorkerRequest request) =>
            new GeneratedInvalidProofProcess(request);
    }

    private class CompletedProcess : IProofWorkerProcess
    {
        public virtual Task WaitForExitAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public void Kill() => throw new InvalidOperationException("A completed worker must not be killed.");
        public void Dispose() { }
    }

    private sealed class GeneratedInvalidProofProcess(ProofGenerationWorkerRequest request) : CompletedProcess
    {
        public override Task WaitForExitAsync(CancellationToken cancellationToken)
        {
            File.WriteAllText(request.ProofLogPath, InvalidProof);
            File.WriteAllText(request.CompletionPath, request.CompletionToken);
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

    private const string InvalidProof = """
        (declare-fun x () Int)
        (define-const positive Bool (> x 0))
        (assume positive)
        (declare-fun rup () Proof)
        (infer rup)
        """;
}
