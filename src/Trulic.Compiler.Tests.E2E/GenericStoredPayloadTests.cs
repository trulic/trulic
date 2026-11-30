namespace Trulic.Compiler.Tests.E2E;

/// <summary>Cells selects three containers, five routes and three landings by hand; missing language routes receive no coverage.</summary>
public class GenericStoredPayloadTests
{
    public static IEnumerable<object[]> Cells =>
        from kind in new[] { "Map", "List", "Option" }
        from route in new[] { "call-explicit", "call-context", "brace-context", "brace-inferred", "holder" }
        from landing in new[] { "exact", "base", "checked" }
        select new object[] { kind, route, landing };

    [Fact]
    public void Population() => Assert.Equal(45, Cells.Count());

    internal static string Source(string kind, string route, string landing)
    {
        var stored = kind switch { "Map" => "Map<String, Count>", "List" => "List<Count>", _ => "Option<Count>" };
        var target = kind switch { "Map" => "Map<String, Integer>", "List" => "List<Integer>", _ => "Option<Integer>" };
        var two = kind switch { "Map" => "Map { \"a\": 3, \"b\": 7 }", "List" => "[3, 7]", _ => "Some(3)" };
        var one = kind switch { "Map" => "Map { \"a\": 3 }", "List" => "[3]", _ => "None" };
        if (landing == "checked")
        {
            stored = stored.Replace("Count", "B", StringComparison.Ordinal);
            target = target.Replace("Integer", "BA", StringComparison.Ordinal);
            two = two.Replace("3", "B { N: 3 }", StringComparison.Ordinal).Replace("7", "B { N: 7 }", StringComparison.Ordinal);
            one = one.Replace("3", "B { N: 3 }", StringComparison.Ordinal);
        }
        var slot = landing switch { "exact" => stored, "base" => target, _ => "Prices" };
        var head = route.EndsWith("explicit", StringComparison.Ordinal) ? $"Box<{slot}>" : "Box";
        var expression = route.StartsWith("call", StringComparison.Ordinal) ? $"{head}.Full(m)"
            : route.StartsWith("brace", StringComparison.Ordinal) ? "Box.Full { V: m }"
            : "Box.Full(m)";
        var body = route switch
        {
            "brace-inferred" => $"let b = Later.Full {{ {"Seed: seed, V: m"} }}; return match b {{ Later.Full {{ Seed: s, V: v }} => v }};",
            "holder" => $"let b = Holder<{slot}> {{ V: m }}; return b.V;",
            _ => $"let b: Box<{slot}> = {expression}; return match b {{ Box.Full(v) => v }};",
        };
        return $$"""
            module Test.StoredPayload
            error E { Bad }
            shape B { N: Integer }
            type BA: B
            type Count: Integer
            type Prices: {{target}}
              check {{(kind == "Option" ? "value != None" : "value.Length > 1")}} rejects E.Bad
            union Box<T> { Full(V: T) }
            union Later<T> { Full(Seed: T, V: {{(landing == "checked" ? "T" : kind == "Map" ? "Map<String, T>" : kind + "<T>")}}) }
            shape Holder<T> { V: T }
            pure F(m: {{stored}}, seed: {{(landing == "checked" ? "Prices" : landing == "exact" ? "Count" : "Integer")}}): {{slot}}
              {{(landing == "checked" ? "rejects E.Bad" : "")}}
              verify "values" { ({{two}}, {{(landing == "checked" ? two : "1")}}) == {{two}} }
              {{(landing == "checked" ? $"verify \"reject\" {{ ({one}, {two}) rejects E.Bad }}" : "")}}
            { {{body}} }
            """;
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void StoredPayload_CompilesAndPreservesValues(string kind, string route, string landing)
    {
        Assert.Equal(landing == "checked" ? ["values: Pass", "reject: Pass"] : new[] { "values: Pass" },
            ListSlotElementGridTests.RunRows([Source(kind, route, landing)], withActual: true));
    }

    [Fact]
    public void Issue5_StoredMapAtContextPinnedCase()
    {
        const string source = """
            module Test.Issue5
            type Count: Integer
            union Held<T> {
              Nothing
              Has(V: T)
            }
            pure F(m: Map<String, Count>): Held<Map<String, Integer>>
              verify "v" { (Map { "a": 1 }) == Held.Has(Map { "a": 1 }) }
            { return Held.Has(m); }
            """;
        Assert.Equal(["v: Pass"], ListSlotElementGridTests.RunRows([source], withActual: true));
    }
}
