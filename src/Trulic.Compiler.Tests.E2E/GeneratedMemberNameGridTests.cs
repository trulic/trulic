using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A type may take the name of a member that the compiler generates on another
/// declaration's class (language reference §2, "Names the host type holds",
/// refuses only a declaration's own name). The grid crosses each class the
/// compiler emits for a declaration (the host) with each member name of that
/// class and each use of a type of that name inside it. The names are read off
/// the control module's compiled classes by reflection, declared and inherited,
/// so a member an emitter adds becomes a cell here. A cell whose type kind
/// refuses the name for itself has that refusal; every other cell analyses
/// clean, compiles and runs every row Verified, with the control's diagnostics
/// and rows (the control names the type <c>Zed</c>). Cells of one host and use
/// compile together, without the solver. The hosts and uses are hand-kept: a
/// class that a new declaration kind emits is not checked until a host here
/// names it.
/// </summary>
public sealed class GeneratedMemberNameGridTests
{
    private const string ControlName = "Zed";

    /// <summary>The names each type kind refuses for itself, as the reference's
    /// TRULIC2169 table lists them.</summary>
    private static readonly Dictionary<string, string[]> OwnNameRefusals = new(StringComparer.Ordinal)
    {
        ["error"] = ["Equals", "GetHashCode", "ToString", "PrintMembers", "EqualityContract", "Variants"],
        ["enum"] = ["Equals", "GetHashCode", "ToString", "GetType", "MemberwiseClone", "ReferenceEquals", "Finalize"],
        ["shape"] = ["Equals", "GetHashCode", "ToString", "PrintMembers", "EqualityContract", "Deconstruct",
            "Parse", "ParseDraft", "ParseAt", "Create"],
        ["type union"] = ["Value", "Case", "TryGet", "Equals", "GetHashCode", "ToString",
            "Parse", "ParseDraft", "ParseAt", "Variants", "GetType", "MemberwiseClone", "ReferenceEquals", "Finalize"],
    };

    /// <summary>The type kind each use declares under the cell's name.</summary>
    private static string KindOf(string host, string use) => use switch
    {
        "rejection" => "error",
        "member" or "pattern" => "enum",
        "construction" or "type" => "shape",
        "own" => host == "enum" ? "enum" : "type union",
        _ => throw new ArgumentOutOfRangeException(nameof(use), use, null),
    };

    private static readonly (string Host, string[] Uses)[] Hosts =
    [
        ("alias", ["rejection", "member", "pattern", "construction"]),
        ("shape", ["rejection", "member", "pattern", "construction", "type"]),
        ("entity", ["rejection", "member", "pattern", "construction", "type"]),
        ("union", ["type"]),
        ("error", ["type"]),
        ("function", ["rejection", "member", "pattern", "construction"]),
        ("transitions", ["rejection", "member"]),
        ("enum", ["own"]),
        ("type union", ["own", "type"]),
    ];

    public static TheoryData<string, string> HostUses()
    {
        var data = new TheoryData<string, string>();
        foreach (var (host, uses) in Hosts)
            foreach (var use in uses)
                data.Add(host, use);
        return data;
    }

