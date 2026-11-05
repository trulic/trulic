using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

public sealed class CallerProvenanceTests
{
    [Fact]
    public async Task SeparateProcesses_RetainFormerRows_AndFixOnlyTheCallee()
    {
        var root = Path.Combine(Path.GetTempPath(), "trulic-provenance-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "trulic.json"), "{}");
            const string lib = "module Gate.Lib\npure Clamp(n: Integer): Integer\n verify \"own\" { (5) == 5 }\n{\n if (n < 0) { return 0; }\n if (n > 100) { return 100; }\n return n;\n}\n";
            const string app = "module Gate.App\nimport Gate.Lib { Clamp }\npure Price(n: Integer): Integer\n verify \"price\" { (-3) == 0 }\n{ return Clamp(n); }\n";
            var libPath = Path.Combine(root, "lib.trulic");
            var appPath = Path.Combine(root, "app.trulic");
            File.WriteAllText(libPath, lib);
            File.WriteAllText(appPath, app);
            var before = await RunAsync(root, "compile");
            Assert.Equal(1, before.Exit);
            Assert.Equal(new[] { "ERR TRULIC3005 lib.trulic(6,15): Clamp: then branch of `if (n > 100)` (line 6) is reached by no verify row. The inputs (n = 101) reach it: `trulic compile fix` adds the row `(101) == ___`, and the expected value is yours to state" }, Messages(before.Output));
            var edited = app.Replace("(-3) == 0", "(500) == 100", StringComparison.Ordinal);
            File.WriteAllText(appPath, edited);
            for (var i = 0; i < 2; i++)
            {
                var after = await RunAsync(root, "compile");
                Assert.Equal(1, after.Exit);
                Assert.Equal(new[] { "ERR TRULIC3005 lib.trulic(5,13): Clamp: then branch of `if (n < 0)` (line 5) is reached by no verify row. Previously reached through Gate.App.Price: Price \"price\" row at 4:19. The inputs (n = -1000) reach it: `trulic compile fix` adds the row `(-1000) == ___`, and the expected value is yours to state" }, Messages(after.Output));
                Assert.Equal(lib, File.ReadAllText(libPath));
            }
            var fixedRun = await RunAsync(root, "compile", "fix");
            Assert.Equal(0, fixedRun.Exit);
            Assert.Equal(Trulic.Compiler.Formatting.Formatter.Format(edited).Output, File.ReadAllText(appPath));
            Assert.Equal(Trulic.Compiler.Formatting.Formatter.Format(lib.Replace("(5) == 5", "(5) == 5\n(-1000) == ___", StringComparison.Ordinal)).Output,
                File.ReadAllText(libPath));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static string[] Messages(string output)
    {
        var lines = output.ReplaceLineEndings("\n").Split('\n');
        return [.. lines.Select((line, i) => (line, i)).Where(p => p.line.TrimStart().StartsWith("ERR TRULIC3005", StringComparison.Ordinal))
            .Select(p => Regex.Replace(string.Join(" ", lines.Skip(p.i).TakeWhile((line, index) => index == 0 || line.Length > 0 && !line.StartsWith("  ", StringComparison.Ordinal) && !line.StartsWith('╭'))), @"\s+", " ").Trim())];
    }

    private static async Task<(int Exit, string Output)> RunAsync(string root, params string[] args)
    {
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add(typeof(CompileCommand).Assembly.Location);
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await process.WaitForExitAsync(timeout.Token);
        return (process.ExitCode, await stdout + await stderr);
    }
}
