using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace Trulic.Verification.Mutation;

/// <summary>
/// What a running <c>trulic compile</c> is measuring, kept at
/// <see cref="RelativePath"/> under the root while its mutation step runs, so
/// the language server can show the measurement. The build deletes the file
/// when the step ends, also when it is cancelled. A build that crashes leaves
/// it behind; <see cref="ProcessRunning"/> and <see cref="Updated"/> let a
/// reader tell that apart.
/// </summary>
/// <param name="ProcessId">The build's process.</param>
/// <param name="ProcessStarted">When that process started, so a process
/// that later reuses the id does not count as the build.</param>
/// <param name="Updated">When the build last wrote the file.</param>
/// <param name="Phase">The phase the step is in, as the build names it.</param>
/// <param name="Done">Items of the phase that finished.</param>
/// <param name="Items">Items the phase has.</param>
/// <param name="Survived">Variants that survived so far.</param>
/// <param name="Targets">The declarations the step measures, by
/// module-qualified name.</param>
internal sealed record MutationProgressFile(
    int ProcessId,
    DateTimeOffset ProcessStarted,
    DateTimeOffset Updated,
    string Phase,
    int Done,
    int Items,
    int Survived,
    IReadOnlyList<string> Targets)
{
    public static readonly string RelativePath = Path.Combine(".trulic", "mutation-progress.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, NewLine = "\n" };

    /// <summary>Replaces the file in one move, so a reader never sees half of
    /// it. A write that fails is skipped: progress never fails a build.</summary>
    public static void Write(string root, MutationProgressFile snapshot)
    {
        ArgumentNullException.ThrowIfNull(root);
        string? temp = null;
        try
        {
            var path = Path.Combine(root, RelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(snapshot, JsonOptions) + "\n");
            File.Move(temp, path, overwrite: true);
            temp = null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { /* A reader may hold the file, or the disk is full; the next write tries again. */ }
        finally
        {
            if (temp is not null)
            {
                try { File.Delete(temp); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { /* Ignored like the file. */ }
            }
        }
    }

    /// <summary>Deletes the file when this process wrote it, so a build never
    /// ends the progress of another build in the same root.</summary>
    public static void DeleteOwn(string root)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (Read(root) is not { } snapshot) return;
        using var process = Process.GetCurrentProcess();
        if (snapshot.ProcessId != process.Id || snapshot.ProcessStarted.UtcDateTime != process.StartTime.ToUniversalTime()) return;
        try { File.Delete(Path.Combine(root, RelativePath)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { /* A reader treats a file whose process is gone as stale. */ }
    }

    /// <summary>The file under <paramref name="root"/>, or null when it is
    /// absent or unreadable.</summary>
    public static MutationProgressFile? Read(string root)
    {
        ArgumentNullException.ThrowIfNull(root);
        try
        {
            var path = Path.Combine(root, RelativePath);
            return File.Exists(path) ? JsonSerializer.Deserialize<MutationProgressFile>(File.ReadAllText(path), JsonOptions) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        { return null; }
    }

    /// <summary>The snapshot for the current process.</summary>
    public static MutationProgressFile ForCurrentProcess(
        DateTimeOffset updated, string phase, int done, int items, int survived, IReadOnlyList<string> targets)
    {
        using var process = Process.GetCurrentProcess();
        return new MutationProgressFile(process.Id, process.StartTime.ToUniversalTime(), updated, phase, done, items, survived, targets);
    }

    /// <summary>Whether the process that wrote the file still runs.</summary>
    public bool ProcessRunning()
    {
        try
        {
            using var process = Process.GetProcessById(ProcessId);
            return !process.HasExited && process.StartTime.ToUniversalTime() == ProcessStarted.UtcDateTime;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
        { return false; }
    }
}
