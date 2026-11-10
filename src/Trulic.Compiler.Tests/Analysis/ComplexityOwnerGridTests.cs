using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Reflection;
using System.Text.RegularExpressions;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Xunit.Sdk;

namespace Trulic.Compiler.Tests.Analysis;

public class ComplexityOwnerGridTests
{
    private static readonly Type[] Declarations = ModuleDeclarationTypes();

    private static Type[] AstDeclarationRecords => typeof(AstNode).Assembly.GetTypes()
        .Where(type => !type.IsAbstract && typeof(AstNode).IsAssignableFrom(type) && type.Name.EndsWith("Decl", StringComparison.Ordinal))
        .OrderBy(type => type.Name, StringComparer.Ordinal).ToArray();

    private static Type[] ModuleDeclarationTypes()
    {
        var parser = Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler", "Syntax", "Parsing");
        var methods = Directory.EnumerateFiles(parser, "*.cs").SelectMany(path => CSharpSyntaxTree.ParseText(File.ReadAllText(path))
            .GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()).ToArray();
        var dispatch = methods.Single(method => method.Identifier.ValueText == "ParseDeclarationAfterModifiers");
        var types = new HashSet<Type>();
        foreach (var statement in dispatch.DescendantNodes().OfType<ReturnStatementSyntax>())
        {
            if (statement.Expression is LiteralExpressionSyntax literal && literal.RawKind == (int)SyntaxKind.NullLiteralExpression) continue;
            var call = Assert.IsType<InvocationExpressionSyntax>(statement.Expression);
            var name = Assert.IsType<IdentifierNameSyntax>(call.Expression).Identifier.ValueText;
            var returnType = methods.Single(method => method.Identifier.ValueText == name).ReturnType.ToString();
            var type = typeof(AstNode).Assembly.GetType("Trulic.Compiler.Ast." + returnType);
            Assert.NotNull(type);
            Assert.True(typeof(AstNode).IsAssignableFrom(type));
            types.Add(type);
        }
        return types.OrderBy(type => type.Name, StringComparer.Ordinal).ToArray();
    }

    private static Type[] Governed => Declarations.Where(type => type.GetProperty("Body") is not null
        || type.GetProperty("Checks") is not null || type.GetProperty("Transitions") is not null).ToArray();

    [Fact]
    public void DeclarationPopulation_IsBoundedIndependentlyOfTheOwnerEnumerator()
    {
        Assert.Equal(new[] { "EntityDecl", "EnumDecl", "ErrorDecl", "FieldDecl", "FunctionDecl", "ImportDecl", "ModuleDecl",
            "ParamDecl", "ProjectionDecl", "ShapeDecl", "TagDecl", "TraitDecl", "TypeAliasDecl", "UnionDecl" }, AstDeclarationRecords.Select(type => type.Name));
        Assert.Equal(new[] { "EntityDecl", "EnumDecl", "ErrorDecl", "FunctionDecl", "ProjectionDecl", "ShapeDecl", "TagDecl", "TraitDecl", "TypeAliasDecl", "UnionDecl" }, Declarations.Select(type => type.Name));
        Assert.Equal(new[] { "EntityDecl", "FunctionDecl", "ShapeDecl", "TypeAliasDecl", "UnionDecl" }, Governed.Select(type => type.Name));
        Assert.Equal(5, Declarations.Length - Governed.Length);
        Assert.Equal(4, AstDeclarationRecords.Length - Declarations.Length);
        Assert.Equal(336, Cases().Count());
        var thresholds = Cases().Select(row => Fixture((string)row[0], (string)row[1], (string)row[2], (string)row[3], (string)row[4]).Expected.Cc)
            .SelectMany(cc => new[] { -1, 0, 1 }.Select(offset => (Maximum: cc + offset, Offset: offset))).ToArray();
        Assert.Equal(1008, thresholds.Length);
        Assert.Equal(24, thresholds.Count(cell => cell.Maximum < 1));
        Assert.Equal(new[] { (-1, 312), (0, 336), (1, 336) }, thresholds.Where(cell => cell.Maximum >= 1)
            .GroupBy(cell => cell.Offset).OrderBy(group => group.Key).Select(group => (group.Key, group.Count())));
        Assert.Equal(new[] { ("EntityDecl", 100), ("FunctionDecl", 48), ("ShapeDecl", 100), ("TypeAliasDecl", 16), ("UnionDecl", 72) },
            Cases().GroupBy(row => (string)row[0]).Select(group => (group.Key, group.Count())).OrderBy(pair => pair.Key, StringComparer.Ordinal));
        Assert.Equal(new[] { ("Body", 16), ("CheckCondition", 84), ("CheckReject", 84), ("Fallback", 24), ("Guard", 48), ("Target", 48), ("Update", 32) },
            Cases().GroupBy(row => (string)row[2]).Select(group => (group.Key, group.Count())).OrderBy(pair => pair.Key, StringComparer.Ordinal));
    }

