using System.Globalization;
using System.Text.RegularExpressions;

static class Resources
{
    public static string Describe(string text)
    {
        var samples = text.ReplaceLineEndings("\n").Split("sample=", StringSplitOptions.RemoveEmptyEntries);
        string? Scope(string sample) => sample.Split('\n').FirstOrDefault(l => l.StartsWith("cgroup_v2_path=/", StringComparison.Ordinal));
        var sameScope = samples.Length > 0 && Scope(samples[0]) is not null && samples.All(s => Scope(s) == Scope(samples[0]));
        string Section(string sample, string name) => Regex.Match(sample, @"(?m)^\[" + Regex.Escape(name) + @"\]\n([^\[]*)").Groups[1].Value;
        long? Number(string value) => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= 0 ? n : null;
        long? Counter(string sample, string section, string name) => Number(Regex.Match(Section(sample, section), @"(?m)^" + Regex.Escape(name) + @" (\d+)\s*$").Groups[1].Value);
        long? Pressure(string sample, string section) => Number(Regex.Match(Section(sample, section), @"(?m)^some .*\btotal=(\d+)\s*$").Groups[1].Value);
        string Delta(Func<string, long?> read, bool scopeValid)
        {
            var values = samples.Select(read).ToArray();
            if (!scopeValid || values.Length < 2 || values.Any(v => v is null)) return "unknown";
            for (var i = 1; i < values.Length; i++)
                if (values[i] < values[i - 1]) return "unknown";
            return (values[^1]!.Value - values[0]!.Value).ToString(CultureInfo.InvariantCulture);
        }
        string Gauge(Func<string, long?> read, bool valid, bool maximum)
        {
            var values = samples.Select(s => valid ? read(s) : null).ToArray();
            var known = values.Where(v => v.HasValue).Select(v => v!.Value).ToArray();
            return $"{(known.Length == 0 ? "unknown" : (maximum ? known.Max() : known.Min()).ToString(CultureInfo.InvariantCulture))} (unknown snapshots={values.Count(v => v is null)})";
        }
        string Io(string counter)
        {
            var rows = samples.Select(s => Section(s, "cgroup/io.stat").Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToArray()).ToArray();
            if (!sameScope || rows.Length < 2 || rows.Any(r => r.Length == 0)) return "unknown";
            var devices = rows[0].Select(r => r[0]).Order(StringComparer.Ordinal).ToArray();
            if (devices.Distinct().Count() != devices.Length || rows.Any(r => !r.Select(v => v[0]).Order(StringComparer.Ordinal).SequenceEqual(devices))) return "unknown";
            long sum = 0;
            foreach (var device in devices)
            {
                var values = rows.Select(r => Number(r.Single(v => v[0] == device).Skip(1).FirstOrDefault(v => v.StartsWith(counter + "=", StringComparison.Ordinal))?.Split('=')[1] ?? "")).ToArray();
                if (values.Any(v => v is null)) return "unknown";
                for (var i = 1; i < values.Length; i++) if (values[i] < values[i - 1]) return "unknown";
                try { sum = checked(sum + values[^1]!.Value - values[0]!.Value); }
                catch (OverflowException) { return "unknown"; }
            }
            return sum.ToString(CultureInfo.InvariantCulture);
        }
        var uptime = samples.Select(s => double.TryParse(Regex.Match(s, @"(?m)^uptime=([\d.]+) ").Groups[1].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) ? (double?)value : null).ToArray();
        var sameVm = uptime.Length > 0 && uptime.All(v => v.HasValue) && uptime.Zip(uptime.Skip(1)).All(pair => pair.First <= pair.Second);
        var cpu = Delta(s => Counter(s, "cgroup/cpu.stat", "usage_usec"), sameScope);
        var throttled = Delta(s => Counter(s, "cgroup/cpu.stat", "nr_throttled"), sameScope);
        var memory = Gauge(s => Number(Section(s, "cgroup/memory.current").Trim()), sameScope, maximum: true);
        var available = Gauge(s => Number(Regex.Match(Section(s, "vm/meminfo"), @"(?m)^MemAvailable:\s+(\d+) kB").Groups[1].Value), true, maximum: false);
        string Psi(string prefix, bool valid) => string.Join('/', new[] { "cpu", "memory", "io" }.Select(kind => Delta(s => Pressure(s, (prefix == "cgroup/" ? prefix + kind + ".pressure" : prefix + kind)), valid)));
        return $"{samples.Length} snapshots; shared-cgroup CPU delta={cpu} us; throttle-event delta={throttled}. Shared-cgroup memory peak observed bytes={memory}; I/O read/write byte deltas={Io("rbytes")}/{Io("wbytes")}; PSI some total deltas cpu/memory/io us={Psi("cgroup/", sameScope)}. VM MemAvailable minimum observed KiB={available}; VM PSI some total deltas cpu/memory/io us={Psi("vm/pressure/", sameVm)}. Gauges are sampled; shared scopes are not exclusive job totals; gaps/resets/scope changes make interval deltas unknown.";
    }
}
