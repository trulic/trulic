using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Another module's private function is no callee of the module that imports
/// it (language reference §2, "Visibility"; <see cref="ImportBindings.Brings"/>):
/// its name yields to a public function, a public alias's conversion, a
/// public union's case and an intrinsic member, and a call that names only it
/// is <c>TRULIC2176</c> at the
/// call. Module <c>A</c> declares a private <c>F</c> of each kind and a public
/// <c>UseA</c> that calls it, module <c>B</c> answers the name <c>F</c> with
/// a public declaration of each kind (or with nothing), and module <c>C</c>
/// imports both and calls <c>F</c> in each shape. Two public sides sit in
/// <c>A</c> itself, beside the private namesake: an alias beside a private
/// function, and a function beside a private type. The grid crosses the four
/// axes with both orders of the files. The language checks the rule, so the
/// fallthrough is clean, and the refused cells are those where no public
/// declaration answers the call, or where the call is an intrinsic member's.
/// A combination that declares two functions or two types <c>F</c> in
/// <c>A</c> is no program and is not a cell (<see cref="IsAProgram"/>).
/// <para>
/// A private <c>F</c> used to take the name in the typer's callee lookup
/// (false <c>TRULIC2157</c>), in the emits index (false <c>TRULIC2139</c> and
/// <c>TRULIC2141</c>), in the alias-call lookup (false <c>TRULIC2176</c>), as
/// a case's construction (false <c>TRULIC2147</c>, or <c>TRULIC2176</c> with it) and
/// in the member-spelling rule (<c>TRULIC2175</c> without its fix). A call that
/// named only it was typed by its return type, so <c>TRULIC2115</c> or
/// <c>TRULIC2117</c> stood beside the <c>TRULIC2176</c>, or in its place.
/// </para>
/// </summary>
public sealed class PrivateFunctionNamesakeGridTests
{
    /// <summary>The private <c>F</c> module <c>A</c> declares, by kind.</summary>
    private static readonly string[] Privates = ["absent", "same signature", "other return", "emitting", "rejecting", "type"];

    /// <summary>What module <c>B</c> declares under the name, and the call
    /// shapes each answers.</summary>
    private static readonly (string Public, string[] Shapes)[] Publics =
    [
        ("function", ["bare", "let", "ufcs", "qualified", "if", "match", "check"]),
        ("alias", ["bare", "let", "qualified", "if"]),
        ("checked alias", ["match", "qualified match"]),
        ("case", ["bare", "let", "if", "match", "qualified"]),
        ("intrinsic", ["ufcs"]),
        ("none", ["bare", "let", "ufcs", "qualified", "if", "match", "check", "own private"]),
        ("same-module alias", ["bare", "let", "qualified", "if"]),
        ("same-module function", ["bare", "let", "ufcs", "qualified", "if", "match", "check"]),
    ];

    /// <summary>Whether a combination is a program. A private type pairs only
    /// with the public function beside it, and that function only with no
    /// private namesake or the private type: <c>A</c> declares one function
    /// and one type of a name. A list that leaves <c>F</c> out of <c>A</c>'s
    /// import leaves the same-module public <c>F</c> out too, which the
    /// <c>none</c> side's refusals already cover.</summary>
    private static bool IsAProgram(string kind, string pub, string imports) =>
        (kind == "type") == (pub == "same-module function" && kind != "absent")
        && !(pub.StartsWith("same-module", StringComparison.Ordinal) && imports == "A listed other, B");

    private static readonly string[] Imports =
        ["A, B", "B, A", "A, B listed", "A aliased, B", "A, B aliased", "A listed other, B"];

    /// <summary>The order the files reach the compiler: a reader that walks
    /// the module list meets the private function before the host in the
    /// first and after it in the second.</summary>
    private static readonly string[] Orders = ["A, B, C", "C, B, A"];