    [Theory]
    [MemberData(nameof(HostUses))]
    public void EachMemberName_OfAGeneratedClass_NamesATypeOfTheModule(string host, string use)
    {
        var control = Cell(host, use, ControlName, 0);
        var controlAnalysis = Analyse(control.Source);
        Assert.True(controlAnalysis.Errors.Count == 0,
            $"{host} × {use} control: {string.Join("; ", controlAnalysis.Errors)}");
        var controlRun = CompileAndRun([control]);
        Assert.True(controlRun.Errors.Count == 0,
            $"{host} × {use} control: {string.Join("; ", controlRun.Errors.SelectMany(e => e.Value))}");
        var controlRows = controlRun.Rows[control.Id];
        Assert.NotEmpty(controlRows);
        Assert.All(controlRows, row => Assert.Equal(VerificationState.Verified, row));

        var names = MemberNames(controlRun.Assembly!, control.Module, HostClasses(host, use))
            .Where(name => name != ControlName && !Omitted(host, use, name))
            .ToList();
        Assert.NotEmpty(names);

        var failures = new List<string>();
        var legal = new List<CellSource>();
        var kind = KindOf(host, use);
        for (var index = 0; index < names.Count; index++)
        {
            var name = names[index];
            var cell = Cell(host, use, name, index + 1);
            var analysis = Analyse(cell.Source);
            if (Refusal(host, use, kind, name) is { } code)
            {
                if (analysis.Errors.Count != 1 || analysis.Errors[0].Code != code
                    || !analysis.Errors[0].Message.Contains(name, StringComparison.Ordinal))
                    failures.Add($"{name}: expected one {code} naming it, got {string.Join("; ", analysis.Errors)}");
                continue;
            }
            if (analysis.Errors.Count > 0)
            {
                failures.Add($"{name}: {string.Join("; ", analysis.Errors)}");
                continue;
            }
            if (!analysis.Shape.SequenceEqual(controlAnalysis.Shape))
                failures.Add($"{name}: diagnostics {string.Join(", ", analysis.Shape)} differ from the control's {string.Join(", ", controlAnalysis.Shape)}");
            legal.Add(cell);
        }

        var run = CompileAndRun(legal);
        foreach (var cell in legal)
        {
            if (run.Errors.TryGetValue(cell.Id, out var errors))
            {
                failures.Add($"{cell.Name}: {errors[0]}");
                continue;
            }
            if (run.Assembly is null)
                continue;
            var rows = run.Rows.TryGetValue(cell.Id, out var found) ? found : [];
            if (rows.Count != controlRows.Count || rows.Any(row => row != VerificationState.Verified))
                failures.Add($"{cell.Name}: rows {string.Join(", ", rows)}, the control's {controlRows.Count} Verified");
        }

        Assert.True(failures.Count == 0,
            $"{host} × {use}: {failures.Count} of {names.Count} cells fail:\n" + string.Join("\n", failures));
        Assert.True(CellCounts.TryGetValue((host, use), out var counts) && counts == (names.Count, legal.Count),
            $"{host} × {use}: {names.Count} names, {legal.Count} legal; the table says {counts}");
    }

    [Fact]
    public void TheCountTable_HoldsEachHostAndUseOnce() =>
        Assert.Equal(
            Hosts.SelectMany(h => h.Uses.Select(use => (h.Host, use))).Order(),
            CellCounts.Keys.Select(k => (k.Host, k.Use)).Order());

    /// <summary>The names and the legal cells of each host and use, so a
    /// member an emitter adds or drops changes a count here.</summary>
    private static readonly Dictionary<(string Host, string Use), (int Names, int Legal)> CellCounts = new()
    {
        [("alias", "rejection")] = (25, 18),
        [("alias", "member")] = (25, 19),
        [("alias", "pattern")] = (25, 19),
        [("alias", "construction")] = (25, 15),
        [("shape", "rejection")] = (23, 16),
        [("shape", "member")] = (23, 17),
        [("shape", "pattern")] = (23, 17),
        [("shape", "construction")] = (25, 15),
        [("shape", "type")] = (25, 15),
        [("entity", "rejection")] = (23, 16),
        [("entity", "member")] = (23, 17),
        [("entity", "pattern")] = (23, 17),
        [("entity", "construction")] = (26, 16),
        [("entity", "type")] = (26, 16),
        [("union", "type")] = (16, 7),
        [("error", "type")] = (13, 7),
        // The functions class of `pure F` holds F and what it inherits from
        // `object`, which an enum may not take: each cell is a refusal.
        [("function", "rejection")] = (14, 8),
        [("function", "member")] = (6, 0),
        [("function", "pattern")] = (6, 0),
        [("function", "construction")] = (6, 3),
        [("transitions", "rejection")] = (11, 8),
        [("transitions", "member")] = (11, 5),
        [("enum", "own")] = (17, 9),
        [("type union", "own")] = (74, 62),
        [("type union", "type")] = (74, 68),
    };

    /// <summary>
    /// A field of a shape or an entity is a value in its checks, so a check
    /// that names a type through it reads the field (reference, "Qualified
    /// names"); those cells are not about the generated member. Cells that
    /// name a field through an example, a construction or a field type stay.
    /// A name the module declares itself is a second declaration of it
    /// (TRULIC2003), not a member of a generated class.
    /// </summary>
    private static bool Omitted(string host, string use, string name) =>
        TemplateNames.Contains(name)
        || (host is "shape" or "entity"
            && use is "rejection" or "member" or "pattern"
            && name is "Id" or "K" or "T");

    private static readonly string[] TemplateNames =
        ["Other", "Tone", "Amount", "Box", "Door", "Pick", "Fault", "Card", "Cash", "Pay", "F", "Make", "Sample"];

