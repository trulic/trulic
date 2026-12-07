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
        ["entity"] = ["Equals", "GetHashCode", "ToString", "PrintMembers", "EqualityContract", "Deconstruct",
            "Parse", "ParseDraft", "ParseAt", "Create"],
        ["type"] = ["Value", "Create", "CompareTo", "Equals", "GetHashCode", "ToString", "PrintMembers", "Deconstruct",
            "Parse", "ParseDraft", "ParseAt", "Checked", "Validate"],
        ["union"] = ["Equals", "GetHashCode", "ToString", "PrintMembers", "EqualityContract",
            "Parse", "ParseDraft", "ParseAt", "Variants"],
        ["type union"] = ["Value", "Case", "TryGet", "Equals", "GetHashCode", "ToString",
            "Parse", "ParseDraft", "ParseAt", "Variants"],
    };

    /// <summary>The type kind each use declares under the cell's name.</summary>
    private static string KindOf(string host, string use) => use switch
    {
        "rejection" => "error",
        "member" or "pattern" => "enum",
        "type" when host == "injected error" => "union",
        "construction" or "type" => "shape",
        "own" => host switch
        {
            "type union" or "enum" or "shape" or "entity" => host,
            "alias" => "type",
            _ => "union",
        },
        // A member of the host itself, named in its own declaration.
        "variant" or "field" or "example" => use,
        _ => throw new ArgumentOutOfRangeException(nameof(use), use, null),
    };

    private static readonly (string Host, string[] Uses)[] Hosts =
    [
        ("alias", ["rejection", "member", "pattern", "construction", "own", "variant"]),
        ("shape", ["rejection", "member", "pattern", "construction", "type", "own", "variant", "field", "example"]),
        ("entity", ["rejection", "member", "pattern", "construction", "type", "own", "variant", "field", "example"]),
        ("union", ["type"]),
        ("error", ["type"]),
        ("function", ["rejection", "member", "pattern", "construction"]),
        ("transitions", ["rejection", "member"]),
        ("enum", ["own"]),
        ("type union", ["own", "type"]),
        ("injected error", ["type"]),
        ("imported injected error", ["type"]),
        ("union with a block", ["own"]),
        ("status column", ["own"]),
        ("shape with a block", ["rejection", "example"]),
    ];

    public static TheoryData<string, string> HostUses()
    {
        var data = new TheoryData<string, string>();
        foreach (var (host, uses) in Hosts)
            foreach (var use in uses)
                data.Add(host, use);
        return data;
    }

    internal static void EachMemberName_OfAGeneratedClass_NamesATypeOfTheModule(string host, string use)
    {
        var control = Cell(host, use, ControlName, 0);
        var controlAnalysis = Analyse(control);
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
        if (host is "shape" or "entity" && use == "variant")
            Assert.Contains("CompareTo", names);

        var failures = new List<string>();
        var legal = new List<CellSource>();
        var refused = new List<CellSource>();
        var kind = KindOf(host, use);
        for (var index = 0; index < names.Count; index++)
        {
            var name = names[index];
            var cell = Cell(host, use, name, index + 1);
            var analysis = Analyse(cell);
            if (Refusal(host, use, kind, name) is { } code)
            {
                if (analysis.Errors.Count != 1 || analysis.Errors[0].Code != code
                    || !analysis.Errors[0].Message.Contains(code == "TRULIC2123" ? (use == "member" ? "'Hi'" : "'Bad'") : name, StringComparison.Ordinal))
                    failures.Add($"{name}: expected one {code} naming it, got {string.Join("; ", analysis.Errors)}");
                else if (use == "variant")
                    refused.Add(cell);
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

        // An inline rejection is refused only for a name a class that holds
        // it already declares, so each refused cell fails C# past analysis.
        var refusedRun = CompileAndRun(refused);
        foreach (var cell in refused.Where(cell => !refusedRun.Errors.ContainsKey(cell.Id)))
            failures.Add($"{cell.Name}: refused, but its C# compiles past analysis");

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
        [("alias", "rejection")] = (26, 19),
        [("alias", "member")] = (26, 20),
        [("alias", "pattern")] = (26, 20),
        [("alias", "construction")] = (26, 16),
        [("shape", "rejection")] = (27, 18),
        [("shape", "member")] = (27, 20),
        [("shape", "pattern")] = (27, 21),
        [("shape", "construction")] = (27, 17),
        [("shape", "type")] = (27, 17),
        [("entity", "rejection")] = (28, 18),
        [("entity", "member")] = (28, 20),
        [("entity", "pattern")] = (28, 22),
        [("entity", "construction")] = (28, 18),
        [("entity", "type")] = (28, 18),
        [("union", "type")] = (18, 9),
        [("error", "type")] = (15, 9),
        // The functions class of `pure F` holds F and what it inherits from
        // `object`, which an enum may not take: each cell is a refusal.
        [("function", "rejection")] = (14, 8),
        [("function", "member")] = (6, 0),
        [("function", "pattern")] = (6, 0),
        [("function", "construction")] = (6, 3),
        [("transitions", "rejection")] = (11, 8),
        [("transitions", "member")] = (11, 5),
        [("enum", "own")] = (33, 25),
        [("type union", "own")] = (75, 66),
        [("type union", "type")] = (75, 69),
        [("injected error", "type")] = (18, 12),
        [("imported injected error", "type")] = (18, 12),
        [("union with a block", "own")] = (25, 10),
        [("status column", "own")] = (23, 9),
        [("shape with a block", "rejection")] = (19, 13),
        [("alias", "own")] = (26, 9),
        [("shape", "own")] = (27, 10),
        [("entity", "own")] = (28, 10),
        [("alias", "variant")] = (25, 5),
        [("shape", "variant")] = (26, 7),
        [("entity", "variant")] = (27, 7),
        [("shape", "field")] = (25, 8),
        [("entity", "field")] = (25, 8),
        [("shape", "example")] = (27, 8),
        [("entity", "example")] = (28, 8),
        [("shape with a block", "example")] = (19, 5),
    };

    /// <summary>
    /// The cells left out: a name the module declares itself is a second
    /// declaration of it (TRULIC2003), not a member of a generated class, and
    /// a field named like another field of its record is a duplicate field
    /// (TRULIC2036), which every construction of the record reports again.
    /// </summary>
    private static bool Omitted(string host, string use, string name) =>
        TemplateNames.Contains(name)
        || (use == "field" && (name is "K" or "T" || (host == "entity" && name == "Id")));

    private static readonly string[] TemplateNames =
        ["Other", "Tone", "Amount", "Box", "Door", "Pick", "Fault", "Card", "Cash", "Pay", "F", "Make", "Sample"];

    /// <summary>
    /// The refusal a cell has, or null for a legal cell: the kind's own-name
    /// table (TRULIC2169); an error named like the rejection a check names
    /// inline (TRULIC2003, `Low`); and an enum named like one of its members
    /// (TRULIC2061, `Lo` and `Hi`).
    /// </summary>
    private static string? Refusal(string host, string use, string kind, string name) =>
        use is "variant" or "field" or "example" ? MemberRefusal(host, use, name)
        : OwnNameRefusals.TryGetValue(kind, out var refused) && refused.Contains(name) ? "TRULIC2169"
        : use is "rejection" or "own" && host is "alias" or "shape" or "entity" && name == "Low" ? "TRULIC2003"
        // The nested types the checks of the type itself generate, and a
        // record named after its own field or example (§2.3).
        : use == "own" && host is "alias" or "shape" or "entity" && name is "Rejection" or "Variants" or "CreateRejection"
            ? "TRULIC2169"
        : use == "own" && host is "shape" or "entity" && (name is "K" or "T" or "One" || (host == "entity" && name == "Id"))
            ? "TRULIC2169"
        : use == "own" && host == "enum" && name is "Lo" or "Hi" ? "TRULIC2061"
        // A status column's members, and the commands a union's own block puts on it.
        : host is "union with a block" or "status column" && name == "Name" ? "TRULIC2169"
        : host == "union with a block" && name == "Command" ? "TRULIC2169"
        : host is "union with a block" or "status column" && name is "Open" or "Shut" ? "TRULIC2061"
        // An entry named after its union heads that union's facts (§3.5.1).
        : host is "union with a block" or "status column" && name is "Close" or "Unlock" ? "TRULIC2003"
        : FieldHeadRefusal(host, use, name);

    /// <summary>The nested types an inline rejection and a second owner add to
    /// the template's alias or record (§2.3).</summary>
    private static readonly string[] NestedTypes = ["Rejection", "Variants", "CreateRejection"];

    /// <summary>The members each inline rejection's record declares: the
    /// message it states and the members of a record. It has no positional
    /// parameters, so no <c>Deconstruct</c>.</summary>
    private static readonly string[] RejectionRecordMembers =
        ["Message", "Equals", "GetHashCode", "ToString", "PrintMembers", "EqualityContract"];

    /// <summary>The members of <c>object</c> a field of a record may not take
    /// (§2.3): its positional parameter binds to the member.</summary>
    private static readonly string[] ObjectReserved = ["GetType", "MemberwiseClone", "ReferenceEquals"];

    /// <summary>The members of <c>object</c> a static member or a nested
    /// record of the same name hides (CS0108): an example or an inline
    /// rejection may not take one (§2.3).</summary>
    private static readonly string[] ObjectHidden = ["Equals", "GetHashCode", "ToString", "GetType", "MemberwiseClone", "ReferenceEquals"];

    /// <summary>
    /// The refusal of a member the declaration names after another member of
    /// its own class. An inline rejection is TRULIC2003 for a name the type
    /// already holds: its members, the nested types, a member of its record,
    /// and a record's fields and example. A field is TRULIC2169 for a member
    /// the record declares, a member of <c>object</c> it may not take and a
    /// nested type; an example for a member the record declares, a nested type
    /// and a field, and a field named like an example is that example's
    /// TRULIC2169. One named like the inline rejection is the rejection's
    /// TRULIC2003, and a second example of one name is TRULIC2003.
    /// </summary>
    private static string? MemberRefusal(string host, string use, string name)
    {
        // The block puts the nested `Command` union on the record beside its
        // field `Q`; its other members sit on the transitions class.
        if (host == "shape with a block")
            return OwnNameRefusals["shape"].Append("Q").Append("Command").Contains(name)
                || (use == "example" && ObjectHidden.Contains(name)) ? "TRULIC2169" : null;
        var fields = host == "entity" ? new[] { "Id", "K", "T" } : ["K", "T"];
        return use switch
        {
            "variant" when host == "alias" =>
                OwnNameRefusals["type"].Concat(NestedTypes).Concat(RejectionRecordMembers).Concat(ObjectHidden)
                    .Contains(name) ? "TRULIC2003" : null,
            "variant" =>
                OwnNameRefusals[host].Concat(NestedTypes).Concat(RejectionRecordMembers).Concat(fields).Concat(ObjectHidden)
                    .Append("One").Contains(name) ? "TRULIC2003" : null,
            _ when name == "Low" => "TRULIC2003",
            "field" when name == "One" => "TRULIC2169",
            "field" => OwnNameRefusals[host].Concat(ObjectReserved).Concat(NestedTypes).Contains(name) ? "TRULIC2169" : null,
            _ when name == "One" => "TRULIC2003",
            _ => OwnNameRefusals[host].Concat(NestedTypes).Concat(fields).Concat(ObjectHidden).Contains(name) ? "TRULIC2169" : null,
        };
    }

    /// <summary>
    /// A record's field is a value in its checks ("Qualified names"), so a
    /// check that reaches a type through a field of the record's own name reads
    /// the field, which has no such member (TRULIC2123), as a transition's does.
    /// The field <c>T</c> holds the type of its own name in the member and
    /// pattern cells, so <c>T.Hi</c> reads the type (Color Color) and is legal;
    /// a pattern reads its variants from the subject's type, so a pattern cell
    /// is legal over any field.
    /// </summary>
    private static string? FieldHeadRefusal(string host, string use, string name) =>
        host is "shape" or "entity"
        && (name is "K" || (name == "Id" && host == "entity"))
        && use is "rejection" or "member"
        || (host is "shape" or "entity" && name == "T" && use == "rejection")
        || (host == "shape with a block" && name == "Q")
            ? "TRULIC2123"
            : null;

    // ---- the modules ----------------------------------------------------------

    /// <summary>A cell's files: its <c>.trulic</c> modules and an extern's
    /// host implementation. <paramref name="Module"/> holds the host classes.</summary>
    private sealed record CellSource(string Id, string Name, string Module, IReadOnlyList<(string File, string Text)> Files);

    private static CellSource Cell(string host, string use, string name, int index)
    {
        var id = $"C{index}";
        var module = $"Test.{id}";
        if (host is "injected error" or "imported injected error")
            return new CellSource(id, name, module, Injected(host, id, module, name)
                .Select(file => (file.File, file.Text.ReplaceLineEndings("\n"))).ToList());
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
            "union with a block" => UnionWithABlock(name),
            "status column" => StatusColumn(name),
            "shape with a block" => ShapeWithABlock(use, name),
            _ => throw new ArgumentOutOfRangeException(nameof(host), host, null),
        };
        return new CellSource(id, name, module, [($"{id}.trulic", $"module {module}\n\n{body}".ReplaceLineEndings("\n"))]);
    }

    /// <summary>
    /// An error whose case holds the type, and an extern that returns it, so
    /// the error gains the case <c>Unexpected</c>: the extern's module declares
    /// the error, or imports it from the module beside it.
    /// </summary>
    private static (string File, string Text)[] Injected(string host, string id, string module, string n)
    {
        var extern_ = host == "injected error" ? module : $"{module}Ext";
        var impl = $"{id}.Ext.impl.cs";
        var error = $$"""
            {{Referenced("type", n)}}
            error Fault {
              Bad(X: {{n}})
            }

            pure Make(a: Integer): Integer
              rejects Fault.Bad
              check a != 3 rejects Fault.Bad({{n}} { M: a })
              verify "make" {
                (1) == 1
                (3) rejects Fault.Bad
              }
            {
              return a;
            }
            """;
        var function = $$"""
            public extern F(n: Integer): Result<Integer, Fault>
              verify "f" {
                (1) == 1
              }
            """;
        var implementation = $$"""
            namespace {{extern_}};

            public static partial class {{EmittedTypeNames.FunctionsClass(extern_)}}
            {
                private static partial global::Trulic.Runtime.Result<long, global::{{module}}.Fault> F__Impl(long n) =>
                    global::Trulic.Runtime.Result.Ok<long, global::{{module}}.Fault>(n);
            }
            """;
        // An extern module declares no shape and no function besides its
        // externs, so there the type is a union and the extern's row runs.
        var local = $$"""
            union {{n}} {
              Held(M: Integer)
            }

            error Fault {
              Bad(X: {{n}})
            }
            """;
        return host == "injected error"
            ? [($"{id}.trulic", $"extern module {module} impl \"{impl}\"\n\n{local}\n\n{function}\n"), ($"{id}/{impl}", implementation)]
            : [($"{id}.trulic", $"module {module}\n\n{error}\n"),
               ($"{id}.Ext.trulic", $"extern module {extern_} impl \"{impl}\"\n\nimport {module}\n\n{function}\n"),
               ($"{id}/{impl}", implementation)];
    }

    /// <summary>A union that owns its block, so its transitions class names
    /// it in its seed, its patterns and its targets.</summary>
    private static string UnionWithABlock(string n) => $$"""
        union {{n}} {
          Open
          Shut

          transitions {
            init Shut

            Close {
              Open => Shut
            }

            Unlock {
              Shut => Open
            }

            verify "gate" {
              Unlock({{n}}.Shut) is {{n}}.Open
              Close({{n}}.Open) is {{n}}.Shut
            }
          }
        }
        """;

    /// <summary>A status column: a union a shape's block governs.</summary>
    private static string StatusColumn(string n) => $$"""
        union {{n}} {
          Open
          Shut
        }

        shape Door {
          State: {{n}}
          Q: Integer

          transitions on State {
            Unlock: Shut => Open
            Close: Open => Shut

            verify "door" {
              Unlock(Door { State: {{n}}.Shut, Q: 0 }) is { State: {{n}}.Open }
            }
          }
        }
        """;

    /// <summary>A shape whose block puts <c>Command</c> on its record, and
    /// whose check rejects with the type, or which holds an example of the
    /// name and rejects with another error.</summary>
    private static string ShapeWithABlock(string use, string n)
    {
        var (owner, member) = use == "example" ? ("Other", "Worse") : (n, "Bad");
        return $$"""
        {{(use == "example" ? Other : Referenced("rejection", n))}}
        shape Door {
          Q: Integer
          check Q != 7 rejects {{owner}}.{{member}}
        {{(use == "example" ? $"  example {n} {{\n    Q: 1\n  }}\n" : "")}}

          transitions {
            init { Q: 0 }

            Go(x: Integer) {
              _ => with { Q: x }
            }

            verify "door" {
              Go(Door { Q: 0 }, 1) is { Q: 1 }
            }
          }
        }

        pure Make(a: Integer): Integer
          rejects {{owner}}
          verify "make" {
            (1) == 1
            (7) rejects {{owner}}.{{member}}
          }
        {
          let d = Door { Q: a };
          return d.Q;
        }
        """;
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
    /// <c>Variants</c>, <c>Low</c>) and a second owner (<c>CreateRejection</c>);
    /// an own cell gives the alias the name.</summary>
    private static string Alias(string use, string n)
    {
        var (check, row) = use is "own" or "variant" ? ("", "") : UseCheck(use, n, "value");
        var low = use == "variant" ? n : "Low";
        return $$"""
            {{Other}}
            {{Referenced(use, n)}}
            type {{(use == "own" ? n : "Amount")}}: Integer
              check value > 0 rejects {{low}}("a count is positive")
              check value != 5 rejects Other.Worse
              {{check}}
              verify "amount" {
                (1) == 1
                (0) rejects {{low}}
                (5) rejects Other.Worse
                {{row}}
              }
            """;
    }

    /// <summary>A shape or an entity with a rejection named inline, a second
    /// owner and an example; the use is in a check, or in the field <c>T</c>
    /// its example and its construction fill; an own cell gives the record
    /// the name.</summary>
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
        var box = use == "own" ? n : "Box";
        var low = use == "variant" ? n : "Low";
        var (field, fieldValue, fieldFill) = use == "field" ? ($"  {n}: Integer\n", $"    {n}: 0\n", $", {n}: 0") : ("", "", "");
        var example = use == "example"
            ? $"  example {n} {{\n{(entity ? "    Id: 2\n" : "")}    K: 2\n    T: {value}\n  }}\n"
            : "";
        return $$"""
            {{Other}}
            enum Tone {
              Soft
              Loud
            }

            {{Referenced(use, n)}}
            {{kind}} {{box}} {
            {{(entity ? "  Id: Integer\n" : "")}}  K: Integer
              T: {{fieldType}}
            {{field}}  check K > 0 rejects {{low}}("a count is positive")
              check K != 5 rejects Other.Worse
              {{check}}
              example One {
            {{(entity ? "    Id: 1\n" : "")}}    K: 1
                T: {{value}}
            {{fieldValue}}  }
            {{example}}}

            pure Make(a: Integer): Integer
              rejects {{box}}.{{low}} | Other{{(use == "rejection" ? " | " + n : "")}}
              verify "make" {
                (1) == 1
                (0) rejects {{box}}.{{low}}
                (5) rejects Other.Worse
                {{row}}
              }
            {
              let b = {{box}} { {{(entity ? "Id: 1, " : "")}}K: a, T: {{value}}{{fieldFill}} };
              return b.K;
            }

            pure Sample(): Integer
              verify "sample" {
                () == 1
              }
            {
              return {{box}}.One.K;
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
          rejects Fault.Held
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

    /// <summary>
    /// A record check's <c>rejects Kind.Bad</c>, where <c>Kind</c> is a field
    /// of the record and an error, reads the field ("Qualified names"). Over
    /// a field that has no <c>Bad</c> it is the refusal a transition over the
    /// same field gives; over a field whose type has <c>Bad</c> it reads a
    /// value, which a record's check cannot reject with. Both used to pass
    /// analysis: the first failed in the host, the second at a landing
    /// (TRULIC3021). The head is the field, not an owner, so an error that
    /// lacks <c>Bad</c> adds no TRULIC3004, and with no error of its name the
    /// head is still the field (D38).
    /// </summary>
    [Theory]
    [InlineData("record", "Integer", "TRULIC2123", "Member 'Bad' is not declared for this value")]
    [InlineData("transition", "Integer", "TRULIC2123", "Member 'Bad' is not declared for this value")]
    [InlineData("transition whose error lacks the member", "Integer", "TRULIC2123", "Member 'Bad' is not declared for this value")]
    [InlineData("record", "Holder", "TRULIC2123",
        "Rejection 'Kind.Bad' in shape 'Box' reads its field 'Kind', a value; a check rejects with a rejection.")]
    [InlineData("record whose error lacks the member", "Integer", "TRULIC2123", "Member 'Bad' is not declared for this value")]
    [InlineData("record without the error", "Integer", "TRULIC2123", "Member 'Bad' is not declared for this value")]
    public void ARejectionOwnerAFieldNames_ReadsTheField(string where, string fieldType, string? code, string? message)
    {
        var error = where switch
        {
            "record without the error" => "",
            "record whose error lacks the member" or "transition whose error lacks the member" => "error Kind {\n  Other\n}\n\n",
            _ => "error Kind {\n  Bad\n}\n\n",
        };
        var body = where.StartsWith("transition", StringComparison.Ordinal)
            ? $"shape Box {{\n  Kind: {fieldType}\n\n  transitions {{\n    init {{ Kind: 0 }}\n\n    Go(n: Integer) {{\n"
              + "      _ => with { Kind: n } when n != 7\n      otherwise rejects Kind.Bad\n    }\n\n"
              + "    verify \"box\" {\n      Go(Box { Kind: 0 }, 1) is { Kind: 1 }\n    }\n  }\n}\n"
            : $"shape Holder {{\n  Bad: {(fieldType == "Holder" ? "Kind" : "Integer")}\n}}\n\nshape Box {{\n  Kind: {fieldType}\n  N: Integer\n  check N > 0 rejects Kind.Bad\n}}\n";
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse($"module Test.Owner\n\n{error}{body}".ReplaceLineEndings("\n"))])
            .Diagnostics.Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Message}").ToList();
        Assert.Equal(code is null ? [] : [$"{code} {message}"], errors);
    }

    public static TheoryData<string, string, string, bool> FieldHeadCells()
    {
        var data = new TheoryData<string, string, string, bool>();
        foreach (var position in new[] { "record", "transition" })
            foreach (var form in new[] { "path", "call", "construction" })
                foreach (var field in new[] { "scalar", "holder", "Color Color" })
                    foreach (var known in new[] { true, false })
                        data.Add(position, form, field, known);
        return data;
    }

    /// <summary>
    /// A rejection whose head names a field of the record and whose owner
    /// names an error, crossed over the rejection's form (a path, a payload
    /// call, a named construction), its position (a record's check, a
    /// transition) and the field's type (a scalar, a holder whose member has
    /// the error's type, the error itself). A path or a call reads the field
    /// (<c>RejectionForms.FieldHeaded</c>), except over the error itself,
    /// where a path to one of its members names that member (Color Color); a
    /// named construction always names its owner, so an unknown member is
    /// the owner's refusal (TRULIC3004) and a known one builds. A legal cell
    /// compiles and runs its rows. A transition may reject with the value of a
    /// declared error a holder field holds; its block's error is the value's
    /// (<see cref="TransitionFieldValueGridTests"/> crosses that rule).
    /// </summary>
    [Theory]
    [MemberData(nameof(FieldHeadCells))]
    public void AFieldHeadedRejection_IsReadByItsForm(string position, string form, string field, bool known)
    {
        var expected = FieldHeadOutcome(position, form, field, known);
        var cell = FieldHeadCell(position, form, field, known, legal: expected is null);
        var errors = SemanticAnalyzer.Analyze(Modules(cell)).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Message}").ToList();
        if (expected is not null)
        {
            Assert.Equal([expected], errors);
            return;
        }
        Assert.True(errors.Count == 0, string.Join(" | ", errors));
        var run = CompileAndRun([cell]);
        Assert.True(run.Errors.Count == 0, string.Join("\n", run.Errors.SelectMany(e => e.Value)));
        Assert.NotEmpty(run.Rows[cell.Id]);
        Assert.All(run.Rows[cell.Id], row => Assert.Equal(VerificationState.Verified, row));
    }

    /// <summary>
    /// The one error a cell has, or null for a legal cell. A construction
    /// names its owner: an unknown member is the owner's TRULIC3004. A call
    /// reads the field and calls its member, which no function answers
    /// (TRULIC2002), except over the error itself with a known member. A
    /// path reads the field (TRULIC2123 where the member is missing), except
    /// over the error itself with a known member; over a holder it reads a
    /// value, which a record's check may not reject with.
    /// </summary>
    private static string? FieldHeadOutcome(string position, string form, string field, bool known)
    {
        var (member, written) = FieldHeadForm(form, known);
        var subject = position == "record" ? "shape 'Box'" : "transition 'Go'";
        return form switch
        {
            "construction" => known ? null : $"TRULIC3004 Rejection '{member}' is not a variant of 'Kind' in {subject}.",
            "call" => known && field == "Color Color"
                ? null
                : $"TRULIC2002 Member call '{member}' is not a Trulic intrinsic or a known function",
            _ when known && field == "Color Color" => null,
            _ when known && field == "holder" && position == "transition" => null,
            _ when known && field == "holder" =>
                $"TRULIC2123 Rejection '{written}' in shape 'Box' reads its field 'Kind', a value; a check rejects with a rejection.",
            _ => $"TRULIC2123 Member '{member}' is not declared for this value",
        };
    }

    /// <summary>
    /// A transition may reject with a declared error a field holds, as it could
    /// before the record rule: here a value of an imported error, beside a
    /// check that names that error through its import qualifier, so the
    /// block's error is that error. It compiles and runs, and the record
    /// rule (TRULIC2123 for a record's check) does not reach the transition.
    /// </summary>
    [Fact]
    public void ATransitionRejectingWithAFieldValue_OfItsBlocksError_StillBuilds()
    {

        string Box(string holderType, string init, string check, string rows) => $$"""
            shape Holder {
              Bad: {{holderType}}
            }

            shape Box {
              Kind: Holder
              N: Integer

              transitions {
                init { Kind: Holder { Bad: {{init}} }, N: 0 }

                Go(n: Integer) {
                  _ => with { N: n } when n != 7
            {{check}}
                  otherwise rejects Kind.Bad
                }

                verify "box" {
                  Go(Box { Kind: Holder { Bad: {{init}} }, N: 0 }, 1) is { N: 1 }
            {{rows}}
                }
              }
            }
            """;
        string Row(string init, int n, string rejection) =>
            $"      Go(Box {{ Kind: Holder {{ Bad: {init} }}, N: 0 }}, {n}) rejects {rejection}";
        (string File, string Text)[] files =
        [
            ("F0.Lib.trulic", "module Test.FieldValueLib\n\nerror Kind {\n  Bad\n  Worse\n}\n"),
            ("F0.trulic", "module Test.FieldValue\n\nimport Test.FieldValueLib as Lib { Kind }\n\n"
                + Box("Kind", "Lib.Kind.Bad", "        check n != 8 rejects Lib.Kind.Worse",
                    Row("Lib.Kind.Bad", 8, "Lib.Kind.Worse") + "\n" + Row("Lib.Kind.Bad", 7, "Lib.Kind.Bad"))),
        ];
        var cell = new CellSource("F0", "imported error value", "Test.FieldValue",
            files.Select(f => (f.File, f.Text.ReplaceLineEndings("\n"))).ToList());
        var errors = SemanticAnalyzer.Analyze(Modules(cell)).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Message}").ToList();
        Assert.True(errors.Count == 0, string.Join(" | ", errors));
        var run = CompileAndRun([cell]);
        Assert.True(run.Errors.Count == 0, string.Join("\n", run.Errors.SelectMany(e => e.Value)));
        Assert.Equal(3, run.Rows[cell.Id].Count);
        Assert.All(run.Rows[cell.Id], row => Assert.Equal(VerificationState.Verified, row));
    }

    /// <summary>An alias whose checks name rejections of its own is an owner
    /// as an error is, so a field of its name reads the field (TRULIC2123),
    /// not an unknown owner.</summary>
    [Fact]
    public void AFieldNamedLikeAnAliasWithRejections_ReadsTheField() =>
        Assert.Equal(
            ["TRULIC2123 Member 'Low' is not declared for this value"],
            SemanticAnalyzer.Analyze([TrulicParser.Parse("""
                module Test.AliasOwner

                type Code: Integer
                  check value > 0 rejects Low("a code is positive")

                shape Box {
                  Code: Integer
                  N: Integer
                  check N > 0 rejects Code.Low
                }
                """.ReplaceLineEndings("\n"))]).Diagnostics
                .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
                .Select(d => $"{d.Code} {d.Message}"));

    /// <summary>The member each form writes: a member without fields for a
    /// path, one with a field for a call and a construction.</summary>
    private static (string Member, string Written) FieldHeadForm(string form, bool known) => form switch
    {
        "path" => (known ? "Plain" : "Missing", $"Kind.{(known ? "Plain" : "Missing")}"),
        "call" => (known ? "Bad" : "Missing", $"Kind.{(known ? "Bad" : "Missing")}(1)"),
        _ => (known ? "Bad" : "Missing", $"Kind.{(known ? "Bad" : "Missing")} {{ X: 1 }}"),
    };

    private static CellSource FieldHeadCell(string position, string form, string field, bool known, bool legal)
    {
        var (member, written) = FieldHeadForm(form, known);
        var (fieldType, value) = field switch
        {
            "scalar" => ("Integer", "0"),
            "holder" => ("Holder", "Holder { Plain: Kind.Plain, Bad: Kind.Bad(2) }"),
            _ => ("Kind", "Kind.Plain"),
        };
        var row = $"Kind.{member}";
        // A refused cell carries no row: a row would repeat its error, or
        // name a channel the refused rejection does not give.
        var make = $$"""
            pure Make(a: Integer): Integer
              rejects {{row}}
              verify "make" {
                (1) == 1
                (0) rejects {{row}}
              }
            {
              let b = Box { Kind: {{value}}, N: a };
              return b.N;
            }
            """;
        var record = position == "record"
            ? $$"""
                shape Box {
                  Kind: {{fieldType}}
                  N: Integer
                  check N > 0 rejects {{written}}
                }

                {{(legal ? make : "")}}
                """
            : $$"""
                shape Box {
                  Kind: {{fieldType}}
                  N: Integer

                  transitions {
                    init { Kind: {{value}}, N: 0 }

                    Go(n: Integer) {
                      _ => with { N: n } when n != 7
                      otherwise rejects {{written}}
                    }

                    verify "box" {
                      Go(Box { Kind: {{value}}, N: 0 }, 1) is { N: 1 }
                      {{(legal ? $"Go(Box {{ Kind: {value}, N: 0 }}, 7) rejects {row}" : "")}}
                    }
                  }
                }
                """;
        var source = $$"""
            module Test.FieldHead

            error Kind {
              Plain
              Bad(X: Integer)
            }

            shape Holder {
              Plain: Kind
              Bad: Kind
            }

            {{record}}
            """;
        return new CellSource("F0", "", "Test.FieldHead", [("F0.trulic", source.ReplaceLineEndings("\n"))]);
    }

    // The record sub-cube crosses both owners, intrinsic/alias routes, forms,
    // field/static binding and independent value/error member existence. Import
    // identity and composed paths are separate sub-cubes below. Transition
    // value channels are TransitionFieldValueGridTests'.
    // IntrinsicRejectionCells crosses typed intrinsic reads and calls in both
    // positions. `contains` is a keyword, so no error can declare that variant;
    // that error-member axis has only false. A transition refuses the value,
    // which is no declared error, by its non-error rule (TRULIC2103).
    public static TheoryData<string, string, string, bool, bool> IntrinsicRejectionCells()
    {
        var data = new TheoryData<string, string, string, bool, bool>();
        foreach (var owner in new[] { "shape", "entity" })
        foreach (var position in new[] { "record", "transition" })
        foreach (var member in new[] { "Length", "contains" })
        foreach (var errorMember in new[] { true, false })
        foreach (var collision in new[] { true, false })
            if (member != "contains" || !errorMember)
                data.Add(owner, position, member, errorMember, collision);
        return data;
    }

    [Fact]
    public void IntrinsicRejectionPopulation_IsComplete()
    {
        var cells = IntrinsicRejectionCells();
        Assert.Equal(24, cells.Count);
        var outcomes = cells.GroupBy(row => (bool)row[4] ? (string)row[1] == "record" ? "TRULIC2123" : "TRULIC2103"
                : (bool)row[3] ? "clean" : "TRULIC3004")
            .ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(new Dictionary<string, int> { ["TRULIC2103"] = 6, ["TRULIC2123"] = 6, ["TRULIC3004"] = 8, ["clean"] = 4 }
            .OrderBy(p => p.Key), outcomes.OrderBy(p => p.Key));
    }

    [Theory]
    [MemberData(nameof(IntrinsicRejectionCells))]
    public void ATypedIntrinsicFieldRejection_IsRefusedBeforeEmission(
        string owner, string position, string member, bool errorMember, bool collision)
    {
        var field = collision ? "Kind" : "Text";
        var written = "Kind." + member + (member == "contains" ? "(\"a\")" : "");
        var declaration = (errorMember ? member : "Other") + (member == "contains" ? "(X: String)" : "");
        var id = owner == "entity" ? "Id: 1, " : "";
        var value = $"Box {{ {id}{field}: \"abc\", N: 0 }}";
        var legal = !collision && errorMember;
        var body = position == "record"
            ? $"  check N > 0 rejects {written}\n"
            : $"  transitions {{\n    init {{ {id}{field}: \"abc\", N: 0 }}\n"
              + $"    Go(n: Integer) {{\n      _ => with {{ N: n }} when n != 7\n      otherwise rejects {written}\n    }}\n"
              + (legal ? $"    verify \"go\" {{\n      Go({value}, 1) is {{ N: 1 }}\n      Go({value}, 7) rejects {written}\n    }}\n" : "")
              + "  }\n";
        var source = $"module Test.IntrinsicRejection\n\nerror Kind {{ {declaration} }}\n\n"
            + $"{owner} Box {{\n{(owner == "entity" ? "  Id: Integer\n" : "")}  {field}: String\n  N: Integer\n{body}}}\n";
        if (legal && position == "record")
            source += $"\npure Make(n: Integer): Integer\n  rejects Kind\n  verify \"make\" {{\n    (1) == 1\n    (0) rejects {written}\n  }}\n{{\n  let b = Box {{ {id}{field}: \"abc\", N: n }};\n  return b.N;\n}}\n";
        var cell = new CellSource("I0", "typed intrinsic rejections", "Test.IntrinsicRejection", [("I0.trulic", source)]);
        var parsed = Modules(cell);
        var result = SemanticAnalyzer.Analyze(parsed);
        var analyses = Assert.IsType<ModuleAnalysisSet>(result.Analyses);
        var analysis = analyses.For(analyses.Modules.Single());
        var record = analysis.Module.Declarations.Single(d => d is Ast.ShapeDecl or Ast.EntityDecl);
        var checks = record is Ast.ShapeDecl shape ? shape.Checks : ((Ast.EntityDecl)record).Checks;
        var transitions = record is Ast.ShapeDecl s ? s.Transitions : ((Ast.EntityDecl)record).Transitions;
        var head = position == "record" ? checks.Single().RejectsExpr : transitions!.Entries.Single().OtherwiseRejects!;
        Assert.True(analysis.Typed.TryGetType(head, out var type));
        if (collision)
            Assert.Equal(new BoundTypeIdentity.BuiltIn(member == "Length" ? "Integer" : "Boolean"), Assert.IsType<BoundType>(type).Identity);
        var subject = position == "record" ? $"{owner} 'Box'" : "transition 'Go'";
        var expected = !collision
            ? (Code: "TRULIC3004", Message: $"Rejection '{member}' is not a variant of 'Kind' in {subject}.")
            : position == "record"
                ? (Code: "TRULIC2123", Message: $"Rejection 'Kind.{member}' in {subject} reads its field 'Kind', a value; a check rejects with a rejection.")
                : (Code: "TRULIC2103", Message: $"Rejection 'Kind.{member}' in {subject} reads its field 'Kind', a value of type "
                    + $"'{(member == "Length" ? "Integer" : "Boolean")}', which is not a declared error; a transition rejects with a declared error.");
        var at = source.Split('\n').Select((text, index) => (text, index))
            .Single(p => p.text.TrimStart().StartsWith(position == "record" ? "check N" : "otherwise rejects", StringComparison.Ordinal));
        var actual = result.Diagnostics.Select(d => (d.Code, d.Message, d.Severity, d.Location.Line, d.Location.Column)).ToList();
        List<(string, string, Diagnostics.DiagnosticSeverity, int, int)> wanted = legal ? []
            : [(expected.Code, expected.Message, Diagnostics.DiagnosticSeverity.Error,
                at.index + 1, at.text.IndexOf(written, StringComparison.Ordinal) + 1)];
        Assert.Equal(wanted, actual);
        var symbols = new SymbolTable(parsed[0].Name);
        symbols.Register(parsed[0]);
        Assert.Equal(wanted, new TypeChecker(symbols, parsed).Check(parsed[0])
            .Select(d => (d.Code, d.Message, d.Severity, d.Location.Line, d.Location.Column)).ToList());
        if (!legal) return;
        var run = CompileAndRun([cell]);
        Assert.Empty(run.Errors);
        Assert.Equal(2, run.Rows[cell.Id].Count);
        Assert.All(run.Rows[cell.Id], row => Assert.Equal(VerificationState.Verified, row));
    }

    // Named constructions keep a static owner while their payload reads fields.
    [Theory]
    [InlineData("shape", "record")]
    [InlineData("entity", "record")]
    [InlineData("shape", "transition")]
    [InlineData("entity", "transition")]
    public void AnIntrinsicCallInAStaticRejectionPayload_StillRuns(string owner, string position)
    {
        var id = owner == "entity" ? "Id: 1, " : "";
        var value = $"Box {{ {id}Kind: \"abc\", N: 0 }}";
        const string rejection = "Kind.Bad { X: Kind.contains(\"a\") }";
        var body = position == "record" ? $"  check N > 0 rejects {rejection}\n"
            : $"  transitions {{\n    init {{ {id}Kind: \"abc\", N: 0 }}\n    Go(n: Integer) {{\n"
              + $"      _ => with {{ N: n }} when n != 7\n      otherwise rejects {rejection}\n    }}\n"
              + $"    verify \"go\" {{\n      Go({value}, 1) is {{ N: 1 }}\n      Go({value}, 7) rejects Kind.Bad(true)\n    }}\n  }}\n";
        var source = $"module Test.IntrinsicPayload\n\nerror Kind {{ Bad(X: Boolean) }}\n\n{owner} Box {{\n"
            + (owner == "entity" ? "  Id: Integer\n" : "") + $"  Kind: String\n  N: Integer\n{body}}}\n";
        if (position == "record")
            source += $"\npure Make(n: Integer): Integer\n  rejects Kind\n  verify \"make\" {{\n    (1) == 1\n    (0) rejects Kind.Bad(true)\n  }}\n{{\n  let b = Box {{ {id}Kind: \"abc\", N: n }};\n  return b.N;\n}}\n";
        var cell = new CellSource("I0", "intrinsic construction payload", "Test.IntrinsicPayload", [("I0.trulic", source)]);
        Assert.Empty(SemanticAnalyzer.Analyze(Modules(cell)).Diagnostics);
        var run = CompileAndRun([cell]);
        Assert.Empty(run.Errors);
        Assert.Equal(2, run.Rows[cell.Id].Count);
        Assert.All(run.Rows[cell.Id], row => Assert.Equal(VerificationState.Verified, row));
    }

    public static TheoryData<string, string, string, bool, bool, bool> RecordRouteCells()
    {
        var data = new TheoryData<string, string, string, bool, bool, bool>();
        foreach (var owner in new[] { "shape", "entity" })
        foreach (var route in new[] { "String", "Code" })
        foreach (var form in new[] { "path", "call", "construction" })
        foreach (var fieldMember in new[] { true, false })
        foreach (var errorMember in new[] { true, false })
        foreach (var collision in new[] { true, false })
            data.Add(owner, route, form, fieldMember, errorMember, collision);
        return data;
    }

    [Fact]
    public void RecordRoutePopulation_IsComplete()
    {
        Assert.Equal(96, RecordRouteCells().Count);
        var outcomes = RecordRouteCells().GroupBy(row => RecordRouteOutcome(
            (string)row[0], (string)row[2], (bool)row[3], (bool)row[4], (bool)row[5],
            (bool)row[3] ? (string)row[1] == "String" ? "Length" : "Value" : "Missing")?.Code ?? "clean")
            .ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(new Dictionary<string, int>
        {
            ["clean"] = 32, ["TRULIC3004"] = 32, ["TRULIC2002"] = 12, ["TRULIC2175"] = 4, ["TRULIC2123"] = 16,
        }.OrderBy(p => p.Key), outcomes.OrderBy(p => p.Key));
    }

    private sealed record RecordRefusal(string Code, string Message, bool AtMember = false);

    private static RecordRefusal? RecordRouteOutcome(
        string owner, string form, bool fieldMember, bool errorMember, bool collision,
        string member = "", string written = "") => form == "construction" || !collision
        ? errorMember ? null : new("TRULIC3004", $"Rejection '{member}' is not a variant of 'Kind' in {owner} 'Box'.")
        : form == "call" && member == "Length" ? new("TRULIC2175", "`Length` is a value, not a call: write `.Length` without parentheses. It takes no argument.", true)
        : form == "call" ? new("TRULIC2002", $"Member call '{member}' is not a Trulic intrinsic or a known function" + (member == "Value" ? "; did you mean 'Values'?" : ""))
        : fieldMember
            ? new("TRULIC2123", $"Rejection '{written}' in {owner} 'Box' reads its field 'Kind', a value; a check rejects with a rejection.")
            : new("TRULIC2123", $"Member '{member}' is not declared for this value", true);

    [Theory]
    [MemberData(nameof(RecordRouteCells))]
    public void ARecordFieldHead_UsesTheCompleteBinderType(
        string owner, string route, string form, bool fieldMember, bool errorMember, bool collision)
    {
        var member = fieldMember ? route == "String" ? "Length" : "Value" : "Missing";
        var written = "Kind." + member + (form == "path" ? "" : form == "call" ? "(29)" : " { X: 29 }");
        var expected = RecordRouteOutcome(owner, form, fieldMember, errorMember, collision, member, written);
        var field = collision ? "Kind" : "Text";
        var payload = form == "path" ? "" : "(X: Integer)";
        var source = $"module Test.RecordRoute\n\nerror Kind {{ {(errorMember ? member + payload : "Other" + payload)} }}\ntype Code: Integer\n\n"
            + $"{owner} Box {{\n{(owner == "entity" ? "  Id: Integer\n" : "")}  {field}: {route}\n  N: Integer\n  check N > 0 rejects {written}\n}}\n";
        if (expected is null)
            source += $"\npure Make(n: Integer): Integer\n  rejects Kind\n  verify \"make\" {{\n    (1) == 1\n    (0) rejects Kind.{member}{(form == "path" ? "" : "(29)")}\n  }}\n{{\n  let b = Box {{ {(owner == "entity" ? "Id: 1, " : "")}{field}: {(route == "String" ? "\"abcdefg\"" : "7")}, N: n }};\n  return b.N;\n}}\n";
        var cell = new CellSource("R0", "record routes", "Test.RecordRoute", [("R0.trulic", source)]);
        var parsed = Modules(cell);
        var result = SemanticAnalyzer.Analyze(parsed);
        var analyses = Assert.IsType<ModuleAnalysisSet>(result.Analyses);
        var module = analyses.Modules.Single();
        AssertRecordPayload(analyses.For(module), route, form, fieldMember, collision);
        AssertRecordDiagnostics(result.Diagnostics, expected, source, written, member);
        var directAnalysis = ModuleAnalysis.Build(parsed[0], parsed);
        AssertRecordPayload(directAnalysis, route, form, fieldMember, collision);
        var symbols = new SymbolTable(parsed[0].Name);
        symbols.Register(parsed[0]);
        var direct = new TypeChecker(symbols, parsed).Check(parsed[0]);
        AssertRecordDiagnostics(direct, expected is { Code: "TRULIC2002" } or { AtMember: true } ? null : expected,
            source, written, member);
        if (expected is not null) return;
        var run = CompileAndRun([cell]);
        Assert.Empty(run.Errors);
        Assert.Equal(2, run.Rows[cell.Id].Count);
        Assert.All(run.Rows[cell.Id], row => Assert.Equal(VerificationState.Verified, row));
    }

    private static Ast.AstNode RecordPayload(ModuleAnalysis analysis) =>
        analysis.Module.Declarations.SelectMany(d => d switch
        {
            Ast.ShapeDecl s => s.Checks,
            Ast.EntityDecl e => e.Checks,
            _ => (IReadOnlyList<Ast.CheckClause>)[],
        }).Single().RejectsExpr;

    private static void AssertRecordPayload(ModuleAnalysis analysis, string route, string form, bool member, bool collision)
    {
        var head = RecordPayload(analysis);
        Assert.True(analysis.Typed.TryGetType(head, out var type), "The complete record payload must have a table entry.");
        if (collision && form != "construction")
        {
            if (form == "call" || !member) Assert.Null(type);
            else Assert.Equal(new BoundTypeIdentity.BuiltIn("Integer"), Assert.IsType<BoundType>(type).Identity);
        }
        else Assert.Equal(new BoundTypeIdentity.BuiltIn("ValidationError"), Assert.IsType<BoundType>(type).Identity);
        var absent = new Ast.IdentifierExpr("absent", new Ast.SourceLocation(999, 999));
        Assert.False(analysis.Typed.TryGetType(absent, out _));
    }

    private static void AssertRecordDiagnostics(
        IReadOnlyList<Diagnostics.Diagnostic> diagnostics, RecordRefusal? expected, string source, string written, string member)
    {
        var line = source.Split('\n').Select((text, index) => (text, index)).Single(p => p.text.Contains("check N > 0 rejects", StringComparison.Ordinal));
        var column = line.text.IndexOf(written, StringComparison.Ordinal) + 1;
        if (expected?.AtMember == true) column += "Kind.".Length;
        var actual = diagnostics.Select(d => (d.Code, d.Message, d.Severity, d.Location.Line, d.Location.Column)).ToList();
        var wanted = expected is null ? [] : new List<(string, string, Diagnostics.DiagnosticSeverity, int, int)> { (expected.Code, expected.Message, Diagnostics.DiagnosticSeverity.Error, line.index + 1, column) };
        Assert.True(wanted.SequenceEqual(actual), "Expected: " + string.Join(" | ", wanted) + "\nActual: " + string.Join(" | ", actual));
    }

    // Identity sub-cube: path-only, both record owners, local/imported holders
    // and imported holders beside local homonyms; result identity varies
    // independently of the written error. Calls/constructions use the core grid.
    public static TheoryData<string, string, string, bool, bool, bool> RecordIdentityCells()
    {
        var data = new TheoryData<string, string, string, bool, bool, bool>();
        foreach (var owner in new[] { "shape", "entity" })
        foreach (var scope in new[] { "local", "imported", "homonym" })
        foreach (var result in new[] { "Fault", "Code" })
        foreach (var fieldMember in new[] { true, false })
        foreach (var errorMember in new[] { true, false })
        foreach (var collision in new[] { true, false })
            data.Add(owner, scope, result, fieldMember, errorMember, collision);
        return data;
    }

    [Fact]
    public void RecordIdentityPopulation_IsComplete()
    {
        Assert.Equal(96, RecordIdentityCells().Count);
        var counts = RecordIdentityCells().GroupBy(r => RecordRouteOutcome(
            (string)r[0], "path", (bool)r[3], (bool)r[4], (bool)r[5])?.Code ?? "clean")
            .ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(new Dictionary<string, int> { ["clean"] = 24, ["TRULIC3004"] = 24, ["TRULIC2123"] = 48 }
            .OrderBy(p => p.Key), counts.OrderBy(p => p.Key));
    }

    [Theory]
    [MemberData(nameof(RecordIdentityCells))]
    public void ARecordFieldHead_PreservesTheHeldDeclarationIdentity(
        string owner, string scope, string resultType, bool fieldMember, bool errorMember, bool collision)
    {
        var member = fieldMember ? "Bad" : "Missing";
        var written = "Kind." + member;
        var expected = RecordRouteOutcome(owner, "path", fieldMember, errorMember, collision, member, written);
        var declarations = $"error Fault {{ Held }}\ntype Code: Integer\nshape Holder {{\n  Bad: {resultType}\n  example One: Holder {{ Bad: {(resultType == "Code" ? "7" : "Fault.Held")} }}\n}}\n";
        var imported = scope != "local";
        var source = "module Test.RecordIdentity\n\n"
            + (imported ? "import Test.RecordLibrary as Lib { Holder }\n" : "")
            + (scope == "homonym" ? "error Fault { Local }\ntype Code: String\n" : "")
            + (imported ? "" : declarations)
            + $"error Kind {{ {(errorMember ? member : "Other")} }}\n{owner} Box {{\n"
            + (owner == "entity" ? "  Id: Integer\n" : "")
            + $"  {(collision ? "Kind" : "Text")}: Holder\n  N: Integer\n  check N > 0 rejects {written}\n}}\n";
        if (expected is null)
            source += $"\npure Make(n: Integer): Integer\n  rejects Kind\n  verify \"make\" {{\n    (1) == 1\n    (0) rejects Kind.{member}\n  }}\n{{\n"
                + $"  let b = Box {{ {(owner == "entity" ? "Id: 1, " : "")}Text: Holder.One, N: n }};\n  return b.N;\n}}\n";
        var files = new List<(string File, string Text)> { ("I0.trulic", source) };
        if (imported) files.Add(("I0.Lib.trulic", "module Test.RecordLibrary\n\n" + declarations));
        var cell = new CellSource("I0", "record identity", "Test.RecordIdentity", files);
        var modules = Modules(cell);
        var analysisResult = SemanticAnalyzer.Analyze(modules);
        var set = Assert.IsType<ModuleAnalysisSet>(analysisResult.Analyses);
        var analysis = set.For(set.Modules.Single(m => m.Name == "Test.RecordIdentity"));
        foreach (var a in new[] { analysis, ModuleAnalysis.Build(modules[0], modules) })
        {
            var head = RecordPayload(a);
            Assert.True(a.Typed.TryGetType(head, out var type));
            if (!collision) Assert.Equal(new BoundTypeIdentity.BuiltIn("ValidationError"), Assert.IsType<BoundType>(type).Identity);
            else if (!fieldMember) Assert.Null(type);
            else
            {
                var identity = new BoundTypeIdentity.Declared(imported ? "Test.RecordLibrary" : "Test.RecordIdentity", resultType);
                Assert.Equal(identity, Assert.IsType<BoundType>(type).Identity);
                var declaration = a.BuiltOver.Single(m => m.Name == identity.ModuleName).Declarations
                    .Single(d => d is Ast.ErrorDecl e && e.Name == resultType || d is Ast.TypeAliasDecl t && t.Name == resultType);
                Assert.Same(declaration, a.DeclarationOf(type!)!.Declaration);
            }
        }
        AssertRecordDiagnostics(analysisResult.Diagnostics, expected, source, written, member);
        var direct = new TypeChecker(analysisResult.SymbolTable, modules).Check(modules[0]);
        AssertRecordDiagnostics(direct, expected is { AtMember: true } ? null : expected, source, written, member);
        if (expected is not null) return;
        var run = CompileAndRun([cell]);
        Assert.Empty(run.Errors);
        Assert.Equal(2, run.Rows[cell.Id].Count);
        Assert.All(run.Rows[cell.Id], r => Assert.Equal(VerificationState.Verified, r));
    }

    // Composed path sub-cube: local holder -> built-in or alias member, with
    // and without an imported error owner at the intermediate name. The head
    // is the field either way (D38), so the classifier reads the value in
    // every cell; only actual/declared final members are crossed here.
    // Missing members and forms use RecordRouteCells. Imported holders require
    // the visible import owner; transition value channels are
    // TransitionFieldValueGridTests'.
    public static TheoryData<string, string, bool, bool> ComposedRecordCells()
    {
        var data = new TheoryData<string, string, bool, bool>();
        foreach (var owner in new[] { "shape", "entity" })
        foreach (var route in new[] { "String", "Code" })
        foreach (var visibleOwner in new[] { true, false })
        foreach (var imported in new[] { true, false })
            if (visibleOwner || !imported)
                data.Add(owner, route, visibleOwner, imported);
        return data;
    }

    [Fact]
    public void ComposedRecordPopulation_IsComplete()
    {
        Assert.Equal(12, ComposedRecordCells().Count);
        Assert.Equal(8, ComposedRecordCells().Count(r => (bool)r[2]));
        Assert.Equal(4, ComposedRecordCells().Count(r => !(bool)r[2]));
    }

    [Theory]
    [MemberData(nameof(ComposedRecordCells))]
    public void AComposedRecordPath_HasAnExplicitClassifierBoundary(string owner, string route, bool visibleOwner, bool importedHolder)
    {
        var member = route == "String" ? "Length" : "Value";
        var source = "module Test.Composed\n\n"
            + (visibleOwner ? $"import Test.ComposedLibrary as Kind {{ {(importedHolder ? "Bad, Holder" : "Bad")} }}\n" : "error Kind { Bad }\n")
            + (importedHolder ? "type Code: String\n" : $"type Code: Integer\nshape Holder {{ Bad: {route} }}\n")
            + $"{owner} Box {{\n"
            + (owner == "entity" ? "  Id: Integer\n" : "")
            + $"  Kind: Holder\n  N: Integer\n  check N > 0 rejects Kind.Bad.{member}\n}}\n";
        var modules = new List<Ast.ModuleDecl> { TrulicParser.Parse(source) };
        if (visibleOwner) modules.Add(TrulicParser.Parse($"module Test.ComposedLibrary\n\nerror Bad {{ {member} }}\ntype Code: Integer\nshape Holder {{ Bad: {route} }}\n"));
        var result = SemanticAnalyzer.Analyze(modules);
        var set = Assert.IsType<ModuleAnalysisSet>(result.Analyses);
        var a = set.For(set.Modules[0]);
        var head = RecordPayload(a);
        Assert.True(RejectionForms.FieldHeaded(head, n => n == "Kind", _ => Ast.TypeRef.Simple("Holder"), a));
        Assert.True(TransitionRejections.ReadsAValue(head, a.Typed));
        Assert.True(a.Typed.TryGetType(head, out var type));
        Assert.Equal(new BoundTypeIdentity.BuiltIn("Integer"), Assert.IsType<BoundType>(type).Identity);
        var symbol = Assert.IsType<Analysis.Binding.Symbol.Member>(a.Typed.SymbolOf(head));
        Assert.Equal(route == "String" ? (BoundTypeIdentity)new BoundTypeIdentity.BuiltIn("String")
            : new BoundTypeIdentity.Declared(importedHolder ? "Test.ComposedLibrary" : "Test.Composed", "Code"),
            Assert.IsType<BoundType>(symbol.Owner).Identity);
        var written = $"Kind.Bad.{member}";
        AssertRecordDiagnostics(result.Diagnostics,
            new("TRULIC2123", $"Rejection '{written}' in {owner} 'Box' reads its field 'Kind', a value; a check rejects with a rejection."),
            source, written, member);
    }

    [Theory]
    [InlineData("shape")]
    [InlineData("entity")]
    public void ABareRecordRejection_KeepsItsInlineIdentity(string owner)
    {
        var source = $"module Test.BareRecord\n\n{owner} Box {{\n"
            + (owner == "entity" ? "  Id: Integer\n" : "")
            + "  Kind: String\n  N: Integer\n  check N > 0 rejects Low\n}\n"
            + "pure Make(n: Integer): Integer\n  rejects Box.Low\n  verify \"make\" {\n    (1) == 1\n    (0) rejects Box.Low\n  }\n{\n"
            + $"  let b = Box {{ {(owner == "entity" ? "Id: 1, " : "")}Kind: \"abcdefg\", N: n }};\n  return b.N;\n}}\n";
        var cell = new CellSource("B0", "bare record", "Test.BareRecord", [("B0.trulic", source)]);
        var result = SemanticAnalyzer.Analyze(Modules(cell));
        Assert.Empty(result.Diagnostics);
        var set = Assert.IsType<ModuleAnalysisSet>(result.Analyses);
        var a = set.For(set.Modules[0]);
        Assert.True(a.Typed.TryGetType(RecordPayload(a), out var type));
        Assert.Equal(new BoundTypeIdentity.BuiltIn("ValidationError"), Assert.IsType<BoundType>(type).Identity);
        var run = CompileAndRun([cell]);
        Assert.Empty(run.Errors);
        Assert.Equal(2, run.Rows[cell.Id].Count);
        Assert.All(run.Rows[cell.Id], r => Assert.Equal(VerificationState.Verified, r));
    }

    public static TheoryData<string> CheckedKinds() => ["alias", "shape", "entity", "generic shape"];

    /// <summary>
    /// A type of each nested type's name is refused exactly where its checks
    /// generate that nested type (§2.3). Across an inline rejection present or
    /// absent, and one owner, two owners, or two owners beside a check that
    /// rejects with text, a refused cell is one TRULIC2169 at the declaration
    /// and fails C# past analysis; every other cell analyses clean, compiles
    /// and runs. A reservation made unconditional, or one that counts a single
    /// owner as two, fails here.
    /// </summary>
    [Theory]
    [MemberData(nameof(CheckedKinds))]
    public void ANestedTypeName_IsRefusedExactlyWhereTheChecksGenerateIt(string kind)
    {
        var failures = new List<string>();
        var legal = new List<CellSource>();
        var (cells, refused) = (0, 0);
        foreach (var inline in new[] { false, true })
            foreach (var owners in new[] { "one", "two", "two and text" })
                foreach (var name in NestedTypes)
                {
                    var cell = NestedTypeCell(kind, inline, owners, name, cells++);
                    var label = $"{name} (inline: {inline}, owners: {owners})";
                    var diagnostics = SemanticAnalyzer.Analyze(Modules(cell)).Diagnostics
                        .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error).ToList();
                    if ((inline && name is "Rejection" or "Variants") || (owners == "two" && name == "CreateRejection"))
                    {
                        refused++;
                        if (diagnostics is not [{ Code: "TRULIC2169" } refusal]
                            || !refusal.Message.Contains($"`{name}`", StringComparison.Ordinal)
                            || (refusal.Location.Line, refusal.Location.Column) != (11, 1))
                            failures.Add($"{label}: expected one TRULIC2169 at (11, 1), got {string.Join("; ", diagnostics.Select(d => $"{d.Code} {d.Location.Line},{d.Location.Column} {d.Message}"))}");
                        if (!CompileAndRun([cell]).Errors.ContainsKey(cell.Id))
                            failures.Add($"{label}: compiles past analysis, so the refusal is not needed");
                    }
                    else if (diagnostics.Count > 0)
                        failures.Add($"{label}: {string.Join("; ", diagnostics.Select(d => $"{d.Code} {d.Message}"))}");
                    else
                        legal.Add(cell);
                }

        var run = CompileAndRun(legal);
        foreach (var cell in legal)
        {
            if (run.Errors.TryGetValue(cell.Id, out var errors))
                failures.Add($"{cell.Name}: {errors[0]}");
            else if (run.Rows.GetValueOrDefault(cell.Id) is not { Count: > 0 } rows || rows.Any(r => r != VerificationState.Verified))
                failures.Add($"{cell.Name}: rows {string.Join(", ", run.Rows.GetValueOrDefault(cell.Id) ?? [])}");
        }
        Assert.True(failures.Count == 0, $"{kind}: {failures.Count} cells fail:\n" + string.Join("\n", failures));
        Assert.Equal((18, 8, 10), (cells, refused, legal.Count));
    }

    /// <summary>A type named <paramref name="n"/>, declared at line 11, whose
    /// checks name an inline rejection or not, and the owners given.</summary>
    private static CellSource NestedTypeCell(string kind, bool inline, string owners, string n, int index)
    {
        var (first, second) = inline ? ("Small", "Fault.Low") : ("Fault.Low", "Other.Worse");
        var subject = kind == "alias" ? "value" : "K";
        var checks = $"  check {subject} > 0 rejects {first}\n"
            + (owners == "one" ? "" : $"  check {subject} != 5 rejects {second}\n")
            + (owners == "two and text" ? $"  check {subject} != 6 rejects \"not six\"\n" : "");
        var generic = kind == "generic shape";
        var body = kind == "alias"
            ? $"type {n}: Integer\n{checks}  verify \"v\" {{\n    (1) == 1\n    (0) rejects {first}\n"
              + (owners == "one" ? "" : $"    (5) rejects {second}\n") + "  }\n"
            : $"{(generic ? "shape" : kind)} {n}{(generic ? "<T>" : "")} {{\n{(kind == "entity" ? "  Id: Integer\n" : "")}  K: Integer\n"
              + $"{(generic ? "  V: T\n" : "")}{checks}"
              + $"  example One{(generic ? $": {n}<Integer>" : "")} {{\n{(kind == "entity" ? "    Id: 1\n" : "")}    K: 1\n"
              + $"{(generic ? "    V: 2\n" : "")}  }}\n}}\n\n"
              + $"pure Sample(): Integer\n  verify \"sample\" {{\n    () == 1\n  }}\n{{\n  return {n}.One.K;\n}}\n";
        var id = $"N{index}";
        var module = $"Test.{id}";
        var source = $"module {module}\n\nerror Fault {{\n  Low\n}}\n\nerror Other {{\n  Worse\n}}\n\n{body}";
        return new CellSource(id, $"{n} (inline: {inline}, owners: {owners})", module, [($"{id}.trulic", source)]);
    }

    /// <summary>
    /// A generic shape's fields sit on the generic record and its nested types
    /// on the non-generic companion, so a field may take a nested type's name
    /// there; on a non-generic shape it is refused at the field (TRULIC2169).
    /// </summary>
    [Theory]
    [InlineData("Rejection")]
    [InlineData("Variants")]
    [InlineData("CreateRejection")]
    public void AGenericShapesField_MayTakeANestedTypesName(string n)
    {
        var source = $$"""
            module Test.F0

            error Fault {
              Low
            }

            shape Box<T> {
              K: Integer
              V: T
              {{n}}: Integer
              check K > 0 rejects Small
              check K != 5 rejects Fault.Low
              example One: Box<Integer> {
                K: 1
                V: 2
                {{n}}: 3
              }
            }

            pure Sample(): Integer
              verify "sample" {
                () == 3
              }
            {
              return Box.One.{{n}};
            }
            """.ReplaceLineEndings("\n");
        var cell = new CellSource("F0", n, "Test.F0", [("F0.trulic", source)]);
        Assert.Empty(Analyse(cell).Errors);
        var run = CompileAndRun([cell]);
        Assert.Empty(run.Errors);
        Assert.Equal([VerificationState.Verified], run.Rows[cell.Id]);
    }

    public static TheoryData<string, string, bool> BlockExampleCells() => new()
    {
        { "shape", "Command", true },
        { "entity", "Command", true },
        { "shape", "Go", false },
        { "entity", "Go", false },
    };

    /// <summary>
    /// A record's block that generates commands puts the nested union
    /// <c>Command</c> on the record, so an example of that name is refused at
    /// the example (TRULIC2169) and fails C# past analysis; an example named
    /// like a command (<c>Go</c>) compiles and runs.
    /// </summary>
    [Theory]
    [MemberData(nameof(BlockExampleCells))]
    public void AnExampleNamedLikeTheBlocksCommandUnion_IsRefused(string kind, string n, bool refused)
    {
        var entity = kind == "entity";
        var source = $$"""
            module Test.B0

            {{kind}} Door {
            {{(entity ? "  Id: Integer\n" : "")}}  Q: Integer

              transitions {
                init { {{(entity ? "Id: 1, " : "")}}Q: 0 }

                Go(x: Integer) {
                  _ => with { Q: x }
                }

                verify "door" {
                  Go(Door { {{(entity ? "Id: 1, " : "")}}Q: 0 }, 1) is { Q: 1 }
                }
              }

              example {{n}} {
            {{(entity ? "    Id: 1\n" : "")}}    Q: 1
              }
            }

            pure Make(): Integer
              verify "make" {
                () == 1
              }
            {
              return Door.{{n}}.Q;
            }
            """.ReplaceLineEndings("\n");
        var cell = new CellSource("B0", n, "Test.B0", [("B0.trulic", source)]);
        var errors = SemanticAnalyzer.Analyze(Modules(cell)).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error).ToList();
        var run = CompileAndRun([cell]);
        if (refused)
        {
            var refusal = Assert.Single(errors);
            Assert.Equal("TRULIC2169", refusal.Code);
            Assert.Contains($"the example `{n}` of {kind} `Door`", refusal.Message, StringComparison.Ordinal);
            Assert.Equal((entity ? 19 : 18, 3), (refusal.Location.Line, refusal.Location.Column));
            Assert.True(run.Errors.ContainsKey(cell.Id), "the refused module compiles past analysis");
            return;
        }
        Assert.Empty(errors);
        Assert.Empty(run.Errors);
        Assert.Equal(2, run.Rows[cell.Id].Count);
        Assert.All(run.Rows[cell.Id], row => Assert.Equal(VerificationState.Verified, row));
    }

    /// <summary>
    /// A check that names the owner's own inline rejection under the owner's
    /// name, bare (<c>rejects Zed.Small</c>) or with its module
    /// (<c>rejects Test.S0.Zed.Small</c>), beside <c>rejects Small</c>, names
    /// the one owner the bare spelling names: the owner is the declaration the
    /// head resolves to. So <c>Create</c> rejects with the owner's
    /// <c>Rejection</c>, a handling form answers it, and a type
    /// <c>CreateRejection</c> in that shape is free.
    /// </summary>
    [Theory]
    [InlineData("Zed", false)]
    [InlineData("CreateRejection", false)]
    [InlineData("Zed", true)]
    [InlineData("CreateRejection", true)]
    public void ASelfQualifiedInlineRejection_IsTheOwnersOwn(string n, bool withModule)
    {
        var self = withModule ? $"Test.S0.{n}" : n;
        var source = $$"""
            module Test.S0

            type {{n}}: Integer
              check value > 0 rejects Small
              check value != 5 rejects {{self}}.Small
              verify "self" {
                (1) == 1
                (0) rejects {{n}}.Small
                (5) rejects Small
              }

            pure Handle(a: Integer): Integer
              verify "handle" {
                (1) == 1
                (0) == -1
                (5) == -1
              }
            {
              return match {{n}}(a) {
                {{n}}.Small => -1
                z => z.Value
              };
            }
            """.ReplaceLineEndings("\n");
        var cell = new CellSource("S0", n, "Test.S0", [("S0.trulic", source)]);
        Assert.Empty(Analyse(cell).Errors);
        var run = CompileAndRun([cell]);
        Assert.Empty(run.Errors);
        Assert.Equal(6, run.Rows[cell.Id].Count);
        Assert.All(run.Rows[cell.Id], row => Assert.Equal(VerificationState.Verified, row));
    }

    /// <summary>
    /// A shape's or an entity's check that names the record's own inline
    /// rejection under the record's name, bare or with its module, names the
    /// record's one owner too: the record compiles and runs, and a record
    /// named <c>CreateRejection</c> in that shape is free.
    /// </summary>
    [Theory]
    [InlineData("shape", "Box", false)]
    [InlineData("shape", "Box", true)]
    [InlineData("shape", "CreateRejection", true)]
    [InlineData("entity", "Box", true)]
    [InlineData("entity", "CreateRejection", true)]
    public void ARecordsSelfQualifiedInlineRejection_IsTheRecordsOwn(string kind, string n, bool withModule)
    {
        var entity = kind == "entity";
        var self = withModule ? $"Test.S1.{n}" : n;
        var source = $$"""
            module Test.S1

            {{kind}} {{n}} {
            {{(entity ? "  Id: Integer\n" : "")}}  K: Integer
              check K > 0 rejects Small
              check K != 5 rejects {{self}}.Small
              example One {
            {{(entity ? "    Id: 1\n" : "")}}    K: 1
              }
            }

            pure Make(a: Integer): Integer
              rejects {{n}}.Small
              verify "make" {
                (1) == 1
                (0) rejects {{n}}.Small
                (5) rejects {{n}}.Small
              }
            {
              let b = {{n}} { {{(entity ? "Id: 1, " : "")}}K: a };
              return b.K;
            }

            pure Sample(): Integer
              verify "sample" {
                () == 1
              }
            {
              return {{n}}.One.K;
            }
            """.ReplaceLineEndings("\n");
        var cell = new CellSource("S1", $"{kind} {n}", "Test.S1", [("S1.trulic", source)]);
        Assert.Empty(Analyse(cell).Errors);
        var run = CompileAndRun([cell]);
        Assert.Empty(run.Errors);
        Assert.Equal(4, run.Rows[cell.Id].Count);
        Assert.All(run.Rows[cell.Id], row => Assert.Equal(VerificationState.Verified, row));
    }

    /// <summary>
    /// An inline rejection may take the name <c>CreateRejection</c> where the
    /// checks name one owner, since no union of that name is generated, and
    /// may not beside a second owner (TRULIC2003).
    /// </summary>
    [Theory]
    [InlineData("alias", false)]
    [InlineData("alias", true)]
    [InlineData("shape", false)]
    [InlineData("shape", true)]
    public void AnInlineRejectionNamedCreateRejection_IsFreeBesideOneOwner(string kind, bool second)
    {
        var extra = second ? "  check K != 5 rejects Fault.Low\n" : "";
        var rows = second ? "    (5) rejects Fault.Low\n" : "";
        var body = kind == "alias"
            ? $"type Amount: Integer\n{extra.Replace("K", "value")}  check value > 0 rejects CreateRejection\n"
              + $"  verify \"amount\" {{\n    (1) == 1\n    (0) rejects CreateRejection\n{rows}  }}\n"
            : $"shape Box {{\n  K: Integer\n{extra}  check K > 0 rejects CreateRejection\n  example One {{\n    K: 1\n  }}\n}}\n\n"
              + "pure Sample(): Integer\n  verify \"sample\" {\n    () == 1\n  }\n{\n  return Box.One.K;\n}\n";
        var cell = new CellSource("R0", kind, "Test.R0",
            [("R0.trulic", $"module Test.R0\n\nerror Fault {{\n  Low\n}}\n\n{body}")]);
        var errors = Analyse(cell).Errors;
        if (second)
        {
            var clash = Assert.Single(errors);
            Assert.Equal("TRULIC2003", clash.Code);
            Assert.Contains("'CreateRejection'", clash.Message, StringComparison.Ordinal);
            Assert.True(CompileAndRun([cell]).Errors.ContainsKey(cell.Id), "the refused module compiles past analysis");
            return;
        }
        Assert.Empty(errors);
        var run = CompileAndRun([cell]);
        Assert.Empty(run.Errors);
        Assert.NotEmpty(run.Rows[cell.Id]);
        Assert.All(run.Rows[cell.Id], row => Assert.Equal(VerificationState.Verified, row));
    }

    /// <summary>
    /// A generic shape's examples live on its non-generic companion class,
    /// with its rejections, so an example there may take the name of a field
    /// or of a member only the generic record declares, and not the shape's
    /// own name, a nested type its checks generate, or a member of
    /// <c>object</c> its static member would hide (TRULIC2169).
    /// </summary>
    [Theory]
    [InlineData("K", null)]
    [InlineData("Parse", null)]
    [InlineData("Equals", "TRULIC2169")]
    [InlineData("GetType", "TRULIC2169")]
    [InlineData("Box", "TRULIC2169")]
    [InlineData("Rejection", "TRULIC2169")]
    [InlineData("Variants", "TRULIC2169")]
    public void AGenericShapesExample_IsRefusedOnlyForItsCompanionsNames(string n, string? code)
    {
        var source = $$"""
            module Test.G0

            shape Box<T> {
              K: Integer
              V: T
              check K > 0 rejects Low
              example {{n}}: Box<Integer> {
                K: 1
                V: 2
              }
            }

            pure Sample(): Integer
              verify "sample" {
                () == 1
              }
            {
              return Box.{{n}}.K;
            }
            """.ReplaceLineEndings("\n");
        var cell = new CellSource("G0", n, "Test.G0", [("G0.trulic", source)]);
        var errors = Analyse(cell).Errors;
        if (code is not null)
        {
            var refusal = Assert.Single(errors);
            Assert.Equal(code, refusal.Code);
            Assert.Contains($"`{n}`", refusal.Message, StringComparison.Ordinal);
            return;
        }
        Assert.Empty(errors);
        var run = CompileAndRun([cell]);
        Assert.Empty(run.Errors);
        Assert.Equal([VerificationState.Verified], run.Rows[cell.Id]);
    }

    /// <summary>
    /// The owners of an alias's checks are the declarations their heads
    /// resolve to (<c>RejectionForms.WrittenOwner</c>): another alias's inline
    /// rejection beside a declared error is two owners. The module analyses
    /// clean, compiles and runs, and a type named <c>CreateRejection</c> with
    /// those checks is refused, since the union exists.
    /// </summary>
    [Theory]
    [InlineData("Zed", null)]
    [InlineData("CreateRejection", "TRULIC2169")]
    public void ChecksOfAnotherAliasAndAnError_EmitOneUnionOfBoth(string n, string? code)
    {
        var (first, second) = ("Amount.Small", "Fault.Low");
        var header = "error Fault {\n  Low\n}\n\ntype Amount: Integer\n  check value > 0 rejects Small\n"
            + "  verify \"amount\" {\n    (1) == 1\n    (0) rejects Small\n  }\n\n";
        var source = $"module Test.T1\n\n{header}type {n}: Integer\n  check value > 0 rejects {first}\n"
            + $"  check value != 5 rejects {second}\n  verify \"two\" {{\n    (1) == 1\n    (0) rejects {first}\n    (5) rejects {second}\n  }}\n";
        var cell = new CellSource("T1", n, "Test.T1", [("T1.trulic", source)]);
        var errors = Analyse(cell).Errors;
        if (code is not null)
        {
            var refusal = Assert.Single(errors);
            Assert.Equal(code, refusal.Code);
            Assert.Contains($"`{n}`", refusal.Message, StringComparison.Ordinal);
            return;
        }
        Assert.Empty(errors);
        var run = CompileAndRun([cell]);
        Assert.Empty(run.Errors);
        Assert.NotEmpty(run.Rows[cell.Id]);
        Assert.All(run.Rows[cell.Id], row => Assert.Equal(VerificationState.Verified, row));
    }

    public static TheoryData<string> GenericRecordKinds() => ["shape", "entity"];

    /// <summary>
    /// A generic record's inline rejections live on its non-generic companion
    /// class with its examples and nested types, apart from the generic
    /// record's fields and parser. Each member name of either class names the
    /// rejection: a name the companion or the rejection's own record holds is
    /// TRULIC2003 and fails C# past analysis, and any other analyses clean,
    /// compiles and runs, so <c>rejects Parse</c>, <c>rejects Deconstruct</c>
    /// or a rejection named like a field is free there.
    /// </summary>
    [Theory]
    [MemberData(nameof(GenericRecordKinds))]
    public void AGenericRecordsInlineRejection_IsRefusedOnlyForItsCompanionsNames(string kind)
    {
        var control = GenericRecordCell(kind, ControlName, 0);
        Assert.Empty(Analyse(control).Errors);
        var controlRun = CompileAndRun([control]);
        Assert.Empty(controlRun.Errors);
        Assert.Equal(4, controlRun.Rows[control.Id].Count);
        Assert.All(controlRun.Rows[control.Id], row => Assert.Equal(VerificationState.Verified, row));

        string[] template = ["Box", "Fault", "Low", "Make", "Sample"];
        var names = MemberNames(controlRun.Assembly!, control.Module, ["Box", "Box`1"])
            .Where(name => name != ControlName && !template.Contains(name) && !name.Contains('`'))
            .ToList();
        string[] refused = [.. NestedTypes, .. RejectionRecordMembers, .. ObjectHidden, "One"];

        var failures = new List<string>();
        var legal = new List<CellSource>();
        var refusedCells = new List<CellSource>();
        for (var index = 0; index < names.Count; index++)
        {
            var cell = GenericRecordCell(kind, names[index], index + 1);
            var errors = Analyse(cell).Errors;
            if (refused.Contains(names[index]))
            {
                if (errors is not [{ Code: "TRULIC2003" } clash] || !clash.Message.Contains($"'{names[index]}'", StringComparison.Ordinal))
                    failures.Add($"{names[index]}: expected one TRULIC2003 naming it, got {string.Join("; ", errors)}");
                else
                    refusedCells.Add(cell);
            }
            else if (errors.Count > 0)
                failures.Add($"{names[index]}: {string.Join("; ", errors)}");
            else
                legal.Add(cell);
        }
        var run = CompileAndRun(legal);
        foreach (var cell in legal)
        {
            if (run.Errors.TryGetValue(cell.Id, out var errors))
                failures.Add($"{cell.Name}: {errors[0]}");
            else if (run.Rows.GetValueOrDefault(cell.Id) is not { Count: 4 } rows || rows.Any(r => r != VerificationState.Verified))
                failures.Add($"{cell.Name}: rows {string.Join(", ", run.Rows.GetValueOrDefault(cell.Id) ?? [])}");
        }
        var refusedRun = CompileAndRun(refusedCells);
        foreach (var cell in refusedCells.Where(cell => !refusedRun.Errors.ContainsKey(cell.Id)))
            failures.Add($"{cell.Name}: refused, but its C# compiles past analysis");
        Assert.True(failures.Count == 0, $"generic {kind}: {failures.Count} of {names.Count} cells fail:\n" + string.Join("\n", failures));
        Assert.Contains("Parse", names);
        Assert.Contains("K", names);
        Assert.Contains("CompareTo", names);
        Assert.Contains("Deconstruct", names);
        Assert.Equal(GenericRecordCounts[kind], (names.Count, legal.Count));
    }

    /// <summary>The names and legal cells of each generic record kind.</summary>
    private static readonly Dictionary<string, (int Names, int Legal)> GenericRecordCounts = new(StringComparer.Ordinal)
    {
        ["shape"] = (26, 14),
        ["entity"] = (27, 15),
    };

    /// <summary>A generic shape or entity whose check names the inline
    /// rejection <paramref name="n"/> beside a second owner, with an example.</summary>
    private static CellSource GenericRecordCell(string kind, string n, int index)
    {
        var entity = kind == "entity";
        var id = $"G{index}";
        var module = $"Test.{id}";
        var source = $$"""
            module {{module}}

            error Fault {
              Low
            }

            {{kind}} Box<T> {
            {{(entity ? "  Id: Integer\n" : "")}}  K: Integer
              V: T
              check K > 0 rejects {{n}}
              check K != 5 rejects Fault.Low
              example One: Box<Integer> {
            {{(entity ? "    Id: 1\n" : "")}}    K: 1
                V: 2
              }
            }

            pure Make(a: Integer): Integer
              rejects Box.{{n}} | Fault
              verify "make" {
                (1) == 1
                (0) rejects Box.{{n}}
                (5) rejects Fault.Low
              }
            {
              let b = Box<Integer> { {{(entity ? "Id: 1, " : "")}}K: a, V: 2 };
              return b.K;
            }

            pure Sample(): Integer
              verify "sample" {
                () == 1
              }
            {
              return Box.One.K;
            }
            """.ReplaceLineEndings("\n");
        return new CellSource(id, n, module, [($"{id}.trulic", source)]);
    }

    public static TheoryData<string, bool> CommandRejectionCells() => new()
    {
        { "shape", true },
        { "entity", true },
        { "generic shape", false },
        { "overloaded", false },
    };

    /// <summary>
    /// An inline rejection named <c>Command</c> is refused (TRULIC2003) only
    /// beside a block that generates the nested <c>Command</c> union: a
    /// generic host's block and a block whose transitions overload a name
    /// generate none, so the name is free there and the module runs.
    /// </summary>
    [Theory]
    [MemberData(nameof(CommandRejectionCells))]
    public void AnInlineRejectionNamedCommand_IsRefusedOnlyBesideTheCommandUnion(string host, bool refused)
    {
        var generic = host == "generic shape";
        var entity = host == "entity";
        var door = generic ? "Door<Integer>" : "Door";
        var fill = (entity ? "Id: 1, " : "") + (generic ? "V: 1, " : "");
        var second = host == "overloaded"
            ? "\n    Go(x: Integer, y: Integer) {\n      _ => with { Q: x + y }\n    }\n"
            : "";
        var rows = generic ? "" : $"\n    verify \"door\" {{\n      Go(Door {{ {fill}Q: 0 }}, 1) is {{ Q: 1 }}\n    }}\n";
        var source = $"module Test.D0\n\n{(entity ? "entity" : "shape")} Door{(generic ? "<T>" : "")} {{\n"
            + (entity ? "  Id: Integer\n" : "") + "  Q: Integer\n" + (generic ? "  V: T\n" : "")
            + "  check Q >= 0 rejects Command\n\n  transitions {\n"
            + "    Go(x: Integer) {\n      _ => with { Q: x }\n    }\n" + second + rows + "  }\n}\n\n"
            + "pure Make(a: Integer): Integer\n  rejects Door.Command\n  verify \"make\" {\n    (1) == 1\n    (-1) rejects Door.Command\n  }\n"
            + $"{{\n  let d = {door} {{ {fill}Q: a }};\n  return d.Q;\n}}\n";
        var cell = new CellSource("D0", host, "Test.D0", [("D0.trulic", source)]);
        var errors = Analyse(cell).Errors;
        var run = CompileAndRun([cell]);
        if (refused)
        {
            var clash = Assert.Single(errors);
            Assert.Equal("TRULIC2003", clash.Code);
            Assert.Contains("'Command'", clash.Message, StringComparison.Ordinal);
            Assert.True(run.Errors.ContainsKey(cell.Id), "the refused module compiles past analysis");
            return;
        }
        Assert.Empty(errors);
        Assert.Empty(run.Errors);
        Assert.NotEmpty(run.Rows[cell.Id]);
        Assert.All(run.Rows[cell.Id], row => Assert.Equal(VerificationState.Verified, row));
    }

    /// <summary>The C# classes a host's members belong to, by name in the
    /// control module.</summary>
    private static string[] HostClasses(string host, string use) => host switch
    {
        "alias" => [use == "own" ? ControlName : "Amount"],
        "shape" or "entity" => [use == "own" ? ControlName : "Box"],
        "union" => ["Pick"],
        "error" => ["Fault"],
        "function" => [EmittedTypeNames.FunctionsClass("Test.C0")],
        "transitions" => [EmittedTypeNames.ForTransitions("Door")],
        "enum" => [ControlName, EmittedTypeNames.ForEnumBoundary(ControlName)],
        "type union" => use == "own" ? [ControlName, ControlName + "WireForm"] : ["Pay", "PayWireForm"],
        "injected error" or "imported injected error" => ["Fault"],
        "union with a block" => [ControlName, EmittedTypeNames.ForTransitions(ControlName)],
        "status column" => [ControlName, EmittedTypeNames.ForTransitions("Door")],
        "shape with a block" => ["Door"],
        _ => throw new ArgumentOutOfRangeException(nameof(host), host, null),
    };

    /// <summary>The names a Trulic type can be spelled with, of every member
    /// the host's classes and the classes nested in them declare or inherit.
    /// An explicit interface implementation counts by its own name
    /// (<c>CompareTo</c>), which it leaves free on the class.</summary>
    private static List<string> MemberNames(Assembly assembly, string module, string[] classes)
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        var names = new SortedSet<string>(StringComparer.Ordinal);
        void Visit(Type type)
        {
            foreach (var member in type.GetMembers(all))
                names.Add(member.Name[(member.Name.LastIndexOf('.') + 1)..]);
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
    private static Analysed Analyse(CellSource cell)
    {
        var diagnostics = SemanticAnalyzer.Analyze(Modules(cell)).Diagnostics;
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
            var modules = SemanticAnalyzer.Analyze(Modules(cell)).Modules;
            var paths = cell.Files.Where(f => f.File.EndsWith(".trulic", StringComparison.Ordinal)).Select(f => f.File).ToList();
            foreach (var (hint, text) in CodeGenPipeline.EmitProject(modules, paths, config: null))
                trees.Add(CSharpSyntaxTree.ParseText(text, path: $"{cell.Id}/{hint}"));
            foreach (var (file, text) in cell.Files.Where(f => f.File.EndsWith(".cs", StringComparison.Ordinal)))
                trees.Add(CSharpSyntaxTree.ParseText(text, path: file));
        }
        var compilation = RoslynReferences.CreateCompilationWithHiddenMemberErrors(trees);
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
            .GroupBy(r => Path.GetFileNameWithoutExtension(r.SourceFile).Split('.')[0])
            .ToDictionary(g => g.Key, g => g.Select(r => r.State).ToList());
        return new Run(assembly, [], rows);
    }

    private static List<Ast.ModuleDecl> Modules(CellSource cell) =>
        cell.Files.Where(f => f.File.EndsWith(".trulic", StringComparison.Ordinal))
            .Select(f => TrulicParser.Parse(f.Text)).ToList();

    [GridPart]
    public sealed class EachMemberName_OfAGeneratedClass_NamesATypeOfTheModule_Part0
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(GeneratedMemberNameGridTests.HostUses(), 0);
        [Theory, MemberData(nameof(Cells))]
        public void EachMemberName_OfAGeneratedClass_NamesATypeOfTheModule(string host, string use) =>
            GeneratedMemberNameGridTests.EachMemberName_OfAGeneratedClass_NamesATypeOfTheModule(host, use);
    }

    [GridPart]
    public sealed class EachMemberName_OfAGeneratedClass_NamesATypeOfTheModule_Part1
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(GeneratedMemberNameGridTests.HostUses(), 1);
        [Theory, MemberData(nameof(Cells))]
        public void EachMemberName_OfAGeneratedClass_NamesATypeOfTheModule(string host, string use) =>
            GeneratedMemberNameGridTests.EachMemberName_OfAGeneratedClass_NamesATypeOfTheModule(host, use);
    }

    [GridPart]
    public sealed class EachMemberName_OfAGeneratedClass_NamesATypeOfTheModule_Part2
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(GeneratedMemberNameGridTests.HostUses(), 2);
        [Theory, MemberData(nameof(Cells))]
        public void EachMemberName_OfAGeneratedClass_NamesATypeOfTheModule(string host, string use) =>
            GeneratedMemberNameGridTests.EachMemberName_OfAGeneratedClass_NamesATypeOfTheModule(host, use);
    }

    [GridPart]
    public sealed class EachMemberName_OfAGeneratedClass_NamesATypeOfTheModule_Part3
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(GeneratedMemberNameGridTests.HostUses(), 3);
        [Theory, MemberData(nameof(Cells))]
        public void EachMemberName_OfAGeneratedClass_NamesATypeOfTheModule(string host, string use) =>
            GeneratedMemberNameGridTests.EachMemberName_OfAGeneratedClass_NamesATypeOfTheModule(host, use);
    }
}
