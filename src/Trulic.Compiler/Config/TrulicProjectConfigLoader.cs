using System.IO;
using System.Text.Json;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;

namespace Trulic.Compiler.Config;

/// <summary>
/// Loads <c>trulic.json</c> by walking up from a starting path.
/// Returns the parsed config and any diagnostics produced during loading.
/// </summary>
public static class TrulicProjectConfigLoader
{
    public const string FileName = "trulic.json";

    private static readonly SourceLocation FileLocation = new(0, 0);

    /// <summary>
    /// TRULIC4011, which the source generator reports when a project builds
    /// <c>.trulic</c> files and no <c>trulic.json</c> reached it.
    /// </summary>
    public static Diagnostic NoProjectConfigForGenerator() => new Diagnostic(
        DiagnosticCodes.GeneratorNoProjectConfig,
        "No trulic.json was found above this project, up to the folder that holds .git, so the Trulic sources build with the default settings. Run 'trulic init' to create one, or add TRULIC4011 to NoWarn.",
        DiagnosticSeverity.Warning,
        FileLocation);

    /// <summary>
    /// Walk up from <paramref name="startPath"/> (a file or directory) until
    /// a <c>trulic.json</c> is found or the git repo root / filesystem root
    /// is reached. Returns <see cref="TrulicProjectConfig.Empty"/> when no
    /// file is found.
    /// </summary>
    public static (TrulicProjectConfig Config, IReadOnlyList<Diagnostic> Diagnostics)
        Discover(string startPath)
    {
        var candidate = FindConfigFile(startPath);
        return candidate is null ? (TrulicProjectConfig.Empty, []) : Load(candidate);
    }

    /// <summary>
    /// Walk up from <paramref name="startPath"/> (a file or directory) and
    /// return the path of the nearest <c>trulic.json</c>, or null when none is
    /// found before the git repo root / filesystem root. The path lets callers
    /// that must reload or surface config on the exact file (chiefly the LSP,
    /// which watches it) locate it without re-implementing the walk.
    /// </summary>
    public static string? FindConfigFile(string startPath)
    {
        // Guard an empty/null start: Path.GetFullPath would throw on it, and
        // "no start path" simply means "no config discoverable".
        if (string.IsNullOrEmpty(startPath))
            return null;

        // Normalize to an absolute path first. A relative start (e.g. `.`)
        // otherwise breaks the walk-up: Path.GetDirectoryName(".") is "" then
        // null, so discovery never leaves the input directory and a parent
        // trulic.json is silently missed. GetFullPath anchors the walk on the
        // current directory so relative and absolute inputs discover the same
        // config (#479).
        var fullPath = Path.GetFullPath(startPath);
        var dir = File.Exists(fullPath)
            ? Path.GetDirectoryName(fullPath)
            : fullPath;

        while (dir is not null)
        {
            var candidate = Path.Combine(dir, FileName);
            if (File.Exists(candidate))
                return candidate;

            // Stop at the top of the checkout so we don't accidentally pick up
            // a trulic.json from an unrelated parent project. A worktree or a
            // submodule has a .git file there in place of the folder.
            var git = Path.Combine(dir, ".git");
            if (Directory.Exists(git) || File.Exists(git))
                break;

            dir = Path.GetDirectoryName(dir);
        }

        return null;
    }

