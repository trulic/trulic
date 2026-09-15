using System.Diagnostics;

namespace Trulic.Cli.ProofChecking;

internal sealed record ProofCheckWorkerRequest(
    string ProofLogPath,
    string CompletionPath,
    string CompletionToken);

internal sealed record ProofGenerationWorkerRequest(
    string QueryPath,
    string ProofLogPath,
    string CompletionPath,
    string CompletionToken);

internal interface IProofWorkerProcessFactory
{
    IProofWorkerProcess StartCheck(ProofCheckWorkerRequest request);
    IProofWorkerProcess StartGeneration(ProofGenerationWorkerRequest request);
}

internal interface IProofWorkerProcess : IDisposable
{
    Task WaitForExitAsync(CancellationToken cancellationToken);
    void Kill();
}

internal enum ProofWorkerCompletionStatus
{
    Completed,
    MissingOrInvalid,
    TimedOut
}

internal static class ProofWorkerCompletion
{
    public static async Task<ProofWorkerCompletionStatus> RunAsync(
        Func<string, string, IProofWorkerProcess> start,
        CancellationToken deadlineToken,
        CancellationToken cancellationToken)
    {
        var completionDirectory = Path.Combine(Path.GetTempPath(), $"trulic-proof-worker-{Guid.NewGuid():N}");
        Directory.CreateDirectory(completionDirectory);
        var completionPath = Path.Combine(completionDirectory, "completed");
        var completionToken = Guid.NewGuid().ToString("N");

        try
        {
            using var process = start(completionPath, completionToken);
            using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(deadlineToken, cancellationToken);
            try
            {
                await process.WaitForExitAsync(linkedCancellation.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (linkedCancellation.IsCancellationRequested)
            {
                process.Kill();
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                return ProofWorkerCompletionStatus.TimedOut;
            }

            if (!File.Exists(completionPath))
                return ProofWorkerCompletionStatus.MissingOrInvalid;

            var completion = await File.ReadAllTextAsync(completionPath, cancellationToken).ConfigureAwait(false);
            return completion == completionToken
                ? ProofWorkerCompletionStatus.Completed
                : ProofWorkerCompletionStatus.MissingOrInvalid;
        }
        finally
        {
            Directory.Delete(completionDirectory, recursive: true);
        }
    }
}

internal sealed class ProofWorkerProcessFactory(string executablePath, string? assemblyPath)
    : IProofWorkerProcessFactory
{
    public static ProofWorkerProcessFactory ForAssembly(string assemblyPath)
    {
        var dotnetHost = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";
        return new(dotnetHost, assemblyPath);
    }

    public static ProofWorkerProcessFactory ForCurrentCli()
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("The CLI process path is unavailable.");
        return Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            ? new(executable, typeof(CliApp).Assembly.Location)
            : new(executable, null);
    }

    public IProofWorkerProcess StartCheck(ProofCheckWorkerRequest request) =>
        Start(
            InternalProofWorker.CheckMode,
            request.ProofLogPath,
            request.CompletionPath,
            request.CompletionToken);

    public IProofWorkerProcess StartGeneration(ProofGenerationWorkerRequest request) =>
        Start(
            InternalProofWorker.GenerationMode,
            request.QueryPath,
            request.ProofLogPath,
            request.CompletionPath,
            request.CompletionToken);

    private ProcessProofWorker Start(string mode, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo(executablePath)
        {
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false
        };
        if (assemblyPath is not null)
            startInfo.ArgumentList.Add(assemblyPath);
        startInfo.ArgumentList.Add(mode);
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        return new ProcessProofWorker(Process.Start(startInfo)
            ?? throw new InvalidOperationException("The proof worker did not start."));
    }

    private sealed class ProcessProofWorker(Process process) : IProofWorkerProcess
    {
        private readonly Task<string> standardOutput = process.StandardOutput.ReadToEndAsync();
        private readonly Task<string> standardError = process.StandardError.ReadToEndAsync();

        public async Task WaitForExitAsync(CancellationToken cancellationToken)
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            await Task.WhenAll(standardOutput, standardError).ConfigureAwait(false);
        }

        public void Kill()
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) when (process.HasExited)
            {
            }
        }

        public void Dispose() => process.Dispose();
    }
}