    /// <summary>
    /// The refusal a cell has, or null for a legal cell: the kind's own-name
    /// table (TRULIC2169); an error named like the rejection a check names
    /// inline (TRULIC2003, `Low`); and an enum named like one of its members
    /// (TRULIC2061, `Lo` and `Hi`).
    /// </summary>
    private static string? Refusal(string host, string use, string kind, string name) =>
        OwnNameRefusals.TryGetValue(kind, out var refused) && refused.Contains(name) ? "TRULIC2169"
        : use == "rejection" && host is "alias" or "shape" or "entity" && name == "Low" ? "TRULIC2003"
        : use == "own" && host == "enum" && name is "Lo" or "Hi" ? "TRULIC2061"
        : null;

    // ---- the modules ----------------------------------------------------------

    private sealed record CellSource(string Id, string Name, string Module, string Source);

    private static CellSource Cell(string host, string use, string name, int index)
    {
        var id = $"C{index}";
        var module = $"Test.{id}";
        var body = host switch
        {
            "alias" => Alias(use, name),
            "shape" or "entity" => Record(host, use, name),
            "union" => Union(name),
            "error" => Error(name),
            "function" => Function(use, name),
            "transitions" => Transitions(use, name),
            "enum" => Enum(name),
            "type union" => TypeUnion(use, name),
            _ => throw new ArgumentOutOfRangeException(nameof(host), host, null),
        };
        return new CellSource(id, name, module, $"module {module}\n\n{body}".ReplaceLineEndings("\n"));
    }

    /// <summary>The declaration a use names: an error to reject with, an enum
    /// to read or match, a checked shape to build, a shape to hold.</summary>
    private static string Referenced(string use, string n) => use switch
    {
        "rejection" => $"error {n} {{\n  Bad\n}}\n",
        "member" or "pattern" => $"enum {n} {{\n  Lo\n  Hi\n}}\n",
        "construction" => $"shape {n} {{\n  Qty: Integer\n  check Qty != -1000 rejects Other.Worse\n}}\n",
        "type" => $"shape {n} {{\n  M: Integer\n}}\n",
        _ => "",
    };

    private const string Other = "error Other {\n  Worse\n}\n";

    /// <summary>A check over <paramref name="v"/> that uses the type, and the
    /// row that reaches its false side.</summary>
    private static (string Check, string Row) UseCheck(string use, string n, string v) => use switch
    {
        "rejection" => ($"check {v} != 7 rejects {n}.Bad", $"(7) rejects {n}.Bad"),
        "member" => ($"check {v} != 8 || {n}.Lo == {n}.Hi rejects Other.Worse", "(8) rejects Other.Worse"),
        "pattern" => ($"check match {n}.Lo {{ {n}.Lo => {v} != 9, {n}.Hi => true }} rejects Other.Worse", "(9) rejects Other.Worse"),
        "construction" => ($"check {n} {{ Qty: {v} }}.Qty != 10 rejects Other.Worse", "(10) rejects Other.Worse"),
        _ => throw new ArgumentOutOfRangeException(nameof(use), use, null),
    };

    /// <summary>An alias with a rejection named inline (<c>Rejection</c>,
    /// <c>Variants</c>, <c>Low</c>) and a second owner (<c>CreateRejection</c>).</summary>
    private static string Alias(string use, string n)
    {
        var (check, row) = UseCheck(use, n, "value");
        return $$"""
            {{Other}}
            {{Referenced(use, n)}}
            type Amount: Integer
              check value > 0 rejects Low("a count is positive")
              check value != 5 rejects Other.Worse
              {{check}}
              verify "amount" {
                (1) == 1
                (0) rejects Low
                (5) rejects Other.Worse
                {{row}}
              }
            """;
    }

