using System;
using System.IO;
using Xunit.Abstractions;

namespace Trulic.Testing;

/// <summary>Shows what a generated control reached: in the test's output, and in the Markdown file that
/// <c>TRULIC_CONTROL_REPORT</c> names. The nightly job names the summary of its run.</summary>
internal static class ControlReport
{
    internal static void Write(ITestOutputHelper output, string markdown)
    {
        output.WriteLine(markdown);
        if (Environment.GetEnvironmentVariable("TRULIC_CONTROL_REPORT") is { Length: > 0 } path)
            File.AppendAllText(path, markdown + "\n\n");
    }
}