    [Fact]
    public void ExecutableBoundaryProperties_CannotDisappearFromTheGrid()
    {
        var types = Governed.Concat(new[] { typeof(CheckClause), typeof(TransitionArrow), typeof(TransitionEntry), typeof(TransitionsBlock) }).ToArray();
        var properties = types.SelectMany(type => type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(property => CarriesNode(property.PropertyType))
            .Select(property => type.Name + "." + property.Name)).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] {
            "CheckClause.Condition", "CheckClause.RejectsExpr", "FunctionDecl.Body", "FunctionDecl.Checks", "FunctionDecl.Doc", "FunctionDecl.ForallBlocks",
            "FunctionDecl.MoreRejects", "FunctionDecl.Params", "FunctionDecl.Rejects", "FunctionDecl.ReturnTags", "FunctionDecl.ReturnType", "FunctionDecl.VerifyBlocks",
            "TransitionArrow.Checks", "TransitionArrow.Guard", "TransitionArrow.SourcePatterns", "TransitionArrow.TargetVariant", "TransitionArrow.WithUpdates",
            "TransitionEntry.Arrows", "TransitionEntry.Clauses", "TransitionEntry.Doc", "TransitionEntry.HeadPattern", "TransitionEntry.OtherwiseRejects", "TransitionEntry.Params",
            "TransitionsBlock.Entries", "TransitionsBlock.ForallBlocks", "TransitionsBlock.Handles", "TransitionsBlock.InitRecord", "TransitionsBlock.Never", "TransitionsBlock.VerifyBlocks"
        }.Concat(new[] {
            "TypeAliasDecl.BaseType", "TypeAliasDecl.Checks", "TypeAliasDecl.Doc", "TypeAliasDecl.VerifyBlocks",
            "ShapeDecl.TraitImpls", "ShapeDecl.Fields", "ShapeDecl.Checks", "ShapeDecl.Transitions", "ShapeDecl.Examples", "ShapeDecl.Tags", "ShapeDecl.ImplementBlocks", "ShapeDecl.Doc",
            "EntityDecl.TraitImpls", "EntityDecl.Fields", "EntityDecl.Checks", "EntityDecl.Transitions", "EntityDecl.Examples", "EntityDecl.Tags", "EntityDecl.ImplementBlocks", "EntityDecl.Doc",
            "UnionDecl.Variants", "UnionDecl.Doc", "UnionDecl.TypeCases", "UnionDecl.Transitions"
        }).Order(StringComparer.Ordinal), properties);
    }

    private static bool CarriesNode(Type type) => typeof(AstNode).IsAssignableFrom(type)
        || type.HasElementType && CarriesNode(type.GetElementType()!)
        || type.IsGenericType && type.GetGenericArguments().Any(CarriesNode);

    public static IEnumerable<object[]> Cases()
    {
        foreach (var declaration in Governed)
        foreach (var visibility in Enum.GetValues<Visibility>().Where(value => value != Visibility.Internal))
        {
            var forms = declaration == typeof(FunctionDecl) ? Enum.GetValues<FunctionKind>().Where(kind => kind != FunctionKind.Extern).Select(kind => kind.ToString())
                : declaration == typeof(TypeAliasDecl) ? new[] { "check" }
                : declaration == typeof(UnionDecl) ? new[] { "command", "facts" } : new[] { "check", "command", "facts" };
            foreach (var form in forms)
            {
                var roots = form is "Pure" or "Contextual" ? new[] { "Body", "CheckCondition", "CheckReject" }
                    : form == "check" ? new[] { "CheckCondition", "CheckReject" }
                    : new[] { "Target", "Guard", "CheckCondition", "CheckReject" }
                        .Concat(form == "command" ? new[] { "Fallback" } : [])
                        .Concat(declaration == typeof(ShapeDecl) || declaration == typeof(EntityDecl) ? new[] { "Update" } : []).ToArray();
                foreach (var root in roots)
                foreach (var decision in new[] { "linear", "if", "match", "table" })
                    // The parser accepts value-name table inputs; direct check fields have type-name spelling.
                    if (!(decision == "table" && form == "check" && declaration != typeof(TypeAliasDecl)))
                        yield return [declaration.Name, form, root, visibility.ToString(), decision];
            }
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void SourceRootsAndThresholds_UseIndependentIdentityCountAndLocation(string declaration, string form, string root, string visibility, string decision)
    {
        var (source, expected) = Fixture(declaration, form, root, visibility, decision);
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        Assert.DoesNotContain(analysis.Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error && diagnostic.Code.StartsWith("TRULIC2", StringComparison.Ordinal));
        var actual = Owners(analysis.Modules).ToArray();
        AssertOwners([expected], actual);
        foreach (var offset in new[] { -1, 0, 1 })
        {
            var maximum = expected.Cc + offset;
            if (maximum < 1) continue; // CC 1 has no lower positive ceiling; the exclusion is counted in the grid record.
            var diagnostics = analysis.Modules.SelectMany(module => ComplexityCeilingAnalyzer.Analyze(module, maximum, ModuleAnalysis.Build(module, analysis.Modules))).ToArray();
            Assert.Equal(offset == -1 ? 1 : 0, diagnostics.Length);
            if (offset == -1)
                Assert.Equal(("TRULIC3023", DiagnosticSeverity.Warning, expected.Location), (diagnostics[0].Code, diagnostics[0].Severity, diagnostics[0].Location));
        }
    }

    private static (string Source, DocOutcomeOwner Expected) Fixture(string declaration, string form, string root, string visibility, string decision)
    {
        var expression = decision switch {
            "linear" => "0", "if" => "if (b) { 1 } else { 0 }",
            "match" => "match n { 0 => 0\n 1 => 1\n _ => 2 }",
            "table" => "table(n) { (0) => 0\n (1) => 1\n (_) => 2 }", _ => throw new InvalidOperationException(decision) };
        var delta = decision switch { "linear" => 0, "if" => 1, _ => 2 };
        var prefix = visibility == "Private" ? "private " : "";
        var beginning = "module Test.Grid\nerror E { Bad(Amount: Integer) }\n";
        string text;
        string target;
        string kind;
        var baseline = 1;
        if (form is "Pure" or "Contextual")
        {
            var check = root == "Body" ? "" : root == "CheckCondition" ? "check (" + expression + ") >= 0 rejects E.Bad(0)" : "check b rejects E.Bad(" + expression + ")";
            text = "@OWNER@" + prefix + form.ToLowerInvariant() + " Item(n: Integer, b: Boolean): Integer\n rejects E\n" + check + "\n{ return " + (root == "Body" ? expression : "0") + "; }";
            baseline += root == "Body" ? 0 : 1;
            target = "Test.Grid.Item";
            kind = "function";
        }
        else if (form == "check")
        {
            var condition = root == "CheckCondition" ? "(" + expression + ") >= 0" : "b";
            var rejection = root == "CheckReject" ? expression : "0";
            var check = "check " + condition + " rejects E.Bad(" + rejection + ")";
            if (declaration == "TypeAliasDecl")
            {
                check = Regex.Replace(check, @"\bn\b", "value");
                check = Regex.Replace(check, @"\bb\b", "(value > 0)");
                text = "@OWNER@" + prefix + "type Item: Integer\n " + check;
            }
            else
            {
                check = Regex.Replace(Regex.Replace(check, @"\bn\b", "N"), @"\bb\b", "B");
                text = "@OWNER@" + prefix + (declaration == "ShapeDecl" ? "shape" : "entity") + " Item {\n Id: Integer\n N: Integer\n B: Boolean\n " + check + "\n}";
            }
            baseline++;
            target = "check:Test.Grid.Item";
            kind = "check";
        }
        else
        {
            var facts = form == "facts";
            if (facts) expression = decision == "table" ? "table(e) { (Event.Set { N: 0, B: _ }) => 0\n (Event.Set { N: 1, B: _ }) => 1\n (_) => 2 }"
                : Regex.Replace(Regex.Replace(expression, @"\bn\b", "e.N"), @"\bb\b", "e.B");
            var guard = root == "Fallback" ? "b" : "(" + expression + ") >= 0";
            var arrow = (facts ? "_" : "Open") + " => Closed(" + (root == "Target" ? expression : "0") + ")";
            if (root is "Guard" or "Fallback") { arrow += " when " + guard; baseline++; }
            if (root == "Guard" && facts) { arrow += "\n _ => Open"; baseline++; }
            if (root is "CheckCondition" or "CheckReject")
            {
                arrow += "\n check " + (root == "CheckCondition" ? "(" + expression + ") >= 0" : facts ? "e.B" : "b")
                    + " rejects E.Bad(" + (root == "CheckReject" ? expression : "0") + ")";
                baseline++;
            }
            if (root == "Update") arrow += "\n with { N: " + expression + " }";
            if (root == "Fallback" || root == "Guard" && !facts) arrow += "\n otherwise rejects E.Bad(" + (root == "Fallback" ? expression : "0") + ")";
            var entry = facts ? "@OWNER@Event { Set e {\n " + arrow + "\n} }" : "@OWNER@Go(n: Integer, b: Boolean) {\n " + arrow + "\n}";
            beginning += "union Event { Set(N: Integer, B: Boolean) }\n";
            if (declaration == "UnionDecl")
                text = prefix + "union Item { Open\n Closed(Value: Integer)\n transitions { init Open\n" + entry + "\n} }";
            else
            {
                beginning += "union Status { Open\n Closed(Value: Integer) }\n";
                text = prefix + (declaration == "ShapeDecl" ? "shape" : "entity") + " Item { Id: Integer\n Status: Status\n N: Integer\n transitions on Status {\n" + (facts ? "init { Id: 0, Status: Status.Open, N: 0 }\n" : "") + entry + "\n} }";
            }
            target = "Test.Grid.Item." + (facts ? "handles:Event" : "Go");
            kind = facts ? "facts" : "transition";
        }
        var marked = beginning + text;
        var marker = marked.IndexOf("@OWNER@", StringComparison.Ordinal);
        var before = marked.Substring(0, marker);
        var location = new SourceLocation(before.Count(character => character == '\n') + 1, marker - before.LastIndexOf('\n'));
        return (marked.Replace("@OWNER@", "", StringComparison.Ordinal), new(target, kind == "check" ? "Test.Grid.Item" : kind == "function" ? target : "Test.Grid.Item", kind, baseline + delta, location));
    }

    private static IEnumerable<DocOutcomeOwner> Owners(IReadOnlyList<ModuleDecl> modules) =>
        modules.SelectMany(module => DocOutcomeOwners.Of(module, ModuleAnalysis.Build(module, modules)));

    private static void AssertOwners(IReadOnlyList<DocOutcomeOwner> expected, IEnumerable<DocOutcomeOwner> actual) =>
        Assert.Equal(expected.OrderBy(owner => owner.Target, StringComparer.Ordinal), actual.OrderBy(owner => owner.Target, StringComparer.Ordinal));

    [Fact]
    public void Exclusions_AreNonExecutableDeclarationsAndBodylessExterns()
    {
        var data = TrulicParser.Parse("module Test.Empty\nerror E { Bad }\ntype Alias: Integer\nshape Shape { N: Integer }\nentity Entity { Id: Integer }\nunion State { Open\nClosed }");
        Assert.Equal(5, data.Declarations.Count);
        Assert.Empty(Owners([data]));
        Assert.Equal(new[] { FunctionKind.Pure, FunctionKind.Contextual, FunctionKind.Extern }, Enum.GetValues<FunctionKind>());
        foreach (var visibility in new[] { "", "public " })
        {
            var external = TrulicParser.Parse("extern module Test.Host\n" + visibility + "extern Read(n: Integer): Integer because \"Host implementation\"");
            Assert.Single(external.Declarations);
            Assert.Null(external.Declarations.OfType<FunctionDecl>().Single().Body);
            Assert.Empty(Owners([external]));
        }
    }

    [Fact]
    public void SameNamedFunctionAndCheck_AndMultipleFactEntries_RetainIndependentOwners()
    {
        var marked = """
            module Test.Special
            error E { Bad }
            @0@type Item: Integer check value > 0 rejects E.Bad
            @1@pure Item(n: Integer): Integer { return n; }
            union Event { First(N: Integer)
              Second(N: Integer) }
            union State {
              Open
              Closed(Value: Integer)
              transitions {
                init Open
                @2@Go(n: Integer): Open => Closed(n)
                @3@Go(b: Boolean): Open => Closed(if (b) { 1 } else { 0 })
                @4@Event {
                  First e: _ => Closed(if (e.N > 0) { 1 } else { 0 })
                  Second e: _ => Closed(if (e.N > 0) { 2 } else { 0 })
                }
              }
            }
            """;
        var expected = new[] {
            Marked(marked, "@0@", "check:Test.Special.Item", "Test.Special.Item", "check", 2),
            Marked(marked, "@1@", "Test.Special.Item", "Test.Special.Item", "function", 1),
            Marked(marked, "@2@", "Test.Special.State.Go_0", "Test.Special.State", "transition", 1),
            Marked(marked, "@3@", "Test.Special.State.Go_1", "Test.Special.State", "transition", 2),
            Marked(marked, "@4@", "Test.Special.State.handles:Event", "Test.Special.State", "facts", 3),
        };
        var source = Regex.Replace(marked, @"@\d@", "");
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Code.StartsWith("TRULIC2", StringComparison.Ordinal));
        AssertOwners(expected, Owners(analysis.Modules));
        Assert.Equal(new[] { 3, 1, 0 }, new[] { 1, 2, 3 }.Select(maximum => analysis.Modules.SelectMany(module => ComplexityCeilingAnalyzer.Analyze(module, maximum, ModuleAnalysis.Build(module, analysis.Modules))).Count()));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void InheritedOverloads_ChargeLocalClausesOnceAndExcludeTheLenderFallback(bool imported, bool nested)
    {
        const string state = """
            error E { Bad(Amount: Integer) }
            union Status {
              Open
              Closed
              transitions {
                @0@Go(n: Integer) { Open => Closed when n > 0
                  otherwise rejects E.Bad(if (n > 1) { 1 } else { 0 }) }
                @1@Go(b: Boolean) { Open => Closed when b
                  otherwise rejects E.Bad(if (b) { 1 } else { 0 }) }
              }
            }
            """;
        var localValue = nested ? "if (amount > 0) { 1 } else { 0 }" : "0";
        var record = "module Test.Decorated\n" + (imported ? "import Test.Dependency { Status, E }\n" : state + "\n") + $$"""
            shape Item {
              Status: Status
              N: Integer
              transitions on Status {
                @2@Go(amount: Integer)
                  check amount >= 0 rejects E.Bad({{localValue}})
                  with { N: {{localValue}} }
              }
            }
            """;
        var dependency = "module Test.Dependency\n" + state;
        var sources = imported ? new[] { dependency, record } : new[] { record };
        var config = Trulic.Compiler.Config.TrulicProjectConfig.Empty with { NamespacePrefix = "Emit.Only", Complexity = new Trulic.Compiler.Config.ComplexityConfig(2) };
        var analysis = SemanticAnalyzer.Analyze(sources.Select(text => TrulicParser.Parse(Regex.Replace(text, @"@\d@", ""))).ToArray(), config);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Code.StartsWith("TRULIC2", StringComparison.Ordinal));
        var stateModule = imported ? "Test.Dependency" : "Test.Decorated";
        var stateSource = imported ? dependency : record;
        var expected = new[] {
            Marked(stateSource, "@0@", stateModule + ".Status.Go_0", stateModule + ".Status", "transition", 3),
            Marked(stateSource, "@1@", stateModule + ".Status.Go_1", stateModule + ".Status", "transition", 3),
            Marked(record, "@2@", "Test.Decorated.Item.Go_0", "Test.Decorated.Item", "transition", nested ? 4 : 2),
            Marked(record, "@2@", "Test.Decorated.Item.Go_1", "Test.Decorated.Item", "transition", nested ? 4 : 2),
        };
        AssertOwners(expected, Owners(analysis.Modules));
        var warnings = analysis.ModuleDiagnostics.Where(d => d.Diagnostic.Code == "TRULIC3023").ToArray();
        Assert.Equal(nested ? 4 : 2, warnings.Length);
        Assert.Equal(expected.Where(owner => owner.Cc > 2).OrderBy(owner => owner.Target, StringComparer.Ordinal)
            .Select(owner => (owner.Target.Contains(".Status.", StringComparison.Ordinal) ? stateModule : "Test.Decorated",
                DiagnosticSeverity.Warning, $"Transition '{owner.Target}' has cyclomatic complexity {owner.Cc}, above the configured maximum of 2.", owner.Location)),
            warnings.OrderBy(warning => warning.Diagnostic.Message, StringComparer.Ordinal)
                .Select(warning => (warning.ModuleName!, warning.Diagnostic.Severity, warning.Diagnostic.Message, warning.Diagnostic.Location)));
    }

    private static DocOutcomeOwner Marked(string source, string marker, string target, string declaration, string kind, int cc)
    {
        var before = Regex.Replace(source.Substring(0, source.IndexOf(marker, StringComparison.Ordinal)), @"@\d@", "");
        return new(target, declaration, kind, cc, new SourceLocation(before.Count(c => c == '\n') + 1, before.Length - before.LastIndexOf('\n')));
    }

    [Fact]
    public void PopulationAndRootAssertions_DetectOmissionMutants()
    {
        var (source, expected) = Fixture("FunctionDecl", "Pure", "Body", "Public", "if");
        var module = TrulicParser.Parse(source);
        AssertOwners([expected], Owners([module]));
        var missing = module with { Declarations = module.Declarations.Where(node => node is not FunctionDecl).ToArray() };
        Assert.Empty(Owners([missing]));
        Assert.Throws<EqualException>(() => AssertOwners([expected], Owners([missing])));
        var function = module.Declarations.OfType<FunctionDecl>().Single();
        var straight = TrulicParser.Parse("module Test.Grid pure Flat(n: Integer, b: Boolean): Integer { return 0; }").Declarations.OfType<FunctionDecl>().Single();
        var omittedRoot = module with { Declarations = module.Declarations.Select(node => ReferenceEquals(node, function) ? function with { Body = straight.Body } : node).ToArray() };
        Assert.Equal(1, Assert.Single(Owners([omittedRoot])).Cc);
        Assert.Throws<EqualException>(() => AssertOwners([expected], Owners([omittedRoot])));
    }
}