    /// <summary>A shape or an entity with a rejection named inline, a second
    /// owner and an example; the use is in a check, or in the field <c>T</c>
    /// its example and its construction fill.</summary>
    private static string Record(string kind, string use, string n)
    {
        var (fieldType, value) = use switch
        {
            "member" or "pattern" => (n, $"{n}.Lo"),
            "construction" => (n, $"{n} {{ Qty: 2 }}"),
            "type" => (n, $"{n} {{ M: 2 }}"),
            _ => ("Tone", "Tone.Soft"),
        };
        var (check, row) = use switch
        {
            "rejection" => ($"check K != 7 rejects {n}.Bad", $"(7) rejects {n}.Bad"),
            "member" => ($"check K != 8 || T == {n}.Hi rejects Other.Worse", "(8) rejects Other.Worse"),
            "pattern" => ($"check match T {{ {n}.Lo => K != 9, {n}.Hi => true }} rejects Other.Worse", "(9) rejects Other.Worse"),
            _ => ("", ""),
        };
        var entity = kind == "entity";
        return $$"""
            {{Other}}
            enum Tone {
              Soft
              Loud
            }

            {{Referenced(use, n)}}
            {{kind}} Box {
            {{(entity ? "  Id: Integer\n" : "")}}  K: Integer
              T: {{fieldType}}
              check K > 0 rejects Low("a count is positive")
              check K != 5 rejects Other.Worse
              {{check}}
              example One {
            {{(entity ? "    Id: 1\n" : "")}}    K: 1
                T: {{value}}
              }
            }

            pure Make(a: Integer): Integer
              rejects Box.Low | Other{{(use == "rejection" ? " | " + n : "")}}
              verify "make" {
                (1) == 1
                (0) rejects Box.Low
                (5) rejects Other.Worse
                {{row}}
              }
            {
              let b = Box { {{(entity ? "Id: 1, " : "")}}K: a, T: {{value}} };
              return b.K;
            }

            pure Sample(): Integer
              verify "sample" {
                () == 1
              }
            {
              return Box.One.K;
            }
            """;
    }

    /// <summary>A union whose case holds the type.</summary>
    private static string Union(string n) => $$"""
        {{Referenced("type", n)}}
        union Pick {
          Plain
          Held(P: {{n}})
        }

        pure Make(a: Integer): Integer
          verify "make" {
            (1) == 2
          }
        {
          let p = Pick.Held({{n}} { M: a });
          return match p {
            Pick.Held(h) => h.M + 1
            Pick.Plain => 0
          };
        }
        """;

    /// <summary>An error whose case holds the type.</summary>
    private static string Error(string n) => $$"""
        {{Referenced("type", n)}}
        error Fault {
          Plain
          Held(P: {{n}})
        }

        pure Make(a: Integer): Integer
          rejects Fault
          check a != 3 rejects Fault.Held({{n}} { M: a })
          verify "make" {
            (1) == 1
            (3) rejects Fault.Held
          }
        {
          return a;
        }
        """;

    /// <summary>A function whose clause has two owners, so the functions
    /// class holds its rejection union too.</summary>
    private static string Function(string use, string n)
    {
        var (check, row) = UseCheck(use, n, "a");
        return $$"""
            {{Other}}
            {{Referenced(use, n)}}
            pure F(a: Integer): Integer
              rejects Other{{(use == "rejection" ? " | " + n : "")}}
              check a > 0 rejects Other.Worse
              {{check}}
              verify "f" {
                (1) == 1
                (0) rejects Other.Worse
                {{row}}
              }
            {
              return a;
            }
            """;
    }

    /// <summary>A transition whose guard or rejection uses the type.</summary>
    private static string Transitions(string use, string n)
    {
        var (guard, rejection) = use == "rejection"
            ? ("n != 7", $"{n}.Bad")
            : ($"n != 7 || {n}.Lo == {n}.Hi", "Other.Worse");
        return $$"""
            {{Other}}
            {{Referenced(use, n)}}
            shape Door {
              Q: Integer

              transitions {
                init { Q: 0 }

                Go(n: Integer) {
                  _ => with { Q: n } when {{guard}}
                  otherwise rejects {{rejection}}
                }

                verify "door" {
                  Go(Door { Q: 0 }, 1) is { Q: 1 }
                  Go(Door { Q: 0 }, 7) rejects {{rejection}}
                }
              }
            }
            """;
    }

    /// <summary>An enum named after a member of its own <c>Boundary</c> class.</summary>
    private static string Enum(string n) => $$"""
        enum {{n}} {
          Lo
          Hi
        }

        pure Pick(a: Integer): {{n}}
          verify "pick" {
            (1) == {{n}}.Lo
            (2) == {{n}}.Hi
          }
        {
          return match a {
            1 => {{n}}.Lo
            _ => {{n}}.Hi
          };
        }
        """;