    /// <summary>
    /// Load and parse a <c>trulic.json</c> at the given <paramref name="configPath"/>.
    /// All structural errors are returned as diagnostics rather than exceptions.
    /// </summary>
    public static (TrulicProjectConfig Config, IReadOnlyList<Diagnostic> Diagnostics)
        Load(string configPath)
    {
        string json;
        try
        {
            json = File.ReadAllText(configPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (TrulicProjectConfig.Empty, new[]
            {
                new Diagnostic(
                    DiagnosticCodes.ConfigJsonParseError,
                    $"Cannot read '{configPath}': {ex.Message}",
                    DiagnosticSeverity.Error,
                    FileLocation),
            });
        }

        return Parse(json, configPath);
    }

    /// <summary>
    /// Parse <c>trulic.json</c> content already in memory.
    /// <paramref name="sourceName"/> names the origin (a file path or hint
    /// name) in diagnostics. This is the entry point for hosts that cannot
    /// touch the filesystem — chiefly the source generator, which receives
    /// the file through Roslyn's <c>AdditionalFiles</c>.
    /// </summary>
    public static (TrulicProjectConfig Config, IReadOnlyList<Diagnostic> Diagnostics)
        Parse(string json, string sourceName)
    {
        var diagnostics = new List<Diagnostic>();

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
        }
        catch (JsonException ex)
        {
            var loc = ex.LineNumber is long line && ex.BytePositionInLine is long col
                ? new SourceLocation((int)(line + 1), (int)(col + 1))
                : FileLocation;

            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ConfigJsonParseError,
                $"JSON parse error in '{sourceName}': {ex.Message}",
                DiagnosticSeverity.Error,
                loc));
            return (TrulicProjectConfig.Empty, diagnostics);
        }

        using (doc)
        {
            var config = ParseRoot(doc.RootElement, sourceName, diagnostics);
            return (config, diagnostics);
        }
    }

    // -------------------------------------------------------------------------

    private static TrulicProjectConfig ParseRoot(
        JsonElement root,
        string configPath,
        List<Diagnostic> diagnostics)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ConfigJsonParseError,
                $"'{configPath}' must be a JSON object.",
                DiagnosticSeverity.Error,
                FileLocation));
            return TrulicProjectConfig.Empty;
        }

        var trackerMap = new Dictionary<string, string>(StringComparer.Ordinal);
        var severityMap = new Dictionary<string, ConfigSeverityOverride>(StringComparer.Ordinal);
        string? trulicLang = null;
        VerifyConfig? verify = null;
        string? namespacePrefix = null;
        FormattingOptions? formatting = null;
        ModuleNamesConfig? moduleNames = null;
        IReadOnlyList<SourceGlob> exclude = [];
        DocsConfig? docs = null;
        ComplexityConfig? complexity = null;

        foreach (var prop in root.EnumerateObject())
        {
            switch (prop.Name)
            {
                case "$schema":
                    break;

                case "formatting":
                    formatting = ParseFormatting(prop.Value, configPath, diagnostics);
                    break;

                case "trackers":
                    ParseTrackers(prop.Value, configPath, trackerMap, diagnostics);
                    break;

                case "diagnostics":
                    ParseDiagnostics(prop.Value, configPath, severityMap, diagnostics);
                    break;

                case "trulic_lang":
                    trulicLang = ParseTrulicLang(prop.Value, configPath, diagnostics);
                    break;

                case "complexity":
                    complexity = ParseComplexity(prop.Value, configPath, diagnostics);
                    break;

                case "verify":
                    verify = ParseVerify(prop.Value, configPath, diagnostics);
                    break;

                case "namespace_prefix":
                    namespacePrefix = ParseNamespacePrefix(prop.Value, configPath, diagnostics);
                    break;

                case "module_names":
                    moduleNames = ParseModuleNames(prop.Value, configPath, diagnostics);
                    break;

                case "exclude":
                    exclude = ParseExclude(prop.Value, configPath, diagnostics);
                    break;

                case "docs":
                    docs = ParseDocs(prop.Value, configPath, diagnostics);
                    break;

                default:
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.ConfigUnknownField,
                        $"Unknown field '{prop.Name}' in '{configPath}'. This field is ignored.",
                        DiagnosticSeverity.Warning,
                        FileLocation));
                    break;
            }
        }

        var config = new TrulicProjectConfig(trackerMap, severityMap, trulicLang, verify, namespacePrefix, formatting, moduleNames)
        {
            Complexity = complexity,
            Exclude = exclude,
            Docs = docs ?? DocsConfig.Default,
        };

        // Raised after the loop, so the `diagnostics` map applies wherever it
        // stands in the file.
        if (docs is not null && !docs.Renders(DocsConfig.Markdown) && !docs.Renders(DocsConfig.Html))
        {
            var noIndex = new Diagnostic(
                DiagnosticCodes.ConfigDocsWithoutIndex,
                $"'docs.formats' in '{configPath}' names neither \"markdown\" nor \"html\", so the build writes no page a reader opens.",
                DiagnosticSeverity.Warning,
                FileLocation);
            if (TryApplyOverride(noIndex, config, out var effective))
                diagnostics.Add(effective);
        }

        return config;
    }

    /// <summary>
    /// Parses <c>docs</c> (#922): an object whose <c>formats</c> is an array of
    /// <see cref="DocsConfig.AllFormats"/> values. An absent or empty list is
    /// <see cref="DocsConfig.Default"/>. Anything else is an error, because a
    /// misspelled format would silently drop docs the project expects.
    /// </summary>
    private static DocsConfig? ParseDocs(JsonElement element, string configPath, List<Diagnostic> diagnostics)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ConfigJsonParseError,
                $"'docs' in '{configPath}' must be an object.",
                DiagnosticSeverity.Error,
                FileLocation));
            return null;
        }

        var valid = string.Join(", ", DocsConfig.AllFormats.Select(f => $"\"{f}\""));
        List<string>? formats = null;
        foreach (var prop in element.EnumerateObject())
        {
            if (prop.Name != "formats")
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.ConfigUnknownField,
                    $"Unknown field 'docs.{prop.Name}' in '{configPath}'. This field is ignored.",
                    DiagnosticSeverity.Warning,
                    FileLocation));
                continue;
            }

            if (prop.Value.ValueKind != JsonValueKind.Array)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.ConfigJsonParseError,
                    $"'docs.formats' in '{configPath}' must be an array of formats: {valid}.",
                    DiagnosticSeverity.Error,
                    FileLocation));
                return null;
            }

            formats = [];
            foreach (var item in prop.Value.EnumerateArray())
            {
                var format = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
                if (format is null || !DocsConfig.AllFormats.Contains(format, StringComparer.Ordinal))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.ConfigJsonParseError,
                        $"'docs.formats' in '{configPath}' holds {item.GetRawText()}, which is not a format. Valid: {valid}.",
                        DiagnosticSeverity.Error,
                        FileLocation));
                    return null;
                }
                if (!formats.Contains(format, StringComparer.Ordinal))
                    formats.Add(format);
            }
        }

        return formats is null || formats.Count == 0 ? null : new DocsConfig(formats);
    }

    /// <summary>
    /// Parses <c>exclude</c> (#922): an array of <see cref="SourceGlob"/>
    /// strings. A malformed list or glob is a hard error (TRULIC4010), because
    /// a source set built without it would hold the files it was meant to drop.
    /// </summary>
    private static List<SourceGlob> ParseExclude(
        JsonElement element,
        string configPath,
        List<Diagnostic> diagnostics)
    {
        void Invalid(string message) => diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ConfigInvalidExclude,
            $"{message} in '{configPath}'.",
            DiagnosticSeverity.Error,
            FileLocation));

        if (element.ValueKind != JsonValueKind.Array)
        {
            Invalid("'exclude' must be an array of glob strings");
            return [];
        }

        var globs = new List<SourceGlob>();
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                Invalid("Each 'exclude' entry must be a glob string");
                continue;
            }

            var pattern = item.GetString()!;
            if (SourceGlob.TryParse(pattern, out var error) is { } glob)
                globs.Add(glob);
            else
                Invalid($"Exclude glob '{pattern}' {error}");
        }

        return globs;
    }

    /// <summary>
    /// Parses the <c>module_names</c> section (ADR-0014). <c>mode</c> is
    /// required and must be <c>"declared"</c> or <c>"folders"</c>. <c>root</c>
    /// and <c>prefix</c> are optional strings (<c>prefix</c> must be a valid
    /// dotted identifier). Because the section selects how module identity is
    /// formed, any malformation is a hard error (TRULIC4009) — the section
    /// yields null (declared behavior) so the rest of the config still loads,
    /// but the error gates the build.
    /// </summary>
    private static ModuleNamesConfig? ParseModuleNames(
        JsonElement element,
        string configPath,
        List<Diagnostic> diagnostics)
    {
        void Invalid(string message) => diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ConfigInvalidModuleNames,
            $"{message} in '{configPath}'.",
            DiagnosticSeverity.Error,
            FileLocation));

        if (element.ValueKind != JsonValueKind.Object)
        {
            Invalid("'module_names' must be an object with a 'mode' of \"declared\" or \"folders\"");
            return null;
        }

        ModuleNamesMode? mode = null;
        string? root = null;
        string? prefix = null;

        foreach (var prop in element.EnumerateObject())
        {
            switch (prop.Name)
            {
                case "mode":
                    if (prop.Value.ValueKind != JsonValueKind.String)
                    {
                        Invalid("'module_names.mode' must be a string (\"declared\" or \"folders\")");
                        return null;
                    }
                    switch (prop.Value.GetString())
                    {
                        case "declared":
                            mode = ModuleNamesMode.Declared;
                            break;
                        case "folders":
                            mode = ModuleNamesMode.Folders;
                            break;
                        case var other:
                            Invalid($"Invalid module_names.mode '{other}'. Expected \"declared\" or \"folders\"");
                            return null;
                    }
                    break;

                case "root":
                    if (prop.Value.ValueKind != JsonValueKind.String)
                    {
                        Invalid("'module_names.root' must be a string");
                        return null;
                    }
                    root = prop.Value.GetString();
                    break;

                case "prefix":
                    if (prop.Value.ValueKind != JsonValueKind.String)
                    {
                        Invalid("'module_names.prefix' must be a string");
                        return null;
                    }
                    prefix = prop.Value.GetString();
                    if (!IsValidNamespacePrefix(prefix!))
                    {
                        Invalid($"Invalid module_names.prefix '{prefix}'. Expected dot-separated " +
                            "identifier segments matching [A-Za-z_][A-Za-z0-9_]*");
                        return null;
                    }
                    break;

                default:
                    Invalid($"Unknown field 'module_names.{prop.Name}'");
                    return null;
            }
        }

        if (mode is null)
        {
            Invalid("'module_names' requires a 'mode' of \"declared\" or \"folders\"");
            return null;
        }

        return new ModuleNamesConfig(mode.Value, root, prefix);
    }

    /// <summary>
    /// Parses the <c>formatting</c> section (#217): the two knobs
    /// <c>lineWidth</c> (positive int, default 100) and <c>indentStyle</c>
    /// (one of <c>Tab</c> / <c>Spaces2</c> / <c>Spaces4</c>, default
    /// <c>Spaces4</c>). An invalid value produces a diagnostic and that field
    /// falls back to its default; the section as a whole still loads.
    /// </summary>
    private static FormattingOptions ParseFormatting(
        JsonElement element,
        string configPath,
        List<Diagnostic> diagnostics)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ConfigJsonParseError,
                $"'formatting' in '{configPath}' must be an object.",
                DiagnosticSeverity.Error,
                FileLocation));
            return FormattingOptions.Default;
        }

        var lineWidth = FormattingOptions.Default.LineWidth;
        var indentStyle = FormattingOptions.Default.IndentStyle;

        foreach (var prop in element.EnumerateObject())
        {
            switch (prop.Name)
            {
                case "lineWidth":
                    if (prop.Value.ValueKind != JsonValueKind.Number ||
                        !prop.Value.TryGetInt32(out var n) ||
                        n < 1)
                    {
                        diagnostics.Add(new Diagnostic(
                            DiagnosticCodes.ConfigJsonParseError,
                            $"'formatting.lineWidth' in '{configPath}' must be a positive integer. Using the default ({lineWidth}).",
                            DiagnosticSeverity.Error,
                            FileLocation));
                        continue;
                    }
                    lineWidth = n;
                    break;

                case "indentStyle":
                    if (prop.Value.ValueKind != JsonValueKind.String ||
                        !Enum.TryParse(prop.Value.GetString(), ignoreCase: true, out IndentStyle parsed) ||
                        !Enum.IsDefined(typeof(IndentStyle), parsed))
                    {
                        diagnostics.Add(new Diagnostic(
                            DiagnosticCodes.ConfigJsonParseError,
                            $"Invalid 'formatting.indentStyle' in '{configPath}'. Expected one of: Tab, Spaces2, Spaces4. Using the default ({indentStyle}).",
                            DiagnosticSeverity.Error,
                            FileLocation));
                        continue;
                    }
                    indentStyle = parsed;
                    break;

                default:
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.ConfigUnknownField,
                        $"Unknown field 'formatting.{prop.Name}' in '{configPath}'. This field is ignored.",
                        DiagnosticSeverity.Warning,
                        FileLocation));
                    break;
            }
        }

        return new FormattingOptions(lineWidth, indentStyle);
    }

    /// <summary>
    /// Parses and validates <c>namespace_prefix</c> (#306, ADR-0006): a dotted
    /// identifier whose segments each match <c>[A-Za-z_][A-Za-z0-9_]*</c>.
    /// A malformed prefix is dropped (returns null) with a
    /// <see cref="DiagnosticCodes.ConfigInvalidNamespacePrefix"/> error so the
    /// rest of the config still loads.
    /// </summary>
    private static string? ParseNamespacePrefix(
        JsonElement element,
        string configPath,
        List<Diagnostic> diagnostics)
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ConfigInvalidNamespacePrefix,
                $"'namespace_prefix' in '{configPath}' must be a string.",
                DiagnosticSeverity.Error,
                FileLocation));
            return null;
        }

        var prefix = element.GetString()!;
        if (!IsValidNamespacePrefix(prefix))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ConfigInvalidNamespacePrefix,
                $"Invalid namespace_prefix '{prefix}' in '{configPath}'. Expected dot-separated " +
                "identifier segments matching [A-Za-z_][A-Za-z0-9_]* (e.g. \"Acme.Billing.Domain\").",
                DiagnosticSeverity.Error,
                FileLocation));
            return null;
        }

        return prefix;
    }

    /// <summary>
    /// True when <paramref name="prefix"/> is one or more identifier segments
    /// (<c>[A-Za-z_][A-Za-z0-9_]*</c>) joined by single dots.
    /// </summary>
    private static bool IsValidNamespacePrefix(string prefix)
    {
        if (string.IsNullOrEmpty(prefix))
            return false;

        foreach (var segment in prefix.Split('.'))
        {
            if (segment.Length == 0)
                return false;
            if (!IsAsciiIdentifierStart(segment[0]))
                return false;
            for (var i = 1; i < segment.Length; i++)
            {
                if (!IsAsciiIdentifierPart(segment[i]))
                    return false;
            }
        }

        return true;
    }

    private static bool IsAsciiIdentifierStart(char c) =>
        c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or '_';

    private static bool IsAsciiIdentifierPart(char c) =>
        IsAsciiIdentifierStart(c) || c is >= '0' and <= '9';

    private static ComplexityConfig? ParseComplexity(JsonElement element, string configPath, List<Diagnostic> diagnostics)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            diagnostics.Add(new Diagnostic(DiagnosticCodes.ConfigJsonParseError,
                $"'complexity' in '{configPath}' must be an object.", DiagnosticSeverity.Error, FileLocation));
            return null;
        }
        int? maximum = null;
        foreach (var property in element.EnumerateObject())
        {
            if (property.Name != "max")
            {
                diagnostics.Add(new Diagnostic(DiagnosticCodes.ConfigUnknownField,
                    $"Unknown field 'complexity.{property.Name}' in '{configPath}'. This field is ignored.",
                    DiagnosticSeverity.Warning, FileLocation));
                continue;
            }
            if (!TryComplexityMaximum(property.Value, out var value))
            {
                diagnostics.Add(new Diagnostic(DiagnosticCodes.ConfigJsonParseError,
                    $"'complexity.max' in '{configPath}' must be a positive integer.", DiagnosticSeverity.Error, FileLocation));
                continue;
            }
            maximum = value;
        }
        return new ComplexityConfig(maximum);
    }

    private static bool TryComplexityMaximum(JsonElement element, out int maximum)
    {
        maximum = 0;
        if (element.ValueKind != JsonValueKind.Number) return false;
        var token = element.GetRawText();
        if (token[0] == '-') return false;
        var exponentAt = token.IndexOf('e');
        if (exponentAt < 0) exponentAt = token.IndexOf('E');
        var mantissa = exponentAt < 0 ? token : token.Substring(0, exponentAt);
        long exponent = 0;
        if (exponentAt >= 0)
        {
            var at = exponentAt + 1;
            var negative = token[at] == '-';
            if (token[at] is '+' or '-') at++;
            for (; at < token.Length; at++)
            {
                // A nonzero coefficient cannot fit a signed 32-bit integer after an exponent larger than its entire token.
                if (exponent > token.Length + 10L) return false;
                exponent = exponent * 10 + token[at] - '0';
            }
            if (negative) exponent = -exponent;
        }
        var dot = mantissa.IndexOf('.');
        var fractionDigits = dot < 0 ? 0 : mantissa.Length - dot - 1;
        var digits = mantissa.Replace(".", "").TrimStart('0');
        if (digits.Length == 0) return false;
        var scale = exponent - fractionDigits;
        var significant = digits.Length;
        while (scale < 0 && significant > 0 && digits[significant - 1] == '0')
        {
            significant--;
            scale++;
        }
        if (scale < 0 || significant + scale > 10) return false;
        for (var at = 0; at < significant + scale; at++)
        {
            var digit = at < significant ? digits[at] - '0' : 0;
            if (maximum > (int.MaxValue - digit) / 10) return false;
            maximum = maximum * 10 + digit;
        }
        return maximum > 0;
    }

    private static VerifyConfig? ParseVerify(
        JsonElement element,
        string configPath,
        List<Diagnostic> diagnostics)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ConfigJsonParseError,
                $"'verify' in '{configPath}' must be an object.",
                DiagnosticSeverity.Error,
                FileLocation));
            return null;
        }

        int? maxParallelSmt = null;
        var collectProofEvidence = false;
        List<string>? failOn = null;
        foreach (var prop in element.EnumerateObject())
        {
            switch (prop.Name)
            {
                case "failOn":
                    failOn = ParseFailOn(prop.Value, configPath, diagnostics);
                    break;

                case "maxParallelSmt":
                    if (prop.Value.ValueKind != JsonValueKind.Number ||
                        !prop.Value.TryGetInt32(out var n) ||
                        n < 1)
                    {
                        diagnostics.Add(new Diagnostic(
                            DiagnosticCodes.ConfigJsonParseError,
                            $"'verify.maxParallelSmt' in '{configPath}' must be a positive integer.",
                            DiagnosticSeverity.Error,
                            FileLocation));
                        continue;
                    }
                    maxParallelSmt = n;
                    break;

                case "collectProofEvidence":
                    if (prop.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        diagnostics.Add(new Diagnostic(
                            DiagnosticCodes.ConfigJsonParseError,
                            $"'verify.collectProofEvidence' in '{configPath}' must be a Boolean.",
                            DiagnosticSeverity.Error,
                            FileLocation));
                        continue;
                    }
                    collectProofEvidence = prop.Value.GetBoolean();
                    break;

                default:
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.ConfigUnknownField,
                        $"Unknown field 'verify.{prop.Name}' in '{configPath}'. This field is ignored.",
                        DiagnosticSeverity.Warning,
                        FileLocation));
                    break;
            }
        }

        return new VerifyConfig(maxParallelSmt, collectProofEvidence, failOn);
    }

    /// <summary>
    /// <c>verify.failOn</c>: an array of state names from
    /// <see cref="VerifyConfig.FailOnStates"/>. The list replaces the default
    /// set, so <c>[]</c> fails on no state. Anything else is an error, because a
    /// misspelled state would otherwise drop out of the gate unnoticed.
    /// </summary>
    private static List<string>? ParseFailOn(JsonElement value, string configPath, List<Diagnostic> diagnostics)
    {
        var valid = string.Join(", ", VerifyConfig.FailOnStates.Select(s => $"\"{s}\""));
        if (value.ValueKind != JsonValueKind.Array)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ConfigJsonParseError,
                $"'verify.failOn' in '{configPath}' must be an array of states: {valid}.",
                DiagnosticSeverity.Error,
                FileLocation));
            return null;
        }

        var states = new List<string>();
        foreach (var item in value.EnumerateArray())
        {
            var state = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
            if (state is null || !VerifyConfig.FailOnStates.Contains(state, StringComparer.Ordinal))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.ConfigJsonParseError,
                    $"'verify.failOn' in '{configPath}' holds {item.GetRawText()}, which is not a state. Valid: {valid}.",
                    DiagnosticSeverity.Error,
                    FileLocation));
                return null;
            }
            if (!states.Contains(state, StringComparer.Ordinal))
                states.Add(state);
        }
        return states;
    }

    private static string? ParseTrulicLang(
        JsonElement element,
        string configPath,
        List<Diagnostic> diagnostics)
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ConfigJsonParseError,
                $"'trulic_lang' in '{configPath}' must be a string.",
                DiagnosticSeverity.Error,
                FileLocation));
            return null;
        }

        // Informational field pre-1.0: the compiler reads it but does not gate
        // compilation on it. Future tooling may use this for compatibility
        // diagnostics or migrations.
        return element.GetString();
    }

    private static void ParseTrackers(
        JsonElement element,
        string configPath,
        Dictionary<string, string> trackers,
        List<Diagnostic> diagnostics)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ConfigJsonParseError,
                $"'trackers' in '{configPath}' must be an object.",
                DiagnosticSeverity.Error,
                FileLocation));
            return;
        }

        foreach (var prop in element.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.String)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.ConfigJsonParseError,
                    $"Tracker value for '{prop.Name}' in '{configPath}' must be a string.",
                    DiagnosticSeverity.Error,
                    FileLocation));
                continue;
            }

            var url = prop.Value.GetString()!;
            if (!url.Contains("{id}"))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.ConfigTrackerMissingIdPlaceholder,
                    $"Tracker URL for '{prop.Name}' in '{configPath}' is missing the '{{id}}' placeholder.",
                    DiagnosticSeverity.Error,
                    FileLocation));
                continue;
            }

            trackers[prop.Name] = url;
        }
    }

    private static void ParseDiagnostics(
        JsonElement element,
        string configPath,
        Dictionary<string, ConfigSeverityOverride> severities,
        List<Diagnostic> diagnostics)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ConfigJsonParseError,
                $"'diagnostics' in '{configPath}' must be an object.",
                DiagnosticSeverity.Error,
                FileLocation));
            return;
        }

        // Collect all valid TRULIC codes once for forward-compat warnings.
        var knownCodes = KnownDiagnosticCodes.Value;

        foreach (var prop in element.EnumerateObject())
        {
            var code = prop.Name;

            if (prop.Value.ValueKind != JsonValueKind.String)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.ConfigInvalidSeverityValue,
                    $"Severity for '{code}' in '{configPath}' must be a string.",
                    DiagnosticSeverity.Error,
                    FileLocation));
                continue;
            }

            var raw = prop.Value.GetString()!;
            if (!TryParseSeverity(raw, out var severity))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.ConfigInvalidSeverityValue,
                    $"Invalid severity '{raw}' for '{code}' in '{configPath}'. Expected one of: error, warning, info, none.",
                    DiagnosticSeverity.Error,
                    FileLocation));
                continue;
            }

            if (!knownCodes.Contains(code))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.ConfigUnknownDiagnosticCode,
                    $"Unknown diagnostic code '{code}' in '{configPath}'. This override is ignored.",
                    DiagnosticSeverity.Warning,
                    FileLocation));
                continue;
            }

            if (!IsOverridable(code))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.ConfigNonOverridableDiagnosticCode,
                    $"Diagnostic '{code}' cannot be overridden (syntax, semantic, and soundness-floor diagnostics are locked). This override is ignored.",
                    DiagnosticSeverity.Warning,
                    FileLocation));
                continue;
            }

            severities[code] = severity;
        }
    }

    /// <summary>
    /// Apply severity overrides from <paramref name="config"/> to a list of diagnostics.
    /// Diagnostics overridden to <see cref="ConfigSeverityOverride.None"/> are removed.
    /// </summary>
    public static IReadOnlyList<Diagnostic> ApplyOverrides(
        IReadOnlyList<Diagnostic> diagnostics,
        TrulicProjectConfig config)
    {
        if (config.Diagnostics.Count == 0)
            return diagnostics;

        var result = new List<Diagnostic>(diagnostics.Count);
        foreach (var d in diagnostics)
            if (TryApplyOverride(d, config, out var adjusted))
                result.Add(adjusted);
        return result;
    }

    /// <summary>
    /// Module-attributed overload of <see cref="ApplyOverrides(IReadOnlyList{Diagnostic}, TrulicProjectConfig)"/>:
    /// applies the same severity overrides while preserving each diagnostic's
    /// owning module, so multi-file consumers can still route the surviving
    /// diagnostics to the correct source file.
    /// </summary>
    public static IReadOnlyList<Analysis.ModuleDiagnostic> ApplyOverrides(
        IReadOnlyList<Analysis.ModuleDiagnostic> diagnostics,
        TrulicProjectConfig config)
    {
        if (config.Diagnostics.Count == 0)
            return diagnostics;

        var result = new List<Analysis.ModuleDiagnostic>(diagnostics.Count);
        foreach (var md in diagnostics)
            if (TryApplyOverride(md.Diagnostic, config, out var adjusted))
                result.Add(adjusted == md.Diagnostic ? md : md with { Diagnostic = adjusted });
        return result;
    }

    /// <summary>
    /// Applies any configured severity override to <paramref name="diagnostic"/>.
    /// Returns false when the diagnostic is overridden to
    /// <see cref="ConfigSeverityOverride.None"/> (i.e. should be dropped);
    /// otherwise sets <paramref name="result"/> to the diagnostic with its
    /// (possibly adjusted) severity. Public because every override consumer —
    /// the CLI, the source generator — must apply the same
    /// <c>ConfigSeverityPolicy</c> decision rather than keep its own copy (#234).
    /// A locked code (<c>ConfigSeverityPolicy.IsOverridable</c> false) keeps
    /// its severity whatever <paramref name="config"/> says: the loader
    /// refuses such an override with TRULIC4006, and a config built in code
    /// that holds one is refused here too (#1276 pass 9, N23).
    /// </summary>
    public static bool TryApplyOverride(
        Diagnostic diagnostic, TrulicProjectConfig config, out Diagnostic result)
    {
        if (config.Diagnostics.TryGetValue(diagnostic.Code, out var overrideSeverity)
            && IsOverridable(diagnostic.Code))
        {
            var effect = ConfigSeverityPolicy.ConfigSeverityPolicyFunctions
                .ApplyOverride(ToPolicy(overrideSeverity));
            if (effect is ConfigSeverityPolicy.OverrideEffect.Variants.Adjusted adjusted)
            {
                result = diagnostic with { Severity = FromPolicy(adjusted.Severity) };
                return true;
            }
            result = diagnostic;
            return false; // Dropped
        }

        result = diagnostic;
        return true;
    }

    // -------------------------------------------------------------------------
    // Thin adapters onto the policy compiled from ConfigSeverityPolicy.trulic
    // (the checked-in bootstrap snapshot under Generated/, ADR-0018). The
    // decisions live in the Trulic module; these methods translate vocabulary.
    // -------------------------------------------------------------------------

    private static bool TryParseSeverity(string value, out ConfigSeverityOverride result)
    {
        if (ConfigSeverityPolicy.ConfigSeverityPolicyFunctions.ParseSeverityToken(value)
            is ConfigSeverityPolicy.SeverityParse.Variants.Recognized recognized)
        {
            result = FromPolicy(recognized.Value);
            return true;
        }
        result = (ConfigSeverityOverride)(-1);
        return false;
    }

    /// <summary>
    /// Which codes accept a trulic.json override is decided by
    /// <c>ConfigSeverityPolicy.IsOverridable</c> over the code's thousands
    /// band (with the documented TRULIC2051 / TRULIC3011 exceptions); this
    /// adapter only extracts the band digit from the code string.
    /// </summary>
    private static bool IsOverridable(string code)
    {
        var band = code.StartsWith("TRULIC", StringComparison.Ordinal)
            && code.Length > 6 && code[6] >= '0' && code[6] <= '9'
            ? code[6] - '0'
            : 0;
        return ConfigSeverityPolicy.ConfigSeverityPolicyFunctions.IsOverridable(band, code);
    }

    private static ConfigSeverityPolicy.ConfigSeverity ToPolicy(ConfigSeverityOverride o) => o switch
    {
        ConfigSeverityOverride.Error => ConfigSeverityPolicy.ConfigSeverity.Error,
        ConfigSeverityOverride.Warning => ConfigSeverityPolicy.ConfigSeverity.Warning,
        ConfigSeverityOverride.Info => ConfigSeverityPolicy.ConfigSeverity.Info,
        _ => ConfigSeverityPolicy.ConfigSeverity.Suppressed,
    };

    private static ConfigSeverityOverride FromPolicy(ConfigSeverityPolicy.ConfigSeverity severity) => severity switch
    {
        ConfigSeverityPolicy.ConfigSeverity.Variants.Error => ConfigSeverityOverride.Error,
        ConfigSeverityPolicy.ConfigSeverity.Variants.Warning => ConfigSeverityOverride.Warning,
        ConfigSeverityPolicy.ConfigSeverity.Variants.Info => ConfigSeverityOverride.Info,
        _ => ConfigSeverityOverride.None,
    };

    private static DiagnosticSeverity FromPolicy(ConfigSeverityPolicy.RenderedSeverity severity) => severity switch
    {
        ConfigSeverityPolicy.RenderedSeverity.Variants.Error => DiagnosticSeverity.Error,
        ConfigSeverityPolicy.RenderedSeverity.Variants.Warning => DiagnosticSeverity.Warning,
        _ => DiagnosticSeverity.Info,
    };

    private static readonly Lazy<HashSet<string>> KnownDiagnosticCodes = new(BuildKnownCodes);

    private static HashSet<string> BuildKnownCodes()
    {
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in typeof(DiagnosticCodes)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
        {
            if (field.IsLiteral && field.FieldType == typeof(string))
                codes.Add((string)field.GetRawConstantValue()!);
        }
        return codes;
    }
}
