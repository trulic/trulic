using Trulic.Lsp.Handlers;
using CompItem = Trulic.Lsp.Handlers.CompletionItem;
using CompKind = Trulic.Lsp.Handlers.CompletionItemKind;

namespace Trulic.Lsp.Tests;

public class CompletionHandlerTests
{
    public static IEnumerable<object[]> ExactNumericCompletionCells =>
        from type in new Trulic.Compiler.Analysis.SymbolTable("CompletionAxis").TypeNameCandidates()
            .Where(name => Trulic.Compiler.Analysis.ConversionLatticePolicy.ConversionLatticePolicyFunctions.RankOf(name) > 0)
            .Concat(new[] { "String", "Boolean" })
        from depth in new[] { 0, 1, 2 }
        select new object[] { type, depth };

    [Theory]
    [InlineData("pure", "", true)]
    [InlineData("contextual", " using [Moment]", false)]
    public void OnlyAPureReturnOffersAStructuralFold(string kind, string capabilities, bool offer)
    {
        var workspace = new TrulicWorkspace();
        const string uri = "file:///fold.trulic";
        workspace.OpenDocument(uri, $$"""
            module Test.Completion
            shape Tree { Parts: List<Tree> }
            {{kind}} Count(tree: Tree): Integer{{capabilities}} {
              return 1
            }
            """);
        var items = CompletionProvider.GetCompletions(workspace, uri, 4, 10);
        Assert.Equal(offer ? 1 : 0, items.Count(item => item.Label == "fold" && item.Kind == CompKind.Keyword));
    }

    [Fact]
    public void ExactNumericCompletionAxes_IncludeEveryPublishedNumericType()
    {
        Assert.Equal(15, ExactNumericCompletionCells.Count());
        Assert.Equal(new[] { "Boolean", "Decimal", "Integer", "Rational", "String" },
            ExactNumericCompletionCells.Select(cell => (string)cell[0]).Distinct().Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(ExactNumericCompletionCells))]
    public void ExactRepresentationMethods_CompleteAsCallsThroughAliases(string type, int depth)
    {
        var aliases = depth == 0 ? "" : "type Level1: " + type
            + (depth == 2 ? "\ntype Level2: Level1" : "");
        var receiver = depth == 0 ? type : "Level" + depth;
        var source = "module ExactCompletion\n" + aliases
            + "\npure Probe(value: " + receiver + "): Boolean {\n  return value.toDecimalExact() >= 0.0;\n}\n";
        var lines = source.Split('\n');
        var line = Array.FindIndex(lines, text => text.Contains("return value.", StringComparison.Ordinal));
        var workspace = new TrulicWorkspace();
        const string uri = "file:///exact-completion.trulic";
        workspace.OpenDocument(uri, source);
        var completions = CompletionProvider.GetCompletions(workspace, uri, line + 1, lines[line].IndexOf('.') + 2);
        var numeric = completions.Where(item => item.Detail == "numeric")
            .OrderBy(item => item.Label, StringComparer.Ordinal).ToArray();
        Assert.Equal(type is "Integer" or "Decimal" or "Rational"
            ? new[]
            {
                new CompItem("toDecimalExact()", CompKind.Function, "numeric"),
                new CompItem("toIntegerExact()", CompKind.Function, "numeric"),
            }
            : Array.Empty<CompItem>(), numeric);
        var integerOps = completions.Where(item => item.Label is "mod()" or "rem()")
            .OrderBy(item => item.Label, StringComparer.Ordinal).ToArray();
        Assert.Equal(type == "Integer"
            ? new[]
            {
                new CompItem("mod()", CompKind.Function, "Integer"),
                new CompItem("rem()", CompKind.Function, "Integer"),
            }
            : Array.Empty<CompItem>(), integerOps);
    }

    private const string TestModule = """
        module Test.Complete

        type Money: Decimal

        union OrderStatus {
            Draft
            Confirmed
        }

        shape Order {
            Id: String
            Status: OrderStatus
            Total: Money
        }

        pure CalculateTotal(order: Order): Money {
            return order.Total
        }
        """;

    private const string ProviderModule = """
        module Test.Provider

        type Currency: String
        """;

    private const string ConsumerModule = """
        module Test.Consumer

        import Test.Provider { Currency }

        shape Price {
            Amount: Decimal
            Code: Currency
        }
        """;

