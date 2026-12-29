using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Cli.CliPolicy;
using Trulic.Cli.Output;

namespace Trulic.Cli.Commands;

public sealed class InstructionsCommand : Command<InstructionsCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[FILE]"), Description("UTF-8 file relative to the project root (default: AGENTS.md)")]
        public string FileName { get; init; } = "AGENTS.md";

        [CommandOption("--remove"), Description("Preview removal of the Trulic block")]
        public bool Remove { get; init; }

        [CommandOption("--apply <TOKEN>"), Description("Apply the change from this preview")]
        public string? Apply { get; init; }
    }

    private const string Marker = "trulic:instructions";
    private const string Guidance = """
        <!-- trulic:instructions -->
        ## Trulic

        - Use the project tool. Run `dotnet trulic --help` for available commands and `dotnet trulic guide` for syntax.
        - Before an edit, use the rule review if the installed help offers it. Run `dotnet trulic decisions list` and inspect each relevant decision with `dotnet trulic decisions show ID`. Read the rule, open questions and independent examples.
        - Derive each expected result from an agreed requirement or an independent example. Never copy the result from the implementation. Preserve existing checks unless the policy requires a change.
        - If plausible policies disagree, ask the author about an input that separates them. Wait for the answer before you change the rule or its examples.
        - Run `dotnet trulic check` for focused feedback. Finish with `dotnet trulic compile` for the full build. A focused pass or `dotnet build` cannot replace it.
        <!-- /trulic:instructions -->
        """;

    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static void Write(string line) => CliOutput.WriteUnwrapped(AnsiConsole.Console, line);

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        try
        {
            var root = CommandInput.FindSystem(out var exit);
            if (root is null) return exit;
            var path = Destination(root.Directory, settings.FileName);
            Write($"File: {path}");
            var original = File.Exists(path) ? File.ReadAllBytes(path) : null;
            string text;
            try { text = Utf8.GetString(original ?? []); }
            catch (DecoderFallbackException) { throw new InvalidDataException("Choose a UTF-8 text file."); }
            if (text.Contains('\0')) throw new InvalidDataException("Choose a UTF-8 text file.");
            var (state, index, block) = Scan(text);
            var edit = CliPolicyFunctions.PlanInstructions(state, settings.Remove);
            if (edit == InstructionEdit.Decline)
                throw new InvalidDataException("The Trulic block is edited, incomplete, repeated or from another release. Resolve the markers and text by hand.");
            if (edit == InstructionEdit.Unchanged)
            {
                Write(settings.Remove ? "No Trulic block. No change." : "Trulic instructions already present. No change.");
                return 0;
            }

            var updated = Utf8.GetBytes(settings.Remove ? text.Remove(index, block.Length) : text + block);
            var token = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
            {
                path, original, updated, settings.Remove,
            })));
            if (settings.Apply is null)
            {
                Write(settings.Remove ? "Remove this block:" : "Append this block:");
                Write(block.TrimEnd('\r', '\n'));
                Write($"No files changed. Repeat this command with --apply {token}");
                return 0;
            }

            if (settings.Apply != token) throw Stale();
            cancellationToken.ThrowIfCancellationRequested();
            Save(path, original, updated);
            Write(settings.Remove ? "Removed Trulic instructions." : "Added Trulic instructions.");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            Write($"Instructions stopped. {ex.Message}");
            return 1;
        }
    }

    private static string Destination(string root, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || Path.IsPathRooted(name) || name.Any(char.IsControl) ||
            name.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Contains(".."))
            throw new InvalidDataException("Choose a file inside the project.");
        var path = Path.GetFullPath(name, root);
        for (var entry = path; entry is not null && entry != root; entry = Path.GetDirectoryName(entry))
            if (new FileInfo(entry).LinkTarget is not null)
                throw new InvalidDataException("Choose a file without links in its path.");
        if (Directory.Exists(path) || !Directory.Exists(Path.GetDirectoryName(path)))
            throw new InvalidDataException("Choose a file in an existing folder.");
        return path;
    }

    private static (InstructionBlock State, int Index, string Block) Scan(string text)
    {
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        // The initial newline belongs to the block, even when the previous line has no terminator.
        var block = newline + Guidance.ReplaceLineEndings(newline) + newline;
        if (!text.Contains(Marker, StringComparison.OrdinalIgnoreCase))
            return (InstructionBlock.Absent, -1, block);

        foreach (var ending in new[] { "\n", "\r\n" })
        {
            block = ending + Guidance.ReplaceLineEndings(ending) + ending;
            var index = text.IndexOf(block, StringComparison.Ordinal);
            if (index < 0 || text.Remove(index, block.Length).Contains(Marker, StringComparison.OrdinalIgnoreCase))
                continue;

            // Keep the separator if removal would join two lines the author wrote.
            if (index > 0 && text[index - 1] is not ('\n' or '\uFEFF') && index + block.Length < text.Length)
                return (InstructionBlock.Intact, index + ending.Length, block[ending.Length..]);
            return (InstructionBlock.Intact, index, block);
        }
        return (InstructionBlock.Conflict, -1, "");
    }

    private static InvalidDataException Stale() => new("Preview expired. Preview the instructions again.");

    private static void Save(string path, byte[]? original, byte[] updated)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, updated);
            if (original is not null)
            {
                if (File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly)) throw new UnauthorizedAccessException("The file is read-only.");
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, File.GetUnixFileMode(path));
                if (new FileInfo(path).LinkTarget is not null || !File.ReadAllBytes(path).AsSpan().SequenceEqual(original))
                    throw Stale();
            }
            if (original is null)
            {
                File.Move(temp, path);
                return;
            }

            var backup = temp + ".bak";
            File.Replace(temp, path, backup);
            if (!File.ReadAllBytes(backup).AsSpan().SequenceEqual(original))
            {
                if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(updated))
                    throw new InvalidDataException($"File changed during the edit. Check {path} and {backup}.");
                File.Move(backup, path, overwrite: true);
                throw Stale();
            }
            File.Delete(backup);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
