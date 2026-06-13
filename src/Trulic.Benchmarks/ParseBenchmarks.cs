using BenchmarkDotNet.Attributes;
using Trulic.Runtime;

namespace Trulic.Benchmarks;

/// <summary>
/// Tracks the runtime throughput of the accumulating boundary parsers (#270).
/// The benchmarked <see cref="ParseOrder"/> mirrors the structure the
/// <c>ParserEmitter</c> generates — per-field dictionary lookups, scalar
/// coercion, list/map recursion, error accumulation into a
/// <see cref="ParseResult{T}"/> — so a regression in the runtime types
/// (<see cref="ParseError"/> / <see cref="ParseResult{T}"/>) or the parse
/// shape shows up here. Inputs cover the all-valid, accumulating-failure, and
/// draft-mode paths.
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class ParseBenchmarks
{
    private IReadOnlyDictionary<string, object?> _valid = null!;
    private IReadOnlyDictionary<string, object?> _manyErrors = null!;
    private IReadOnlyDictionary<string, object?> _partial = null!;

    private sealed record Line(string Sku, int Quantity);
    private sealed record Order(
        string Email, IReadOnlyList<Line> Items,
        IReadOnlyDictionary<string, string> Tags, decimal Subtotal, decimal Total);

    [GlobalSetup]
    public void Setup()
    {
        _valid = new Dictionary<string, object?>
        {
            ["Email"] = "a@b.com",
            ["Items"] = Items(20),
            ["Tags"] = new Dictionary<string, object?> { ["region"] = "eu", ["tier"] = "gold" },
            ["Subtotal"] = 10m,
            ["Total"] = 12m,
        };
        _manyErrors = new Dictionary<string, object?>
        {
            ["Email"] = "no-at",
            ["Items"] = Items(20, badEvery: 3),
            ["Tags"] = new Dictionary<string, object?> { ["region"] = 7 },
            ["Subtotal"] = "x",
            ["Total"] = 5m,
        };
        _partial = new Dictionary<string, object?> { ["Email"] = "a@b.com" };
    }

    private static List<object?> Items(int n, int badEvery = 0)
    {
        var list = new List<object?>(n);
        for (var i = 0; i < n; i++)
            list.Add(new Dictionary<string, object?>
            {
                ["Sku"] = "SKU-" + i,
                ["Quantity"] = badEvery > 0 && i % badEvery == 0 ? 0 : i + 1,
            });
        return list;
    }

    [Benchmark(Baseline = true)]
    public object Parse_AllValid() => ParseOrder(_valid, draft: false);

    [Benchmark]
    public object Parse_ManyErrors() => ParseOrder(_manyErrors, draft: false);

    [Benchmark]
    public object Parse_DraftPartial() => ParseOrder(_partial, draft: true);

    private static ParseResult<Order> ParseOrder(IReadOnlyDictionary<string, object?> input, bool draft)
    {
        var errors = new List<ParseError>();

        var email = "";
        var emailOk = false;
        if (!input.TryGetValue("Email", out var rawEmail) || rawEmail is null)
        {
            if (!draft) errors.Add(new ParseError("Email", "MissingRequired"));
        }
        else if (rawEmail is not string es) errors.Add(new ParseError("Email", "InvalidFormat"));
        else if (!es.Contains('@')) errors.Add(new ParseError("Email", "InvalidEmail", "Invalid email format"));
        else { email = es; emailOk = true; }
        _ = emailOk;

        IReadOnlyList<Line> items = System.Array.Empty<Line>();
        if (!input.TryGetValue("Items", out var rawItems) || rawItems is null)
        {
            if (!draft) errors.Add(new ParseError("Items", "MissingRequired"));
        }
        else if (rawItems is not IEnumerable<object?> raw) errors.Add(new ParseError("Items", "InvalidFormat"));
        else
        {
            var acc = new List<Line>();
            var i = 0;
            foreach (var elem in raw)
            {
                var ip = $"Items[{i}]";
                if (elem is not IReadOnlyDictionary<string, object?> im) errors.Add(new ParseError(ip, "InvalidFormat"));
                else
                {
                    var sku = im.TryGetValue("Sku", out var s) && s is string ss ? ss : null;
                    if (sku is null) errors.Add(new ParseError($"{ip}.Sku", "MissingRequired"));
                    var qOk = im.TryGetValue("Quantity", out var q) && q is int;
                    if (!qOk) errors.Add(new ParseError($"{ip}.Quantity", "MissingRequired"));
                    else if ((int)q! <= 0) errors.Add(new ParseError($"{ip}.Quantity", "InvalidQuantity", "Quantity must be positive"));
                    else if (sku is not null) acc.Add(new Line(sku, (int)q!));
                }
                i++;
            }
            items = acc;
        }

        IReadOnlyDictionary<string, string> tags = new Dictionary<string, string>();
        if (!input.TryGetValue("Tags", out var rawTags) || rawTags is null)
        {
            if (!draft) errors.Add(new ParseError("Tags", "MissingRequired"));
        }
        else if (rawTags is not IReadOnlyDictionary<string, object?> tm) errors.Add(new ParseError("Tags", "InvalidFormat"));
        else
        {
            var acc = new Dictionary<string, string>();
            foreach (var k in tm.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                if (tm[k] is string v) acc[k] = v;
                else errors.Add(new ParseError($"Tags[\"{k}\"]", "InvalidFormat"));
            }
            tags = acc;
        }

        var subOk = TryDec(input, "Subtotal", draft, errors, out var subtotal);
        var totOk = TryDec(input, "Total", draft, errors, out var total);
        _ = (subOk, totOk);

        if (!draft && errors.Count == 0 && !(total >= subtotal))
            errors.Add(new ParseError("", "Custom:InvalidTotal", "Total cannot be less than subtotal"));

        return errors.Count == 0
            ? ParseResult.Success(new Order(email, items, tags, subtotal, total))
            : ParseResult.Failure<Order>(errors);
    }

    private static bool TryDec(
        IReadOnlyDictionary<string, object?> input, string field, bool draft,
        List<ParseError> errors, out decimal value)
    {
        value = 0m;
        if (!input.TryGetValue(field, out var raw) || raw is null)
        {
            if (!draft) errors.Add(new ParseError(field, "MissingRequired"));
            return false;
        }
        switch (raw)
        {
            case decimal d: value = d; return true;
            case int i: value = i; return true;
            default:
                errors.Add(new ParseError(field, "InvalidFormat"));
                return false;
        }
    }
}
