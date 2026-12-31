using System.Globalization;

namespace Trulic.Compiler.Config;

/// <summary>One setting of <c>trulic.json</c>, by the path of its key.</summary>
public sealed record EffectiveSetting(string Name, string Value)
{
    /// <summary>The settings of a project that differ from their default and that can change its library, its evidence or
    /// which result stops the build. The pages, the canonical format and the tracker links can change none of those.</summary>
    public static IReadOnlyList<EffectiveSetting> Of(TrulicProjectConfig config)
    {
        if (config is null) throw new ArgumentNullException(nameof(config));
        var settings = new List<EffectiveSetting>();
        void Add<T>(string name, T value, T standard, Func<T, string>? text = null)
        {
            if (!EqualityComparer<T>.Default.Equals(value, standard))
                settings.Add(new(name, text is null ? Convert.ToString(value, CultureInfo.InvariantCulture) ?? "" : text(value)));
        }

        Add("layout", config.Layout, ProjectLayout.Library, _ => "in-host");
        Add("namespace_prefix", config.NamespacePrefix, null);
        Add("boundary.casing", config.Boundary.Casing, BoundaryCasing.Pascal, _ => "camel");
        Add("module_names.mode", config.ModuleNames?.Mode ?? ModuleNamesMode.Declared, ModuleNamesMode.Declared, _ => "folders");
        Add("module_names.root", config.ModuleNames?.Root, null);
        Add("module_names.prefix", config.ModuleNames?.Prefix, null);
        // The library names the types of a referenced project, and reads their fields, by the settings of that project.
        Add("references.namespace_prefix", ByValue((config.ReferencePrefixes ?? new Dictionary<string, string?>()).Where(entry => !string.IsNullOrEmpty(entry.Value))
            .Select(entry => (entry.Key, entry.Value!))), "");
        Add("references.boundary.casing", ByValue((config.ReferenceBoundaries ?? new Dictionary<string, BoundaryConfig>()).Where(entry => entry.Value.Casing != BoundaryCasing.Pascal)
            .Select(entry => (entry.Key, "camel"))), "");
        Add("complexity.max", config.Complexity?.Max, null);
        Add("verify.failOn", string.Join(", ", (config.Verify?.FailOn ?? VerifyConfig.DefaultFailOn).OrderBy(state => state, StringComparer.Ordinal)),
            string.Join(", ", VerifyConfig.DefaultFailOn.OrderBy(state => state, StringComparer.Ordinal)), text => text.Length == 0 ? "none" : text);
        var explore = config.Verify?.Explore ?? new ExplorationConfig();
        var standard = new ExplorationConfig();
        Add("verify.explore.rule", explore.Rule, standard.Rule);
        Add("verify.explore.budget", explore.Budget, standard.Budget);
        Add("verify.explore.seed", explore.Seed, standard.Seed);
        Add("verify.explore.engines", explore.Engines, standard.Engines);
        Add("verify.explore.claims", explore.Claims, standard.Claims, _ => "false");
        Add("verify.discover", config.Verify?.Discover ?? true, true, _ => "false");
        foreach (var (code, severity) in config.Diagnostics.OrderBy(entry => entry.Key, StringComparer.Ordinal).Select(entry => (entry.Key, entry.Value)))
            settings.Add(new($"diagnostics.{code}", severity.ToString().ToLowerInvariant()));
        return settings;
    }

    private static string ByValue(IEnumerable<(string Module, string Value)> settings) => string.Join("; ", settings
        .GroupBy(setting => setting.Value, StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal)
        .Select(group => $"{group.Key} for {string.Join(", ", group.Select(setting => setting.Module).OrderBy(module => module, StringComparer.Ordinal))}"));

    /// <summary>The digest of the settings, for a comparison of two builds.</summary>
    public static string DigestOf(IEnumerable<EffectiveSetting> settings) =>
        Digest.OfParts(settings.Select(setting => $"{setting.Name}={setting.Value}"));
}
