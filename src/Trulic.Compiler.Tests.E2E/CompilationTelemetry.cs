using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Trulic.Compiler.Tests.E2E;

internal sealed class CompilationTelemetry : IDisposable
{
    private static readonly object Sync = new();
    private static int records;
    private readonly string path;
    private readonly string owner;
    private readonly string caller;
    private readonly long started = Stopwatch.GetTimestamp();
    private readonly long allocated = GC.GetAllocatedBytesForCurrentThread();
    private readonly int thread = Environment.CurrentManagedThreadId;

    private CompilationTelemetry(string root, string owner, string caller)
    {
        path = Path.Combine(root, $"operations.{Environment.ProcessId}.tsv");
        this.owner = owner;
        this.caller = caller;
    }

    public static IDisposable? Begin(string owner, [CallerMemberName] string caller = "")
        => BeginAt(Environment.GetEnvironmentVariable("CI_PERF_HELPER_ROOT"), owner, caller);

    internal static IDisposable? BeginAt(string? root, string owner, string caller)
    {
        if (string.IsNullOrEmpty(root) || Volatile.Read(ref records) >= 32768) return null;
        try
        {
            Directory.CreateDirectory(root);
            var test = new StackTrace().GetFrames().Select(f => f.GetMethod())
                .FirstOrDefault(m => m is not null && m.IsDefined(typeof(Xunit.FactAttribute), inherit: true));
            caller = test is null ? caller : $"{test.DeclaringType?.Name}.{test.Name}";
            if (OperatingSystem.IsLinux() && !File.Exists(Path.Combine(root, $"host.{Environment.ProcessId}")))
            {
                var stat = File.ReadAllText("/proc/self/stat");
                var start = stat[(stat.LastIndexOf(')') + 2)..].Split(' ')[19];
                File.WriteAllText(Path.Combine(root, $"host.{Environment.ProcessId}"), $"{Environment.ProcessId} {start}\n");
            }
            return new CompilationTelemetry(root, owner, caller);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (ArgumentException) { return null; }
        catch (NotSupportedException) { return null; }
    }

    public void Dispose()
    {
        var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        var bytes = Environment.CurrentManagedThreadId == thread
            ? GC.GetAllocatedBytesForCurrentThread() - allocated : -1;
        try
        {
            lock (Sync)
            {
                if (records >= 32768) return;
                records++;
                File.AppendAllText(path, string.Join('\t', owner, caller,
                    Environment.ProcessId, thread, started,
                    elapsed.ToString("R", CultureInfo.InvariantCulture), bytes) + "\n");
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
