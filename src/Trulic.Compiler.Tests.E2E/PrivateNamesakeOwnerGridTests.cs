using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A private declaration of an imported module never takes a name a public
/// one answers (language reference §2, "Visibility"; the rule
/// <see cref="VariantDomains.ResolveTypeOwnership"/> applies to type names).
/// Module <c>D</c> declares a private <c>Fault</c> of each kind (or a private
/// <c>Secret</c> that shares its cases), module
/// <c>L</c> a public <c>error Fault { Bad Worse }</c> or a public checked alias
/// <c>type Fault: Integer check value > 0 rejects Worse</c> (the public-owner
/// axis, each with its own sites), and module <c>M</c> imports both and names
/// <c>L</c>'s owner. The grid crosses the kind of the
/// private namesake with the shape of the two imports and the place the name
/// is written, and every cell analyses clean, compiles, runs its rows and
/// generates the mutation variants of the cell with no namesake. The fallthrough
/// is clean because the language checks the rule; no cell is excluded.
/// <para>
/// A private error or union imported first used to take the name in the
/// variant-domain index, so a module that analysed clean failed in the host or
/// drew a false TRULIC3004 or TRULIC2176. A private union or error that shares
/// a case name also drew a false TRULIC2003 on a record's inline rejection, and
/// a public union's named construction a false TRULIC2157 (the fact theory).
/// A private declaration of any type name also counted where a case name is
/// read: a clause-free check (TRULIC2133), an inline rejection (TRULIC2003), a
/// public alias's bare channel (TRULIC2170), a bare <c>reject</c>'s mutation
/// swap, and a <c>table</c> over the public error, which failed in the host.
/// </para>
/// </summary>
public sealed class PrivateNamesakeOwnerGridTests
{
    /// <summary>The private namesake <c>D</c> declares, by kind. The last four
    /// share the public owner's case <c>Worse</c> (the first three with a
    /// payload) and declare <c>Lost</c>, which the public owner lacks.</summary>
    private static readonly (string Kind, string Declaration)[] Kinds =
    [
        ("none", ""),
        ("shape", "private shape Fault {\n  X: Integer\n}\n"),
        ("error", "private error Fault {\n  Other\n}\n"),
        ("alias", "private type Fault: String\n"),
        ("union", "private union Fault {\n  A\n  B\n}\n"),
        ("checked shape", "private shape Fault {\n  X: Integer\n  check X > 0 rejects Worse\n}\n"),
        ("checked alias", "private type Fault: Integer\n  check value > 0 rejects Worse\n"),
        ("sharing error", "private error Fault {\n  Worse(Code: Integer)\n  Lost\n}\n"),
        ("sharing union", "private union Fault {\n  Worse(Code: Integer)\n  Lost\n}\n"),
        ("other-named error", "private error Secret {\n  Worse(Code: Integer)\n  Lost\n}\n"),
        ("other-named union", "private union Secret {\n  Worse\n  Lost\n}\n"),
        ("type-named error", "private error Lost {\n  Other\n}\n"),
    ];

    private static readonly string[] Imports =
        ["D whole, L listed", "L listed, D whole", "both whole, D first", "both whole, L first",
         "D aliased, L listed", "D whole, L aliased", "D whole, L aliased, qualified"];

    private static readonly string[] Sites =
        ["arrow", "function", "record", "match", "inline", "table", "clause-free", "bare reject", "alias inline", "bare case"];

    /// <summary>The order the files reach the compiler: a reader that walks the
    /// module list in input order meets the private namesake after the public
    /// owner in the first, and before it in the second.</summary>
    private static readonly string[] Orders = ["host, public, private", "private, public, host"];

    /// <summary>The sites where the public owner is a checked alias,
    /// <c>type Fault: Integer check value > 0 rejects Worse</c>, rather than the
    /// error: the public-owner axis, each value with the places it can be
    /// written.</summary>
    private static readonly string[] AliasOwnerSites = ["alias channel", "alias bare channel"];

    public static TheoryData<string, string, string, string> Cells()
    {
        var data = new TheoryData<string, string, string, string>();
        foreach (var (kind, _) in Kinds)
            foreach (var imports in Imports)
                foreach (var site in Sites.Concat(AliasOwnerSites))
                    foreach (var order in Orders)
                        data.Add(kind, imports, site, order);
        return data;
    }

