namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A variant of a generic union at each slot that states its type, written
/// bare or with its union, payload-free or payload-carrying, emits the
/// instance its slot pins and runs (#1116, #1241 D2). The code-gen rewrite
/// writes a bare variant's union in (<c>Empty</c> as <c>Box.Empty</c>), and
/// the emitter reads that write-in's type from the source table; a write-in
/// that misses the entry emits <c>Box.Empty</c> without type arguments,
/// which the host refuses (CS0305). Each cell runs a row that reads the
/// value back and a counterpart row that expects the other reading, so a
/// cell that builds the wrong variant cannot pass. The rewrite spells
/// another module's union by its global name, so a second grid crosses the
/// declaring module with the spelling of the value and of the patterns.
/// The slot, shape, spelling and module axes are hand-kept: a slot the
/// language adds is not crossed until <see cref="Slots"/> names it.
/// </summary>
public class GenericVariantSlotGridTests
{
    private const string Declarations = """
        union Box<T> {
          Full(Item: T)
          Empty
        }

        shape Holder {
          B: Box<Integer>
        }

        pure Read(b: Box<Integer>): Integer
        {
          return match b {
            Box.Empty => 0
            Box.Full(v) => v + 1
          };
        }
        """;

    public static readonly string[] Slots =
    [
        "an annotated let", "a return", "an argument", "a construction field", "a list element",
        "a match arm", "a block-bodied branch", "a row argument", "a row's expected side",
    ];

    public static readonly string[] Shapes = ["payload-free", "payload-carrying"];

    public static readonly string[] Qualifications = ["bare", "qualified"];

    public static TheoryData<string, string, string> Cells()
    {
        var cells = new TheoryData<string, string, string>();
        foreach (var slot in Slots)
            foreach (var shape in Shapes)
                foreach (var qualification in Qualifications)
                    cells.Add(slot, shape, qualification);
        return cells;
    }

    [Fact]
    public void TheGrid_CrossesEveryAxis() =>
        Assert.Equal(Slots.Length * Shapes.Length * Qualifications.Length, Cells().Count);

    [Theory]
    [MemberData(nameof(Cells))]
    public void AVariantAtASlot_EmitsTheInstanceAndRuns(string slot, string shape, string qualification)
    {
        var head = qualification == "bare" ? "" : "Box.";
        var (value, reading, other) = shape == "payload-free"
            ? ($"{head}Empty", 0, "Box.Full(3)")
            : ($"{head}Full(3)", 4, "Box.Empty");
        var source = $$"""
            module Test.GenericSlot
            {{Declarations}}
            {{Cell(slot, value, reading, other)}}
            """;
        // A union value's rendering is not this grid's subject, so the
        // expected-side cell's counterpart pins its outcome alone.
        var expectedSide = slot == "a row's expected side";
        Assert.Equal(
            ["right: Pass", expectedSide ? "wrong: Fail" : $"wrong: Fail {reading}"],
            ListSlotElementGridTests.RunRows([source], withActual: !expectedSide));
    }