    public static TheoryData<string, string, string, string, string> Cells()
    {
        var data = new TheoryData<string, string, string, string, string>();
        foreach (var kind in Privates)
            foreach (var (pub, shapes) in Publics)
                foreach (var shape in shapes)
                    foreach (var imports in Imports.Where(imports => IsAProgram(kind, pub, imports)))
                        foreach (var order in Orders)
                            data.Add(kind, pub, shape, imports, order);
        return data;
    }

    private static List<Cell> AllCells() =>
        Cells().Select(row => new Cell((string)row[0], (string)row[1], (string)row[2], (string)row[3], (string)row[4])).ToList();

    /// <summary>5 private function kinds × 27 public-side shapes × 6 import
    /// shapes × 2 file orders, then the same-module sides: the alias (4 shapes)
    /// beside the 5 kinds, and the function (7 shapes) beside no namesake or a
    /// private type, under 5 import shapes. The refused cells: every intrinsic cell (the member
    /// call is TRULIC2175 whatever <c>A</c> declares), and every
    /// <c>none</c> cell but the own private function's, where nothing public
    /// answers the call.</summary>
    [Fact]
    public void Population_IsComplete()
    {
        var cells = AllCells();
        Assert.Equal(1960, cells.Count);
        Assert.Equal(1960, cells.Distinct().Count());
        var outcomes = cells.GroupBy(cell => Expected(cell, SourceOf(cell, "P")) switch
        {
            [] => "legal",
            [var error] => error.Split(' ')[0],
            _ => "several",
        }).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(new Dictionary<string, int>
        {
            ["legal"] = 5 * (7 + 4 + 2 + 5 + 1) * 6 * 2 + (5 * 4 + 2 * 7) * 5 * 2,
            ["TRULIC2175"] = 5 * 1 * 6 * 2,
            // A private F a call reaches: every shape under every import but
            // the list that leaves it out.
            ["TRULIC2176"] = 4 * 7 * 5 * 2,
            // Nothing declares F, or the list leaves the private one out.
            ["TRULIC2002"] = (1 * 7 * 6 + 4 * 7 * 1) * 2,
        }.OrderBy(p => p.Key), outcomes.OrderBy(p => p.Key));
    }

