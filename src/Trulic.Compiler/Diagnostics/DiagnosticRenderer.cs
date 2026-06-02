namespace Trulic.Compiler.Diagnostics;

/// <summary>
/// Renders diagnostics in rustc style: severity header, file location,
/// source snippet with caret, optional label and trailing help suggestion (#263).
/// </summary>
public static class DiagnosticRenderer
{
    /// <summary>Renders a single diagnostic against its source text.</summary>
    public static string Render(
        Diagnostic diagnostic, string source, string? filePath = null, bool color = false)
    {
        throw new NotImplementedException();
    }

    /// <summary>Renders a list of diagnostics, separated by blank lines.</summary>
    public static string RenderAll(
        IReadOnlyList<Diagnostic> diagnostics, string source, string? filePath = null, bool color = false)
    {
        throw new NotImplementedException();
    }
}