    /// <summary>A union with type cases named after a member of its own
    /// classes, or one whose case is the type.</summary>
    private static string TypeUnion(string use, string n)
    {
        var (shapes, union, card) = use == "own"
            ? ("shape Card {\n  M: Integer\n}\n", $"union {n}(Card, Cash)", "Card")
            : (Referenced("type", n), $"union Pay({n}, Cash)", n);
        var unionName = use == "own" ? n : "Pay";
        return $$"""
            {{shapes}}
            shape Cash {
              M: Integer
            }

            {{union}}

            pure Make(a: Integer): Integer
              verify "make" {
                (1) == 1
              }
            {
              let u: {{unionName}} = {{card}} { M: a };
              return a;
            }
            """;
    }

    /// <summary>The C# classes a host's members belong to, by name in the
    /// control module.</summary>
    private static string[] HostClasses(string host, string use) => host switch
    {
        "alias" => ["Amount"],
        "shape" or "entity" => ["Box"],
        "union" => ["Pick"],
        "error" => ["Fault"],
        "function" => [EmittedTypeNames.FunctionsClass("Test.C0")],
        "transitions" => [EmittedTypeNames.ForTransitions("Door")],
        "enum" => [ControlName, EmittedTypeNames.ForEnumBoundary(ControlName)],
        "type union" => use == "own" ? [ControlName, ControlName + "WireForm"] : ["Pay", "PayWireForm"],
        _ => throw new ArgumentOutOfRangeException(nameof(host), host, null),
    };

    /// <summary>The names a Trulic type can be spelled with, of every member
    /// the host's classes and the classes nested in them declare or inherit.</summary>
    private static List<string> MemberNames(Assembly assembly, string module, string[] classes)
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        var names = new SortedSet<string>(StringComparer.Ordinal);
        void Visit(Type type)
        {
            foreach (var member in type.GetMembers(all))
                names.Add(member.Name);
            foreach (var nested in type.GetNestedTypes(all))
                Visit(nested);
        }
        foreach (var name in classes)
            Visit(assembly.GetType($"{module}.{name}", throwOnError: true)!);
        return names.Where(name => Regex.IsMatch(name, "^[A-Z][A-Za-z0-9_]*$")).ToList();
    }

    // ---- analysis, compilation and rows --------------------------------------

    private sealed record Seen(string Code, string Message)
    {
        public override string ToString() => $"{Code} {Message}";
    }

    private sealed record Analysed(List<Seen> Errors, List<string> Shape);

    /// <summary>The module's errors, and every diagnostic by code and line,
    /// which a cell shares with its control whatever the name's length.</summary>
    private static Analysed Analyse(string source)
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;
        return new Analysed(
            diagnostics.Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
                .Select(d => new Seen(d.Code, d.Message)).ToList(),
            diagnostics.Select(d => $"{d.Code}@{d.Location.Line}").Order(StringComparer.Ordinal).ToList());
    }

    private sealed record Run(
        Assembly? Assembly,
        Dictionary<string, List<string>> Errors,
        Dictionary<string, List<VerificationState>> Rows);

    /// <summary>Emits each cell as its own project, compiles them together and
    /// runs every row. A host error names the cell its file belongs to.</summary>
    private static Run CompileAndRun(IReadOnlyList<CellSource> cells)
    {
        if (cells.Count == 0)
            return new Run(null, [], []);
        var trees = new List<SyntaxTree>();
        foreach (var cell in cells)
        {
            var module = SemanticAnalyzer.Analyze([TrulicParser.Parse(cell.Source)]).Modules;
            foreach (var (hint, text) in CodeGenPipeline.EmitProject(module, [$"{cell.Id}.trulic"], config: null))
                trees.Add(CSharpSyntaxTree.ParseText(text, path: $"{cell.Id}/{hint}"));
        }
        var compilation = CSharpCompilation.Create(
            "GeneratedMemberName_" + Guid.NewGuid().ToString("N"),
            trees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        if (!result.Success)
        {
            var errors = result.Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .GroupBy(d => d.Location.SourceTree?.FilePath.Split('/')[0] ?? "")
                .ToDictionary(g => g.Key, g => g.Select(d => $"{d.Location.SourceTree?.FilePath}{d.Location.GetLineSpan().StartLinePosition}: {d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}").ToList());
            return new Run(null, errors, []);
        }
        var assembly = Assembly.Load(stream.ToArray());
        var rows = VerificationExecutor.Run(EmittedManifest.EntriesIn(assembly))
            .Where(r => r.Claim == ModuleVcClaim.None)
            .GroupBy(r => Path.GetFileNameWithoutExtension(r.SourceFile))
            .ToDictionary(g => g.Key, g => g.Select(r => r.State).ToList());
        return new Run(assembly, [], rows);
    }
}
