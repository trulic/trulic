using Microsoft.CodeAnalysis;

namespace Trulic.Analyzers.Tests;

/// <summary>
/// The three things an error-path test must pin: the code, a message that names
/// the offending symbol, and a location a reader can navigate to.
/// </summary>
internal static class DiagnosticAssert
{
    /// <summary>
    /// Pins the code and the exact source the squiggle covers. The 1-based line
    /// and column are the position an editor shows; <paramref name="text"/> is
    /// the source under the reported span, so a span that drifts to a
    /// neighbouring expression fails even when the line is unchanged.
    /// </summary>
    internal static void Fired(Diagnostic diagnostic, string text, int line, int column)
    {
        Assert.Equal(HostInstantConversionAnalyzer.DiagnosticId, diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);

        var span = diagnostic.Location.GetLineSpan();
        Assert.Equal(HostCompilation.HostFilePath, span.Path);
        Assert.Equal(line, span.StartLinePosition.Line + 1);
        Assert.Equal(column, span.StartLinePosition.Character + 1);

        var tree = Assert.IsAssignableFrom<SyntaxTree>(diagnostic.Location.SourceTree);
        Assert.Equal(text, tree.GetText().ToString(diagnostic.Location.SourceSpan));
    }

    /// <summary>
    /// The message must name the symbol that refused the value and the generated
    /// declaration that owns it, so the host can find the seam without opening
    /// the generated file.
    /// </summary>
    internal static void Names(Diagnostic diagnostic, string receiver, string owner)
    {
        var message = diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains($"'{receiver}'", message, StringComparison.Ordinal);
        Assert.Contains(owner, message, StringComparison.Ordinal);
    }
}
