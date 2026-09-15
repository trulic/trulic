using System.Diagnostics;
using Trulic.Verification.Smt;

namespace Trulic.Cli.ProofChecking;

internal enum ProofLogCheckStatus
{
    Checked,
    InspectionRejected,
    CheckerRejected,
    TimedOut
}

internal sealed record ProofLogCheckResult(ProofLogCheckStatus Status);

internal sealed record ProofCheckWorkerRequest(
    string ProofLogPath,
    string CompletionPath,
    string CompletionToken);

internal interface IProofCheckWorkerProcessFactory
{
    IProofCheckWorkerProcess Start(ProofCheckWorkerRequest request);
}

internal interface IProofCheckWorkerProcess : IDisposable
{
    Task WaitForExitAsync(CancellationToken cancellationToken);
    void Kill();
}

internal sealed class ProofLogChecker(IProofCheckWorkerProcessFactory processFactory)
{
    public async Task<ProofLogCheckResult> CheckAsync(
        string queryPath,
        string proofLogPath,
        CancellationToken deadlineToken,
        CancellationToken cancellationToken)
    {
        var inspection = ProofLogInspector.Inspect(queryPath, proofLogPath);
        if (inspection.Failure != ProofLogInspectionFailure.None)
            return new(ProofLogCheckStatus.InspectionRejected);

        var completionDirectory = Path.Combine(Path.GetTempPath(), $"trulic-proof-check-{Guid.NewGuid():N}");
        Directory.CreateDirectory(completionDirectory);
        var completionPath = Path.Combine(completionDirectory, "completed");
        var completionToken = Guid.NewGuid().ToString("N");

        try
        {
            using var process = processFactory.Start(new(proofLogPath, completionPath, completionToken));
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
                return new(ProofLogCheckStatus.TimedOut);
            }

            if (!File.Exists(completionPath))
                return new(ProofLogCheckStatus.CheckerRejected);

            var completion = await File.ReadAllTextAsync(completionPath, cancellationToken).ConfigureAwait(false);
            return completion == completionToken
                ? new(ProofLogCheckStatus.Checked)
                : new(ProofLogCheckStatus.CheckerRejected);
        }
        finally
        {
            Directory.Delete(completionDirectory, recursive: true);
        }
    }
}

internal sealed class ProofCheckProcessFactory(string executablePath, string? assemblyPath)
    : IProofCheckWorkerProcessFactory
{
    public static ProofCheckProcessFactory ForAssembly(string assemblyPath)
    {
        var dotnetHost = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";
        return new(dotnetHost, assemblyPath);
    }

    public static ProofCheckProcessFactory ForCurrentCli()
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("The CLI process path is unavailable.");
        return Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            ? new(executable, typeof(CliApp).Assembly.Location)
            : new(executable, null);
    }

    public IProofCheckWorkerProcess Start(ProofCheckWorkerRequest request)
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
        startInfo.ArgumentList.Add(InternalProofCheckWorker.Mode);
        startInfo.ArgumentList.Add(request.ProofLogPath);
        startInfo.ArgumentList.Add(request.CompletionPath);
        startInfo.ArgumentList.Add(request.CompletionToken);

        return new ProcessProofCheckWorker(Process.Start(startInfo)
            ?? throw new InvalidOperationException("The proof checker worker did not start."));
    }

    private sealed class ProcessProofCheckWorker(Process process) : IProofCheckWorkerProcess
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
