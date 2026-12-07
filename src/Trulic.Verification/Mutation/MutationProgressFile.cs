using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace Trulic.Verification.Mutation;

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

    public static MutationProgressFile ForCurrentProcess(
        DateTimeOffset updated, string phase, int done, int items, int survived, IReadOnlyList<string> targets)
    {
        using var process = Process.GetCurrentProcess();
        return new MutationProgressFile(process.Id, process.StartTime.ToUniversalTime(), updated, phase, done, items, survived, targets);
    }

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