    /// <summary>The cell's function: <c>right</c> expects the reading of
    /// <paramref name="value"/> and <c>wrong</c> the reading of
    /// <paramref name="other"/>.</summary>
    private static string Cell(string slot, string value, int reading, string other)
    {
        var rows = $$"""
              verify "right" { () == {{reading}} }
              verify "wrong" { () == {{(reading == 0 ? 4 : 0)}} }
            """;
        return slot switch
        {
            "an annotated let" => $$"""
                pure Cell(): Integer
                {{rows}}
                {
                  let b: Box<Integer> = {{value}};
                  return Read(b);
                }
                """,
            "a return" => $$"""
                pure Make(): Box<Integer>
                {
                  return {{value}};
                }
                pure Cell(): Integer
                {{rows}}
                {
                  return Read(Make());
                }
                """,
            "an argument" => $$"""
                pure Cell(): Integer
                {{rows}}
                {
                  return Read({{value}});
                }
                """,
            "a construction field" => $$"""
                pure Cell(): Integer
                {{rows}}
                {
                  let h = Holder { B: {{value}} };
                  return Read(h.B);
                }
                """,
            "a list element" => $$"""
                pure Cell(): Integer
                {{rows}}
                {
                  let xs: List<Box<Integer>> = [{{value}}, {{other}}];
                  return match xs.Head {
                    Some(b) => Read(b)
                    None => 9
                  };
                }
                """,
            "a match arm" => $$"""
                pure Make(flag: Boolean): Box<Integer>
                {
                  return match flag {
                    true => {{value}}
                    false => {{other}}
                  };
                }
                pure Cell(): Integer
                {{rows}}
                {
                  return Read(Make(true));
                }
                """,
            "a block-bodied branch" => $$"""
                pure Make(flag: Boolean): Box<Integer>
                {
                  return if (flag) { {{value}} } else { {{other}} };
                }
                pure Cell(): Integer
                {{rows}}
                {
                  return Read(Make(true));
                }
                """,
            "a row argument" => $$"""
                pure Cell(b: Box<Integer>): Integer
                  verify "right" { ({{value}}) == {{reading}} }
                  verify "wrong" { ({{value}}) == {{(reading == 0 ? 4 : 0)}} }
                {
                  return Read(b);
                }
                """,
            "a row's expected side" => $$"""
                pure Cell(): Box<Integer>
                  verify "right" { () == {{value}} }
                  verify "wrong" { () == {{other}} }
                {
                  return {{(value.Contains("Empty", StringComparison.Ordinal) ? "Box.Empty" : "Box.Full(3)")}};
                }
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(slot), slot, null),
        };
    }

    /// <summary>The case names the module grid's union declares, composed
    /// (NFC), and the decomposed spelling (NFD) of each, which names the same
    /// case: an identifier is read in NFC.</summary>
    private const string EmptyName = "Émpty";
    private const string FullName = "Fûll";

    public static readonly string[] Spellings = ["NFC", "NFD"];

    private static string Spelled(string name, string spelling) =>
        spelling == "NFC" ? name : name.Normalize(System.Text.NormalizationForm.FormD);

    public static TheoryData<string, string, string, string, string> ModuleCells()
    {
        var cells = new TheoryData<string, string, string, string, string>();
        foreach (var module in new[] { "local", "imported" })
            foreach (var shape in Shapes)
                foreach (var value in Qualifications)
                    foreach (var pattern in Qualifications)
                        foreach (var spelling in Spellings)
                            cells.Add(module, shape, value, pattern, spelling);
        return cells;
    }

    [Fact]
    public void TheModuleGrid_CrossesEveryAxis()
    {
        Assert.Equal(
            2 * Shapes.Length * Qualifications.Length * Qualifications.Length * Spellings.Length,
            ModuleCells().Count);
        Assert.NotEqual(EmptyName.Length, Spelled(EmptyName, "NFD").Length);
        Assert.NotEqual(FullName.Length, Spelled(FullName, "NFD").Length);
    }

    /// <summary>A variant of a generic union this module or another one
    /// declares, at an annotated <c>let</c> and as the <c>match</c> patterns
    /// that read it back, each written bare or with its union, and its name
    /// spelled composed or decomposed. The rewrite spells another module's
    /// union by its global name, in a value and in a pattern, and both emit
    /// its instance. A decomposed name is wider in the source than the name
    /// it reads as, so the rewrite of a bare one cannot be found by its
    /// width.</summary>
    [Theory]
    [MemberData(nameof(ModuleCells))]
    public void AVariantOfALocalOrImportedUnion_EmitsTheInstanceInValueAndPattern(
        string module, string shape, string value, string pattern, string spelling)
    {
        var union = $$"""
            union Box<T> {
              {{FullName}}(Item: T)
              {{EmptyName}}
            }
            """;
        var empty = Spelled(EmptyName, spelling);
        var full = Spelled(FullName, spelling);
        var built = (value == "bare" ? "" : "Box.") + (shape == "payload-free" ? empty : $"{full}(3)");
        var head = pattern == "bare" ? "" : "Box.";
        var reading = shape == "payload-free" ? 0 : 4;
        var cell = $$"""
            pure Cell(): Integer
              verify "right" { () == {{reading}} }
            {
              let b: Box<Integer> = {{built}};
              return match b {
                {{head}}{{empty}} => 0
                {{head}}{{full}}(v) => v + 1
              };
            }
            """;
        var sources = module == "local"
            ? new[] { $"module Test.GenericSlot\n{union}\n{cell}" }
            : [$"module Test.Boxes\n{union}", $"module Test.GenericSlot\nimport Test.Boxes\n{cell}"];
        Assert.Equal(["right: Pass"], ListSlotElementGridTests.RunRows(sources, withActual: true));
    }
}