    /// <summary>12 kinds × 7 import shapes × (10 sites of the public error + 2 of
    /// the public checked alias) × 2 file orders, each clean.</summary>
    [Fact]
    public void Population_IsComplete()
    {
        var cells = Cells().Select(row => new Cell((string)row[0], (string)row[1], (string)row[2], (string)row[3])).ToList();
        Assert.Equal(2016, cells.Count);
        Assert.Equal(2016, cells.Distinct().Count());
        Assert.All(cells, cell =>
            Assert.Equal(cell.Site is "function" or "record" or "bare reject" ? 5 : 4, SourceOf(cell, "P").Rows.Count));
    }

    /// <summary>
    /// Each cell analyses with no error, and its mutation variants are those
    /// of the cell with no namesake: a private namesake removes no variant.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cells))]
    public void ACell_AnalysesCleanAndMutatesAsWithNoNamesake(string kind, string imports, string site, string order)
    {
        var cell = new Cell(kind, imports, site, order);
        var (errors, variants) = Analyse(SourceOf(cell, "P"));
        Assert.Equal([], errors);
        var (_, plain) = Analyse(SourceOf(cell with { Kind = "none" }, "P"));
        // A match or a table over the error, and an alias owner's landing, have no
        // operator to apply, so their cells compare two empty lists; every other
        // site has variants to lose.
        if (site is not ("match" or "table") && !AliasOwnerSites.Contains(site))
            Assert.NotEmpty(plain);
        Assert.Equal(plain, variants);
    }

    /// <summary>
    /// Every cell, compiled together and run. Each row's state is pinned: the
    /// rows that name the thrown or returned member verify, and the row that
    /// names another member fails, so a row cannot pass whatever arrives.
    /// </summary>
    [Fact]
    public void EveryCell_CompilesAndRunsItsRows()
    {
        var cells = Cells().Select(row => new Cell((string)row[0], (string)row[1], (string)row[2], (string)row[3])).ToList();
        var sources = cells.Select((cell, index) => SourceOf(cell, $"Pn{index}")).ToList();
        var assembly = Compile(sources.Select(source => (source.Id, source.Files)), "PrivateNamesake_");
        var rows = RowsById(assembly);
        foreach (var source in sources)
        {
            Assert.True(rows.TryGetValue(source.Id, out var states), $"{source.Id} {source.Cell} ran no row");
            Assert.Equal(
                source.Rows.OrderBy(r => r.Key).Select(r => $"{source.Id} {source.Cell}@{r.Key} {r.Value}"),
                states!.OrderBy(r => r.Key).Select(r => $"{source.Id} {source.Cell}@{r.Key} {r.Value}"));
        }
        // The arrow's generated entry returns the public error.
        foreach (var source in sources.Where(s => s.Cell.Site == "arrow"))
        {
            var go = assembly.GetType($"{source.Prefix}.M.BoxTransitions")!.GetMethod("Go", BindingFlags.Public | BindingFlags.Static)!;
            Assert.Equal($"{source.Prefix}.L.Fault", go.ReturnType.GetGenericArguments()[1].GetGenericArguments()[1].FullName);
        }
    }

    public static TheoryData<string, bool, bool> FactCells()
    {
        var data = new TheoryData<string, bool, bool>();
        foreach (var kind in new[] { "none", "union", "error" })
            foreach (var privateFirst in new[] { true, false })
                foreach (var privateFileFirst in new[] { true, false })
                    data.Add(kind, privateFirst, privateFileFirst);
        return data;
    }

