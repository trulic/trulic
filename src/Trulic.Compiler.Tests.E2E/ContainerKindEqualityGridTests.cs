using System.Globalization;
using System.Reflection;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Two containers of different kinds have no equality (§3.3.1, #1440): the
/// host's equality helper takes one type, and a <c>List</c> converts to no
/// <c>Option</c>. The grid crosses the kind of each operand's focal container,
/// the operator, an alias around one focal container, and the container the
/// focal pair sits in. A pair of one kind with no alias compiles and runs; an
/// alias beside its own base is <c>TRULIC2094</c>; every pair of two kinds is
/// one <c>TRULIC2116</c> at the comparison. The axes are hand-kept, and
/// <see cref="EveryAxis_IsCrossedInFull"/> pins each size. The grid is
/// analysis-only for its refused cells, so it is not sampled.
/// </summary>
public sealed class ContainerKindEqualityGridTests
{
    /// <summary>Each kind over an element <c>{0}</c>.</summary>
    private static readonly Dictionary<string, string> Kinds = new(StringComparer.Ordinal)
    {
        ["List"] = "List<{0}>",
        ["Option"] = "Option<{0}>",
        ["Map"] = "Map<String, {0}>",
        ["Result"] = "Result<{0}, String>",
    };

    private static readonly string[] Operators = ["==", "!="];

    /// <summary>The stored types that hold a shape or its trait <c>{0}</c>
    /// in the shape/trait cells (#1583), each with a builder a row writes, or
    /// null where a pure function builds none. <c>{1}</c> is a companion arm
    /// that compares in the shape's direction: <c>Card</c> beside the shape,
    /// its union <c>Choice</c> beside the trait.</summary>
    private static readonly Dictionary<string, (string Type, string? Builder)> TraitHolders = new(StringComparer.Ordinal)
    {
        ["List"] = ("List<{0}>", "[{0}]"),
        ["Map"] = ("Map<String, {0}>", "Map {{ \"a\": {0} }}"),
        ["Option"] = ("Option<{0}>", "Some({0})"),
        ["Result-success"] = ("Result<{0}, String>", null),
        ["Result-error"] = ("Result<String, {0}>", null),
        ["Option-of-Result"] = ("Option<Result<{0}, String>>", "None"),
        ["Result-of-List"] = ("Result<List<{0}>, String>", null),
        ["Result-union-success"] = ("Result<{1}, {0}>", null),
        ["Result-union-error"] = ("Result<{0}, {1}>", null),
        ["List-of-Result-union-success"] = ("List<Result<{1}, {0}>>", "[]"),
    };

    public static IEnumerable<object[]> TraitContainerCells() =>
        from holder in TraitHolders.Keys
        from op in Operators
        from left in new[] { "Bill", "Totalled" }
        from right in new[] { "Bill", "Totalled" }
        select new object[] { holder, op, left, right };

    [Theory]
    [MemberData(nameof(TraitContainerCells))]
    public void StoredShapeAndTraitContainersHaveNoEquality(string holder, string op, string left, string right)
    {
        var (type, builder) = TraitHolders[holder];
        var leftType = string.Format(type, left, left == "Bill" ? "Card" : "Choice");
        var rightType = string.Format(type, right, right == "Bill" ? "Card" : "Choice");
        var declarations = """
            module Aj.App
            trait Totalled { Total: Integer }
            shape Bill : Totalled { Total: Integer }
            shape Card { Number: Integer }
            union Choice(Card, String)
            """;

        if (left == right)
        {
            // `One` gives the module a manifest where `Eq` takes no row.
            var value = builder is null ? null : string.Format(builder, "Bill { Total: 1 }");
            var row = value is null ? "" : $"\n  verify \"same\" {{ ({value}, {value}) == {(op == "==" ? "true" : "false")} }}";
            var runs = declarations + $$"""

                pure One(): Integer
                  verify "one" { () == 1 }
                { return 1; }
                pure Eq(a: {{leftType}}, b: {{rightType}}): Boolean{{row}}
                { return a {{op}} b; }
                """;
            var arms = type.Contains("{1}", StringComparison.Ordinal) ? 1 : 2;
            Assert.Equal(value is null ? ["one: Pass"] : ["one: Pass", "same: Pass"],
                ListSlotElementGridTests.RunRows([runs], withActual: true,
                        host: type.Contains("Result", StringComparison.Ordinal) ? assembly => AssertResultArmsCompare(assembly, op, arms) : null)
                    .Order(StringComparer.Ordinal));
            return;
        }

        var (a, b) = left == "Totalled" ? ("@a", "b") : ("a", "@b");
        var (at, _, source) = StoredContainerScalarGridTests.Unmark(declarations + $$"""

            private pure Eq(a: {{leftType}}, b: {{rightType}}): Boolean { return {{a}} {{op}} {{b}}; }
            """);
        var error = Assert.Single(Errors(source));
        Assert.Equal(DiagnosticCodes.DeclaredTypeMismatch, error.Code);
        Assert.Equal(at, (error.Location.Line, error.Location.Column));
        Assert.Equal($"`{leftType} {op} {rightType}` is not an equality this language defines: "
            + "a stored container of a shape and one of its trait have different element types. "
            + "Compare two values of one type.", error.Message);
    }

    /// <summary>
    /// A pure function builds no <c>Result</c>, so no row reaches a same-type
    /// <c>Eq</c> over one: the host calls it with a <c>Bill</c> in one arm at
    /// a time, beside an equal value and beside a different one. An arm that
    /// holds the companion <c>{1}</c> is left out.
    /// </summary>
    private static void AssertResultArmsCompare(Assembly assembly, string op, int arms)
    {
        var bill = assembly.GetTypes().Single(t => t.Name == "Bill");
        var operand = assembly.GetTypes().Single(t => t.Name.EndsWith("Functions", StringComparison.Ordinal))
            .GetMethod("Eq", BindingFlags.Public | BindingFlags.Static)!.GetParameters()[0].ParameterType;
        var compared = 0;
        foreach (var error in new[] { false, true })
        {
            if (HostValue(operand, 1, error, bill) is not { } one)
                continue;
            Assert.Equal(op == "==", AliasLandingE2ETests.CallIn(assembly, "Eq", one, HostValue(operand, 1, error, bill)!));
            Assert.Equal(op != "==", AliasLandingE2ETests.CallIn(assembly, "Eq", one, HostValue(operand, 2, error, bill)!));
            compared++;
        }
        Assert.Equal(arms, compared);
    }

    /// <summary>A host value of <paramref name="type"/> holding
    /// <paramref name="n"/> as a text or a <c>Bill</c> total, in the error arm
    /// of each <c>Result</c> when <paramref name="error"/> is set and in its
    /// success arm otherwise; null where a layer is none of these.</summary>
    private static object? HostValue(Type type, int n, bool error, Type bill)
    {
        if (type == typeof(string))
            return n.ToString(CultureInfo.InvariantCulture);
        if (type.IsAssignableFrom(bill))
            return Activator.CreateInstance(bill, (long)n);
        if (!type.IsGenericType)
            return null;
        var arguments = type.GetGenericArguments();
        var definition = type.GetGenericTypeDefinition();
        var (holder, method, held) =
            definition == typeof(global::Trulic.Runtime.Result<,>)
                ? (typeof(global::Trulic.Runtime.Result), error ? "Error" : "Ok", arguments[error ? 1 : 0])
            : definition == typeof(global::Trulic.Runtime.Option<>)
                ? (typeof(global::Trulic.Runtime.Option), "Some", arguments[0])
            : definition == typeof(global::Trulic.Runtime.TrulicList<>)
                ? (typeof(global::Trulic.Runtime.TrulicList), "Of", arguments[0])
            : (null, "", typeof(void));
        if (holder is null || HostValue(held, n, error, bill) is not { } inner)
            return null;
        object argument = inner;
        if (method == "Of")
        {
            var items = Array.CreateInstance(held, 1);
            items.SetValue(inner, 0);
            argument = items;
        }
        return holder.GetMethod(method)!.MakeGenericMethod(arguments).Invoke(null, [argument]);
    }

    /// <summary>Where <c>type Focal</c> stands: nowhere, or around the left or
    /// the right focal container.</summary>
    private static readonly string[] Aliases = ["none", "left", "right"];

    /// <summary>The container each focal container sits in, and the part a
    /// refusal names for it.</summary>
    private static readonly (string Name, string Type, string? Part)[] Nestings =
    [
        ("top", "{0}", null),
        ("list", "List<{0}>", "element"),
        ("option", "Option<{0}>", "payload"),
        ("map-value", "Map<String, {0}>", "value"),
        ("result-success", "Result<{0}, String>", "success"),
        ("result-error", "Result<String, {0}>", "error"),
    ];

    public static IEnumerable<object[]> Cells() =>
        from left in Kinds.Keys
        from right in Kinds.Keys
        from op in Operators
        from alias in Aliases
        from nesting in Nestings
        select new object[] { left, right, op, alias, nesting.Name };

    [Fact]
    public void EveryAxis_IsCrossedInFull()
    {
        var traitCells = TraitContainerCells().ToArray();
        Assert.Equal(80, traitCells.Select(cell => string.Join("|", cell)).Distinct().Count());
        Assert.Equal(40, traitCells.Count(cell => Equals(cell[2], cell[3])));
        var cells = Cells().ToArray();
        Assert.Equal(576, cells.Length);
        Assert.Equal(48, cells.Count(cell => Outcome(cell) == "runs"));
        Assert.Equal(96, cells.Count(cell => Outcome(cell) == "alias-base"));
        Assert.Equal(432, cells.Count(cell => Outcome(cell) == "kinds"));
        Assert.Equal(cells.Length, cells.Select(cell => string.Join("|", cell)).Distinct(StringComparer.Ordinal).Count());

        static string Outcome(object[] cell) =>
            (string)cell[0] != (string)cell[1] ? "kinds" : (string)cell[3] == "none" ? "runs" : "alias-base";
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void TwoKinds_HaveNoEquality(string left, string right, string op, string alias, string nestingName)
    {
        var nesting = Nestings.Single(n => n.Name == nestingName);
        var leftFocal = string.Format(Kinds[left], "Integer");
        var rightFocal = string.Format(Kinds[right], "Integer");
        var leftType = string.Format(nesting.Type, alias == "left" ? "Focal" : leftFocal);
        var rightType = string.Format(nesting.Type, alias == "right" ? "Focal" : rightFocal);
        var focalAlias = alias switch
        {
            "left" => $"type Focal: {leftFocal}\n",
            "right" => $"type Focal: {rightFocal}\n",
            _ => "",
        };

        if (left == right && alias == "none")
        {
            var (a, b) = (RowValue(leftType), RowValue(rightType));
            var row = a is null || b is null ? "" : $"\n  verify \"v\" {{ ({a}, {b}) == {(op == "==" ? "true" : "false")} }}";
            // `One` gives the module a manifest where `Eq` takes no row.
            var runs = "module Probe.Kinds\npure One(): Integer\n  verify \"one\" { () == 1 }\n{ return 1; }\n"
                + $"pure Eq(x: {leftType}, y: {rightType}): Boolean{row}\n{{ return x {op} y; }}\n";
            Assert.Equal(row.Length == 0 ? ["one: Pass"] : ["one: Pass", "v: Pass"],
                ListSlotElementGridTests.RunRows([runs], withActual: true).Order(StringComparer.Ordinal));
            return;
        }

        var source = $"module Probe.Kinds\n{focalAlias}private pure Eq(x: {leftType}, y: {rightType}): Boolean {{ return x {op} y; }}\n";
        var error = Assert.Single(Errors(source));
        var at = source.IndexOf($"x {op} y", StringComparison.Ordinal);
        Assert.Equal(source[..at].Count(c => c == '\n') + 1, error.Location.Line);
        Assert.Equal(at - source.LastIndexOf('\n', at), error.Location.Column);

        if (left == right)
        {
            var aliased = alias == "left" ? leftFocal : rightFocal;
            var inside = nesting.Part is null ? "" : " inside its operands";
            Assert.Equal(DiagnosticCodes.AliasBaseComparison, error.Code);
            Assert.Equal($"operator `{op}` compares `Focal` with its base type `{aliased}`{inside} — "
                + $"the base {(nesting.Part is null ? "operand" : "value")} has not passed `Focal`'s validation, "
                + "so the comparison crosses the alias's nominal boundary", error.Message);
            return;
        }

        Assert.Equal(DiagnosticCodes.MismatchedScalarEquality, error.Code);
        var lead = $"`{leftType} {op} {rightType}` is not an equality this language defines. ";
        Assert.Equal(nesting.Part is { } part
            ? lead + $"Its {part} types `{leftFocal}` and `{rightFocal}` do not have one equality. "
                + $"Bring both {part} values to one type first, then compare."
            : lead + $"`{left}` and `{right}` are different containers, and neither converts to the other. "
                + "Compare two values of one type.",
            error.Message);
    }

    /// <summary>Each kind a constant can build, as a builder over an element
    /// <c>{0}</c>: a pure function builds no <c>Result</c>.</summary>
    private static readonly Dictionary<string, string> Builders = new(StringComparer.Ordinal)
    {
        ["List"] = "[{0}]",
        ["Option"] = "Some({0})",
        ["Map"] = "Map {{ \"a\": {0} }}",
    };

    /// <summary>The container a constant's focal builder sits in, as a type
    /// and a builder.</summary>
    private static readonly (string Name, string Type, string Builder, string? Part)[] ConstantNestings =
    [
        ("top", "{0}", "{0}", null),
        ("list", "List<{0}>", "[{0}]", "element"),
        ("option", "Option<{0}>", "Some({0})", "payload"),
        ("map-value", "Map<String, {0}>", "Map {{ \"a\": {0} }}", "value"),
    ];

    public static IEnumerable<object[]> ConstantCells() =>
        from variable in Kinds.Keys
        from constant in Builders.Keys
        from op in Operators
        from constantFirst in new[] { false, true }
        from nesting in ConstantNestings
        select new object[] { variable, constant, op, constantFirst, nesting.Name };

    [Fact]
    public void EveryConstantAxis_IsCrossedInFull()
    {
        var cells = ConstantCells().ToArray();
        Assert.Equal(192, cells.Length);
        Assert.Equal(48, cells.Count(cell => (string)cell[0] == (string)cell[1]));
        Assert.Equal(cells.Length, cells.Select(cell => string.Join("|", cell)).Distinct(StringComparer.Ordinal).Count());
    }

    /// <summary>A constant takes the other operand's element type, but no
    /// container converts to one of another kind, so a constant builder of
    /// another kind is <c>TRULIC2116</c> in a body, in either order.</summary>
    [Theory]
    [MemberData(nameof(ConstantCells))]
    public void AConstantOfAnotherKind_HasNoEquality(string variable, string constant, string op, bool constantFirst, string nestingName)
    {
        var nesting = ConstantNestings.Single(n => n.Name == nestingName);
        var variableFocal = string.Format(Kinds[variable], "Integer");
        var constantFocal = string.Format(Kinds[constant], "Integer");
        var variableType = string.Format(nesting.Type, variableFocal);
        var constantType = string.Format(nesting.Type, constantFocal);
        var value = string.Format(nesting.Builder, string.Format(Builders[constant], "1"));
        var comparison = constantFirst ? $"{value} {op} x" : $"x {op} {value}";

        if (variable == constant)
        {
            var row = RowValue(variableType) is { } a ? $"\n  verify \"v\" {{ ({a}) == {(op == "==" ? "false" : "true")} }}" : "";
            var runs = "module Probe.Kinds\npure One(): Integer\n  verify \"one\" { () == 1 }\n{ return 1; }\n"
                + $"pure Eq(x: {variableType}): Boolean{row}\n{{ return {comparison}; }}\n";
            Assert.Equal(row.Length == 0 ? ["one: Pass"] : ["one: Pass", "v: Pass"],
                ListSlotElementGridTests.RunRows([runs], withActual: true).Order(StringComparer.Ordinal));
            return;
        }

        var source = $"module Probe.Kinds\nprivate pure Eq(x: {variableType}): Boolean {{ return {comparison}; }}\n";
        var error = Assert.Single(Errors(source));
        var at = source.IndexOf(comparison, StringComparison.Ordinal);
        Assert.Equal(2, error.Location.Line);
        Assert.Equal(at - source.LastIndexOf('\n', at), error.Location.Column);
        Assert.Equal(DiagnosticCodes.MismatchedScalarEquality, error.Code);
        var (leftType, rightType) = constantFirst ? (constantType, variableType) : (variableType, constantType);
        var (leftFocal, rightFocal) = constantFirst ? (constantFocal, variableFocal) : (variableFocal, constantFocal);
        var (leftKind, rightKind) = constantFirst ? (constant, variable) : (variable, constant);
        var lead = $"`{leftType} {op} {rightType}` is not an equality this language defines. ";
        Assert.Equal(nesting.Part is { } part
            ? lead + $"Its {part} types `{leftFocal}` and `{rightFocal}` do not have one equality. "
                + $"Bring both {part} values to one type first, then compare."
            : lead + $"`{leftKind}` and `{rightKind}` are different containers, and neither converts to the other. "
                + "Compare two values of one type.",
            error.Message);
    }

    /// <summary>A value a row can write for a type, or null where no value of
    /// it can be written: a pure function builds no <c>Result</c>.</summary>
    private static string? RowValue(string type) =>
        type.StartsWith("List<", StringComparison.Ordinal) ? "[]"
        : type.StartsWith("Option<", StringComparison.Ordinal) ? "None"
        : type.StartsWith("Map<", StringComparison.Ordinal) ? type + " {}"
        : null;

    /// <summary>
    /// The arms of a <c>Result</c> meet as two operands do (#1455): a pair of
    /// arms with no equality is <c>TRULIC2116</c>, in either arm, at the top
    /// or inside another container, and the alias rules keep their pairs.
    /// </summary>
    [Theory]
    [InlineData("List<Result<Integer, String>>", "List<Result<String, String>>", "TRULIC2116",
        "Its element equality `Integer == String` is not defined. Bring both element values to one type first, then compare.")]
    [InlineData("List<Result<Integer, String>>", "List<Result<Integer, Boolean>>", "TRULIC2116",
        "Its element equality `String == Boolean` is not defined. Bring both element values to one type first, then compare.")]
    [InlineData("Result<Integer, String>", "Result<String, String>", "TRULIC2116",
        "Its success equality `Integer == String` is not defined. Bring both success values to one type first, then compare.")]
    [InlineData("Result<Integer, String>", "Result<Integer, Boolean>", "TRULIC2116",
        "Its error equality `String == Boolean` is not defined. Bring both error values to one type first, then compare.")]
    [InlineData("Map<String, Result<Integer, String>>", "Map<String, Result<String, String>>", "TRULIC2116",
        "Its value equality `Integer == String` is not defined. Bring both value values to one type first, then compare.")]
    [InlineData("List<Result<Integer, Pile>>", "List<Result<String, Pile>>", "TRULIC2116",
        "Its element equality `Integer == String` is not defined. Bring both element values to one type first, then compare.")]
    [InlineData("List<Result<A, String>>", "List<Result<B, String>>", "TRULIC2093",
        "operator `==` mixes distinct constrained aliases `A` and `B` inside its operands — sibling aliases are nominally "
        + "distinct even when they share a base type, so comparing them defeats the distinction the aliases exist to create")]
    [InlineData("List<Result<A, String>>", "List<Result<Integer, String>>", "TRULIC2094",
        "operator `==` compares `A` with its base type `Integer` inside its operands — the base value has not passed "
        + "`A`'s validation, so the comparison crosses the alias's nominal boundary")]
    public void ResultArms_MeetAsTwoOperandsDo(string left, string right, string code, string detail)
    {
        var source = "module Probe.Arms\ntype A: Integer\ntype B: Integer\nshape Account { N: Integer }\n"
            + "type Pile: List<Result<Account, Pile>>\n"
            + $"private pure Eq(x: {left}, y: {right}): Boolean {{ return x == y; }}\n";
        var error = Assert.Single(Errors(source));
        Assert.Equal(code, error.Code);
        Assert.Equal(code == DiagnosticCodes.MismatchedScalarEquality
            ? $"`{left} == {right}` is not an equality this language defines. {detail}"
            : detail, error.Message);
        Assert.Equal(6, error.Location.Line);
    }

    [Fact]
    public void ResultArmsOfOneType_CompareAndRun()
    {
        var source = "module Probe.Arms\n"
            + "pure Eq(x: List<Result<Integer, String>>, y: List<Result<Integer, String>>): Boolean\n"
            + "  verify \"v\" { ([], []) == true }\n{ return x == y; }\n";
        Assert.Equal(["v: Pass"], ListSlotElementGridTests.RunRows([source], withActual: true));
    }

    /// <summary>
    /// A recursive alias at a slot ends the scalar walk instead of overflowing
    /// the stack: <c>Pile</c> unrolls into itself without end.
    /// </summary>
    [Theory]
    [InlineData("type Pile: List<Result<Integer, Pile>>", "List<Result<Count, Pile>>", "Pile")]
    [InlineData("type Pile: List<Result<Integer, Pile>>\ntype Heap: List<Result<Integer, Heap>>", "Pile", "Heap")]
    public void ARecursiveAliasAtASlot_EndsTheScalarWalk(string aliases, string value, string slot)
    {
        var source = $"module Probe.Arms\ntype Count: Integer\n{aliases}\n"
            + $"private pure F(x: {value}): {slot} {{ return x; }}\n";
        _ = Errors(source);
    }

    private static Diagnostic[] Errors(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
}