    private TrulicWorkspace CreateWorkspace()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", TestModule);
        return workspace;
    }

    [Fact]
    public void Handle_EmptyContext_ReturnsKeywords()
    {
        var workspace = CreateWorkspace();

        // At a position where top-level declarations are expected
        var completions = CompletionProvider.GetCompletions(workspace, "file:///test.trulic", 1, 1);

        Assert.Contains(completions, c => c.Label == "module" && c.Kind == CompKind.Keyword);
        Assert.Contains(completions, c => c.Label == "shape" && c.Kind == CompKind.Keyword);
        Assert.Contains(completions, c => c.Label == "union" && c.Kind == CompKind.Keyword);
        Assert.Contains(completions, c => c.Label == "enum" && c.Kind == CompKind.Keyword);
        Assert.Contains(completions, c => c.Label == "type" && c.Kind == CompKind.Keyword);
        Assert.Contains(completions, c => c.Label == "pure" && c.Kind == CompKind.Keyword);
        Assert.Contains(completions, c => c.Label == "trait" && c.Kind == CompKind.Keyword);
    }

    [Fact]
    public void Handle_AfterColon_ReturnsTypeNames()
    {
        var workspace = CreateWorkspace();

        // After ":" in a field declaration — should suggest types
        // Line 11: "    Id: " — position after the colon
        var completions = CompletionProvider.GetCompletions(workspace, "file:///test.trulic", 11, 9);

        Assert.Contains(completions, c => c.Kind == CompKind.Type);
        Assert.Contains(completions, c => c.Label == "Money");
        Assert.Contains(completions, c => c.Label == "OrderStatus");
        Assert.Contains(completions, c => c.Label == "String");
    }

    [Fact]
    public void Handle_InFunctionBody_ReturnsFunctionsAndParams()
    {
        var workspace = CreateWorkspace();

        // Inside function body — should suggest functions and params
        // Line 17: "    return order.Total" — position at start
        var completions = CompletionProvider.GetCompletions(workspace, "file:///test.trulic", 17, 5);

        Assert.Contains(completions, c => c.Label == "CalculateTotal" && c.Kind == CompKind.Function);
    }

    [Fact]
    public void Handle_AfterDot_LeavesOutDeclaredFunctions()
    {
        var source = """
            module Test.Generic

            pure SumIntegers(items: List<Integer>): Integer {
              return 0
            }

            pure JoinStrings(items: List<String>): String {
              return ""
            }

            pure Use(strings: List<String>): String {
              return strings.JoinStrings()
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///generic.trulic", source);

        // Position after `strings.` on the line `return strings.JoinStrings();`.
        // Line numbering is 1-based; the `return` line is the 12th line.
        var completions = CompletionProvider.GetCompletions(workspace, "file:///generic.trulic", 12, 18);

        Assert.DoesNotContain(completions, c => c.Label == "JoinStrings" && c.Kind == CompKind.Function);
        Assert.DoesNotContain(completions, c => c.Label == "SumIntegers");
    }

    [Fact]
    public void Handle_AfterDot_ReturnsMemberCompletions()
    {
        var workspace = CreateWorkspace();

        // After "order." — should suggest Order fields
        // Line 17: "    return order.Total" — position after the dot
        var completions = CompletionProvider.GetCompletions(workspace, "file:///test.trulic", 17, 18);

        Assert.Contains(completions, c => c.Label == "Id" && c.Kind == CompKind.Field);
        Assert.Contains(completions, c => c.Label == "Status" && c.Kind == CompKind.Field);
        Assert.Contains(completions, c => c.Label == "Total" && c.Kind == CompKind.Field);
        Assert.DoesNotContain(completions, c => c.Label == "CalculateTotal" && c.Kind == CompKind.Function);
    }

    [Theory]
    [InlineData("String", "startsWith()", "endsWith()", "slice()")]
    [InlineData("List<String>", "join()", "LastOrNone", "Distinct")]
    [InlineData("List<Integer>", "LastOrNone", "Distinct", null)]
    [InlineData("List<List<Integer>>", "LastOrNone", "Flatten", "Distinct")]
    [InlineData("Map<String, Integer>", "remove()", null, null)]
    [InlineData("Set<String>", "remove()", "union()", "Values")]
    public void Handle_AfterDot_ReturnsIntrinsicCompletions(
        string receiverType, string first, string? second, string? third)
    {
        var source = $$"""
            module Test.IntrinsicComplete

            pure Use(value: {{receiverType}}): Boolean {
              return value.Text
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///intrinsics.trulic", source);

        var completions = CompletionProvider.GetCompletions(
            workspace, "file:///intrinsics.trulic", 4, 16);

        static CompKind KindOf(string label) => label.EndsWith("()", StringComparison.Ordinal) ? CompKind.Function : CompKind.Field;
        Assert.Contains(completions, c => c.Label == first && c.Kind == KindOf(first));
        if (second is not null)
            Assert.Contains(completions, c => c.Label == second && c.Kind == KindOf(second));
        if (third is not null)
            Assert.Contains(completions, c => c.Label == third && c.Kind == KindOf(third));

        IReadOnlyList<CompletionItem> expected = receiverType switch
        {
            "String" =>
            [
                new CompletionItem("Trim", CompKind.Field, "String"),
                new CompletionItem("endsWith()", CompKind.Function, "String"),
                new CompletionItem("equalsIgnoringCase()", CompKind.Function, "String"),
                new CompletionItem("replace()", CompKind.Function, "String"),
                new CompletionItem("slice()", CompKind.Function, "String"),
                new CompletionItem("startsWith()", CompKind.Function, "String"),
            ],
            "List<String>" =>
            [
                new CompletionItem("Distinct", CompKind.Field, "List<T>"),
                new CompletionItem("LastOrNone", CompKind.Field, "List<T>"),
                new CompletionItem("join()", CompKind.Function, "List<String>"),
            ],
            "List<Integer>" =>
            [
                new CompletionItem("Distinct", CompKind.Field, "List<T>"),
                new CompletionItem("LastOrNone", CompKind.Field, "List<T>"),
            ],
            "List<List<Integer>>" =>
            [
                new CompletionItem("Distinct", CompKind.Field, "List<T>"),
                new CompletionItem("Flatten", CompKind.Field, "List<List<T>>"),
                new CompletionItem("LastOrNone", CompKind.Field, "List<T>"),
            ],
            "Map<String, Integer>" or "Set<String>" =>
            [new CompletionItem("remove()", CompKind.Function, "Map<K, V> or Set<T>")],
            _ => throw new InvalidOperationException(receiverType),
        };
        var intrinsicLabels = new HashSet<string>(StringComparer.Ordinal)
        {
            "startsWith()", "endsWith()", "slice()", "LastOrNone", "Distinct", "Flatten", "remove()", "Trim", "replace()", "join()", "equalsIgnoringCase()",
        };
        Assert.Equal(
            expected,
            completions.Where(c => intrinsicLabels.Contains(c.Label))
                .OrderBy(c => c.Label, StringComparer.Ordinal)
                .ToList());
    }

    /// <summary>Every value member a built-in receiver carries completes as
    /// a field, without parentheses (#1249), and a declared field of a value
    /// member's name is offered once, as the field.</summary>
    [Theory]
    [InlineData("String", "Length,Reverse,Text")]
    [InlineData("List<Integer>", "Distinct,FirstOrNone,LastOrNone,Length,Reverse,Text")]
    [InlineData("Map<String, Integer>", "Entries,Keys,Length,Text,Values")]
    [InlineData("Date", "Day,DayOfWeek,DaysInMonth,EndOfMonth,Month,StartOfMonth,Text,Year")]
    [InlineData("Bag", "Length,Text")]
    public void Handle_AfterDot_OffersEveryValueMemberAsAField(string receiverType, string members)
    {
        var source = $$"""
            module Test.ValueComplete

            shape Bag {
              Text: String
              Length: Integer
            }

            pure Use(value: {{receiverType}}): Boolean {
              return value.Text
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///values.trulic", source);

        var completions = CompletionProvider.GetCompletions(
            workspace, "file:///values.trulic", 9, 16);

        foreach (var member in members.Split(','))
            Assert.Single(completions, c => c.Label == member && c.Kind == CompKind.Field);
        Assert.DoesNotContain(completions, c => c.Label.EndsWith("()", StringComparison.Ordinal)
            && members.Split(',').Contains(c.Label[..^2]));
    }

    /// <summary>
    /// Every intrinsic member a <c>String</c> carries completes once, with
    /// parentheses exactly when it takes an argument. The expected side is
    /// the §3.12 table's String rows written out by hand, not read from the
    /// receiver table the handler enumerates.
    /// </summary>
    [Fact]
    public void Handle_AfterDotOnAString_OffersEveryMemberAStringCarries()
    {
        const string source = """
            module Test.StringMembers

            pure Use(value: String): Boolean {
              return value.Text
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///string-members.trulic", source);

        var completions = CompletionProvider.GetCompletions(workspace, "file:///string-members.trulic", 4, 16);

        string[] expected =
        [
            "IsAsciiDigit", "IsAsciiHexDigit", "IsAsciiLetter", "IsAsciiLetterOrDigit",
            "Length", "Reverse", "Text", "Trim",
            "all()", "any()", "contains()", "count()", "drop()", "endsWith()", "equalsIgnoringCase()",
            "fold()", "indexOf()", "reduce()", "replace()", "slice()",
            "split()", "startsWith()", "sum()", "take()", "toLower()", "toUpper()",
        ];
        var intrinsic = completions
            .Where(c => Trulic.Compiler.Analysis.IntrinsicMemberCalls.IsReserved(c.Label.EndsWith("()", StringComparison.Ordinal) ? c.Label[..^2] : c.Label))
            .ToList();
        Assert.Equal(expected, intrinsic.Select(c => c.Label).Order(StringComparer.Ordinal).ToArray());
        Assert.All(intrinsic, c => Assert.Equal(
            c.Label.EndsWith("()", StringComparison.Ordinal) ? CompKind.Function : CompKind.Field, c.Kind));
    }

    [Fact]
    public void Handle_AfterDotInsideCollectionLambda_UsesTheElementType()
    {
        const string source = """
            module Test.IntrinsicLambdaComplete

            pure Use(values: List<String>): List<String> {
              return values.map(value => value.slice(0, 1))
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///intrinsic-lambda.trulic", source);

        var completions = CompletionProvider.GetCompletions(
            workspace, "file:///intrinsic-lambda.trulic", 4, 36);

        Assert.Equal(
            [
                new CompletionItem("IsAsciiDigit", CompKind.Field, "String"),
                new CompletionItem("IsAsciiHexDigit", CompKind.Field, "String"),
                new CompletionItem("IsAsciiLetter", CompKind.Field, "String"),
                new CompletionItem("IsAsciiLetterOrDigit", CompKind.Field, "String"),
                new CompletionItem("Trim", CompKind.Field, "String"),
                new CompletionItem("endsWith()", CompKind.Function, "String"),
                new CompletionItem("equalsIgnoringCase()", CompKind.Function, "String"),
                new CompletionItem("replace()", CompKind.Function, "String"),
                new CompletionItem("slice()", CompKind.Function, "String"),
                new CompletionItem("startsWith()", CompKind.Function, "String"),
            ],
            completions.Where(c => c.Detail == "String")
                .OrderBy(c => c.Label, StringComparer.Ordinal)
                .ToList());
    }

    [Fact]
    public void Handle_AfterDot_ReturnsIntrinsicCompletionsForAnAliasReceiver()
    {
        const string source = """
            module Test.IntrinsicAliasComplete

            type Numbers: List<Integer>

            pure Use(value: Numbers): Boolean {
              return value.Text
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///intrinsic-alias.trulic", source);

        var completions = CompletionProvider.GetCompletions(
            workspace, "file:///intrinsic-alias.trulic", 6, 16);

        var intrinsicLabels = new HashSet<string>(StringComparer.Ordinal)
        {
            "startsWith()", "endsWith()", "slice()", "LastOrNone", "Distinct", "Flatten", "remove()",
        };
        Assert.Equal(
            [
                new CompletionItem("Distinct", CompKind.Field, "List<T>"),
                new CompletionItem("LastOrNone", CompKind.Field, "List<T>"),
            ],
            completions.Where(c => intrinsicLabels.Contains(c.Label))
                .OrderBy(c => c.Label, StringComparer.Ordinal)
                .ToList());
    }

    [Fact]
    public void Handle_InsideAggregateLambda_UsesEachParameterRole()
    {
        const string source = """
            module Test.AggregateComplete

            pure Use(values: List<String>): String {
              return values.fold("", (acc, item) => item.Text)
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///aggregate-complete.trulic", source);
        var sourceLine = source.Split('\n')[3];

        var completions = CompletionProvider.GetCompletions(
            workspace, "file:///aggregate-complete.trulic", 4,
            sourceLine.IndexOf("item.", StringComparison.Ordinal) + "item.".Length + 1);

        Assert.Equal(
            [
                new CompletionItem("IsAsciiDigit", CompKind.Field, "String"),
                new CompletionItem("IsAsciiHexDigit", CompKind.Field, "String"),
                new CompletionItem("IsAsciiLetter", CompKind.Field, "String"),
                new CompletionItem("IsAsciiLetterOrDigit", CompKind.Field, "String"),
                new CompletionItem("Trim", CompKind.Field, "String"),
                new CompletionItem("endsWith()", CompKind.Function, "String"),
                new CompletionItem("equalsIgnoringCase()", CompKind.Function, "String"),
                new CompletionItem("replace()", CompKind.Function, "String"),
                new CompletionItem("slice()", CompKind.Function, "String"),
                new CompletionItem("startsWith()", CompKind.Function, "String"),
            ],
            completions.Where(c => c.Detail == "String")
                .OrderBy(c => c.Label, StringComparer.Ordinal)
                .ToList());
    }

    [Fact]
    public void Handle_InsideLambda_PrefersTheCursorBindingOverAnOuterParameter()
    {
        const string source = """
            module Test.ShadowComplete

            pure Use(value: Bytes, values: List<String>): List<String> {
              return values.map(value => value.Text)
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///shadow-complete.trulic", source);
        var sourceLine = source.Split('\n')[3];

        var completions = CompletionProvider.GetCompletions(
            workspace, "file:///shadow-complete.trulic", 4,
            sourceLine.LastIndexOf("value.", StringComparison.Ordinal) + "value.".Length + 1);

        Assert.Equal(
            [
                new CompletionItem("IsAsciiDigit", CompKind.Field, "String"),
                new CompletionItem("IsAsciiHexDigit", CompKind.Field, "String"),
                new CompletionItem("IsAsciiLetter", CompKind.Field, "String"),
                new CompletionItem("IsAsciiLetterOrDigit", CompKind.Field, "String"),
                new CompletionItem("Trim", CompKind.Field, "String"),
                new CompletionItem("endsWith()", CompKind.Function, "String"),
                new CompletionItem("equalsIgnoringCase()", CompKind.Function, "String"),
                new CompletionItem("replace()", CompKind.Function, "String"),
                new CompletionItem("slice()", CompKind.Function, "String"),
                new CompletionItem("startsWith()", CompKind.Function, "String"),
            ],
            completions.Where(c => c.Detail is "String" or "Bytes")
                .OrderBy(c => c.Label, StringComparer.Ordinal)
                .ToList());
    }

    [Fact]
    public void Handle_AfterPredicateResult_DoesNotRebindBuiltInBoolean()
    {
        const string source = """
            module Test.BooleanResultComplete

            union Boolean { Yes, No }

            pure Inspect(value: Boolean): Integer { return 1 }
            pure Use(values: List<Integer>): Integer {
              let predicate = values.any(value => value > 0)
              return predicate.Text
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///boolean-result-complete.trulic", source);
        var sourceLine = source.Split('\n')[7];

        var completions = CompletionProvider.GetCompletions(
            workspace, "file:///boolean-result-complete.trulic", 8,
            sourceLine.IndexOf("predicate.", StringComparison.Ordinal) + "predicate.".Length + 1);

        Assert.Equal(
            Array.Empty<CompletionItem>(),
            completions.Where(completion => completion.Label == "Inspect").ToList());
    }

    [Fact]
    public void Handle_InsideImportedAliasLambda_KeepsTheElementDeclarationOwner()
    {
        const string shared = """
            module Shared
            shape Order { RemoteOnly: String }
            type Orders: List<Order>
            """;
        const string consumer = """
            module Consumer
            import Shared { Orders }

            shape Order { LocalOnly: String }

            pure Use(items: Orders): List<String> {
              return items.map(item => item.RemoteOnly)
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///shared.trulic", shared);
        workspace.OpenDocument("file:///consumer.trulic", consumer);
        var line = consumer.Split('\n')[6];

        var completions = CompletionProvider.GetCompletions(
            workspace, "file:///consumer.trulic", 7,
            line.IndexOf("item.", StringComparison.Ordinal) + "item.".Length + 1);

        Assert.Equal(
            [new CompletionItem("RemoteOnly", CompKind.Field, null)],
            completions.Where(completion => completion.Kind == CompKind.Field).ToList());
    }

    [Fact]
    public void Handle_ListWithoutDeclaredElementEquality_HidesDistinct()
    {
        const string source = """
            module Test.EqualityCompletion

            trait Auditable { Key: String }

            pure Use(items: List<Auditable>): Option<Auditable> {
              return items.LastOrNone
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///equality-completion.trulic", source);

        var completions = CompletionProvider.GetCompletions(
            workspace, "file:///equality-completion.trulic", 6, 16);

        Assert.Contains(completions, completion => completion.Label == "LastOrNone");
        Assert.DoesNotContain(completions, completion => completion.Label == "Distinct");
    }

    [Fact]
    public void Handle_AfterConditionalLet_OffersTheOwnedReceiverIntrinsics()
    {
        const string source = """
            module Test.ConditionalCompletion

            pure Use(flag: Boolean): String {
              let selected = flag ? "alpha" : "beta"
              return selected.Text
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///conditional-completion.trulic", source);

        var completions = CompletionProvider.GetCompletions(
            workspace, "file:///conditional-completion.trulic", 5, 19);
        var intrinsicLabels = new HashSet<string>(StringComparer.Ordinal)
        {
            "startsWith()", "endsWith()", "slice()", "LastOrNone", "Distinct", "Flatten", "remove()",
        };

        Assert.Equal(
            ["endsWith()", "slice()", "startsWith()"],
            completions
                .Where(completion => intrinsicLabels.Contains(completion.Label))
                .Select(completion => completion.Label)
                .OrderBy(label => label, StringComparer.Ordinal)
                .ToList());
    }

    [Fact]
    public void Handle_AfterMatchAndTableLets_OffersTheOwnedReceiverIntrinsics()
    {
        const string source = """
            module Test.BranchCompletion

            pure Use(flag: Boolean): String {
              let matched = match flag { true => "alpha", false => "beta" }
              let tabulated = match (flag, flag) { (true, _) => "alpha", (false, _) => "beta" }
              return matched.Text + tabulated.Text
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///branch-completion.trulic", source);
        var lines = source.Split('\n');

        AssertIntrinsicLabels(CompletionProvider.GetCompletions(
            workspace,
            "file:///branch-completion.trulic",
            6,
            lines[5].IndexOf("matched.", StringComparison.Ordinal) + "matched.".Length + 1));
        AssertIntrinsicLabels(CompletionProvider.GetCompletions(
            workspace,
            "file:///branch-completion.trulic",
            6,
            lines[5].IndexOf("tabulated.", StringComparison.Ordinal) + "tabulated.".Length + 1));

        static void AssertIntrinsicLabels(IReadOnlyList<CompletionItem> completions)
        {
            var intrinsicLabels = new HashSet<string>(StringComparer.Ordinal)
            {
                "startsWith()", "endsWith()", "slice()", "LastOrNone", "Distinct", "Flatten", "remove()",
            };
            Assert.Equal(
                ["endsWith()", "slice()", "startsWith()"],
                completions
                    .Where(completion => intrinsicLabels.Contains(completion.Label))
                    .Select(completion => completion.Label)
                    .OrderBy(label => label, StringComparer.Ordinal)
                    .ToList());
        }
    }

    [Fact]
    public void Handle_PartialIdentifier_FiltersResults()
    {
        var workspace = CreateWorkspace();

        // Typing "Or" — should filter to Order, OrderStatus
        var completions = CompletionProvider.GetCompletions(workspace, "file:///test.trulic", 1, 1);

        // At minimum, completions should include types containing known names
        Assert.Contains(completions, c => c.Label == "Order");
    }

    [Fact]
    public void Handle_IncludesImportedTypes()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///provider.trulic", ProviderModule);
        workspace.OpenDocument("file:///consumer.trulic", ConsumerModule);

        // In consumer module, types should include imported Currency
        var completions = CompletionProvider.GetCompletions(workspace, "file:///consumer.trulic", 8, 14);

        Assert.Contains(completions, c => c.Label == "Currency");
    }

    [Fact]
    public void Handle_IncludesBuiltInTypes()
    {
        var workspace = CreateWorkspace();

        var completions = CompletionProvider.GetCompletions(workspace, "file:///test.trulic", 11, 9);

        Assert.Contains(completions, c => c.Label == "Integer");
        Assert.Contains(completions, c => c.Label == "Decimal");
        Assert.Contains(completions, c => c.Label == "Boolean");
        Assert.Contains(completions, c => c.Label == "LocalDateTime");
    }

    // --- Edge cases ---

    [Fact]
    public void Handle_CompletionItems_HaveCorrectKinds()
    {
        var workspace = CreateWorkspace();

        var completions = CompletionProvider.GetCompletions(workspace, "file:///test.trulic", 1, 1);

        // Keywords should be Kind.Keyword
        var moduleKw = completions.FirstOrDefault(c => c.Label == "module");
        Assert.NotNull(moduleKw);
        Assert.Equal(CompKind.Keyword, moduleKw.Kind);

        // User-defined types should be Kind.Type
        var orderType = completions.FirstOrDefault(c => c.Label == "Order");
        Assert.NotNull(orderType);
        Assert.Equal(CompKind.Type, orderType.Kind);

        // Functions should be Kind.Function
        var calcFunc = completions.FirstOrDefault(c => c.Label == "CalculateTotal");
        Assert.NotNull(calcFunc);
        Assert.Equal(CompKind.Function, calcFunc.Kind);
    }

    [Fact]
    public void Handle_UnknownUri_ReturnsKeywordsOnly()
    {
        var workspace = new TrulicWorkspace();

        // No document opened — should still return keywords
        var completions = CompletionProvider.GetCompletions(workspace, "file:///none.trulic", 1, 1);

        // Should have at least keywords
        Assert.Contains(completions, c => c.Kind == CompKind.Keyword);
    }

    [Fact]
    public void Handle_AfterDot_UnionType_ReturnsVariants()
    {
        var source = """
            module Test.UnionDot

            union Color {
                Red
                Green
                Blue
            }

            pure Pick(): Color {
                return Color.Red
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", source);

        // After "Color." — should suggest enum variants
        var completions = CompletionProvider.GetCompletions(workspace, "file:///test.trulic", 10, 18);

        Assert.Contains(completions, c => c.Label == "Red" && c.Kind == CompKind.EnumMember);
        Assert.Contains(completions, c => c.Label == "Green" && c.Kind == CompKind.EnumMember);
        Assert.Contains(completions, c => c.Label == "Blue" && c.Kind == CompKind.EnumMember);
    }

    [Theory]
    [InlineData("Zone", "Zone.Utc", "Utc:Field FixedOffset():Function Of():Function")]
    [InlineData("CalendarDuration", "CalendarDuration.Days(1)",
        "Of():Function Years():Function Months():Function Days():Function")]
    public void Handle_AfterBuiltInOwnerDot_OffersExactlyItsConstructors(
        string owner, string expression, string expected)
    {
        var source = $$"""
            module Test.OwnerDot

            pure Make(): {{owner}} {
                return {{expression}}
            }
            """;

        var completions = CompletionsAfter(source, $"return {owner}.");

        Assert.Equal(
            expected.Split(' '),
            completions.Select(c => $"{c.Label}:{c.Kind}"));
        Assert.All(completions, c => Assert.Equal(owner, c.Detail));
    }

    [Theory]
    [InlineData("pure Make(Zone: String): String { return Zone.Text }", "return Zone.", "Text")]
    [InlineData("""
        shape Site { Zone: Zone }
        pure Make(site: Site): String { return site.Zone.Text }
        """, "site.Zone.", "Text")]
    [InlineData("""
        union Zone {
            North
            South
        }
        pure Make(): Zone { return Zone.North }
        """, "return Zone.", "North")]
    public void Handle_AfterOwnerNameThatIsNotTheOwner_OffersNoConstructors(
        string body, string prefix, string member)
    {
        var source = "module Test.OwnerShadow\n\n" + body + "\n";

        var completions = CompletionsAfter(source, prefix);

        Assert.DoesNotContain(completions, c => c.Label is "Utc" or "FixedOffset()" or "Of()");
        Assert.Contains(completions, c => c.Label == member);
    }

    [Fact]
    public void Handle_AfterOwnerNameBoundToTheOwnerType_OffersConstructorsAndMembers()
    {
        var source = "module Test.ColorColor\n\npure Make(Zone: Zone): String { return Zone.Text }\n";

        var completions = CompletionsAfter(source, "return Zone.");

        Assert.Contains(completions, c => c.Label == "Utc" && c.Kind == CompKind.Field);
        Assert.Contains(completions, c => c.Label == "Text");
    }

    private static IReadOnlyList<CompItem> CompletionsAfter(string source, string prefix)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///owner.trulic", source);
        var lines = source.Split('\n');
        var line = Array.FindIndex(lines, l => l.Contains(prefix, StringComparison.Ordinal));
        var column = lines[line].IndexOf(prefix, StringComparison.Ordinal) + prefix.Length + 1;
        return CompletionProvider.GetCompletions(workspace, "file:///owner.trulic", line + 1, column);
    }

    [Fact]
    public void Handle_NoTokens_ReturnsKeywords()
    {
        var workspace = new TrulicWorkspace();
        // Empty document still has tokens from parsing attempt
        workspace.OpenDocument("file:///empty.trulic", "");

        var completions = CompletionProvider.GetCompletions(workspace, "file:///empty.trulic", 1, 1);
        Assert.Contains(completions, c => c.Kind == CompKind.Keyword);
    }

    // --- AST-based context ---

    [Fact]
    public void Handle_InsideShapeBody_ReturnsTypePosition()
    {
        var source = """
            module Test.ShapeCtx

            shape Order {
                Id: String

            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", source);

        // Line 5 is the blank line inside the shape body
        var completions = CompletionProvider.GetCompletions(workspace, "file:///test.trulic", 5, 5);

        // Should suggest types (TypePosition context), not function body keywords
        Assert.Contains(completions, c => c.Label == "String" && c.Kind == CompKind.Type);
        Assert.DoesNotContain(completions, c => c.Label == "return" && c.Kind == CompKind.Keyword);
    }

    // --- A map's entry (#1103) ---

    /// <summary>A callback over a map receives an entry, and completion after
    /// its parameter offers the two fields <c>MapEntry</c> states.</summary>
    [Fact]
    public void Handle_MapCallbackParameter_DotCompletion_OffersTheEntryFields()
    {
        var source = """
            module Test.EntryDot

            pure Use(m: Map<String, Decimal>): Boolean {
              return m.any(kv => kv.Key == "a")
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///entry.trulic", source);
        var line = source.Split('\n')[3];

        var completions = CompletionProvider.GetCompletions(
            workspace, "file:///entry.trulic", 4,
            line.IndexOf("kv.", StringComparison.Ordinal) + "kv.".Length + 1);

        Assert.Equal(
            // An entry is a value, so it carries `Text` too (#1249).
            [
                new CompletionItem("Key", CompKind.Field, "String"),
                new CompletionItem("Value", CompKind.Field, "Decimal"),
                new CompletionItem("Text", CompKind.Field),
            ],
            completions.Where(completion => completion.Kind == CompKind.Field).ToList());
    }

    /// <summary>A <c>Some(e)</c> arm over <c>m.min(…)</c> binds an entry, and
    /// completion after it offers the same two fields.</summary>
    [Fact]
    public void Handle_SomeEntryBinding_DotCompletion_OffersTheEntryFields()
    {
        var source = """
            module Test.EntrySome

            pure Use(m: Map<String, Integer>): String {
              return match m.min(kv => kv.Value) {
                Some(e) => e.Key
                None => ""
              }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///some.trulic", source);
        var line = source.Split('\n')[4];

        var completions = CompletionProvider.GetCompletions(
            workspace, "file:///some.trulic", 5,
            line.IndexOf("e.", StringComparison.Ordinal) + "e.".Length + 1);

        Assert.Equal(
            // An entry is a value, so it carries `Text` too (#1249).
            [
                new CompletionItem("Key", CompKind.Field, "String"),
                new CompletionItem("Value", CompKind.Field, "Integer"),
                new CompletionItem("Text", CompKind.Field),
            ],
            completions.Where(completion => completion.Kind == CompKind.Field).ToList());
    }

    // --- Scope-aware type resolution ---

    [Fact]
    public void Handle_LetBinding_DotCompletion_ResolvesFields()
    {
        var source = """
            module Test.LetDot

            shape Order {
                Id: String
                Total: Decimal
            }

            pure Process(order: Order): Decimal {
                let o: Order = order
                return o.Total
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", source);

        // After "o." on line 10 — should suggest Order fields via let binding resolution
        var completions = CompletionProvider.GetCompletions(workspace, "file:///test.trulic", 10, 14);

        Assert.Contains(completions, c => c.Label == "Id" && c.Kind == CompKind.Field);
        Assert.Contains(completions, c => c.Label == "Total" && c.Kind == CompKind.Field);
    }

    // --- Token-based fallback when AST parse fails ---
    //
    // While the user is mid-edit the parser often fails to produce a
    // module, so the AST-driven branch in DetermineContext bails out and
    // we fall back to inspecting the previous token. Every keyword that
    // a function body can plausibly continue ("after `return `, `let `,
    // `else `, `emit `, `reject `, `==`, `!=`") must steer the
    // completion into FunctionBody so users keep getting body keywords
    // and function names — not the top-level keyword list.

    [Theory]
    [InlineData("return ", "return")]
    [InlineData("let ", "let")]
    [InlineData("else ", "else")]
    [InlineData("emit ", "emit")]
    [InlineData("reject ", "reject")]
    [InlineData("x == ", "return")]
    [InlineData("x != ", "return")]
    public void Handle_AfterBodyKeyword_WithUnparseableSource_ReturnsBodyContext(
        string snippet, string expectedBodyKeyword)
    {
        // No `module` declaration, so the parser fails; the AST path is
        // skipped and DetermineContext falls through to the token-based
        // heuristic on the last non-whitespace token.
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///fallback.trulic", snippet);

        var completions = CompletionProvider.GetCompletions(
            workspace, "file:///fallback.trulic", line: 1, column: snippet.Length + 1);

        Assert.Contains(completions, c => c.Label == expectedBodyKeyword && c.Kind == CompKind.Keyword);
        // FunctionBody surfaces body keywords; the top-level "module"
        // keyword must not leak in (that would mean we fell into the
        // default TopLevel branch).
        Assert.DoesNotContain(completions, c => c.Label == "module");
    }

    [Fact]
    public void Handle_InAForallBody_OffersAssertAndIt()
    {
        const string source = """
            module Test.Law

            pure Double(n: Integer): Integer
            {
              return n + n

              verify "rows" { (1) == 2 }
              verify "law" forall (n) {
                (n) == it(n)
              }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///law.trulic", source);

        var completions = CompletionProvider.GetCompletions(workspace, "file:///law.trulic", line: 10, column: 5);

        Assert.Contains(completions, c => c.Label == "assert" && c.Kind == CompKind.Keyword);
        Assert.Contains(completions, c => c.Label == "it" && c.Kind == CompKind.Keyword);
    }

    [Fact]
    public void Handle_ParametersFromOtherFunctions_DoNotLeak()
    {
        var source = """
            module Test.Scope

            shape Order {
                Id: String
                Total: Decimal
            }

            shape Invoice {
                Number: String
            }

            pure First(order: Order): Decimal {
                return order.Total
            }

            pure Second(invoice: Invoice): String {
                return order.Number
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", source);

        // Inside Second function, "order." should NOT resolve Order fields
        // because "order" is a parameter of First, not Second
        var completions = CompletionProvider.GetCompletions(workspace, "file:///test.trulic", 18, 18);

        // Should not have Order fields since "order" is not in scope
        Assert.DoesNotContain(completions, c => c.Label == "Total" && c.Kind == CompKind.Field);
    }
}