    /// <summary>
    /// A public union <c>Ev</c> beside a private <c>Ev</c> of the same cases
    /// with their payload fields in another order (or a private error of
    /// that name): a fact row, a function's named construction and a row's
    /// argument build the public union, whatever the import order. The
    /// private union's payload order is not the one the factory takes.
    /// </summary>
    [Theory]
    [MemberData(nameof(FactCells))]
    public void APublicUnion_BuildsBesideAPrivateNamesake(string kind, bool privateFirst, bool privateFileFirst)
    {
        var namesake = kind switch
        {
            "union" => "private union Ev {\n  Hit(A: Integer, B: String)\n  Miss\n}\n",
            "error" => "private error Ev {\n  Hit(A: Integer, B: String)\n  Miss\n}\n",
            _ => "",
        };
        var imports = privateFirst ? "import P.D\nimport P.L { Ev, Seen }" : "import P.L { Ev, Seen }\nimport P.D";
        var host = $$"""
            module P.M

            {{imports}}

            shape Tally {
              Total: Integer
              Note: String

              transitions {
                init { Total: 0, Note: "" }

                Ev {
                  Hit h: _ => with { Total: Total + h.A, Note: h.B }
                  Miss: _ => unchanged
                }

                verify "tally" {
                  [
                    Ev.Hit { A: 2, B: "x" },
                    Ev.Miss,
                  ] is { Total: 2, Note: "x" }
                }
              }
            }

            pure Make(n: Integer): Ev
              verify "make" {
                (2) == Ev.Hit { A: 2, B: "x" }
              }
            {
              return Ev.Hit { A: n, B: "x" };
            }

            pure Twice(e: Ev): Integer
              verify "twice" {
                (Ev.Hit { A: 2, B: "x" }) == 4
                (Ev.Miss) == 0
              }
            {
              return Seen(e) * 2;
            }

            pure IsMiss(e: Ev): Integer
              verify "is miss" {
                (Ev.Miss) == 1
                (Ev.Hit { B: "y", A: 3 }) == 0
              }
            {
              if (e == Miss) {
                return 1;
              }
              return 0;
            }

            """;
        const string library = """
            module P.L

            union Ev {
              Hit(B: String, A: Integer)
              Miss
            }

            pure Seen(e: Ev): Integer
              verify "seen" {
                (Ev.Hit { B: "y", A: 3 }) == 3
                (Ev.Miss) == 0
              }
            {
              return match e {
                Hit h => h.A
                Miss => 0
              };
            }

            """;
        var files = new List<(string File, string Text)>
        {
            ("Fact.trulic", host), ("Fact.L.trulic", library),
            ("Fact.D.trulic", $"module P.D\n\n{namesake}\nshape Keep {{\n  X: Integer\n}}\n"),
        };
        if (privateFileFirst)
            files.Reverse();
        var analysed = SemanticAnalyzer.Analyze(files.Select(f => TrulicParser.Parse(f.Text)).ToList());
        Assert.Equal([], analysed.Diagnostics.Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error).Select(d => $"{d.Code} {d.Message}"));
        var assembly = Compile([("Fact", files)], "PrivateNamesakeFact_");
        var states = VerificationExecutor.Run(EmittedManifest.EntriesIn(assembly))
            .Where(r => r.Claim == ModuleVcClaim.None)
            .Select(r => $"{Path.GetFileName(r.SourceFile)}:{r.Line} {r.State}")
            .Order(StringComparer.Ordinal);
        Assert.Equal(
            ["Fact.L.trulic:10 Verified", "Fact.L.trulic:11 Verified", "Fact.trulic:19 Verified",
             "Fact.trulic:29 Verified", "Fact.trulic:37 Verified", "Fact.trulic:38 Verified",
             "Fact.trulic:46 Verified", "Fact.trulic:47 Verified"],
            states);
    }

    public static TheoryData<string, string> VerdictCells()
    {
        var data = new TheoryData<string, string>();
        foreach (var form in new[] { "bare record check", "bare transition head", "message as payload", "clause-free alias check", "lone private head", "transitive private case", "public record owner" })
            foreach (var kind in new[] { "union", "sharing error", "sharing union", "other-named error", "other-named union", "checked alias" })
                data.Add(form, kind);
        return data;
    }

    /// <summary>
    /// What a private namesake must not change: the verdict beside it is the
    /// verdict with no namesake, each help included. A record's bare check
    /// <c>rejects Worse</c> beside a visible error that declares <c>Worse</c> is
    /// TRULIC2003. A transition's bare head <c>rejects Worse</c> is TRULIC2095,
    /// whose help names the visible error only, and so is a head <c>rejects Lost</c>
    /// that only a private declaration answers, whose help names no owner. A row
    /// that writes an alias rejection's message as a payload
    /// (<c>rejects Lost("not positive")</c>) is TRULIC2172. A clause-free check
    /// <c>rejects Worse</c> that names a public alias's rejection analyses as it
    /// does with no namesake (its host failure is another defect, plan item BY).
    /// A clause-free check <c>rejects Lost</c> whose case only a private
    /// declaration of a module imported through another declares is refused as
    /// with no namesake: no help tells the module to import the private one.
    /// Beside a public plain record <c>Fault</c>, <c>rejects Fault.Worse</c> is
    /// refused as with no namesake: the record holds the name.
    /// </summary>
    [Theory]
    [MemberData(nameof(VerdictCells))]
    public void AVerdict_IsTheSameBesideANamesake(string form, string kind)
    {
        List<string> Errors(string k)
        {
            var files = VerdictSource(form, k);
            return SemanticAnalyzer.Analyze(files.Select(f => TrulicParser.Parse(f.Text)).ToList()).Diagnostics
                .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
                .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message} | {d.Help}")
                .ToList();
        }
        var plain = Errors("none");
        string? code = form switch
        {
            "bare record check" => "TRULIC2003",
            "bare transition head" or "lone private head" => "TRULIC2095",
            "message as payload" => Diagnostics.DiagnosticCodes.RejectionMessageAsPayload,
            "transitive private case" => "TRULIC2001",
            "public record owner" => "",
            _ => null,
        };
        if (code is null)
            Assert.Empty(plain);
        else if (code.Length == 0)
            Assert.NotEmpty(plain);
        else
            Assert.Contains(plain, refusal => refusal.StartsWith(code + " ", StringComparison.Ordinal));
        Assert.Equal(plain, Errors(kind));
    }

    private static List<(string File, string Text)> VerdictSource(string form, string kind)
    {
        var host = form switch
        {
            "bare record check" => string.Join("\n", "module P.M", "", "import P.D", "import P.L { Fault }", "",
                "shape Rec {", "  N: Integer", "  check N != 7 rejects Worse", "}", ""),
            "bare transition head" or "lone private head" => string.Join("\n", "module P.M", "", "import P.D", "import P.L { Fault }", "",
                "shape Box {", "  N: Integer", "", "  transitions {", "    init { N: 0 }", "",
                "    Go(n: Integer): _ => with { N: n }", $"      check n != 7 rejects {(form == "lone private head" ? "Lost" : "Worse")}",
                "  }", "}", ""),
            "public record owner" => string.Join("\n", "module P.M", "", "import P.D", "import P.L { Fault }", "",
                "pure Pick(n: Integer): Integer", "  rejects Fault.Worse", "  verify \"pick\" {", "    (1) == 1", "  }",
                "{", "  return n;", "}", ""),
            "transitive private case" => string.Join("\n", "module P.M", "", "import P.L { Fault }", "",
                "pure Pick(n: Integer): Integer", "  check n != 7 rejects Lost", "  verify \"pick\" {", "    (1) == 1", "  }",
                "{", "  return n;", "}", ""),
            "clause-free alias check" => string.Join("\n", "module P.M", "", "import P.D", "import P.L { Code }", "",
                "pure Pick(n: Integer): Integer", "  check n != 7 rejects Worse", "  verify \"pick\" {", "    (1) == 1", "  }",
                "{", "  return n;", "}", ""),
            _ => string.Join("\n", "module P.M", "", "import P.D", "import P.L { Fault }", "",
                "type Code: Integer", "  check value > 0 rejects Lost(\"not positive\")", "",
                "pure Make(n: Integer, f: Fault): Code", "  rejects Code.Lost", "  verify \"make\" {",
                "    (1, Fault.Bad) == 1", "    (0, Fault.Bad) rejects Code.Lost", "    (0, Fault.Bad) rejects Lost(\"not positive\")",
                "  }", "{", "  let code: Code = n;", "  return code;", "}", ""),
        };
        var library = form switch
        {
            "clause-free alias check" => "module P.L\n\ntype Code: Integer\n  check value > 0 rejects Worse\n",
            "transitive private case" => "module P.L\n\nimport P.D\n\nerror Fault {\n  Bad\n  Worse\n}\n",
            "public record owner" => "module P.L\n\nshape Fault {\n  X: Integer\n}\n",
            _ => "module P.L\n\nerror Fault {\n  Bad\n  Worse\n}\n",
        };
        return
        [
            ("P.trulic", host),
            ("P.L.trulic", library),
            ("P.D.trulic", $"module P.D\n\n{Kinds.Single(k => k.Kind == kind).Declaration}\nshape Keep {{\n  X: Integer\n}}\n"),
        ];
    }

    public static TheoryData<string> AliasChannelKinds() =>
        new("none", "checked alias", "checked shape", "sharing error", "other-named error", "other-named union");

    /// <summary>
    /// A function's bare <c>rejects Worse</c> names a public alias's rejection
    /// (<c>type Code: Integer check value > 0 rejects Worse</c>) beside a private
    /// namesake that also declares <c>Worse</c>: the channel is the alias's, the
    /// module analyses clean, and its rows run.
    /// </summary>
    [Theory]
    [MemberData(nameof(AliasChannelKinds))]
    public void APublicAliasRejection_IsTheBareChannelBesideAPrivateNamesake(string kind)
    {
        var files = new List<(string File, string Text)>
        {
            ("Alias.trulic", string.Join("\n", "module P.M", "", "import P.D", "import P.L { Code }", "",
                "pure F(n: Integer): Integer", "  rejects Worse", "  verify \"f\" {", "    (1) == 1", "    (0) rejects Worse",
                "  }", "{", "  if (n < 1) {", "    reject Worse;", "  }", "  return n;", "}", "")),
            ("Alias.L.trulic", "module P.L\n\ntype Code: Integer\n  check value > 0 rejects Worse\n"),
            ("Alias.D.trulic", $"module P.D\n\n{Kinds.Single(k => k.Kind == kind).Declaration}\nshape Keep {{\n  X: Integer\n}}\n"),
        };
        var analysed = SemanticAnalyzer.Analyze(files.Select(f => TrulicParser.Parse(f.Text)).ToList());
        Assert.Equal([], analysed.Diagnostics.Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message} | {d.Help}"));
        var assembly = Compile([("Alias", files)], "PrivateNamesakeAlias_");
        Assert.Equal(
            ["Alias.trulic:10 Verified", "Alias.trulic:9 Verified"],
            VerificationExecutor.Run(EmittedManifest.EntriesIn(assembly))
                .Where(r => r.Claim == ModuleVcClaim.None)
                .Select(r => $"{Path.GetFileName(r.SourceFile)}:{r.Line} {r.State}")
                .Order(StringComparer.Ordinal));
    }

    /// <summary>A private <c>Fault</c> that the module names itself stays
    /// TRULIC2176, through an import list and through its module's
    /// qualifier.</summary>
    [Theory]
    [InlineData("import P.D { Fault }", "Fault", "TRULIC2176 3:1 'Fault' is private to module 'P.D': another module cannot import it | TRULIC2176 6:11 'Fault' is private to module 'P.D': another module cannot use it | TRULIC3003 5:1 Rejection variant 'Lost' is declared in 'Fault' but never used in function 'Pick' | TRULIC2176 9:17 'Fault' is private to module 'P.D': another module cannot use it | TRULIC2176 13:12 'Fault' is private to module 'P.D': another module cannot use it")]
    [InlineData("import P.D as X\nimport P.L { Fault }", "X.Fault", "TRULIC3003 6:1 Rejection variant 'Lost' is declared in 'X.Fault' but never used in function 'Pick' | TRULIC2176 7:11 'Fault' is private to module 'P.D': another module cannot use it | TRULIC2176 14:12 'Fault' is private to module 'P.D': another module cannot use it")]
    public void APrivateFaultTheModuleNames_StaysRefused(string imports, string owner, string expected)
    {
        var host = $$"""
            module P.M

            {{imports}}

            pure Pick(n: Integer): Integer
              rejects {{owner}}
              verify "pick" {
                (1) == 1
                (7) rejects {{owner}}.Worse
              }
            {
              if (n == 7) {
                reject {{owner}}.Worse;
              }
              return n;
            }

            """;
        var modules = new[]
        {
            host, "module P.L\n\nerror Fault {\n  Bad\n  Worse\n}\n",
            "module P.D\n\nprivate error Fault {\n  Worse(Code: Integer)\n  Lost\n}\n\nshape Keep {\n  X: Integer\n}\n",
        }.Select(TrulicParser.Parse).ToList();
        Assert.Equal(expected.Split(" | "), SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"));
    }

    /// <summary>
    /// The modules of the plan item's report, written as it gave them:
    /// <c>D</c>'s private shape <c>Fault</c>, <c>L</c>'s error, and an arrow
    /// in <c>M</c> that rejects with <c>Fault.Worse</c>. Before #1459 the
    /// generated entry returned <c>D</c>'s shape (CS0050) and the manifest
    /// tested the shape (CS8121); this pins the public error.
    /// </summary>
    [Fact]
    public void TheReportedModules_RejectWithThePublicError()
    {
        var files = new List<(string File, string Text)>
        {
            ("Report.D.trulic", "module P.D\n\nprivate shape Fault {\n  X: Integer\n}\n\nshape Keep {\n  X: Integer\n}\n"),
            ("Report.L.trulic", "module P.L\n\nerror Fault {\n  Bad\n  Worse\n}\n"),
            ("Report.trulic", """
                module P.M

                import P.D
                import P.L { Fault }

                shape Box {
                  N: Integer

                  transitions {
                    init { N: 0 }

                    Go(n: Integer): _ => with { N: n }
                      check n != 7 rejects Fault.Worse

                    verify "go" {
                      Go(Box { N: 0 }, 1) is { N: 1 }
                      Go(Box { N: 0 }, 7) rejects Fault.Worse
                    }
                  }
                }

                """),
        };
        var analysed = SemanticAnalyzer.Analyze(files.Select(f => TrulicParser.Parse(f.Text)).ToList());
        Assert.Equal([], analysed.Diagnostics.Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error).Select(d => d.Code));
        var assembly = Compile([("Report", files)], "PrivateNamesakeReport_");
        var go = assembly.GetType("P.M.BoxTransitions")!.GetMethod("Go", BindingFlags.Public | BindingFlags.Static)!;
        Assert.Equal("P.L.Fault", go.ReturnType.GetGenericArguments()[1].GetGenericArguments()[1].FullName);
        Assert.Equal(
            ["Report.trulic:16 Verified", "Report.trulic:17 Verified"],
            VerificationExecutor.Run(EmittedManifest.EntriesIn(assembly))
                .Where(r => r.Claim == ModuleVcClaim.None)
                .Select(r => $"{Path.GetFileName(r.SourceFile)}:{r.Line} {r.State}")
                .Order(StringComparer.Ordinal));
    }

    private static (List<string> Errors, List<string> Variants) Analyse(Source source)
    {
        var analysed = SemanticAnalyzer.Analyze(source.Files.Select(f => TrulicParser.Parse(f.Text)).ToList());
        var errors = analysed.Diagnostics.Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}").ToList();
        var host = analysed.Modules.Single(m => m.Name == $"{source.Prefix}.M");
        var variants = errors.Count > 0
            ? []
            : MutationVariantGenerator.Generate(host, analysed.Modules)
                .Select(v => $"{v.Op} {v.TargetFqn} {v.Location.Line}:{v.Location.Column} {v.Original} -> {v.Replacement}")
                .ToList();
        return (errors, variants);
    }

    private static Dictionary<string, Dictionary<int, VerificationState>> RowsById(Assembly assembly) =>
        VerificationExecutor.Run(EmittedManifest.EntriesIn(assembly))
            .Where(r => r.Claim == ModuleVcClaim.None)
            .GroupBy(r => Path.GetFileNameWithoutExtension(r.SourceFile))
            .ToDictionary(g => g.Key, g => g.ToDictionary(r => r.Line, r => r.State));

    private static Assembly Compile(IEnumerable<(string Id, IReadOnlyList<(string File, string Text)> Files)> sources, string name)
    {
        var trees = new List<SyntaxTree>();
        foreach (var (id, files) in sources)
        {
            var modules = SemanticAnalyzer.Analyze(files.Select(f => TrulicParser.Parse(f.Text)).ToList()).Modules;
            foreach (var (hint, text) in CodeGenPipeline.EmitProject(modules, files.Select(f => f.File).ToList(), config: null))
                trees.Add(CSharpSyntaxTree.ParseText(text, path: $"{id}/{hint}"));
        }
        var compilation = CSharpCompilation.Create(
            name + Guid.NewGuid().ToString("N"), trees, RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var emitted = compilation.Emit(stream);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error).Take(20)
            .Select(d => $"{d.Location.SourceTree?.FilePath}{d.Location.GetLineSpan().StartLinePosition}: {d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}")));
        return Assembly.Load(stream.ToArray());
    }

    private sealed record Cell(string Kind, string Imports, string Site, string Order)
    {
        public override string ToString() => $"[{Kind} | {Imports} | {Site} | {Order}]";
    }

    private sealed record Source(
        Cell Cell, string Id, string Prefix,
        IReadOnlyList<(string File, string Text)> Files, IReadOnlyDictionary<int, VerificationState> Rows);

    /// <summary>The three modules of a cell, under <paramref name="prefix"/>,
    /// and the state each of the host's rows owes, by line.</summary>
    private static Source SourceOf(Cell cell, string prefix)
    {
        var d = $"{prefix}.D";
        var l = $"{prefix}.L";
        var imports = cell.Imports switch
        {
            "D whole, L listed" => $"import {d}\nimport {l} {{ Fault }}",
            "L listed, D whole" => $"import {l} {{ Fault }}\nimport {d}",
            "both whole, D first" => $"import {d}\nimport {l}",
            "both whole, L first" => $"import {l}\nimport {d}",
            "D aliased, L listed" => $"import {d} as X\nimport {l} {{ Fault }}",
            "D whole, L aliased" or "D whole, L aliased, qualified" => $"import {d}\nimport {l} as Lx",
            _ => throw new ArgumentOutOfRangeException(nameof(cell)),
        };
        // The spelling of the public error where a value or an owner names
        // it; a type position takes the bare name, which every import shape
        // brings in.
        var f = cell.Imports == "D whole, L aliased, qualified" ? "Lx.Fault" : "Fault";
        var aliasOwner = AliasOwnerSites.Contains(cell.Site);
        var lines = new List<string> { $"module {prefix}.M", "" };
        lines.AddRange(imports.Split('\n'));
        lines.Add("");
        var rows = new Dictionary<int, VerificationState>();
        void Row(string text, VerificationState state)
        {
            lines.Add(text);
            rows[lines.Count] = state;
        }
        const VerificationState Verified = VerificationState.Verified;
        const VerificationState Failed = VerificationState.Failed;
        switch (cell.Site)
        {
            case "arrow":
                lines.AddRange(["shape Box {", "  N: Integer", "", "  transitions {", "    init { N: 0 }", "",
                    "    Go(n: Integer): _ => with { N: n }", $"      check n != 7 rejects {f}.Worse", "", "    verify \"go\" {"]);
                Row("      Go(Box { N: 0 }, 1) is { N: 1 }", Verified);
                Row($"      Go(Box {{ N: 0 }}, 7) rejects {f}.Worse", Verified);
                Row("      Go(Box { N: 0 }, 7) rejects Worse", Verified);
                Row($"      Go(Box {{ N: 0 }}, 7) rejects {f}.Bad", Failed);
                lines.AddRange(["    }", "  }", "}"]);
                break;
            case "function":
                lines.AddRange(["pure Pick(n: Integer): Integer", $"  rejects {f}", $"  check n != 8 rejects {f}.Bad", "  verify \"pick\" {"]);
                Row("    (1) == 1", Verified);
                Row($"    (8) rejects {f}.Bad", Verified);
                Row($"    (7) rejects {f}.Worse", Verified);
                Row("    (7) rejects Worse", Verified);
                Row($"    (7) rejects {f}.Bad", Failed);
                lines.AddRange(["  }", "{", "  if (n == 7) {", $"    reject {f}.Worse;", "  }", "  return n;", "}"]);
                break;
            case "record":
                lines.AddRange(["shape Rec {", "  N: Integer", $"  check N != 7 rejects {f}.Worse",
                    $"  check N != 8 rejects {f}.Bad", "}", "",
                    "pure Build(n: Integer): Rec", $"  rejects {f}", "  verify \"build\" {"]);
                Row("    (1) is { N: 1 }", Verified);
                Row($"    (8) rejects {f}.Bad", Verified);
                Row($"    (7) rejects {f}.Worse", Verified);
                Row("    (7) rejects Worse", Verified);
                Row($"    (7) rejects {f}.Bad", Failed);
                lines.AddRange(["  }", "{", "  return Rec { N: n };", "}"]);
                break;
            case "match":
                lines.AddRange(["pure Score(f: Fault): Integer", "  verify \"score\" {"]);
                Row($"    ({f}.Bad) == 1", Verified);
                Row($"    ({f}.Worse) == 2", Verified);
                Row("    (Worse) == 2", Verified);
                Row($"    ({f}.Worse) == 1", Failed);
                lines.AddRange(["  }", "{", "  return match f {", "    Bad => 1", "    Worse => 2", "  };", "}"]);
                break;
            case "inline":
                lines.AddRange(["shape Rec {", "  N: Integer", "  F: Fault", "  check N != 7 rejects Lost(\"seven is lost\")", "}", "",
                    "pure Build(n: Integer): Rec", "  rejects Rec.Lost", "  verify \"build\" {"]);
                Row("    (1) is { N: 1 }", Verified);
                Row("    (7) rejects Rec.Lost", Verified);
                Row("    (7) rejects Lost", Verified);
                Row("    (1) rejects Lost", Failed);
                lines.AddRange(["  }", "{", $"  return Rec {{ N: n, F: {f}.Bad }};", "}"]);
                break;
            case "table":
                lines.AddRange(["pure Score(f: Fault): Integer", "  verify \"score\" {"]);
                Row($"    ({f}.Bad) == 1", Verified);
                Row($"    ({f}.Worse) == 2", Verified);
                Row("    (Worse) == 2", Verified);
                Row($"    ({f}.Worse) == 1", Failed);
                lines.AddRange(["  }", "{", "  return table (f) {", "    (Bad) => 1", "    (Worse) => 2", "  };", "}"]);
                break;
            case "clause-free":
                lines.AddRange(["pure Pick(n: Integer): Integer", "  check n != 7 rejects Worse", "  verify \"pick\" {"]);
                Row("    (1) == 1", Verified);
                Row("    (2) == 2", Verified);
                Row("    (3) == 3", Verified);
                Row("    (1) == 2", Failed);
                lines.AddRange(["  }", "{", "  return n;", "}"]);
                break;
            case "bare reject":
                lines.AddRange(["pure Pick(n: Integer): Integer", $"  rejects {f}", $"  check n != 8 rejects {f}.Bad", "  verify \"pick\" {"]);
                Row("    (1) == 1", Verified);
                Row($"    (8) rejects {f}.Bad", Verified);
                Row($"    (7) rejects {f}.Worse", Verified);
                Row("    (7) rejects Worse", Verified);
                Row($"    (7) rejects {f}.Bad", Failed);
                lines.AddRange(["  }", "{", "  if (n == 7) {", "    reject Worse;", "  }", "  return n;", "}"]);
                break;
            case "alias inline":
                lines.AddRange(["type Code: Integer", "  check value > 0 rejects Lost(\"not positive\")", "",
                    "pure Make(n: Integer, f: Fault): Code", "  rejects Code.Lost", "  verify \"make\" {"]);
                Row($"    (1, {f}.Bad) == 1", Verified);
                Row($"    (0, {f}.Bad) rejects Code.Lost", Verified);
                Row($"    (0, {f}.Bad) rejects Lost", Verified);
                Row($"    (1, {f}.Bad) rejects Lost", Failed);
                lines.AddRange(["  }", "{", "  let code: Code = n;", "  return code;", "}"]);
                break;
            case "alias channel" or "alias bare channel":
                lines.AddRange(["pure Make(n: Integer): Fault",
                    cell.Site == "alias channel" ? $"  rejects {f}.Worse" : "  rejects Worse", "  verify \"make\" {"]);
                Row("    (1) == 1", Verified);
                Row($"    (0) rejects {f}.Worse", Verified);
                Row("    (0) rejects Worse", Verified);
                Row("    (1) rejects Worse", Failed);
                lines.AddRange(["  }", "{", "  let code: Fault = n;", "  return code;", "}"]);
                break;
            case "bare case":
                lines.AddRange(["pure Pick(f: Fault): Integer", "  verify \"pick\" {"]);
                Row($"    ({f}.Worse) == 1", Verified);
                Row($"    ({f}.Bad) == 0", Verified);
                Row("    (Worse) == 1", Verified);
                Row($"    ({f}.Worse) == 0", Failed);
                lines.AddRange(["  }", "{", "  if (f == Worse) {", "    return 1;", "  }", "  return 0;", "}"]);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(cell));
        }
        var declaration = Kinds.Single(k => k.Kind == cell.Kind).Declaration;
        var id = prefix;
        var files = new List<(string File, string Text)>
        {
            ($"{id}.trulic", string.Join("\n", lines) + "\n"),
            ($"{id}.L.trulic", aliasOwner
                ? $"module {l}\n\ntype Fault: Integer\n  check value > 0 rejects Worse\n"
                : $"module {l}\n\nerror Fault {{\n  Bad\n  Worse\n}}\n"),
            ($"{id}.D.trulic", $"module {d}\n\n{declaration}\nshape Keep {{\n  X: Integer\n}}\n"),
        };
        if (cell.Order == "private, public, host")
            files.Reverse();
        return new Source(cell, id, prefix, files, rows);
    }
}
