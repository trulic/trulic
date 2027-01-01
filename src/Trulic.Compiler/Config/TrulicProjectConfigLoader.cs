using System.IO;
using System.Text.Json;
using Trulic.Compiler.Config.ProjectPolicy;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Config;

public static class TrulicProjectConfigLoader
{
    public const string FileName = "trulic.json";

    private static readonly SourceLocation FileLocation = new(0, 0);

    public static Diagnostic NoProjectConfigForGenerator() => new Diagnostic(
        DiagnosticCodes.GeneratorNoProjectConfig,
        "No trulic.json was found above this project, up to the folder that holds .git, so the Trulic sources build with the default settings. Run 'trulic init' to create one, or add TRULIC4011 to NoWarn.",
        DiagnosticSeverity.Warning,
        FileLocation);

    public static (TrulicProjectConfig Config, IReadOnlyList<Diagnostic> Diagnostics)
        Discover(string startPath)
    {
        var candidate = FindConfigFile(startPath);
        return candidate is null ? (TrulicProjectConfig.Empty, []) : Load(candidate);
    }

    public static string? FindConfigFile(string startPath)
    {
        if (string.IsNullOrEmpty(startPath))
            return null;

        var fullPath = Path.GetFullPath(startPath);
        var dir = File.Exists(fullPath)
            ? Path.GetDirectoryName(fullPath)
            : fullPath;

        while (dir is not null)
        {
            var candidate = Path.Combine(dir, FileName);
            if (File.Exists(candidate))
                return candidate;

            var git = Path.Combine(dir, ".git");
            if (Directory.Exists(git) || File.Exists(git))
                break;

            dir = Path.GetDirectoryName(dir);
        }

        return null;
    }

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
            ReportRepeatedKeys(doc.RootElement, "", sourceName, diagnostics);
            var config = ParseRoot(doc.RootElement, sourceName, diagnostics);
            return (config, diagnostics);
        }
    }

    /// <summary>JSON keeps the last value of a repeated key, so the earlier setting would have no effect.</summary>
    private static void ReportRepeatedKeys(JsonElement element, string path, string sourceName, List<Diagnostic> diagnostics)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                ReportRepeatedKeys(item, path, sourceName, diagnostics);
            return;
        }
        if (element.ValueKind != JsonValueKind.Object)
            return;
        foreach (var keys in element.EnumerateObject().GroupBy(property => property.Name, StringComparer.Ordinal))
        {
            var key = path.Length == 0 ? keys.Key : $"{path}.{keys.Key}";
            if (keys.Skip(1).Any())
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.ConfigJsonParseError,
                    $"'{key}' occurs more than once in '{sourceName}'. Keep one of them.",
                    DiagnosticSeverity.Error,
                    FileLocation));
            foreach (var property in keys)
                ReportRepeatedKeys(property.Value, key, sourceName, diagnostics);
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
        BoundaryConfig? boundary = null;
        ProjectLayout layout = ProjectLayout.Library;
        ComplexityConfig? complexity = null;
        List<string>? projects = null;
        List<string> references = [];
        var written = new List<string>();

        foreach (var prop in root.EnumerateObject())
        {
            if (prop.Name != "$schema")
                written.Add(prop.Name);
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

                case "boundary":
                    boundary = ParseBoundary(prop.Value, configPath, diagnostics);
                    break;

                case "layout":
                    layout = ParseLayout(prop.Value, configPath, diagnostics);
                    break;

                case "projects":
                    projects = ParseFolders(prop.Value, "projects", DiagnosticCodes.ConfigInvalidProjects, configPath, diagnostics);
                    break;

                case "references":
                    references = ParseFolders(prop.Value, "references", DiagnosticCodes.ConfigInvalidReference, configPath, diagnostics);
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
            Boundary = boundary ?? BoundaryConfig.Default,
            Layout = layout,
            Projects = projects,
            References = references,
            WrittenKeys = written,
        };

        if (ProjectPolicyFunctions.InvalidProjectSetting(projects is not null, "references", references.Count > 0))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ConfigInvalidProjects,
                $"'{configPath}' lists both 'projects' and 'references'. A workspace owns no module, so it references no project: move 'references' into the member that imports from them.",
                DiagnosticSeverity.Error,
                FileLocation));
        }

        if (ProjectPolicyFunctions.InvalidProjectSetting(projects is not null, "layout", written.Contains("layout")))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ConfigInvalidLayout,
                $"'{configPath}' sets both 'projects' and 'layout'. A workspace owns no host unit, so it sets no 'layout': set 'layout' on each member project instead.",
                DiagnosticSeverity.Error,
                FileLocation));
        }

        if (docs is not null && ProjectPolicyFunctions.MissingIndex(Runtime.TrulicList.From(docs.Formats)))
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

    private static BoundaryConfig? ParseBoundary(JsonElement element, string configPath, List<Diagnostic> diagnostics)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ConfigInvalidBoundary,
                $"'boundary' in '{configPath}' must be an object.",
                DiagnosticSeverity.Error,
                FileLocation));
            return null;
        }

        var casing = BoundaryCasing.Pascal;
        foreach (var prop in element.EnumerateObject())
        {
            if (prop.Name != "casing")
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.ConfigUnknownField,
                    $"Unknown field 'boundary.{prop.Name}' in '{configPath}'. This field is ignored.",
                    DiagnosticSeverity.Warning,
                    FileLocation));
                continue;
            }
            if (prop.Value.ValueKind != JsonValueKind.String)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.ConfigInvalidBoundary,
                    $"'boundary.casing' in '{configPath}' must be \"pascal\" or \"camel\".",
                    DiagnosticSeverity.Error,
                    FileLocation));
                continue;
            }
            var raw = prop.Value.GetString();
            if (string.Equals(raw, "pascal", StringComparison.Ordinal))
                casing = BoundaryCasing.Pascal;
            else if (string.Equals(raw, "camel", StringComparison.Ordinal))
                casing = BoundaryCasing.Camel;
            else
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.ConfigInvalidBoundary,
                    $"Invalid 'boundary.casing' value '{raw}' in '{configPath}'. Expected \"pascal\" or \"camel\".",
                    DiagnosticSeverity.Error,
                    FileLocation));
        }

        return new BoundaryConfig(casing);
    }

    private static ProjectLayout ParseLayout(JsonElement element, string configPath, List<Diagnostic> diagnostics)
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ConfigInvalidLayout,
                $"'layout' in '{configPath}' must be \"library\" or \"in-host\".",
                DiagnosticSeverity.Error,
                FileLocation));
            return ProjectLayout.Library;
        }

        var raw = element.GetString();
        if (string.Equals(raw, "library", StringComparison.Ordinal))
            return ProjectLayout.Library;
        if (string.Equals(raw, "in-host", StringComparison.Ordinal))
            return ProjectLayout.InHost;

        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ConfigInvalidLayout,
            $"Invalid 'layout' value '{raw}' in '{configPath}'. Expected \"library\" or \"in-host\".",
            DiagnosticSeverity.Error,
            FileLocation));
        return ProjectLayout.Library;
    }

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
        string? source = null;
        foreach (var prop in element.EnumerateObject())
        {
            if (prop.Name == "source")
            {
                source = prop.Value.ValueKind == JsonValueKind.String ? StringOrNull(prop.Value) : null;
                if (!DocsConfig.IsSourceMode(source))
                    diagnostics.Add(new Diagnostic(DiagnosticCodes.ConfigJsonParseError,
                        $"'docs.source' in '{configPath}' must be \"none\", \"links\" or \"embedded\".",
                        DiagnosticSeverity.Error, FileLocation));
                continue;
            }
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

        return new DocsConfig(formats is { Count: > 0 } ? formats : DocsConfig.Default.Formats) { Source = source };
    }

    /// <summary>The string, or null when its escapes do not decode to valid UTF-16 (a lone surrogate).</summary>
    private static string? StringOrNull(JsonElement item)
    {
        try
        {
            return item.GetString();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static List<string> ParseFolders(
        JsonElement element, string key, string code, string configPath, List<Diagnostic> diagnostics)
    {
        void Invalid(string message) => diagnostics.Add(new Diagnostic(
            code, $"{message} in '{configPath}'.", DiagnosticSeverity.Error, FileLocation));

        if (element.ValueKind != JsonValueKind.Array)
        {
            Invalid($"'{key}' must be an array of folder paths");
            return [];
        }

        var folders = new List<string>();
        foreach (var item in element.EnumerateArray())
        {
            var raw = item.ValueKind == JsonValueKind.String ? StringOrNull(item) : null;
            var folder = raw is null ? null : ProjectFolders.Normalize(raw);
            if (folder is null)
            {
                Invalid($"Each '{key}' entry must be a relative folder path, such as \"src/Billing\"; {item.GetRawText()} is not");
                continue;
            }
            if (folders.Contains(folder, StringComparer.Ordinal))
            {
                Invalid($"'{key}' lists the folder '{folder}' twice");
                continue;
            }
            folders.Add(folder);
        }
        return folders;
    }

    /// <summary>A member's settings over its workspace's (ADR-0050): a map merges by entry and the member's
    /// entry wins, any other key the member writes replaces the workspace's, and the keys that name files or
    /// folders of one file stay its own.</summary>
    public static TrulicProjectConfig Inherit(TrulicProjectConfig workspace, TrulicProjectConfig member)
    {
        Source Origin(string key, bool? written = null) =>
            ProjectPolicyFunctions.Setting(key, written ?? member.WrittenKeys.Contains(key));

        TrulicProjectConfig Read(string key, bool? written = null) => Origin(key, written) switch
        {
            Source.Member => member,
            Source.Workspace => workspace,
            _ => throw new InvalidOperationException($"'{key}' requires a map."),
        };

        IReadOnlyDictionary<string, T> Map<T>(string key,
            Func<TrulicProjectConfig, IReadOnlyDictionary<string, T>> read)
        {
            if (Origin(key) != Source.Merge) return read(Read(key));
            var entries = new Dictionary<string, T>(StringComparer.Ordinal);
            foreach (var entry in read(workspace).Concat(read(member)))
                entries[entry.Key] = entry.Value;
            return entries;
        }

        return new TrulicProjectConfig(
            Map("trackers", c => c.Trackers),
            Map("diagnostics", c => c.Diagnostics),
            Read("trulic_lang").TrulicLang,
            Read("verify").Verify,
            Read("namespace_prefix").NamespacePrefix,
            Read("formatting").Formatting,
            Read("module_names").ModuleNames)
        {
            Complexity = Read("complexity").Complexity,
            Docs = Read("docs").Docs with
            {
                Source = Read("docs.source", member.Docs.Source is not null).Docs.Source,
                MemberSource = member.Docs.Source,
            },
            Boundary = Read("boundary").Boundary,
            Layout = Read("layout").Layout,
            Exclude = Read("exclude").Exclude,
            References = Read("references").References,
            Projects = Read("projects").Projects,
            WrittenKeys = member.WrittenKeys,
        };
    }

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
        ExplorationConfig? explore = null;
        var discover = true;
        foreach (var prop in element.EnumerateObject())
        {
            switch (prop.Name)
            {
                case "explore":
                    explore = ParseExploration(prop.Value, configPath, diagnostics);
                    break;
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

                case "discover":
                    if (prop.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        diagnostics.Add(new Diagnostic(
                            DiagnosticCodes.ConfigJsonParseError,
                            $"'verify.discover' in '{configPath}' must be a Boolean.",
                            DiagnosticSeverity.Error,
                            FileLocation));
                        continue;
                    }
                    discover = prop.Value.GetBoolean();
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

        return new VerifyConfig(maxParallelSmt, collectProofEvidence, failOn) { Explore = explore, Discover = discover };
    }

    private static ExplorationConfig? ParseExploration(JsonElement element, string path, List<Diagnostic> diagnostics)
    {
        void Invalid(string detail) => diagnostics.Add(new Diagnostic(DiagnosticCodes.ConfigJsonParseError,
            $"'verify.explore' in '{path}' {detail}.", DiagnosticSeverity.Error, FileLocation));

        if (element.ValueKind != JsonValueKind.Object)
        {
            Invalid("must be an object");
            return null;
        }
        var config = new ExplorationConfig();
        foreach (var field in element.EnumerateObject())
        {
            var value = field.Value;
            switch (field.Name)
            {
                case "rule" when value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()):
                    config = config with { Rule = value.GetString() };
                    break;
                case "budget" when value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var budget)
                    && budget is >= 1 and <= ExplorationConfig.MaximumBudget:
                    config = config with { Budget = budget };
                    break;
                case "seed" when value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var seed) && seed >= 0:
                    config = config with { Seed = seed };
                    break;
                case "engines" when value.ValueKind == JsonValueKind.String && value.GetString() is "both" or "evaluator":
                    config = config with { Engines = value.GetString()! };
                    break;
                case "claims" when value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                    config = config with { Claims = value.GetBoolean() };
                    break;
                default:
                    Invalid($"has an unknown field or invalid value for '{field.Name}'");
                    break;
            }
        }
        return config;
    }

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

    /// <summary>Whether a <c>diagnostics</c> entry may change the severity of <paramref name="code"/>.</summary>
    public static bool IsOverridable(string code)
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