    /// <summary>Each cell analyses with exactly the errors it owes: none for
    /// a legal cell, and one, pinned by code, place and text, for a refused
    /// cell.</summary>
    [Theory]
    [MemberData(nameof(Cells))]
    public void ACell_AnalysesWithTheErrorsItOwes(string kind, string pub, string shape, string imports, string order)
    {
        var cell = new Cell(kind, pub, shape, imports, order);
        var source = SourceOf(cell, "P");
        var analysed = SemanticAnalyzer.Analyze(source.Files.Select(f => TrulicParser.Parse(f.Text)).ToList());
        var errors = analysed.Diagnostics.Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message} | {d.Help}").ToList();
        Assert.Equal(Expected(cell, source), errors);
    }

    /// <summary>
    /// Every legal cell, compiled together and run. Each row's state is
    /// pinned: the rows that read the public <c>F</c>'s answer verify, and a
    /// row that expects another answer fails, so a row cannot pass whatever
    /// arrives. <c>A</c>'s own rows run too: its public function reaches its
    /// private <c>F</c>.
    /// </summary>
    [Fact]
    public void EveryLegalCell_CompilesAndRunsItsRows()
    {
        var sources = AllCells().Select((cell, index) => SourceOf(cell, $"Pf{index}"))
            .Where(source => Expected(source.Cell, source).Count == 0)
            .ToList();
        Assert.Equal(1480, sources.Count);
        var assembly = Compile(sources.Select(source => (source.Id, source.Files)), "PrivateFunctionNamesake_");
        var rows = VerificationExecutor.Run(EmittedManifest.EntriesIn(assembly))
            .Where(r => r.Claim == ModuleVcClaim.None)
            .GroupBy(r => Path.GetFileNameWithoutExtension(r.SourceFile))
            .ToDictionary(g => g.Key, g => g.ToDictionary(r => r.Line, r => r.State));
        foreach (var source in sources)
        {
            foreach (var (file, owed) in source.Rows)
            {
                Assert.True(rows.TryGetValue(Path.GetFileNameWithoutExtension(file), out var states), $"{source.Id} {source.Cell} {file} ran no row");
                Assert.Equal(
                    owed.OrderBy(r => r.Key).Select(r => $"{source.Id} {source.Cell} {file}@{r.Key} {r.Value}"),
                    states!.OrderBy(r => r.Key).Select(r => $"{source.Id} {source.Cell} {file}@{r.Key} {r.Value}"));
            }
        }
    }

    /// <summary>
    /// A public type and a private function of one name in one module: a
    /// public signature that names the type names no private type, so it is
    /// no TRULIC2177, and a private type of the name still is one.
    /// </summary>
    [Theory]
    [InlineData("""
        private pure F(x: Integer): Integer {
          return x;
        }

        /// A code.
        type F: Integer
        """, false)]
    [InlineData("""
        /// A code.
        private type F: Integer
        """, true)]
    public void APublicSignature_NamingAType_JudgesTheTypeNotAFunctionOfItsName(string declarations, bool refused)
    {
        var module = TrulicParser.Parse($$"""
            module P.A

            {{declarations}}

            /// Keeps a code.
            pure Keep(f: F): F
              verify "keep" {
                (1) == 1
              }
            {
              return f;
            }
            """);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}").ToList();
        Assert.Equal(refused
            ? ["TRULIC2177 7:14 'Keep' is public, but its parameter 'f' names the private type 'F': a module that reaches 'Keep' cannot name 'F'",
               "TRULIC2177 7:18 'Keep' is public, but its return type names the private type 'F': a module that reaches 'Keep' cannot name 'F'"]
            : [], errors);
    }

    [Theory]
    [InlineData("import Probe.A", "A.F")]
    [InlineData("import Probe.A as L", "L.F")]
    [InlineData("import Probe.A { F }", "A.F")]
    public void APublicUnionBesideAPrivateFunction_StillRefusesTheCall(string import, string target)
    {
        var library = TrulicParser.Parse("""
            module Probe.A

            private pure F(x: Integer): Integer { return x; }
            union F { Empty }
            """);
        var host = TrulicParser.Parse($$"""
            module Probe.C

            {{import}}

            pure Go(n: Integer): Integer
              verify "go" {
                (1) == 1
              }
            {
              return {{target}}(n);
            }
            """);
        var errors = SemanticAnalyzer.Analyze([library, host]).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message} | {d.Help}");
        Assert.Equal(
            ["TRULIC2176 10:10 'F' is private to module 'Probe.A': another module cannot use it | "
                + "only 'Probe.A' reaches `F`; drop `private` from its declaration to use it here"],
            errors);
    }

    /// <summary>The errors a cell owes, by code, place, text and help.</summary>
    private static List<string> Expected(Cell cell, Source source)
    {
        var name = cell.Public == "intrinsic" ? "Length" : "F";
        if (cell.Public == "intrinsic")
            return [$"TRULIC2175 {source.CallAt} `Length` is a value, not a call: write `.Length` without parentheses. "
                + "`trulic compile fix` drops them. | "];
        if (cell.Public != "none" || cell.Shape == "own private")
            return [];
        // A list that leaves the private F out leaves out its qualified
        // spellings too, as it does a public function's.
        var reached = cell.Private != "absent" && cell.Imports != "A listed other, B";
        if (reached)
            return [$"TRULIC2176 {source.CallAt} '{name}' is private to module '{source.Prefix}.A': another module cannot use it | "
                + $"only '{source.Prefix}.A' reaches `{name}`; drop `private` from its declaration to use it here"];
        return cell.Shape == "qualified"
            ? [$"TRULIC2002 {source.CallAt} '{source.Qualifier}.F' names no function: '{source.Qualifier}' is a module qualifier, "
                + $"and the module it names declares no function 'F' this module can see, or the import's list does not name it. "
                + "A variant is written after its union. | "]
            : cell.Shape == "ufcs"
                ? [$"TRULIC2002 {source.CallAt} Member call 'F' is not a Trulic intrinsic or a known function | "]
                : [$"TRULIC2002 {source.CallAt} Function 'F' is not defined | "];
    }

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

    private sealed record Cell(string Private, string Public, string Shape, string Imports, string Order)
    {
        public override string ToString() => $"[{Private} | {Public} | {Shape} | {Imports} | {Order}]";
    }

    /// <summary>A cell's three files, the place of its call, the qualifier
    /// its qualified call writes, and the state each row owes, by file and
    /// line.</summary>
    private sealed record Source(
        Cell Cell, string Id, string Prefix, string Qualifier, string CallAt,
        IReadOnlyList<(string File, string Text)> Files,
        IReadOnlyDictionary<string, IReadOnlyDictionary<int, VerificationState>> Rows);

    private static Source SourceOf(Cell cell, string prefix)
    {
        var a = $"{prefix}.A";
        var b = $"{prefix}.B";
        var intrinsic = cell.Public == "intrinsic";
        var name = intrinsic ? "Length" : "F";
        var parameter = intrinsic ? "String" : "Integer";
        var (good, bad) = intrinsic ? ("\"s\"", "\"\"") : ("1", "-1");
        // The side whose call shapes and rows a same-module side shares.
        var side = cell.Public switch
        {
            "same-module alias" => "alias",
            "same-module function" => "function",
            _ => cell.Public,
        };
        var listed = cell.Public switch
        {
            "function" or "alias" or "checked alias" => "F",
            "case" => "Figure",
            _ => "Other",
        };
        var imports = cell.Imports switch
        {
            "A, B" => $"import {a}\nimport {b}",
            "B, A" => $"import {b}\nimport {a}",
            "A, B listed" => $"import {a}\nimport {b} {{ {listed} }}",
            "A aliased, B" => $"import {a} as Ax\nimport {b}",
            "A, B aliased" => $"import {a}\nimport {b} as Bx",
            "A listed other, B" => $"import {a} {{ UseA }}\nimport {b}",
            _ => throw new ArgumentOutOfRangeException(nameof(cell)),
        };
        // A case is qualified by its union.
        var qualifier = cell.Public switch
        {
            "none" or "same-module alias" or "same-module function" => cell.Imports == "A aliased, B" ? "Ax" : "A",
            "case" => "Figure",
            _ => cell.Imports == "A, B aliased" ? "Bx" : "B",
        };

        // Module A: the private F, and a public function that reaches it.
        var aRows = new Dictionary<int, VerificationState>();
        var aLines = new List<string> { $"module {a}", "" };
        void ARow(string row)
        {
            aLines.Add("    " + row);
            aRows[aLines.Count] = VerificationState.Verified;
        }
        if (cell.Private == "emitting")
            aLines.AddRange(["union Ping {", "  Pinged", "}", ""]);
        if (cell.Private == "rejecting")
            aLines.AddRange(["error Fault {", "  Neg", "}", ""]);
        var check = intrinsic ? "x != \"\"" : "x >= 0";
        switch (cell.Private)
        {
            case "absent" or "type":
                if (cell.Private == "type")
                    aLines.AddRange(["private type F: Integer", ""]);
                aLines.AddRange(["/// Answers five.", $"pure UseA(x: {parameter}): Integer", "  verify \"uses\" {"]);
                ARow($"({good}) == 5");
                aLines.AddRange(["  }", "{", "  return 5;", "}", ""]);
                break;
            case "same signature" or "other return" or "emitting" or "rejecting":
                var returns = cell.Private == "other return" ? "String" : "Integer";
                var value = cell.Private == "other return" ? "\"a\"" : "100";
                aLines.Add($"private pure {name}(x: {parameter}): {returns}");
                if (cell.Private == "rejecting")
                    aLines.AddRange(["  rejects Fault", $"  check {check} rejects Fault.Neg"]);
                aLines.Add("{");
                if (cell.Private == "emitting")
                    aLines.Add("  emit Ping.Pinged;");
                aLines.AddRange([$"  return {value};", "}", ""]);
                aLines.AddRange(["/// Reaches the private function.", $"pure UseA(x: {parameter}): {returns}"]);
                if (cell.Private == "rejecting")
                    aLines.Add("  rejects Fault");
                aLines.Add("  verify \"uses\" {");
                ARow($"({good}) == {value}" + (cell.Private == "emitting" ? " emits [Ping.Pinged]" : ""));
                if (cell.Private == "rejecting")
                    ARow($"({bad}) rejects Fault.Neg");
                aLines.AddRange(["  }", "{", $"  return {name}(x);", "}", ""]);
                break;
        }
        // The same-module public side, beside the private namesake.
        if (cell.Public == "same-module alias")
            aLines.AddRange(["/// A code.", "type F: Integer", ""]);
        if (cell.Public == "same-module function")
        {
            aLines.AddRange(["/// Adds ten.", "pure F(x: Integer): Integer", "  verify \"f\" {"]);
            ARow("(1) == 11");
            aLines.AddRange(["  }", "{", "  return x + 10;", "}", ""]);
        }

        // Module B: the public answer to the name, and a function an import
        // list can name instead.
        var bLines = new List<string> { $"module {b}", "" };
        switch (cell.Public)
        {
            case "function":
                bLines.AddRange(["/// Adds ten.", "pure F(x: Integer): Integer", "  verify \"f\" {", "    (1) == 11", "  }",
                    "{", "  return x + 10;", "}", ""]);
                break;
            case "alias":
                bLines.AddRange(["/// A code.", "type F: Integer", ""]);
                break;
            case "checked alias":
                bLines.AddRange(["/// A positive code.", "type F: Integer", "  check value > 0 rejects Worse", "  verify \"f\" {",
                    "    (1) == 1", "    (0) rejects Worse", "  }", ""]);
                break;
            case "case":
                bLines.AddRange(["/// A figure.", "union Figure {", "  F(R: Integer)", "  Dot", "}", ""]);
                break;
        }
        bLines.AddRange(["/// Answers its argument.", "pure Other(x: Integer): Integer", "  verify \"other\" {", "    (1) == 1", "  }",
            "{", "  return x;", "}", ""]);

        // Module C: the call. Each row names what B's F answers, and the
        // failing row what the private F would.
        var cRows = new Dictionary<int, VerificationState>();
        var cLines = new List<string> { $"module {prefix}.C", "" };
        cLines.AddRange(imports.Split('\n'));
        cLines.Add("");
        if (cell.Shape == "check")
            cLines.AddRange(["error Low {", "  Neg", "}", ""]);
        if (cell.Shape == "own private")
            cLines.AddRange(["private pure F(x: Integer): Integer {", "  return x + 1000;", "}", ""]);
        var returnType = side switch
        {
            "alias" => "F",
            "case" when cell.Shape != "match" => "Figure",
            _ => "Integer",
        };
        cLines.Add("/// Calls F.");
        cLines.Add(intrinsic ? "pure Go(s: String): Integer" : $"pure Go(n: Integer): {returnType}");
        if (cell.Shape == "check")
            cLines.AddRange(["  rejects Low", "  check F(n) > 10 rejects Low.Neg"]);
        cLines.Add("  verify \"go\" {");
        void Row(string row, VerificationState state)
        {
            cLines.Add("    " + row);
            cRows[cLines.Count] = state;
        }
        var (body, verified, failed) = (side, cell.Shape) switch
        {
            ("intrinsic", _) => ("return s.Length();", new[] { "(\"ab\") == 2" }, "(\"ab\") == 100"),
            (_, "own private") => ("return F(n);", ["(1) == 1001"], "(1) == 100"),
            ("alias", "bare") => ("return F(n);", ["(1) == 1"], "(1) == 2"),
            ("alias", "let") => ("let v = F(n);\n  return v;", ["(1) == 1"], "(1) == 2"),
            ("alias", "qualified") => ($"return {qualifier}.F(n);", ["(1) == 1"], "(1) == 2"),
            ("alias", "if") => ("return if (n > 0) { F(n) } else { F(5) };", ["(1) == 1", "(0) == 5"], "(1) == 5"),
            ("checked alias", "match") => ("return match F(n) {\n    Worse => 0\n    _ => 1\n  };", ["(1) == 1", "(0) == 0"], "(1) == 0"),
            ("case", "bare") => ("return F(n);", ["(1) == Figure.F(1)"], "(1) == Figure.Dot"),
            ("case", "let") => ("let v = F(n);\n  return v;", ["(1) == Figure.F(1)"], "(1) == Figure.Dot"),
            ("case", "if") => ("return if (n > 0) { F(n) } else { Dot };", ["(1) == Figure.F(1)", "(0) == Figure.Dot"], "(1) == Figure.Dot"),
            ("case", "match") => ("return match F(n) {\n    F(r) => r\n    Dot => 0\n  };", ["(1) == 1", "(2) == 2"], "(1) == 0"),
            ("case", "qualified") => ("return Figure.F(n);", ["(1) == Figure.F(1)"], "(1) == Figure.Dot"),
            ("checked alias", "qualified match") =>
                ($"return match {qualifier}.F(n) {{\n    Worse => 0\n    _ => 1\n  }};", ["(1) == 1", "(0) == 0"], "(1) == 0"),
            (_, "bare") => ("return F(n);", ["(1) == 11"], "(1) == 100"),
            (_, "let") => ("let v = F(n);\n  return v + 1;", ["(1) == 12"], "(1) == 101"),
            (_, "ufcs") => ("return n.F();", ["(1) == 11"], "(1) == 100"),
            (_, "qualified") => ($"return {qualifier}.F(n);", ["(1) == 11"], "(1) == 100"),
            (_, "if") => ("return if (n > 0) { F(n) } else { 0 };", ["(1) == 11", "(0) == 0"], "(1) == 100"),
            (_, "match") => ("return match F(n) {\n    11 => 1\n    _ => 0\n  };", ["(1) == 1", "(2) == 0"], "(1) == 0"),
            (_, "check") => ("return n;", ["(1) == 1", "(0) rejects Low.Neg"], "(1) rejects Low.Neg"),
            _ => throw new ArgumentOutOfRangeException(nameof(cell)),
        };
        foreach (var row in verified)
            Row(row, VerificationState.Verified);
        Row(failed, VerificationState.Failed);
        cLines.AddRange(["  }", "{"]);
        var bodyStart = cLines.Count + 1;
        var bodyLines = body.Split('\n');
        cLines.Add("  " + bodyLines[0]);
        cLines.AddRange(bodyLines.Skip(1));
        cLines.AddRange(["}", ""]);

        // Where the call to F is written: its callee, the value a member call
        // is made on, or an intrinsic's member.
        var callAt = "";
        for (var i = 0; i < cLines.Count && callAt.Length == 0; i++)
        {
            var spelled = cell.Shape switch
            {
                "ufcs" => $".{name}(",
                "qualified" or "qualified match" => $"{qualifier}.F(",
                _ => "F(",
            };
            var at = i >= bodyStart - 1 || cell.Shape == "check" ? cLines[i].IndexOf(spelled, StringComparison.Ordinal) : -1;
            if (at >= 0 && !cLines[i].Contains("pure ", StringComparison.Ordinal))
                callAt = $"{i + 1}:{at + 1 + (intrinsic ? 1 : cell.Shape == "ufcs" ? -1 : 0)}";
        }

        var files = new Dictionary<string, (string File, string Text)>
        {
            ["A"] = ($"{prefix}_A.trulic", string.Join("\n", aLines)),
            ["B"] = ($"{prefix}_B.trulic", string.Join("\n", bLines)),
            ["C"] = ($"{prefix}_C.trulic", string.Join("\n", cLines)),
        };
        var ordered = cell.Order.Split(", ").Select(key => files[key]).ToList();
        var rows = new Dictionary<string, IReadOnlyDictionary<int, VerificationState>>
        {
            [files["A"].File] = aRows,
            [files["C"].File] = cRows,
        };
        return new Source(cell, prefix, prefix, qualifier, callAt, ordered, rows);
    }
}
