using System.Reflection;
using System.Runtime.ExceptionServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using Trulic.Runtime.Internal.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Parses Trulic source, emits C#, compiles it to an in-memory assembly,
/// loads it, and invokes the generated methods. This is a stronger guarantee
/// than <see cref="CodeGenCompilationTests"/>: it proves the generated code
/// not only compiles but produces the expected runtime results.
/// </summary>
public class CodeGenExecutionTests
{
    public static IEnumerable<object[]> NumericExpectedValueCells =>
        from actual in Analysis.SymbolTable.BuiltInTypeNames.Order(StringComparer.Ordinal)
        where Analysis.ConversionLatticePolicy.ConversionLatticePolicyFunctions.RankOf(actual) > 0
        from expected in Analysis.SymbolTable.BuiltInTypeNames.Order(StringComparer.Ordinal)
        where Analysis.ConversionLatticePolicy.ConversionLatticePolicyFunctions.RankOf(expected) > 0
        from carrier in new[] { "Scalar", "List", "Option", "Map" }
        from qualified in new[] { false, true }
        select new object[] { actual, expected, carrier, qualified };

    [Theory]
    [MemberData(nameof(NumericExpectedValueCells))]
    public void VerifyNumericRepresentations_CompareAtTheirExactJoin(
        string actual, string expected, string carrier, bool qualified)
    {
        string Type(string numeric) => carrier switch
        {
            "Scalar" => numeric,
            "List" => $"List<{numeric}>",
            "Option" => $"Option<{numeric}>",
            "Map" => $"Map<String, {numeric}>",
            _ => throw new InvalidOperationException(carrier),
        };
        string Value(string numeric, string value)
        {
            return carrier switch
            {
                "Scalar" => value,
                "List" => $"[{value}]",
                "Option" => $"Some({value})",
                "Map" => $"Map<String, {numeric}> {{ \"k\": {value} }}",
                _ => throw new InvalidOperationException(carrier),
            };
        }
        string Zero(string numeric) => Value(numeric, numeric == "Integer" ? "0" : "0.0");
        (string Name, string Value, Rational Exact)[] exceptional = expected == "Rational" ?
        [
            ("Fraction", "(1.0 / 1000003.0)", new Rational(1, 1000003)),
            ("Tiny", "(0.0000000000000000000000000001 * 0.0000000000000000000000000001)",
                new Rational(System.Numerics.BigInteger.One, System.Numerics.BigInteger.Pow(10, 56))),
            ("Huge", "(79228162514264337593543950335.0 + 1)",
                new Rational(System.Numerics.BigInteger.One << 96, System.Numerics.BigInteger.One)),
        ] : [];
        var exceptionalHelpers = string.Join("\n", exceptional.Select(item => $$"""
            pure {{item.Name}}(): {{Type(expected)}}
            {
              return {{Value(expected, item.Value)}}

              verify "{{item.Name}}Source" { () == {{Value(expected, item.Value)}} }
            }
            """));
        var helper = $$"""
            pure Expected(): {{Type(expected)}}
            {
              return {{Zero(expected)}}

              verify "source" { () == {{Zero(expected)}} }
            }
            {{exceptionalHelpers}}
            """;
        var subject = $$"""
            module Test.NumericExpected
            {{(qualified ? "import Test.NumericSource as Lib" : "")}}
            pure Subject(): {{Type(actual)}}
            {
              return {{Zero(actual)}}

              verify "same" { () == {{(qualified ? "Lib." : "")}}Expected() }
              verify "different" { () != {{(qualified ? "Lib." : "")}}Expected() }
              {{string.Join("\n", exceptional.Select(item =>
                  "verify \"" + item.Name + "Same\" { () == " + (qualified ? "Lib." : "") + item.Name + "() }\n"
                  + "verify \"" + item.Name + "Different\" { () != " + (qualified ? "Lib." : "") + item.Name + "() }"))}}
            }
            {{(qualified ? "" : helper)}}
            """;
        var assembly = qualified
            ? CompileModulesToAssembly(subject, "module Test.NumericSource\n" + helper)
            : CompileModulesToAssembly(subject);
        var entries = EmittedManifest.EntriesIn(assembly);
        var results = Trulic.Verification.VerificationExecutor.Run(entries);
        var wanted = new List<(string Block, Trulic.Verification.VerificationState State)>
        {
            ("different", Trulic.Verification.VerificationState.Failed),
            ("same", Trulic.Verification.VerificationState.Verified),
            ("source", Trulic.Verification.VerificationState.Verified),
        };
        foreach (var item in exceptional)
        {
            wanted.AddRange(
            [
                (item.Name + "Same", Trulic.Verification.VerificationState.Failed),
                (item.Name + "Different", Trulic.Verification.VerificationState.Verified),
                (item.Name + "Source", Trulic.Verification.VerificationState.Verified),
            ]);
            var result = GetFunction(assembly, qualified ? "Test.NumericSource" : "Test.NumericExpected", item.Name)
                .Invoke(null, null);
            var exact = carrier switch
            {
                "Scalar" => Assert.IsType<Rational>(result),
                "List" => Assert.Single(Assert.IsType<TrulicList<Rational>>(result)),
                "Option" => Assert.IsType<Option<Rational>>(result).Value,
                "Map" => Assert.Single(Assert.IsType<TrulicMap<string, Rational>>(result)).Value,
                _ => throw new InvalidOperationException(carrier),
            };
            Assert.Equal(item.Exact, exact);
        }
        Assert.Equal(wanted.Count, entries.Count);
        Assert.Equal(wanted.Count, results.Count);
        Assert.Equal(wanted.OrderBy(row => row.Block, StringComparer.Ordinal),
            entries.Select((entry, index) => (entry.Block, results[index].State)).OrderBy(row => row.Block, StringComparer.Ordinal));
        Assert.Equal(72, NumericExpectedValueCells.Count());
    }

    public static IEnumerable<object[]> NumericExpectationRootCells =>
        from actual in Analysis.SymbolTable.BuiltInTypeNames.Order(StringComparer.Ordinal)
        where Analysis.ConversionLatticePolicy.ConversionLatticePolicyFunctions.RankOf(actual) > 0
        from expected in Analysis.SymbolTable.BuiltInTypeNames.Order(StringComparer.Ordinal)
        where Analysis.ConversionLatticePolicy.ConversionLatticePolicyFunctions.RankOf(expected) > 0
        from root in new[] { "AliasFunction", "AliasRow", "EmitsResult", "PatternField", "PayloadField" }
        select new object[] { actual, expected, root };

    [Theory]
    [MemberData(nameof(NumericExpectationRootCells))]
    public void NumericExpectationRoots_PreserveTheComparedValues(string actual, string expected, string root)
    {
        var helper = $$"""
            pure Expected(n: Integer): {{expected}}
            {
              return n == 0 ? 0 : 1

              verify "source" { (0) == 0 }
            }
            """;
        var declaration = root switch
        {
            "AliasFunction" => $$"""
                type Number: {{actual}}
                pure Subject(): Number
                {
                  return 0

                  verify "same" { () == Expected(0) }
                  verify "different" { () == Expected(1) }
                }
                """,
            "AliasRow" => $$"""
                type Number: {{actual}}
                  verify "same" { (0) == Expected(0) }
                  verify "different" { (0) == Expected(1) }
                """,
            "EmitsResult" => $$"""
                union Event { Done }
                pure Subject(): {{actual}}
                {
                  emit Event.Done; return 0

                  verify "same" { () == Expected(0) emits [ Event.Done ] }
                  verify "different" { () == Expected(1) emits [ Event.Done ] }
                }
                """,
            "PatternField" => $$"""
                shape Item { Number: {{actual}} }
                pure Subject(): Item
                {
                  return Item { Number: 0 }

                  verify "same" { () is { Number: Expected(0) } }
                  verify "different" { () is { Number: Expected(1) } }
                }
                """,
            "PayloadField" => $$"""
                error Fault { Bad(Number: {{actual}}) }
                pure Subject(n: Boolean): Integer rejects Fault
                {
                  if (n) { reject Fault.Bad { Number: 0 } } return 0

                  verify "same" { (true) rejects Fault.Bad { Number: Expected(0) } }
                  verify "different" { (true) rejects Fault.Bad { Number: Expected(1) } }
                  verify "success" { (false) == 0 }
                }
                """,
            _ => throw new InvalidOperationException(root),
        };
        var source = "module Test.NumericExpectationRoots\n" + helper + declaration;
        var narrows = Analysis.ConversionLatticePolicy.ConversionLatticePolicyFunctions.RankOf(expected)
            > Analysis.ConversionLatticePolicy.ConversionLatticePolicyFunctions.RankOf(actual);
        if (narrows && root is "AliasRow" or "PatternField" or "PayloadField")
        {
            var diagnostics = Analysis.SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
                .Where(diagnostic => diagnostic.Severity == Diagnostics.DiagnosticSeverity.Error).ToList();
            var codes = root == "AliasRow" ? new[] { "TRULIC2004", "TRULIC2004", "TRULIC2115", "TRULIC2115" }
                : root == "PatternField" && expected == "Decimal" ? new[] { "TRULIC2076", "TRULIC2076" }
                : new[] { "TRULIC2115", "TRULIC2115" };
            Assert.Equal(codes, diagnostics.Select(diagnostic => diagnostic.Code).Order(StringComparer.Ordinal));
            Assert.Equal(2, diagnostics.Count(diagnostic => diagnostic.Message.Contains(
                actual == "Integer" ? ".toIntegerExact()" : ".toDecimalExact()", StringComparison.Ordinal)));
            Assert.Equal(45, NumericExpectationRootCells.Count());
            return;
        }
        var assembly = CompileModulesToAssembly(source);
        var entries = EmittedManifest.EntriesIn(assembly);
        var results = Trulic.Verification.VerificationExecutor.Run(entries);
        var wanted = new List<(string Block, Trulic.Verification.VerificationState State)>
        {
            ("different", Trulic.Verification.VerificationState.Failed),
            ("same", Trulic.Verification.VerificationState.Verified),
            ("source", Trulic.Verification.VerificationState.Verified),
        };
        if (root == "PayloadField") wanted.Add(("success", Trulic.Verification.VerificationState.Verified));
        Assert.Equal(wanted.Count, entries.Count);
        Assert.Equal(wanted.Count, results.Count);
        Assert.Equal(wanted.OrderBy(row => row.Block, StringComparer.Ordinal),
            entries.Select((entry, index) => (entry.Block, results[index].State)).OrderBy(row => row.Block, StringComparer.Ordinal));
        Assert.Equal(45, NumericExpectationRootCells.Count());
    }

    public static IEnumerable<object[]> QuantizationNumericCells =>
        from type in Analysis.SymbolTable.BuiltInTypeNames.Order(StringComparer.Ordinal)
        where Analysis.ConversionLatticePolicy.ConversionLatticePolicyFunctions.RankOf(type) > 0
        from mode in Enum.GetNames<TrulicRounding>()
        select new object[] { type, mode };

    [Theory]
    [MemberData(nameof(QuantizationNumericCells))]
    public void QuantizationOfAnExistingGridPoint_StillSelectsRationalArithmetic(string type, string mode)
    {
        var assembly = CompileModulesToAssembly($$"""
            module Test.GridArithmetic
            pure Add(n: {{type}}): Rational
            {
              let settled = n rounded {{mode}} to 0;
              return settled + 1;

              verify "zero" { (0) == 1.0 }
            }
            pure AddBeforeSettlement(n: {{type}}): Rational
            {
              return (n + 1) rounded {{mode}} to 0;

              verify "zero" { (0) == 1.0 }
            }
            """);
        object input = type switch
        {
            "Integer" => (object)long.MaxValue,
            "Decimal" => (object)decimal.MaxValue,
            "Rational" => Rational.ParseExact("79228162514264337593543950335"),
            _ => throw new InvalidOperationException(type),
        };
        var actual = GetFunction(assembly, "Test.GridArithmetic", "Add").Invoke(null, [input]);
        Assert.Equal(Rational.ParseExact(type == "Integer"
            ? "9223372036854775808" : "79228162514264337593543950336"), Assert.IsType<Rational>(actual));
        var late = GetFunction(assembly, "Test.GridArithmetic", "AddBeforeSettlement");
        if (type == "Integer")
            Assert.IsType<OverflowException>(Assert.Throws<TargetInvocationException>(() => late.Invoke(null, [input])).InnerException);
        else
            Assert.Equal(Rational.ParseExact("79228162514264337593543950336"), Assert.IsType<Rational>(late.Invoke(null, [input])));
        Assert.Equal(21, QuantizationNumericCells.Count());
    }

    public static IEnumerable<object[]> WholeLiteralCaptureCases =>
        (from type in Analysis.SymbolTable.BuiltInTypeNames.Order(StringComparer.Ordinal)
         where Analysis.ConversionLatticePolicy.ConversionLatticePolicyFunctions.RankOf(type) > 1
         from spelling in new[] { "20000000000000000000", "0x1158e460913d00000" }
         from negative in new[] { false, true }
         select new object[] { type, (negative ? "-" : "") + spelling })
        .Append(new object[] { "Integer", "-0x8000000000000000" });

    [Theory]
    [MemberData(nameof(WholeLiteralCaptureCases))]
    public void WholeLiteralCapture_PreservesEachExactSpelling(string type, string literal)
    {
        var assembly = CompileModulesToAssembly($$"""
            module Test.ExactWholeCapture
            pure F(): {{type}}
            {
              return {{literal}}

              verify "capture" { () == {{literal}} }
            }
            """);
        var actual = GetFunction(assembly, "Test.ExactWholeCapture", "F").Invoke(null, null);
        object expected = type == "Integer" ? (object)long.MinValue
            : type == "Decimal" ? (object)(literal.StartsWith('-') ? -20000000000000000000m : 20000000000000000000m)
            : Rational.ParseExact(literal.StartsWith('-') ? "-20000000000000000000" : "20000000000000000000");
        Assert.Equal(expected, actual);
        Assert.Equal(9, WholeLiteralCaptureCases.Count());
    }

    /// <summary>
    /// Covers the source-reachable later-path subcube: List container and
    /// element aliases, Map key and value aliases, and an alias-wrapped record.
    /// Direct container alias depth is crossed separately by
    /// <see cref="CodeGenCompilationTests.IndexedUpdate_ContainerAndAliasDepthMatrix_Compiles"/>.
    /// </summary>
    [Fact]
    public void IndexedUpdates_PreserveAliasContainersKeysValuesAndIntermediateRecords()
    {
        var asm = CompileToAssembly("""
            module Test.IndexedAliasUpdates

            type Key: String
            type Count: Integer
            type DirectMap: Map<Key, Count>
            type ChainedMap: DirectMap
            type Counts: List<Count>

            shape Row { Values: Counts }
            type WrappedRow: Row
            shape Holder {
              Plain: Map<Key, Count>
              Direct: DirectMap
              Chained: ChainedMap
              Rows: List<WrappedRow>
              ByRow: Map<Key, WrappedRow>
            }

            pure Run(): Holder {
              let before = Holder {
                Plain: Map<Key, Count> { "p": 1 },
                Direct: Map<Key, Count> { "d": 1 },
                Chained: Map<Key, Count> { "c": 1 },
                Rows: [Row { Values: [1] }],
                ByRow: Map<Key, WrappedRow> { "r": Row { Values: [1] } }
              }
              let after = before with {
                Plain["p"]: 2,
                Direct["new"]: 3,
                Chained["c"]: 4,
                Rows[0].Values[0]: 5,
                ByRow["r"].Values[0]: 6
              }
              return after
            }

            pure Missing(): Holder {
              let before = Holder {
                Plain: Map<Key, Count> { },
                Direct: Map<Key, Count> { },
                Chained: Map<Key, Count> { },
                Rows: [],
                ByRow: Map<Key, WrappedRow> { }
              }
              return before with { ByRow["missing"].Values[0]: 9 }
            }
            """);

        var result = GetFunction(
            asm, "Test.IndexedAliasUpdates", "Run").Invoke(null, null)!;

        Assert.Equal(
            "Holder { Plain = {\"p\": 2}, Direct = {\"d\": 1, \"new\": 3}, Chained = {\"c\": 4}, Rows = [Row { Values = [5] }], ByRow = {\"r\": Row { Values = [6] }} }",
            result.ToString());

        var missing = Assert.Throws<TargetInvocationException>(() =>
            GetFunction(asm, "Test.IndexedAliasUpdates", "Missing").Invoke(null, null));
        Assert.IsType<InvalidOperationException>(missing.InnerException);
    }

    [Fact]
    public void AliasLiteralPayloadPatterns_RunForDirectAndChainedAliases()
    {
        var asm = CompileToAssembly("""
            module Test.AliasLiteralPayloadPatterns

            type Direct: Integer
            type Base: Integer
            type Chained: Base
            union DirectU { V(N: Direct), W }
            union ChainedU { V(N: Chained), W }

            pure DirectNamed(n: Integer): Integer {
              return match DirectU.V(n) { V { N: 7 } => 1, _ => 0 }
            }

            pure DirectPositional(n: Integer): Integer {
              return match DirectU.V(n) { V(7) => 1, _ => 0 }
            }

            pure ChainedNamed(n: Integer): Integer {
              return match ChainedU.V(n) { V { N: 7 } => 1, _ => 0 }
            }

            pure ChainedPositional(n: Integer): Integer {
              return match ChainedU.V(n) { V(7) => 1, _ => 0 }
            }
            """);

        foreach (var name in new[]
        {
            "DirectNamed", "DirectPositional", "ChainedNamed", "ChainedPositional",
        })
        {
            var function = GetFunction(asm, "Test.AliasLiteralPayloadPatterns", name);
            Assert.Equal(1L, function.Invoke(null, [7L]));
            Assert.Equal(0L, function.Invoke(null, [8L]));
        }
    }

    [Fact]
    public void AliasQualifiedPayloadVariants_ConstructAndExecute()
    {
        var asm = CompileToAssembly("""
            module Test.AliasQualifiedPayloadVariants

            union Status { Draft, Active(Level: Integer) }
            type StatusAlias: Status

            pure Positional(): Integer {
              return match StatusAlias.Active(7) { Active(level) => level, _ => 0 }
            }

            pure Named(): Integer {
              return match StatusAlias.Active { Level: 9 } { Active(level) => level, _ => 0 }
            }
            """);

        Assert.Equal(7L, GetFunction(
            asm, "Test.AliasQualifiedPayloadVariants", "Positional").Invoke(null, null));
        Assert.Equal(9L, GetFunction(
            asm, "Test.AliasQualifiedPayloadVariants", "Named").Invoke(null, null));
    }

    [Fact]
    public void ImportedAliasQualifiedPayloadVariants_UseTheDeclaringUnion()
    {
        var asm = CompileModulesToAssembly(
            """
            module Test.AliasVariantLibrary

            union Status { Draft, Active(Level: Integer) }
            type StatusAlias: Status
            """,
            """
            module Test.AliasVariantConsumer

            import Test.AliasVariantLibrary { Status, StatusAlias }

            pure Positional(): Integer
            {
              return match StatusAlias.Active(11) { Status.Active(level) => level, _ => 0 }

              verify "positional" { () == 11 }
            }

            pure Named(): Integer
            {
              return match StatusAlias.Active { Level: 13 } { Status.Active(level) => level, _ => 0 }

              verify "named" { () == 13 }
            }
            """);

        Assert.Equal(11L, GetFunction(
            asm, "Test.AliasVariantConsumer", "Positional").Invoke(null, null));
        Assert.Equal(13L, GetFunction(
            asm, "Test.AliasVariantConsumer", "Named").Invoke(null, null));
    }

    [Fact]
    public void AliasPayloadBindings_RetainEveryWrapper()
    {
        var asm = CompileToAssembly("""
            module Test.AliasPayloadBindings

            type A1: Integer
            type A2: A1
            type A3: A2
            union U { V(N: A3), W }

            pure Named(u: U): Integer {
              return match u { V { N: x } => x.Value.Value.Value, _ => 0 }
            }

            pure Positional(u: U): Integer {
              return match u { V(x) => x.Value.Value.Value, _ => 0 }
            }

            pure RunNamed(): Integer { return Named(U.V(7)) }
            pure RunPositional(): Integer { return Positional(U.V(9)) }
            """);

        Assert.Equal(7L, GetFunction(asm, "Test.AliasPayloadBindings", "RunNamed").Invoke(null, null));
        Assert.Equal(9L, GetFunction(asm, "Test.AliasPayloadBindings", "RunPositional").Invoke(null, null));
    }

    [Fact]
    public void ListComposition_EmitsNumericWideningAndBothExplicitNominalTargets()
    {
        var asm = CompileToAssembly("""
            module Test.ListComposition
            type Quantity: Integer

            pure ReadSecond(values: List<Rational>): Rational { return match values.get(1) { Some(value) => value, None => 0 } }
            pure Numeric(): Rational { return match [1, 2.5].LastOrNone { Some(value) => value, None => 0.0 } }
            pure NumericReverse(): Rational { return match [2.5, 1].LastOrNone { Some(value) => value, None => 0.0 } }
            pure NumericCall(): Rational { return ReadSecond([1, 2.5]) }
            pure Alias(): Integer {
              let q: Quantity = 2
              let values: List<Quantity> = [1, q]
              return match values.LastOrNone { Some(value) => value.Value, None => 0 }
            }
            pure Base(): Integer {
              let q: Quantity = 2
              let values: List<Integer> = [1, q]
              return match values.get(1) { Some(value) => value, None => 0 }
            }
            """);

        Assert.Equal(Rational.FromDecimal(2.5m), GetFunction(asm, "Test.ListComposition", "Numeric").Invoke(null, null));
        Assert.Equal(new Rational(1, 1), GetFunction(asm, "Test.ListComposition", "NumericReverse").Invoke(null, null));
        Assert.Equal(Rational.FromDecimal(2.5m), GetFunction(asm, "Test.ListComposition", "NumericCall").Invoke(null, null));
        Assert.Equal(2L, GetFunction(asm, "Test.ListComposition", "Alias").Invoke(null, null));
        Assert.Equal(2L, GetFunction(asm, "Test.ListComposition", "Base").Invoke(null, null));
    }

    [Fact]
    public void ExplicitAliasListTarget_RunsItsElementValidation()
    {
        var asm = CompileToAssembly("""
            module Test.ListValidation

            error QuantityError { NotPositive }
            type Positive: Integer
              check value > 0 rejects QuantityError.NotPositive

            pure Valid(): Integer {
              let q: Positive = 2
              let values: List<Positive> = [1, q]
              return match values.get(0) { Some(value) => value.Value, None => 0 }
            }
            pure Invalid(): Integer {
              let q: Positive = 2
              let values: List<Positive> = [0, q]
              return match values.get(0) { Some(value) => value.Value, None => 0 }
            }
            """);

        Assert.Equal(1L, GetFunction(asm, "Test.ListValidation", "Valid").Invoke(null, null));
        var invalid = Assert.Throws<TargetInvocationException>(() =>
            GetFunction(asm, "Test.ListValidation", "Invalid").Invoke(null, null));
        var validation = Assert.IsType<AliasValidationException>(invalid.InnerException);
        Assert.Equal("Test.ListValidation.QuantityError.NotPositive", validation.RejectionKind);
        Assert.Equal("value", validation.Error.Path);
    }

    [Fact]
    public void RefinedAlias_CreateReportsTheFirstFailedCheckAsStructuredData()
    {
        var asm = CompileToAssembly("""
            module Test.AliasBoundary

            error BoundaryError { TooSmall, TooLarge }
            type Bounded: Integer
              check "minimum" value >= 1 rejects BoundaryError.TooSmall because "must be positive"
              check "nonzero" value != 0 rejects BoundaryError.TooLarge because "must not be zero"
            """);

        var alias = asm.GetType("Test.AliasBoundary.Bounded");
        Assert.NotNull(alias);
        // `Create` answers with the declared error (#751); the constructor
        // throws, and the exception carries the same first failed check.
        var create = alias.GetMethod("Create", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(create);
        var result = create.Invoke(null, [0L])!;
        Assert.False((bool)result.GetType().GetProperty("IsOk")!.GetValue(result)!);
        Assert.Equal("TooSmall", result.GetType().GetProperty("Error")!.GetValue(result)!.GetType().Name);
        var invocation = Assert.Throws<TargetInvocationException>(() => Activator.CreateInstance(alias, 0L));
        var failure = Assert.IsType<AliasValidationException>(invocation.InnerException);

        Assert.Equal("Test.AliasBoundary.BoundaryError.TooSmall", failure.RejectionKind);
        Assert.Equal("minimum", failure.CheckLabel);
        Assert.Equal("value", failure.ParamName);
        Assert.Equal(new ValidationError("value", "OutOfRange", "must be positive"), failure.Error);
        Assert.Equal("Value '0' is not a valid Bounded: must be positive (Parameter 'value')", failure.Message);
    }

    [Fact]
    public void OwnedOperatorAndWithResultsComposeThroughIntrinsicsAndUserCall()
    {
        var operatorAsm = CompileToAssembly("""
            module Test.OperatorResults
            type String: Integer

            pure DirectOperator(): Boolean { return ("a" + "b").startsWith("a") }
            """);
        Assert.Equal(true, GetFunction(
            operatorAsm, "Test.OperatorResults", "DirectOperator").Invoke(null, null));

        var withAsm = CompileToAssembly("""
            module Test.WithResults

            shape Box {
              Text: String
              example Sample { Text: "old" }
            }
            pure HasPrefix(value: String, prefix: String): Boolean {
              return value.startsWith(prefix)
            }
            pure CallOperator(): Boolean { return HasPrefix("a" + "b", "a") }
            pure DirectWith(): Boolean {
              return (Box { Text: "old" } with { Text: "new" }).Text.startsWith("n")
            }
            pure CallWith(): Boolean {
              return HasPrefix((Box { Text: "old" } with { Text: "new" }).Text, "n")
            }
            """);

        Assert.Equal(true, GetFunction(
            withAsm, "Test.WithResults", "CallOperator").Invoke(null, null));
        Assert.Equal(true, GetFunction(
            withAsm, "Test.WithResults", "DirectWith").Invoke(null, null));
        Assert.Equal(true, GetFunction(
            withAsm, "Test.WithResults", "CallWith").Invoke(null, null));
    }

    public static IEnumerable<object[]> AliasBranchCells() =>
        from scalar in Trulic.Compiler.Analysis.SymbolTable.BuiltInTypeNames
            .Where(name => name == "String" || Trulic.Compiler.Analysis.Binding.ConversionLattice.IsNumeric(name)).Order(StringComparer.Ordinal)
        from depth in new[] { 0, 1, 2 }
        from branch in new[] { "ternary", "match", "table" }
        from route in new[] { "return", "argument", "field", "intrinsic" }
        select new object[] { scalar, depth, branch, route };

    [Fact]
    public void AliasBranchAxes_CrossTheNumericAndTextPopulation()
    {
        var cells = AliasBranchCells().ToArray();
        Assert.Equal(144, cells.Length);
        Assert.Equal(["Decimal", "Integer", "Rational", "String"], cells.Select(cell => (string)cell[0]).Distinct().ToArray());
        Assert.Equal(48, cells.Count(cell => (int)cell[1] == 0));
        Assert.Equal(48, cells.Count(cell => (int)cell[1] == 1));
        Assert.Equal(48, cells.Count(cell => (int)cell[1] == 2));
    }

    [Theory]
    [MemberData(nameof(AliasBranchCells))]
    public void AnAliasBranch_ConvertsOnceAtEverySlot(string scalar, int depth, string branch, string route)
    {
        var selected = branch switch
        {
            "ternary" => "flag ? left : right",
            "match" => "match flag { true => left, false => right }",
            "table" => "match (flag, flag) { (true, _) => left, (false, _) => right }",
            _ => throw new ArgumentOutOfRangeException(nameof(branch)),
        };
        var (one, two) = scalar switch
        {
            "String" => ("\"a\"", "\"z\""),
            "Integer" => ("1", "2"),
            _ => ("1.5", "2.5"),
        };
        var result = scalar;
        var expectedOne = one;
        var expectedTwo = two;
        var expression = route switch
        {
            "return" => selected,
            "argument" => $"Keep({selected})",
            "field" => $"(Box {{ Value: {selected} }}).Value",
            "intrinsic" when scalar == "String" => $"\"alpha\".startsWith({selected})",
            "intrinsic" => $"({selected}).toDecimalExact()",
            _ => throw new ArgumentOutOfRangeException(nameof(route)),
        };
        if (route == "intrinsic")
        {
            result = scalar == "String" ? "Boolean" : "Decimal";
            if (scalar == "String") (expectedOne, expectedTwo) = ("true", "false");
        }
        var input = depth == 0 ? scalar : "Level" + depth;
        BuiltInHeadE2ETests.AssertEveryRowPasses(3, $$"""
            module Probe.AliasBranch
            type Level1: {{scalar}}
            type Level2: Level1
            shape Box { Value: {{scalar}} }
            pure Keep(value: {{scalar}}): {{scalar}}
            {
              return value

              verify "keeps" { ({{one}}) == {{one}} }
            }
            pure Choose(flag: Boolean, left: {{input}}, right: {{input}}): {{result}}
            {
              return {{expression}}

              verify "first" { (true, {{one}}, {{two}}) == {{expectedOne}} }
              verify "second" { (false, {{one}}, {{two}}) == {{expectedTwo}} }
            }
            """);
    }

    [Theory]
    [InlineData("n == 0 ? Copy(E.Bad(0)) : E.Bad(n)")]
    [InlineData("match n { 0 => Copy(E.Bad(0)), _ => E.Bad(n) }")]
    [InlineData("match (n, n) {\n    (0, _) => Copy(E.Bad(0))\n    (_, _) => E.Bad(n)\n  }")]
    public void AJoinedCheckHeadReturnsTheRejectionItBuilds(string head)
    {
        var asm = CompileToAssembly($$"""
            module Test.JoinedCheckHead
            error E { Bad(N: Integer) }
            type Copy: E
            pure F(n: Integer): Integer
              rejects E
              check n > 0 rejects {{head}}
            { return n }
            """);
        var method = GetFunction(asm, "Test.JoinedCheckHead", "F");
        foreach (var (input, payload) in new[] { (0L, 0L), (-1L, -1L) })
        {
            var result = method.Invoke(null, [input])!;
            Assert.True((bool)PropertyOf(result, "IsError")!);
            var error = PropertyOf(result, "Error")!;
            Assert.Equal("Bad", error.GetType().Name);
            Assert.Equal(payload, PropertyOf(error, "N"));
        }
        var ok = method.Invoke(null, [1L])!;
        Assert.False((bool)PropertyOf(ok, "IsError")!);
        Assert.Equal(1L, PropertyOf(ok, "Value"));
    }

    /// <summary>The module of #1805 with its checks declared: the host sees each rejection in a <c>Result</c>, and a
    /// lambda that handles the rejection keeps a plain return type and runs over a zero divisor.</summary>
    [Fact]
    public void ADeclaredCheckReachesTheHost_DirectlyAndThroughAHandlingLambda()
    {
        const string source = """
            module Review.Declared

            error E { Invalid }

            error MathError { DivideByZero }

            pure Check(n: Integer): Integer
              rejects E
              check n > 0 rejects E.Invalid
            {
              return n

              verify "valid" {
                (1) == 1
                (0) rejects E.Invalid
              }
            }

            pure Caller(n: Integer): Integer
              rejects E
            {
              return Check(n)

              verify "ok" {
                (1) == 1
                (0) rejects E.Invalid
              }
            }

            pure SafeDiv(a: Integer, b: Integer): Rational
              rejects MathError
              check b != 0 rejects MathError.DivideByZero
            {
              return a / b

              verify "divides" {
                (a: 10, b: 2) == 5
                (a: 10, b: 0) rejects MathError.DivideByZero
              }
            }

            pure Scale(xs: List<Integer>): List<Rational>
            {
              return xs.map(x => match SafeDiv(10, x) {
                DivideByZero => 0,
                q => q
              })

              verify "zero falls back" {
                ([2, 5]) == [5, 2]
                ([0, 5]) == [0, 2]
              }
            }
            """;
        BuiltInHeadE2ETests.AssertEveryRowPasses(8, source);

        var asm = CompileToAssembly(source);
        var caller = GetFunction(asm, "Review.Declared", "Caller");
        Assert.Equal(typeof(Trulic.Runtime.Result<,>), caller.ReturnType.GetGenericTypeDefinition());
        var rejected = caller.Invoke(null, [0L])!;
        Assert.True((bool)PropertyOf(rejected, "IsError")!);
        Assert.Equal("Invalid", PropertyOf(rejected, "Error")!.GetType().Name);
        Assert.Equal(3L, PropertyOf(caller.Invoke(null, [3L])!, "Value"));

        var divided = GetFunction(asm, "Review.Declared", "SafeDiv").Invoke(null, [10L, 0L])!;
        Assert.Equal("DivideByZero", PropertyOf(divided, "Error")!.GetType().Name);
        var scale = GetFunction(asm, "Review.Declared", "Scale");
        Assert.False(scale.ReturnType.IsGenericType && scale.ReturnType.GetGenericTypeDefinition() == typeof(Trulic.Runtime.Result<,>));
    }

    private static Assembly CompileToAssembly(string trulicSource, params string[] csharpSources)
        => CompileToAssembly(trulicSource, withManifest: false, csharpSources);

    private static Assembly CompileToAssembly(
        string trulicSource,
        bool withManifest,
        params string[] csharpSources)
    {
        var module = TrulicParser.Parse(trulicSource);
        if (withManifest)
        {
            var analysisErrors = Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([module]).Diagnostics
                .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
                .ToList();
            Assert.True(analysisErrors.Count == 0,
                "The fixture must be analysis-clean:\n"
                + string.Join("\n", analysisErrors.Select(d => $"{d.Code}: {d.Message}")));
        }

        var emitted = CSharpEmitter.Emit(module)
            .Concat(withManifest ? ManifestEmitter.Emit(module) : [])
            .ToList();
        Assert.NotEmpty(emitted);

        var syntaxTrees = emitted
            .Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
            .ToList();
        syntaxTrees.AddRange(
            csharpSources.Select((source, index) =>
                CSharpSyntaxTree.ParseText(source, path: $"Impl{index}.cs")));

        var compilation = RoslynReferences.CreateCompilation(syntaxTrees);

        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted, "Emit failed");

        peStream.Seek(0, SeekOrigin.Begin);
        return Assembly.Load(peStream.ToArray());
    }

    private static MethodInfo GetFunction(Assembly asm, string moduleName, string functionName)
    {
        var className = moduleName.Split('.').Last() + "Functions";
        var fullTypeName = $"{moduleName}.{className}";
        var type = asm.GetType(fullTypeName)
            ?? throw new InvalidOperationException($"Type '{fullTypeName}' not found in emitted assembly");
        return type.GetMethod(functionName, BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException($"Method '{functionName}' not found on '{fullTypeName}'");
    }

    // -----------------------------------------------------------------
    // ADR-0011 (#452): capability params are required host-supplied values —
    // codegen injects no default, and a supplied value flows through verbatim.
    // -----------------------------------------------------------------

    [Fact]
    public void ContextualFunction_CapabilityParam_IsRequiredNonNullable()
    {
        var asm = CompileToAssembly("""
            module Test.Cap
            contextual Stamp(): Instant
              using [Moment]
            {
              return Moment
            }
            """);

        var method = GetFunction(asm, "Test.Cap", "Stamp");
        var momentParam = Assert.Single(method.GetParameters());

        // ADR-0011 (#452): the capability is a required, non-nullable
        // parameter — the host must supply it. No optional default, no
        // Nullable<T> shape, so omission is a C# compile error at the call
        // site instead of a silently injected UtcNow.
        Assert.Equal(typeof(DateTimeOffset), momentParam.ParameterType);
        Assert.False(momentParam.IsOptional,
            "Capability parameters must not be optional — the host owns the default policy.");
        Assert.False(momentParam.HasDefaultValue);
    }

    [Fact]
    public void ContextualFunction_ProvidedMoment_IsUsedVerbatim()
    {
        var asm = CompileToAssembly("""
            module Test.Cap
            contextual Stamp(): Instant
              using [Moment]
            {
              return Moment
            }
            """);

        var method = GetFunction(asm, "Test.Cap", "Stamp");
        var explicitMoment = new DateTimeOffset(2026, 1, 20, 12, 0, 0, TimeSpan.Zero);

        // A supplied value flows through unchanged — the default is only for
        // the omitted case (this is what keeps verification deterministic).
        var result = (DateTimeOffset)method.Invoke(null, new object?[] { explicitMoment })!;

        Assert.Equal(explicitMoment, result);
    }

    // -----------------------------------------------------------------
    // Lambda collection intrinsics — verify runtime behavior, not just
    // that the emitted C# compiles.
    // -----------------------------------------------------------------

    [Fact]
    public void Lambda_InMap_TransformsEachElement()
    {
        var asm = CompileToAssembly("""
            module Test.Lambda
            pure Transform(items: List<Integer>): List<Integer>
            {
              return items.map(x => x + 1)
            }
            """);

        var method = GetFunction(asm, "Test.Lambda", "Transform");
        var input = TrulicList.Of<long>(1, 2, 3);
        var result = (TrulicList<long>)method.Invoke(null, [input])!;

        Assert.Equal(TrulicList.Of<long>(2, 3, 4), result);
    }

    [Fact]
    public void Lambda_InFilter_KeepsMatchingElements()
    {
        var asm = CompileToAssembly("""
            module Test.Lambda
            pure Positives(items: List<Integer>): List<Integer>
            {
              return items.filter(x => x > 0)
            }
            """);

        var method = GetFunction(asm, "Test.Lambda", "Positives");
        var input = TrulicList.Of<long>(-1, 0, 1, 2, -3, 4);
        var result = (TrulicList<long>)method.Invoke(null, [input])!;

        Assert.Equal(TrulicList.Of<long>(1, 2, 4), result);
    }

    [Fact]
    public void Lambda_UnderscoreDiscardParameter_IgnoresInput()
    {
        var asm = CompileToAssembly("""
            module Test.Lambda
            pure Zeros(items: List<Integer>): List<Integer>
            {
              return items.map(_ => 0)
            }
            """);

        var method = GetFunction(asm, "Test.Lambda", "Zeros");
        var input = TrulicList.Of<long>(5, 10, 15);
        var result = (TrulicList<long>)method.Invoke(null, [input])!;

        Assert.Equal(TrulicList.Of<long>(0, 0, 0), result);
    }

    [Fact]
    public void ThrowingExternImpl_ReturnsExternFaultError_InsteadOfThrowing()
    {
        var asm = CompileToAssembly("""
            extern module Test.Ext impl "Ext.impl.cs"

            public extern Sha256(data: Bytes): Bytes
            """, """
            using System;
            using Trulic.Runtime;
            namespace Test.Ext;
            public static partial class ExtFunctions
            {
                private static partial TrulicBytes Sha256__Impl(TrulicBytes data) =>
                    throw new InvalidOperationException("boom");
            }
            """);

        var method = GetFunction(asm, "Test.Ext", "Sha256");
        var result = method.Invoke(null, [Trulic.Runtime.TrulicBytes.Empty])!;

        Assert.True((bool)PropertyOf(result, "IsError")!);
        var error = PropertyOf(result, "Error")!;
        Assert.Equal("Unexpected", error.GetType().Name);
        Assert.Equal("Test.Ext.Sha256", PropertyOf(error, "Extern"));
        Assert.Contains("InvalidOperationException", (string)PropertyOf(error, "ExceptionType")!);
        Assert.Equal("boom", PropertyOf(error, "Detail"));
    }

    [Fact]
    public void ThrowingResultExternImpl_ReturnsInjectedUnexpectedVariant()
    {
        var asm = CompileToAssembly("""
            extern module Test.Ext impl "Ext.impl.cs"

            error DecodeError {
              Bad(Position: Integer)
            }

            public extern FromHex(text: String): Result<Bytes, DecodeError>
            """, """
            using System;
            using Trulic.Runtime;
            namespace Test.Ext;
            public static partial class ExtFunctions
            {
                private static partial Result<TrulicBytes, DecodeError> FromHex__Impl(string text) =>
                    throw new FormatException("bad hex");
            }
            """);

        var method = GetFunction(asm, "Test.Ext", "FromHex");
        var result = method.Invoke(null, ["0g"])!;

        Assert.True((bool)PropertyOf(result, "IsError")!);
        var error = PropertyOf(result, "Error")!;
        Assert.Equal("Unexpected", error.GetType().Name);
        Assert.Equal("Test.Ext.FromHex", PropertyOf(error, "Extern"));
        Assert.Contains("FormatException", (string)PropertyOf(error, "ExceptionType")!);
        Assert.Equal("bad hex", PropertyOf(error, "Detail"));
    }

    [Fact]
    public void ExternWithCheckClause_RejectsBelowFloor_AndRunsImplAboveIt()
    {
        var asm = CompileToAssembly("""
            extern module Test.Ext impl "Ext.impl.cs"

            error HashError {
              WeakSalt(ActualLength: Integer, MinimumLength: Integer)
            }

            public extern Derive(password: String, salt: Bytes): Result<String, HashError>
              check salt.Length >= 8 rejects HashError.WeakSalt(salt.Length, 8)
            """, """
            using System;
            using Trulic.Runtime;
            namespace Test.Ext;
            public static partial class ExtFunctions
            {
                private static partial Result<string, HashError> Derive__Impl(string password, TrulicBytes salt) =>
                    Result.Ok<string, HashError>(password + ":" + salt.Length);
            }
            """);

        var method = GetFunction(asm, "Test.Ext", "Derive");

        // Below the floor: the guard rejects before the impl runs.
        var rejected = method.Invoke(null, ["pw", Trulic.Runtime.TrulicBytes.From(new byte[4])])!;
        Assert.True((bool)PropertyOf(rejected, "IsError")!);
        var error = PropertyOf(rejected, "Error")!;
        Assert.Equal("WeakSalt", error.GetType().Name);
        Assert.Equal(4L, PropertyOf(error, "ActualLength"));
        Assert.Equal(8L, PropertyOf(error, "MinimumLength"));

        // At the floor: the impl executes normally.
        var accepted = method.Invoke(null, ["pw", Trulic.Runtime.TrulicBytes.From(new byte[8])])!;
        Assert.True((bool)PropertyOf(accepted, "IsOk")!);
        Assert.Equal("pw:8", PropertyOf(accepted, "Value"));
    }

    [Fact]
    public void ExternWithCheckClause_ThrowingImpl_StillMapsToUnexpected()
    {
        // Checks must not disturb the exception boundary: an impl throw is
        // still converted to the injected Unexpected variant.
        var asm = CompileToAssembly("""
            extern module Test.Ext impl "Ext.impl.cs"

            error HashError {
              WeakSalt(ActualLength: Integer, MinimumLength: Integer)
            }

            public extern Derive(password: String, salt: Bytes): Result<String, HashError>
              check salt.Length >= 8 rejects HashError.WeakSalt(salt.Length, 8)
            """, """
            using System;
            using Trulic.Runtime;
            namespace Test.Ext;
            public static partial class ExtFunctions
            {
                private static partial Result<string, HashError> Derive__Impl(string password, TrulicBytes salt) =>
                    throw new InvalidOperationException("boom");
            }
            """);

        var method = GetFunction(asm, "Test.Ext", "Derive");
        var result = method.Invoke(null, ["pw", Trulic.Runtime.TrulicBytes.From(new byte[8])])!;

        Assert.True((bool)PropertyOf(result, "IsError")!);
        var error = PropertyOf(result, "Error")!;
        Assert.Equal("Unexpected", error.GetType().Name);
        Assert.Equal("boom", PropertyOf(error, "Detail"));
    }

    [Fact]
    public void Lambda_ParameterCollidesWithCSharpKeyword_RunsCorrectly()
    {
        // `params` collides with a C# reserved keyword; the emitter must
        // escape it as `@params` in *both* the parameter position and every
        // reference inside the body for the generated code to run.
        var asm = CompileToAssembly("""
            module Test.Lambda
            pure Shift(items: List<Integer>): List<Integer>
            {
              return items.map(params => params + 1)
            }
            """);

        var method = GetFunction(asm, "Test.Lambda", "Shift");
        var input = TrulicList.Of<long>(10, 20, 30);
        var result = (TrulicList<long>)method.Invoke(null, [input])!;

        Assert.Equal(TrulicList.Of<long>(11, 21, 31), result);
    }

    // -----------------------------------------------------------------
    [Fact]
    public void SingleArgument_PassesTheInput()
    {
        var asm = CompileToAssembly("""
            module Test.Call
            pure Double(n: Integer): Integer { return n * 2 }
            pure Run(x: Integer): Integer {
              return Double(x)
            }
            """);

        var method = GetFunction(asm, "Test.Call", "Run");
        var result = (long)method.Invoke(null, [21])!;

        Assert.Equal(42, result);
    }

    [Fact]
    public void Call_ExtraArgument_PreservesArgumentOrder()
    {
        var asm = CompileToAssembly("""
            module Test.Call
            pure Subtract(a: Integer, b: Integer): Integer { return a - b }
            pure Run(x: Integer, y: Integer): Integer {
              return Subtract(x, y)
            }
            """);

        var method = GetFunction(asm, "Test.Call", "Run");
        var result = (long)method.Invoke(null, [10, 3])!;

        Assert.Equal(7, result);
    }

    [Fact]
    public void Call_InsideConstructExpr_RunsCorrectly()
    {
        var asm = CompileToAssembly("""
            module Test.Call
            shape Box { Value: Integer }
            pure Triple(n: Integer): Integer { return n * 3 }
            pure Make(i: Integer): Box {
              return Box { Value: Triple(i) }
            }
            """);

        var method = GetFunction(asm, "Test.Call", "Make");
        var box = method.Invoke(null, [4])!;
        var value = (long)box.GetType().GetProperty("Value")!.GetValue(box)!;

        Assert.Equal(12, value);
    }

    // -----------------------------------------------------------------
    // Transitions — the emitter produces a `<Shape>Transitions` class of
    // static `Result`-returning methods. Compilation tests only prove
    // these build; here each transition outcome (valid move, invalid
    // source state, failing guard) is executed and its result inspected.
    // -----------------------------------------------------------------

    private const string TransitionSpec = """
        module Test.Trans

        union Light {
          Red
          Green
        }

        error AccessError {
          WrongPin
        }

        shape Signal {
          State: Light

          transitions on State {
            Go {
              Red => Green
            }
          }
        }

        shape Vault {
          State: Light
          Pin: Integer

          transitions on State {
            Open(attempt: Integer) {
              Red => Green
                check attempt == Pin rejects AccessError.WrongPin
                  because "the attempt must match the stored pin"
            }
          }
        }
        """;

    private const string TransitionMultipleChecksSpec = """
        module Test.TransChecks

        union DocStatus {
          Draft
          Published
        }

        error DocError {
          BadTitle
          BadBody
        }

        shape Doc {
          Title: String
          Body: String
          State: DocStatus

          transitions on State {
            Publish {
              Draft => Published
                check Title != "" rejects DocError.BadTitle
                check Body != "" rejects DocError.BadBody
            }
          }
        }
        """;

    private const string TransitionDeepWithSpec = """
        module Test.TransDeep

        union Light {
          Red
          Green
        }

        shape Leaf {
          Note: String
        }

        shape Nested {
          Leaf: Leaf
        }

        shape Outer {
          State: Light
          Nested: Nested

          transitions on State {
            Complete {
              Red => Green
                with { Nested.Leaf.Note: "done" }
            }
          }
        }
        """;

    private static object RestoreRecord(Type type, params (string Name, object? Value)[] fields)
    {
        var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (k, v) in fields) dict[k] = v;
        var res = typeof(DomainRestorer).GetMethod(nameof(DomainRestorer.Restore))!
            .MakeGenericMethod(type).Invoke(new DomainRestorer(), [dict])!;
        Assert.True((bool)PropertyOf(res, "IsSuccess")!, $"Restore<{type.Name}> failed");
        return PropertyOf(res, "Value")!;
    }

    [Fact]
    public void Transition_FromValidSourceState_MovesToTargetState()
    {
        var asm = CompileToAssembly(TransitionSpec);
        var light = EmittedType(asm, "Test.Trans.Light");
        var signal = EmittedType(asm, "Test.Trans.Signal");

        var redSignal = RestoreRecord(signal, ("State", StaticMember(light, "Red")));
        var result = InvokeStatic(EmittedType(asm, "Test.Trans.SignalTransitions"), "Go", redSignal)!;

        Assert.True((bool)PropertyOf(result, "IsOk")!);
        var next = PropertyOf(result, "Value")!;
        Assert.Equal(StaticMember(light, "Green"), PropertyOf(next, "State"));
    }

    [Fact]
    public void Transition_FromInvalidSourceState_IsRejected()
    {
        // `Go` only declares `Red => Green`; invoked on a `Green` signal it
        // must fall through to the `_ => Error` arm rather than silently
        // producing a state.
        var asm = CompileToAssembly(TransitionSpec);
        var light = EmittedType(asm, "Test.Trans.Light");
        var signal = EmittedType(asm, "Test.Trans.Signal");

        var greenSignal = RestoreRecord(signal, ("State", StaticMember(light, "Green")));
        var result = InvokeStatic(EmittedType(asm, "Test.Trans.SignalTransitions"), "Go", greenSignal)!;

        Assert.False((bool)PropertyOf(result, "IsOk")!);
    }

    [Fact]
    public void Transition_WithGuard_RejectsWhenCheckFails_AndPassesWhenCheckHolds()
    {
        var asm = CompileToAssembly(TransitionSpec);
        var light = EmittedType(asm, "Test.Trans.Light");
        var vault = EmittedType(asm, "Test.Trans.Vault");
        var transitions = EmittedType(asm, "Test.Trans.VaultTransitions");

        var locked = RestoreRecord(vault, ("State", StaticMember(light, "Red")), ("Pin", 1234L));

        var wrong = InvokeStatic(transitions, "Open", locked, 9999)!;
        Assert.False((bool)PropertyOf(wrong, "IsOk")!);

        var right = InvokeStatic(transitions, "Open", locked, 1234)!;
        Assert.True((bool)PropertyOf(right, "IsOk")!);
        Assert.Equal(StaticMember(light, "Green"), PropertyOf(PropertyOf(right, "Value")!, "State"));
    }

    [Fact]
    public void Transition_WithMultipleGuards_EnforcesEveryCheckInOrder()
    {
        var asm = CompileToAssembly(TransitionMultipleChecksSpec);
        var status = EmittedType(asm, "Test.TransChecks.DocStatus");
        var doc = EmittedType(asm, "Test.TransChecks.Doc");
        var docError = EmittedType(asm, "Test.TransChecks.DocError");
        var transitions = EmittedType(asm, "Test.TransChecks.DocTransitions");
        var draft = StaticMember(status, "Draft");

        // Assert the whole guard mapping, not just the regression path: an
        // empty title trips the first guard, a present title with an empty
        // body trips the second, and both present succeeds. The first failing
        // check wins even when a later one would also fail. Each failure
        // arrives as the channel's Rejected member, carrying the DocError
        // variant (#744).
        var noTitle = InvokeStatic(transitions, "Publish",
            RestoreRecord(doc, ("Title", ""), ("Body", ""), ("State", draft)))!;
        Assert.False((bool)PropertyOf(noTitle, "IsOk")!);
        var titleError = PropertyOf(PropertyOf(noTitle, "Error")!, "RejectedError")!;
        Assert.IsAssignableFrom(docError, titleError);
        Assert.Equal("BadTitle", titleError.GetType().Name);

        var noBody = InvokeStatic(transitions, "Publish",
            RestoreRecord(doc, ("Title", "Title"), ("Body", ""), ("State", draft)))!;
        Assert.False((bool)PropertyOf(noBody, "IsOk")!);
        var bodyError = PropertyOf(PropertyOf(noBody, "Error")!, "RejectedError")!;
        Assert.IsAssignableFrom(docError, bodyError);
        Assert.Equal("BadBody", bodyError.GetType().Name);

        var ok = InvokeStatic(transitions, "Publish",
            RestoreRecord(doc, ("Title", "Title"), ("Body", "Body"), ("State", draft)))!;
        Assert.True((bool)PropertyOf(ok, "IsOk")!);
        Assert.Equal(StaticMember(status, "Published"),
            PropertyOf(PropertyOf(ok, "Value")!, "State"));
    }

    [Fact]
    public void Transition_WithDeepWithUpdate_UpdatesNestedLeaf()
    {
        var asm = CompileToAssembly(TransitionDeepWithSpec);
        var light = EmittedType(asm, "Test.TransDeep.Light");
        var leaf = EmittedType(asm, "Test.TransDeep.Leaf");
        var nested = EmittedType(asm, "Test.TransDeep.Nested");
        var outer = EmittedType(asm, "Test.TransDeep.Outer");
        var transitions = EmittedType(asm, "Test.TransDeep.OuterTransitions");

        var originalLeaf = Activator.CreateInstance(leaf, "todo");
        var originalNested = Activator.CreateInstance(nested, originalLeaf);
        var originalOuter = RestoreRecord(outer, ("State", StaticMember(light, "Red")), ("Nested", originalNested));
        var result = InvokeStatic(transitions, "Complete", originalOuter)!;

        Assert.True((bool)PropertyOf(result, "IsOk")!);
        var next = PropertyOf(result, "Value")!;
        Assert.Equal(StaticMember(light, "Green"), PropertyOf(next, "State"));
        Assert.Equal("done", PropertyOf(PropertyOf(PropertyOf(next, "Nested")!, "Leaf")!, "Note"));
    }

    [Fact]
    public void Transition_GuardFailure_ReturnsTypedDomainError_NotObjectOrString()
    {
        // #415, #744: a failing guard returns the declared error union typed,
        // not a boxed `object`, wrapped in the block's own channel. The error
        // is the AccessError.WrongPin variant.
        var asm = CompileToAssembly(TransitionSpec);
        var light = EmittedType(asm, "Test.Trans.Light");
        var vault = EmittedType(asm, "Test.Trans.Vault");
        var accessError = EmittedType(asm, "Test.Trans.AccessError");
        var transitions = EmittedType(asm, "Test.Trans.VaultTransitions");

        var locked = RestoreRecord(vault, ("State", StaticMember(light, "Red")), ("Pin", 1234L));
        var wrong = InvokeStatic(transitions, "Open", locked, 9999)!;

        var error = PropertyOf(wrong, "Error")!;
        Assert.False((bool)PropertyOf(error, "IsNotAllowed")!);
        var rejected = PropertyOf(error, "RejectedError")!;
        Assert.IsAssignableFrom(accessError, rejected);   // typed as the declared union, not object
        Assert.Equal("WrongPin", rejected.GetType().Name);
    }

    [Fact]
    public void Transition_NotAllowed_OnRejectingBlock_IsTheBlocksOwnMember_NotTheAuthorsUnion()
    {
        // #744: a state the transition lists no arrow from is refused with the
        // block's own NotAllowed(State, Command). Nothing is added to AccessError.
        var asm = CompileToAssembly(TransitionSpec);
        var light = EmittedType(asm, "Test.Trans.Light");
        var vault = EmittedType(asm, "Test.Trans.Vault");
        var accessError = EmittedType(asm, "Test.Trans.AccessError");
        var transitions = EmittedType(asm, "Test.Trans.VaultTransitions");

        // Open declares only `Red => Green`; invoked on a Green vault it is not allowed.
        var open = RestoreRecord(vault, ("State", StaticMember(light, "Green")), ("Pin", 1234L));
        var result = InvokeStatic(transitions, "Open", open, 1234)!;

        Assert.False((bool)PropertyOf(result, "IsOk")!);
        var error = PropertyOf(result, "Error")!;
        Assert.True((bool)PropertyOf(error, "IsNotAllowed")!);
        Assert.Null(PropertyOf(error, "RejectedError"));
        Assert.Equal("NotAllowed(Green, Open)", error.ToString());
        Assert.DoesNotContain(accessError.GetNestedTypes(), t => t.Name.Contains("Invalid", StringComparison.Ordinal));
    }

    [Fact]
    public void Transition_NotAllowed_OnNonRejectingBlock_UsesNoRejection()
    {
        // #744: a block with no `check … rejects` has the channel
        // TransitionRejection<State, NoRejection>, never `object`/string.
        var asm = CompileToAssembly(TransitionSpec);
        var light = EmittedType(asm, "Test.Trans.Light");
        var signal = EmittedType(asm, "Test.Trans.Signal");

        var greenSignal = RestoreRecord(signal, ("State", StaticMember(light, "Green")));
        var result = InvokeStatic(EmittedType(asm, "Test.Trans.SignalTransitions"), "Go", greenSignal)!;

        Assert.False((bool)PropertyOf(result, "IsOk")!);
        var error = PropertyOf(result, "Error")!;
        Assert.Equal(typeof(TransitionRejection<,>), error.GetType().BaseType!.GetGenericTypeDefinition());
        Assert.Equal(typeof(NoRejection), error.GetType().BaseType!.GetGenericArguments()[1]);
        Assert.Equal("NotAllowed(Green, Go)", error.ToString());
    }

    // -----------------------------------------------------------------
    // Cross-module traits — a trait declared in one module, implemented in
    // another, and consumed polymorphically. Expressible in emitted C# only
    // because the trait interface is emitted exactly once, in its declaring
    // module's namespace (#255): per-namespace copies would make the
    // implementing shape and the trait-typed parameter incompatible CLR types.
    // -----------------------------------------------------------------

    private static Assembly CompileModulesToAssembly(params string[] trulicSources)
    {
        var modules = trulicSources.Select(TrulicParser.Parse).ToList();

        // The analyzer is the gate that admits cross-module trait usage;
        // run it so the test exercises the same path `trulic compile` does.
        var analysis = Analysis.SemanticAnalyzer.Analyze(modules);
        var analysisErrors = analysis.Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(analysisErrors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));

        var paths = Enumerable.Range(0, modules.Count)
            .Select(index => $"Module{index}.trulic")
            .ToList();
        var emitted = CodeGenPipeline.EmitProject(modules, paths, config: null).ToList();
        Assert.NotEmpty(emitted);

        var syntaxTrees = emitted
            .Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
            .ToList();

        var compilation = RoslynReferences.CreateCompilation(syntaxTrees);

        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted, "Emit failed");

        peStream.Seek(0, SeekOrigin.Begin);
        return Assembly.Load(peStream.ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImportedTag_UsesTheDeclaredFieldsAndFlagsOfTheVisibleTag(bool collision)
    {
        const string policy = """
            module Policy
            tag Owner {
              Team: String
              Tier: Integer
            }
            """;
        const string billing = """
            module Billing
            import Policy { Owner }
            shape Ledger {
              @Owner(Tier: 2, Team: "Payments")
              Amount: Integer
            }
            """;
        var assembly = CompileModulesToAssembly(collision
            ? ["module Other\ntag Owner redacts", policy, billing]
            : [policy, billing]);
        var attributes = assembly.GetType("Billing.Ledger")!.GetProperty("Amount")!.GetCustomAttributes(false);
        var owner = Assert.Single(attributes, a => a.GetType().FullName == "Policy.OwnerAttribute");
        Assert.Equal("Payments", owner.GetType().GetProperty("Team")!.GetValue(owner));
        Assert.Equal(2L, owner.GetType().GetProperty("Tier")!.GetValue(owner));
        Assert.False(Assert.Single(attributes.OfType<Trulic.Runtime.TrulicTagAttribute>()).Redacts);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DecoratedTransition_KeepsEachParametersOwnTag(bool collision)
    {
        var assembly = CompileModulesToAssembly(
            """
            module Policy
            tag Mark redacts
            tag Level {
              N: String
              M: Integer
            }
            union Light {
              Red
              Green
              transitions {
                init Red
                Go(x: @Mark @Level(M: 1 + 2, N: "go") Integer): Red => Green
                verify "go" { Go(Red, 1) == Green }
              }
            }
            """,
            $$"""
            module Probe.Use
            import Policy { Light }
            tag Local
            {{(collision ? "tag Mark\ntag Level { N: String, M: Integer }" : "")}}
            error Bad { No }
            shape Signal {
              State: Light
              Limit: Integer
              transitions on State {
                Go(y: @Local Integer)
                  check y == Limit rejects Bad.No
              }
            }
            """);

        var signal = assembly.GetType("Probe.Use.Signal")!;
        var owners = new[] { assembly.GetType("Probe.Use.SignalTransitions")!, signal.GetNestedType("__Transitions", BindingFlags.NonPublic)! };
        foreach (var owner in owners)
        foreach (var method in new[] { "Go", "CanGo" })
        {
            var parameters = owner.GetMethod(method)!.GetParameters();
            var x = parameters.Single(p => p.Name == "x");
            Assert.Equal([("Mark", true), ("Level", false)],
                x.GetCustomAttributes<TrulicTagAttribute>().Select(tag => (tag.Name, tag.Redacts)));
            Assert.NotNull(x.GetCustomAttribute(assembly.GetType("Policy.MarkAttribute")!));
            var level = x.GetCustomAttribute(assembly.GetType("Policy.LevelAttribute")!)!;
            Assert.Equal("go", level.GetType().GetProperty("N")!.GetValue(level));
            Assert.Equal(3L, level.GetType().GetProperty("M")!.GetValue(level));
            Assert.NotNull(parameters.Single(p => p.Name == "y").GetCustomAttribute(assembly.GetType("Probe.Use.LocalAttribute")!));
        }
    }

    [Fact]
    public void ImportedTagKeepsDestinationsAndDisclosureInBothAttributes()
    {
        var assembly = CompileModulesToAssembly(
            "module Policy\ntag Public\ntag Export\ntag Contact propagates blocks [Public, Export]",
            "module Shop\nimport Policy { Contact }\nshape Card { @Contact Name: String }");
        var name = assembly.GetType("Shop.Card")!.GetProperty("Name")!;
        var marker = name.GetCustomAttribute<TrulicTagAttribute>()!;
        Assert.Equal(("Contact", true, false), (marker.Name, marker.Propagates, marker.Redacts));
        Assert.Equal(["Public", "Export"], Assert.IsType<string[]>(marker.Blocks));
        var typed = name.GetCustomAttribute(assembly.GetType("Policy.ContactAttribute")!)!;
        Assert.Equal(marker.Blocks, Assert.IsType<string[]>(typed.GetType().GetProperty("Blocks")!.GetValue(typed)));
    }

    [Fact]
    public void ACommand_HidesATaggedParameterFromItsText()
    {
        var assembly = CompileModulesToAssembly("""
            module Probe.Hide
            tag Secret redacts
            tag Plain
            union Door {
              Shut
              Open
              transitions {
                init Shut
                Unlock(pin: @Secret Integer, by: @Plain Integer): Shut => Open
                verify "unlock" { Unlock(Shut, 1, 2) == Open }
              }
            }
            """);

        var unlock = assembly.GetType("Probe.Hide.Door")!.GetNestedType("Command")!.GetNestedType("Unlock")!;
        var text = Activator.CreateInstance(unlock, 4711L, 7L)!.ToString();

        Assert.DoesNotContain("4711", text);
        Assert.Contains("By = 7", text);
    }

    /// <summary>The converted container names its element types, and another module's type needs its namespace.</summary>
    [Fact]
    public void AnInstantBesideAnImportedType_IsConvertedToUtc()
    {
        var assembly = CompileModulesToAssembly(
            """
            module Lib.Keys
            type Key: String
            """,
            """
            module App.Log
            import Lib.Keys { Key }
            shape Log { Seen: Map<Key, Instant> }
            shape Page<T> { Items: Map<Key, List<Instant>>, Value: T }
            union Entry { Read(Seen: Map<Key, Instant>), Blank }
            pure Has(seen: Map<Key, Instant>, key: Key): Boolean {
              return seen.containsKey(key)
              verify "none" { (Map<Key, Instant> { }, "a") == false }
            }
            """);

        var log = assembly.GetType("App.Log.Log")!;
        var seen = log.GetProperty("Seen")!;
        var key = seen.PropertyType.GetGenericArguments()[0];
        Assert.Equal("Lib.Keys.Key", key.FullName);

        var json = System.Text.Json.JsonSerializer.Deserialize("""{"Seen":{"a":"2026-01-02T03:00:00+02:00"}}""", log)!;
        var value = Assert.Single(((System.Collections.IEnumerable)seen.GetValue(json)!).Cast<object>());
        var at = (DateTimeOffset)value.GetType().GetProperty("Value")!.GetValue(value)!;
        Assert.Equal((TimeSpan.Zero, 1), (at.Offset, at.Hour));
    }

    [Fact]
    public void ImportedUnionPayloadMatch_UsesItsDeclaringUnionAcrossALocalNameCollision()
    {
        var asm = CompileModulesToAssembly(
            """
            module Lib

            union Status {
              Draft
              Sent
            }

            union Envelope {
              Holds(State: Status)
              Empty
            }
            """,
            """
            module App

            import Lib { Envelope }

            union Status { Local }

            pure Pick(e: Envelope): Integer
            {
              return match e {
                Holds(state) => match state {
                  Draft => 1
                  Sent => 2
                }
                _ => 3
              }

              verify "the empty envelope uses the fallback" {
                (Envelope.Empty) == 3
              }
            }
            """);

        var status = EmittedType(asm, "Lib.Status");
        var envelope = EmittedType(asm, "Lib.Envelope");
        var pick = EmittedType(asm, "App.AppFunctions");

        var draft = InvokeStatic(envelope, "Holds", StaticMember(status, "Draft"))!;
        var sent = InvokeStatic(envelope, "Holds", StaticMember(status, "Sent"))!;

        Assert.Equal(1L, InvokeStatic(pick, "Pick", draft));
        Assert.Equal(2L, InvokeStatic(pick, "Pick", sent));
        Assert.Equal(3L, InvokeStatic(pick, "Pick", StaticMember(envelope, "Empty")));
    }

    private const string UnrelatedTaxable = """
        module A
        trait Taxable {
          Currency: String
        }
        """;

    private const string ImportedTaxable = """
        module B
        trait Taxable {
          Total: Integer
        }
        """;

    private const string MappedInvoice = """
        module C
        import B
        shape Invoice : Taxable {
          Amount: Integer
          Total: Integer
          implement Taxable {
            Total = Amount
          }
        }
        pure Read(x: Taxable): Integer
        {
          return x.Total

          verify "mapped" {
            (Invoice { Amount: 21, Total: 63 }) == 21
          }
          verify "unmapped" {
            (Invoice { Amount: 21, Total: 63 }) == 63
          }
        }
        """;

    /// <summary>A record's <c>implement</c> block maps the trait its module imports, not a trait of the same name that
    /// another module of the project declares.</summary>
    [Fact]
    public void AnUnimportedTraitOfTheSameName_LeavesTheImportedTraitsMappingInForce() =>
        Assert.Equal(
            ["mapped: Pass", "unmapped: Fail"],
            ListSlotElementGridTests.RunRows([UnrelatedTaxable, ImportedTaxable, MappedInvoice]));

    /// <summary>The mapped member takes the field type of the trait the record implements, so an unimported trait of the
    /// same name that types the field another way leaves the emitted C# compiling.</summary>
    [Fact]
    public void AnUnimportedTraitOfTheSameNameAndAnotherFieldType_EmitsCompilingCSharp() =>
        Assert.Equal(
            ["mapped: Pass", "unmapped: Fail"],
            ListSlotElementGridTests.RunRows(
                [UnrelatedTaxable.Replace("Currency: String", "Total: String"), ImportedTaxable, MappedInvoice]));

    /// <summary>A module can take each name that the generated C# gives its own members, types and helpers.</summary>
    [Fact]
    public void AModule_CanTakeTheNamesOfTheGeneratedCode() =>
        Assert.Equal(
            ["member: Pass", "Case1: Pass", "Case2: Pass", "Case1: Pass", "Case2: Pass", "field: Pass"],
            ListSlotElementGridTests.RunRows(["""
                module Test.Names
                const Value: Integer = 5
                const Next: Integer = Value + Equals(1)

                pure Equals(n: Integer): Integer {
                  return n + 1

                  verify "member" { (1) == 2 }
                }

                shape Card {
                  N: Integer
                }

                union Held<Value, Parse> {
                  Empty
                  Both(Left: Value, Right: Parse)
                }

                union Loaded<Value, TryGet>(List<Value>, Map<String, TryGet>, Card)

                union Either(Card, String)

                shape EitherWireForm {
                  N: Integer
                }

                entity Task {
                  Id: Integer
                  Action: Action
                }

                union Action {
                  Start
                  Stop
                }

                error With { Low }

                shape Named {
                  N: Integer
                  check N > 0 rejects With.Low
                }

                union Status {
                  Draft
                  Paid

                  transitions {
                    init Draft
                    Pay: Draft => Paid
                  }
                }

                shape Order {
                  StatusTransitions: Status
                  Total: Integer

                  transitions on StatusTransitions {
                    Pay(amount: Integer)
                      check amount == Total rejects With.Low

                    verify "field" {
                      Pay(Order { StatusTransitions: Status.Draft, Total: 3 }, 3) == Order { StatusTransitions: Status.Paid, Total: 3 }
                    }
                  }
                }

                pure Read(from: Card, held: Held<String, Integer>): Integer {
                  let moved = from with { N: from.N + Next }
                  return match held {
                    Both b => b.Right
                    _ => moved.N
                  }

                  verify "words" {
                    (Card { N: 1 }, Held.Empty) == 8
                    (Card { N: 1 }, Held.Both { Left: "a", Right: 6 }) == 6
                  }
                }

                pure Make(n: Integer): Named
                  rejects With
                {
                  return Named { N: n }

                  verify "update" {
                    (1) == Named { N: 1 }
                    (0) rejects With.Low
                  }
                }
                """]));

    /// <summary>The arrow graph reads a bare target as a state, so the arrow must enter that state, not the state that
    /// a field of the same name holds.</summary>
    [Fact]
    public void ABareTargetNamedAsAField_EntersTheState() =>
        Assert.Equal(
            ["shut: Pass"],
            ListSlotElementGridTests.RunRows(["""
                module Test.Target

                union Door {
                  Open
                  Shut
                  Broken
                }

                shape Hall<T> {
                  Door: Door
                  Shut: Door
                  Held: T

                  transitions on Door {
                    Close: Open => Shut
                    never ever Open => Broken

                    verify "shut" {
                      Close(Hall<Integer> { Door: Door.Open, Shut: Door.Broken, Held: 1 }) == Hall<Integer> { Door: Door.Shut, Shut: Door.Broken, Held: 1 }
                    }
                  }
                }
                """]));

    /// <summary>An instance of a generic union fills a slot of another instance by the case it holds.</summary>
    [Fact]
    public void AnInstanceOfAGenericUnion_ConvertsByItsCase() =>
        Assert.Equal(
            ["payload: Pass", "bare: Pass", "typed: Pass", "inline: Pass"],
            ListSlotElementGridTests.RunRows(["""
                module Test.Instances
                type Grams: Integer
                union Held<T> { Full(V: T), Bare }
                union Mixed<T>(List<T>, String) { Neither(V: T) }

                pure Cased(h: Held<Integer>): Held<Decimal> {
                  return h

                  verify "payload" { (Held.Full(3)) == Held.Full(3.0) }
                  verify "bare" { (Held.Bare) == Held.Bare }
                }

                pure Kept(m: Mixed<Grams>): Mixed<Integer> {
                  let kept: Mixed<Integer> = m
                  return kept

                  verify "typed" { ([Grams(3)]) == [3] }
                  verify "inline" { (Mixed.Neither(3)) == Mixed.Neither(3) }
                }
                """]));

    /// <summary>A union converts implicitly from a case type that is a shape, even when another module of the project
    /// declares a trait of the same name (#1793). A trait case converts from no value, as C# allows no conversion from an
    /// interface.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnionCase_ConvertsFromItsOwnCaseType_BesideAnUnimportedTraitOfTheSameName(bool collision)
    {
        const string billing = """
            module Billing
            trait Priced {
              Total: Integer
            }
            shape Owner {
              Total: Integer
            }
            union Holder(Owner, Priced, Integer)
            """;
        var assembly = CompileModulesToAssembly(collision
            ? ["module Other\ntrait Owner {\n  Name: String\n}", billing]
            : [billing]);
        var holder = assembly.GetType("Billing.Holder")!;
        var sources = holder.GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.Name == "op_Implicit" && m.ReturnType == holder)
            .Select(m => m.GetParameters().Single().ParameterType.Name)
            .Order(StringComparer.Ordinal);
        Assert.Equal(["Int64", "Owner"], sources);
    }

    [Fact]
    public void CrossModuleTrait_ShapeFromImportingModule_FlowsThroughTraitTypedFunction()
    {
        var asm = CompileModulesToAssembly(
            """
            module Lib.Billing

            trait Billable {
              Total: Decimal
            }

            shape Subscription : Billable {
              Plan: String
              Total: Decimal

              example Basic {
                Plan: "basic"
                Total: 10.00
              }
            }

            pure ApplyDiscount(item: Billable, rate: Decimal): Rational
            {
              return item.Total * (1.0 - rate)

              verify "10% off a subscription" {
                (Subscription.Basic, 0.10) == 9.00
              }
            }
            """,
            """
            module App.Invoicing

            import Lib.Billing

            shape Invoice : Billable {
              Number: String
              Total: Decimal

              example Sample {
                Number: "INV-1"
                Total: 100.00
              }
            }

            pure DiscountedTotal(invoice: Invoice, rate: Decimal): Rational
            {
              return ApplyDiscount(invoice, rate)

              verify "10% off an invoice" {
                (Invoice.Sample, 0.10) == 90.00
              }
            }
            """);

        // Both modules see one IBillable: the implementing shape's interface
        // is the same CLR type as the trait-typed parameter.
        var billable = EmittedType(asm, "Lib.Billing.IBillable");
        var invoiceType = EmittedType(asm, "App.Invoicing.Invoice");
        Assert.True(billable.IsAssignableFrom(invoiceType));

        var invoice = Activator.CreateInstance(invoiceType, "INV-1", 100.00m);

        // Cross-module call: App.Invoicing's function passes its own shape to
        // Lib.Billing's trait-typed function.
        var viaConsumer = GetFunction(asm, "App.Invoicing", "DiscountedTotal").Invoke(null, [invoice, 0.10m]);
        Assert.Equal(new Rational(90, 1), viaConsumer);

        // Direct polymorphic call into the declaring module.
        var direct = GetFunction(asm, "Lib.Billing", "ApplyDiscount").Invoke(null, [invoice, 0.50m]);
        Assert.Equal(new Rational(50, 1), direct);
    }

    // -----------------------------------------------------------------
    // Read models — the emitter produces a `<Name>Transitions` fold with
    // `Initial`, `Apply` and `Replay`. These execute the fold so a fact that
    // mis-accumulates is caught, not merely a non-compiling reducer.
    // -----------------------------------------------------------------

    // A read model (#744), re-expressed from a projection (D5): its fold is
    // the block's `…Transitions` class.
    private const string ReadModelSpec = """
        module Test.Proj

        union CountEvent {
          Incremented(By: Integer)
          Reset
        }

        shape Counter {
          Total: Integer

          transitions {
            init { Total: 0 }

            CountEvent {
              Incremented evt: _ => with { Total: Total + evt.By }
              Reset: _ => with { Total: 0 }
            }
          }
        }
        """;

    [Fact]
    public void ReadModel_Initial_UsesTheInitRecord()
    {
        var asm = CompileToAssembly(ReadModelSpec);
        var initial = StaticMember(EmittedType(asm, "Test.Proj.CounterTransitions"), "Initial")!;

        Assert.Equal(0L, PropertyOf(initial, "Total"));
    }

    [Fact]
    public void ReadModel_Apply_FoldsEventSequenceIntoState()
    {
        var asm = CompileToAssembly(ReadModelSpec);
        var projection = EmittedType(asm, "Test.Proj.CounterTransitions");
        var countEvent = EmittedType(asm, "Test.Proj.CountEvent");

        object Apply(object state, object @event) => InvokeStatic(projection, "Apply", state, @event)!;
        object Incremented(long by) => InvokeStatic(countEvent, "Incremented", by)!;

        var state = StaticMember(projection, "Initial")!;
        state = Apply(state, Incremented(5));
        state = Apply(state, Incremented(3));
        Assert.Equal(8L, PropertyOf(state, "Total"));

        state = Apply(state, StaticMember(countEvent, "Reset")!);
        Assert.Equal(0L, PropertyOf(state, "Total"));
    }

    [Fact]
    public void Fact_PreservesGenericPayloadTypeForIntrinsics()
    {
        var asm = CompileToAssembly("""
            module Test.Payload

            union Event {
              Added(Items: List<Integer>)
            }
            shape State {
              Final: Option<Integer>

              transitions {
                init { Final: None }

                Event {
                  Added evt: _ => with { Final: evt.Items.LastOrNone }
                }
              }
            }
            """);

        var reducer = EmittedType(asm, "Test.Payload.StateTransitions");
        var eventType = EmittedType(asm, "Test.Payload.Event");
        var initial = StaticMember(reducer, "Initial")!;
        var added = InvokeStatic(eventType, "Added", TrulicList.Of(1L, 2L, 3L))!;
        var state = InvokeStatic(reducer, "Apply", initial, added)!;
        var final = PropertyOf(state, "Final")!;

        Assert.True((bool)PropertyOf(final, "IsSome")!);
        Assert.Equal(3L, PropertyOf(final, "Value"));
    }

    [Fact]
    public void StringLiteralIntrinsic_RemainsResolvedWhenStringIsShadowed()
    {
        var asm = CompileToAssembly("""
            module Test.StringShadow

            type String: Integer

            pure HasPrefix(): Boolean {
              return "alphabet".startsWith("alpha")
            }
            """);

        Assert.True((bool)GetFunction(asm, "Test.StringShadow", "HasPrefix").Invoke(null, [])!);
    }

    [Fact]
    public void ConditionalIntrinsicFacts_ComposeThroughDirectLetAndArgumentPositions()
    {
        var asm = CompileToAssembly("""
            module Test.ConditionalIntrinsics

            pure Inspect(value: Boolean): Integer {
              return value ? 1 : 0
            }
            pure Direct(flag: Boolean): Boolean {
              return (flag ? "alpha" : "beta").startsWith("a")
            }
            pure Let(flag: Boolean): String {
              let selected = flag ? "alpha" : "beta"
              return selected.slice(0, 1)
            }
            pure Argument(flag: Boolean): Boolean {
              return "alpha".startsWith(flag ? "a" : "z")
            }
            pure DirectInspect(flag: Boolean): Integer {
              return Inspect((flag ? "alpha" : "beta").startsWith("a"))
            }
            pure CollectionInspect(values: List<Integer>): Integer {
              return Inspect(values.any(value => value > 0))
            }
            """);

        var direct = GetFunction(asm, "Test.ConditionalIntrinsics", "Direct");
        var let = GetFunction(asm, "Test.ConditionalIntrinsics", "Let");
        var argument = GetFunction(asm, "Test.ConditionalIntrinsics", "Argument");
        var directInspect = GetFunction(asm, "Test.ConditionalIntrinsics", "DirectInspect");
        var collectionInspect = GetFunction(asm, "Test.ConditionalIntrinsics", "CollectionInspect");

        Assert.True((bool)direct.Invoke(null, [true])!);
        Assert.False((bool)direct.Invoke(null, [false])!);
        Assert.Equal("a", let.Invoke(null, [true]));
        Assert.Equal("b", let.Invoke(null, [false]));
        Assert.True((bool)argument.Invoke(null, [true])!);
        Assert.False((bool)argument.Invoke(null, [false])!);
        Assert.Equal(1L, directInspect.Invoke(null, [true]));
        Assert.Equal(0L, directInspect.Invoke(null, [false]));
        Assert.Equal(1L, collectionInspect.Invoke(null, [TrulicList.Of(0L, 2L)]));
        Assert.Equal(0L, collectionInspect.Invoke(null, [TrulicList.Of(0L)]));
    }

    [Fact]
    public void MatchAndTableResults_ComposeThroughIntrinsicArgumentsAndUserCall()
    {
        var asm = CompileToAssembly("""
            module Test.BranchResultIntrinsics

            type Prefix: String
            type WorkPrefix: Prefix
            shape Settings { Enabled: Boolean }
            shape TextSource { Value: String }

            pure Read(value: Settings): Boolean { return value.Enabled }
            pure ReadText(value: TextSource): String { return value.Value }
            pure MatchArgument(flag: Boolean): Boolean {
              return "alpha".startsWith(match flag {
                true => "a"
                false => "z"
              })
            }
            pure TableArgument(flag: Boolean): Boolean {
              return "alpha".startsWith(match (flag, flag) {
                (true, _) => "a"
                (false, _) => "z"
              })
            }
            pure AliasArgument(flag: Boolean, left: WorkPrefix, right: WorkPrefix): Boolean {
              return "alpha".startsWith(match flag {
                true => left
                false => right
              })
            }
            pure ConditionalCall(flag: Boolean, left: Settings, right: Settings): Boolean {
              return match (flag ? Read(left) : Read(right)) {
                true => true
                false => false
              }
            }
            pure MatchArgumentCall(flag: Boolean, left: TextSource, right: TextSource): Boolean {
              return "alpha".startsWith(match flag {
                true => ReadText(left)
                false => ReadText(right)
              })
            }
            pure TableArgumentCall(flag: Boolean, left: TextSource, right: TextSource): Boolean {
              return "alpha".startsWith(match (flag, flag) {
                (true, _) => ReadText(left)
                (false, _) => ReadText(right)
              })
            }
            """);

        Assert.True((bool)GetFunction(asm, "Test.BranchResultIntrinsics", "MatchArgument")
            .Invoke(null, [true])!);
        Assert.False((bool)GetFunction(asm, "Test.BranchResultIntrinsics", "MatchArgument")
            .Invoke(null, [false])!);
        Assert.True((bool)GetFunction(asm, "Test.BranchResultIntrinsics", "TableArgument")
            .Invoke(null, [true])!);
        Assert.False((bool)GetFunction(asm, "Test.BranchResultIntrinsics", "TableArgument")
            .Invoke(null, [false])!);

        var prefix = EmittedType(asm, "Test.BranchResultIntrinsics.Prefix");
        var workPrefix = EmittedType(asm, "Test.BranchResultIntrinsics.WorkPrefix");
        object Wrap(string value) => Activator.CreateInstance(
            workPrefix, Activator.CreateInstance(prefix, value))!;
        Assert.True((bool)GetFunction(asm, "Test.BranchResultIntrinsics", "AliasArgument")
            .Invoke(null, [true, Wrap("a"), Wrap("z")])!);
        Assert.False((bool)GetFunction(asm, "Test.BranchResultIntrinsics", "AliasArgument")
            .Invoke(null, [false, Wrap("a"), Wrap("z")])!);

        var settings = EmittedType(asm, "Test.BranchResultIntrinsics.Settings");
        var enabled = Activator.CreateInstance(settings, [true])!;
        var disabled = Activator.CreateInstance(settings, [false])!;
        Assert.True((bool)GetFunction(asm, "Test.BranchResultIntrinsics", "ConditionalCall")
            .Invoke(null, [true, enabled, disabled])!);
        Assert.False((bool)GetFunction(asm, "Test.BranchResultIntrinsics", "ConditionalCall")
            .Invoke(null, [false, enabled, disabled])!);

        var textSource = EmittedType(asm, "Test.BranchResultIntrinsics.TextSource");
        var a = Activator.CreateInstance(textSource, ["a"])!;
        var z = Activator.CreateInstance(textSource, ["z"])!;
        Assert.True((bool)GetFunction(asm, "Test.BranchResultIntrinsics", "MatchArgumentCall")
            .Invoke(null, [true, a, z])!);
        Assert.False((bool)GetFunction(asm, "Test.BranchResultIntrinsics", "MatchArgumentCall")
            .Invoke(null, [false, a, z])!);
        Assert.True((bool)GetFunction(asm, "Test.BranchResultIntrinsics", "TableArgumentCall")
            .Invoke(null, [true, a, z])!);
        Assert.False((bool)GetFunction(asm, "Test.BranchResultIntrinsics", "TableArgumentCall")
            .Invoke(null, [false, a, z])!);
    }

    [Fact]
    public void QualifiedExampleField_RetainsItsOwnedGenericArguments()
    {
        var rows = ListSlotElementGridTests.RunRows(["""
            module Test.QualifiedExampleField

            shape Subject {
              Items: List<Integer>

              example Sample {
                Items: [1, 2]
              }
            }

            pure LastSample(items: List<Integer>): Option<Integer>
            {
              return items.LastOrNone

              verify "last" {
                (Subject.Sample.Items) == Some(2)
              }
            }
            """], withActual: true);

        Assert.Equal(["last: Pass"], rows);
    }

    [Fact]
    public void LiteralArgument_ExecutesInBodyAndRejectionExpectation()
    {
        var asm = CompileToAssembly("""
            module Probe.LiteralReceiverPayload

            error E {
              Wrap(N: Integer)
            }

            pure Double(x: Integer): Integer
            {
              return x * 2

              verify "doubles" { (2) == 4 }
            }

            pure F(n: Integer): Integer
              rejects E
            {
              if (n == 1) { reject E.Wrap { N: Double(3) } }
              return n

              verify "a call over a literal argument in a payload" {
                (0) == 0
                (9) == 9
                (1) rejects Wrap { N: Double(3) }
              }
            }
            """, withManifest: true);

        var rows = EmittedManifest.EntriesIn(asm);
        Assert.Equal(4, rows.Count);
        var outcomes = rows.Select(row =>
        {
            var context = new RecordingRunContext();
            row.Run(context);
            return context.Outcome;
        }).ToList();
        Assert.Equal([VerifyOutcome.Pass, VerifyOutcome.Pass, VerifyOutcome.Pass, VerifyOutcome.Pass], outcomes);

        var rejected = GetFunction(asm, "Probe.LiteralReceiverPayload", "F").Invoke(null, [1L])!;
        Assert.True((bool)PropertyOf(rejected, "IsError")!);
        var error = PropertyOf(rejected, "Error")!;
        Assert.Equal(6L, PropertyOf(error, "N"));
    }

    [Fact]
    public void IntrinsicArguments_UnwrapTheirSourceAliasChain()
    {
        var asm = CompileToAssembly("""
            module Test.IntrinsicArgumentAliases

            type Prefix: String
            type WorkPrefix: Prefix
            type Offset: Integer
            type WorkOffset: Offset

            pure HasPrefix(text: String, prefix: WorkPrefix): Boolean
            {
              return text.startsWith(prefix)

              verify "matches" { ("alpha", "al") == true }
            }

            pure Piece(text: String, start: WorkOffset): String
            {
              return text.slice(start, 1)

              verify "slice" { ("abc", 1) == "b" }
            }

            pure Without(values: Map<String, Integer>, key: WorkPrefix): Map<String, Integer>
            {
              return values.remove(key)

              verify "remove" { (Map<String, Integer> { "a": 1 }, "a") == Map<String, Integer> { } }
            }

            pure RemoveAliasKey(): Map<Prefix, Integer> {
              return Map<Prefix, Integer> { "a": 1 }.remove("a")
            }
            """);

        var prefixType = EmittedType(asm, "Test.IntrinsicArgumentAliases.Prefix");
        var workPrefixType = EmittedType(asm, "Test.IntrinsicArgumentAliases.WorkPrefix");
        var offsetType = EmittedType(asm, "Test.IntrinsicArgumentAliases.Offset");
        var workOffsetType = EmittedType(asm, "Test.IntrinsicArgumentAliases.WorkOffset");
        var prefix = Activator.CreateInstance(prefixType, "al")!;
        var workPrefix = Activator.CreateInstance(workPrefixType, prefix)!;
        var offset = Activator.CreateInstance(offsetType, 1L)!;
        var workOffset = Activator.CreateInstance(workOffsetType, offset)!;

        Assert.True((bool)GetFunction(asm, "Test.IntrinsicArgumentAliases", "HasPrefix")
            .Invoke(null, ["alpha", workPrefix])!);
        Assert.Equal("b", GetFunction(asm, "Test.IntrinsicArgumentAliases", "Piece")
            .Invoke(null, ["abc", workOffset]));
        Assert.Equal(TrulicMap.Empty<string, long>(),
            GetFunction(asm, "Test.IntrinsicArgumentAliases", "Without")
                .Invoke(null, [TrulicMap.Of(("al", 1L)), workPrefix]));
        Assert.Empty((System.Collections.IEnumerable)GetFunction(
            asm, "Test.IntrinsicArgumentAliases", "RemoveAliasKey").Invoke(null, [])!);
    }

    [Fact]
    public void IntrinsicArgumentTarget_KeepsItsImportedAliasIdentity()
    {
        var asm = CompileModulesToAssembly(
            """
            module Test.KeyLibrary

            type Key: String
            type Values: Map<Key, Integer>

            pure Seed(): Values
            {
              return Map<Key, Integer> { "a": 1 }

              verify "seed" { () == Map<Key, Integer> { "a": 1 } }
            }
            """,
            """
            module Test.KeyConsumer

            import Test.KeyLibrary { Values, Seed }
            type Key: Bytes

            pure WithoutA(): Values
            {
              return Seed().remove("a")

              verify "removes" { () == Seed().remove("a") }
            }
            """);

        var without = GetFunction(asm, "Test.KeyConsumer", "WithoutA")
            .Invoke(null, [])!;
        Assert.Empty((System.Collections.IEnumerable)PropertyOf(without, "Value")!);
    }

    [Fact]
    public void ImportedReduceElement_KeepsItsDeclaringTypeIdentity()
    {
        var asm = CompileModulesToAssembly(
            """
            module Test.ReduceLibrary

            type Money: String
            type Texts: List<Money>

            pure Alpha(): Money
            {
              return "alpha"

              verify "alpha" { () == "alpha" }
            }
            pure Beta(): Money
            {
              return "beta"

              verify "beta" { () == "beta" }
            }
            pure Values(): Texts
            {
              return [Alpha(), Beta()]

              verify "values" { () == [Alpha(), Beta()] }
            }
            """,
            """
            module Test.ReduceConsumer

            import Test.ReduceLibrary { Texts, Values }
            type Money: Bytes

            pure StartsWithA(): Boolean
            {
              return Values().reduce((left, _) => left).startsWith("a")

              verify "starts" { () == true }
            }
            """);

        Assert.True((bool)GetFunction(asm, "Test.ReduceConsumer", "StartsWithA")
            .Invoke(null, [])!);

        var texts = EmittedType(asm, "Test.ReduceLibrary.Texts");
        var parsed = ParseBoundary(texts, new List<object?> { "alpha", "beta" });
        Assert.True(parsed.IsSuccess, string.Join("; ", parsed.Errors));
        Assert.Equal(
            ["alpha", "beta"],
            ((System.Collections.IEnumerable)PropertyOf(parsed.Value!, "Value")!)
                .Cast<object>()
                .Select(value => value.ToString()!)
                .ToArray());

        var refused = ParseBoundary(texts, new List<object?> { 1L, true });
        Assert.False(refused.IsSuccess);
        Assert.Equal(
            [("[0]", "InvalidFormat"), ("[1]", "InvalidFormat")],
            refused.Errors.Select(error => (error.Path, error.Code)).ToArray());
    }

    [Fact]
    public void BoundaryParserDispatch_PreservesOccurrenceIdentityAcrossSupportedCompositions()
    {
        var asm = CompileModulesToAssembly(
            """
            module Test.ParserCore

            type Token: String
              check value.Length > 0 rejects InvalidToken("a token is required")
            """,
            """
            module Test.ParserLibrary

            import Test.ParserCore { Token }

            shape Box<T> { Value: T }

            type BuiltInTexts: List<String>
            type TokenTexts: List<Token>
            type BuiltInBox: Box<String>
            type TokenBox: Box<Token>
            type BuiltInText: String
            type TokenCopy: Token
            """,
            """
            module Test.ParserConsumer

            import Test.ParserLibrary {
              BuiltInTexts,
              TokenTexts,
              BuiltInBox,
              TokenBox,
              BuiltInText,
              TokenCopy
            }

            type Money: Bytes
            type Token: Bytes
            """);

        var builtInTexts = ParseBoundary(
            EmittedType(asm, "Test.ParserLibrary.BuiltInTexts"),
            new List<object?> { "alpha", "beta" });
        Assert.True(builtInTexts.IsSuccess, string.Join("; ", builtInTexts.Errors));
        Assert.Equal(
            ["alpha", "beta"],
            ((System.Collections.IEnumerable)PropertyOf(builtInTexts.Value!, "Value")!)
                .Cast<string>()
                .ToArray());

        var tokenTexts = ParseBoundary(
            EmittedType(asm, "Test.ParserLibrary.TokenTexts"),
            new List<object?> { "alpha", "beta" });
        Assert.True(tokenTexts.IsSuccess, string.Join("; ", tokenTexts.Errors));
        Assert.Equal(
            ["alpha", "beta"],
            ((System.Collections.IEnumerable)PropertyOf(tokenTexts.Value!, "Value")!)
                .Cast<object>()
                .Select(token => (string)PropertyOf(token, "Value")!)
                .ToArray());

        var builtInBox = ParseBoundary(
            EmittedType(asm, "Test.ParserLibrary.BuiltInBox"),
            new Dictionary<string, object?> { ["Value"] = "alpha" });
        Assert.True(builtInBox.IsSuccess, string.Join("; ", builtInBox.Errors));
        Assert.Equal("alpha", PropertyOf(PropertyOf(builtInBox.Value!, "Value")!, "Value"));

        var tokenBox = ParseBoundary(
            EmittedType(asm, "Test.ParserLibrary.TokenBox"),
            new Dictionary<string, object?> { ["Value"] = "alpha" });
        Assert.True(tokenBox.IsSuccess, string.Join("; ", tokenBox.Errors));
        Assert.Equal(
            "alpha",
            PropertyOf(PropertyOf(PropertyOf(tokenBox.Value!, "Value")!, "Value")!, "Value"));

        var builtInText = ParseBoundary(
            EmittedType(asm, "Test.ParserLibrary.BuiltInText"), "alpha");
        Assert.True(builtInText.IsSuccess, string.Join("; ", builtInText.Errors));
        Assert.Equal("alpha", PropertyOf(builtInText.Value!, "Value"));

        var tokenCopy = ParseBoundary(
            EmittedType(asm, "Test.ParserLibrary.TokenCopy"), "alpha");
        Assert.True(tokenCopy.IsSuccess, string.Join("; ", tokenCopy.Errors));
        Assert.Equal("alpha", PropertyOf(PropertyOf(tokenCopy.Value!, "Value")!, "Value"));

        var invalidTokens = ParseBoundary(
            EmittedType(asm, "Test.ParserLibrary.TokenTexts"),
            new List<object?> { "", "" });
        Assert.False(invalidTokens.IsSuccess);
        Assert.Equal(
            [("[0]", "InvalidToken"), ("[1]", "InvalidToken")],
            invalidTokens.Errors.Select(error => (error.Path, error.Code)).ToArray());
    }

    [Fact]
    public void BoundaryParserTargetQualification_ExecutesScalarAndListFieldNameCollisions()
    {
        var asm = CompileToAssembly("""
            module Test.ParserFieldCollision

            shape Entry { Amount: Decimal }
            shape ScalarShadow { Entry: Entry }
            shape ListShadow { Entry: List<Entry> }
            """);

        var scalar = ParseBoundary(
            EmittedType(asm, "Test.ParserFieldCollision.ScalarShadow"),
            new Dictionary<string, object?>
            {
                ["Entry"] = new Dictionary<string, object?> { ["Amount"] = 1.5m },
            });
        Assert.True(scalar.IsSuccess, string.Join("; ", scalar.Errors));
        Assert.Equal(
            1.5m,
            PropertyOf(PropertyOf(scalar.Value!, "Entry")!, "Amount"));

        var list = ParseBoundary(
            EmittedType(asm, "Test.ParserFieldCollision.ListShadow"),
            new Dictionary<string, object?>
            {
                ["Entry"] = new List<object?>
                {
                    new Dictionary<string, object?> { ["Amount"] = 1.5m },
                    new Dictionary<string, object?> { ["Amount"] = 2.5m },
                },
            });
        Assert.True(list.IsSuccess, string.Join("; ", list.Errors));
        Assert.Equal(
            [1.5m, 2.5m],
            ((System.Collections.IEnumerable)PropertyOf(list.Value!, "Entry")!)
                .Cast<object>()
                .Select(entry => (decimal)PropertyOf(entry, "Amount")!)
                .ToArray());
    }

    private static (bool IsSuccess, object? Value, IReadOnlyList<ParseError> Errors) ParseBoundary(
        Type type, object? input)
    {
        var result = InvokeStatic(type, "Parse", input)!;
        var isSuccess = (bool)PropertyOf(result, "IsSuccess")!;
        return (
            isSuccess,
            isSuccess ? PropertyOf(result, "Value") : null,
            ((System.Collections.IEnumerable)PropertyOf(result, "Errors")!)
                .Cast<ParseError>()
                .ToList());
    }

    private static Type EmittedType(Assembly asm, string fullName) =>
        asm.GetType(fullName)
        ?? throw new InvalidOperationException($"Type '{fullName}' not found in emitted assembly");

    private static object? InvokeStatic(Type type, string method, params object?[] args)
    {
        var candidates = type.GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.Name == method && m.GetParameters().Length == args.Length)
            .ToList();
        var methodInfo = candidates.Count == 1
            ? candidates[0]
            : candidates.FirstOrDefault(m =>
                Enumerable.Range(0, args.Length).All(i =>
                    args[i] is null
                        ? !m.GetParameters()[i].ParameterType.IsValueType
                        : m.GetParameters()[i].ParameterType.IsInstanceOfType(args[i])))
            ?? candidates.FirstOrDefault(m => m.GetParameters().Length > 0 && m.GetParameters()[0].ParameterType == typeof(object))
            ?? throw new InvalidOperationException($"Static method '{method}' not found on '{type}'");
        return UnwrapReflectionException(() => methodInfo.Invoke(null, args));
    }

    private static object? StaticMember(Type type, string name)
    {
        var field = type.GetField(name, BindingFlags.Public | BindingFlags.Static);
        if (field is not null) return UnwrapReflectionException(() => field.GetValue(null));
        var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException($"Static member '{name}' not found on '{type}'");
        return UnwrapReflectionException(() => property.GetValue(null));
    }

    private static object? PropertyOf(object instance, string name)
    {
        var property = instance.GetType().GetProperty(name)
            ?? throw new InvalidOperationException($"Property '{name}' not found on '{instance.GetType()}'");
        return UnwrapReflectionException(() => property.GetValue(instance));
    }

    /// <summary>
    /// Reflection wraps exceptions thrown by the invoked member in
    /// <see cref="TargetInvocationException"/>; rethrowing the inner
    /// exception with its original stack trace makes a generated-code
    /// failure surface in the test report as the actual exception
    /// rather than a reflection wrapper.
    /// </summary>
    private static object? UnwrapReflectionException(Func<object?> action)
    {
        try
        {
            return action();
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw; // unreachable
        }
    }

    // -----------------------------------------------------------------
    // Emitter correctness sweep round-trips (#465, #502): compile AND run
    // the repro shapes, asserting the produced values.
    // -----------------------------------------------------------------

    [Fact]
    public void KeywordNamedBindings_ExecuteCorrectly()
    {
        var asm = CompileToAssembly("""
            module Test.Kw

            pure Handle(event: String): String {
              let lock = event
              return lock
            }
            """);

        var method = GetFunction(asm, "Test.Kw", "Handle");
        Assert.Equal("payload", (string)method.Invoke(null, ["payload"])!);
    }

    [Fact]
    public void IntegerLiteralAboveIntRange_ComputesIn64Bits()
    {
        var asm = CompileToAssembly("""
            module Test.Big

            pure Grow(x: Integer): Integer {
              let base = 3000000000
              return base + x
            }
            """);

        var method = GetFunction(asm, "Test.Big", "Grow");
        Assert.Equal(3_000_000_001L, (long)method.Invoke(null, [1L])!);
    }

    [Fact]
    public void EmptyListLiteral_ReturnsEmptyTrulicList()
    {
        var asm = CompileToAssembly("""
            module Test.Empty

            pure NoItems(): List<Integer> {
              return []
            }
            """);

        var method = GetFunction(asm, "Test.Empty", "NoItems");
        var result = (TrulicList<long>)method.Invoke(null, [])!;
        Assert.Equal(0, result.Length);
    }

    [Fact]
    public void ListLiteral_LandsAtDeclared64BitWidth()
    {
        var asm = CompileToAssembly("""
            module Test.Widths

            pure Items(): List<Integer> {
              return [1, 2, 3]
            }
            """);

        var method = GetFunction(asm, "Test.Widths", "Items");
        var result = (TrulicList<long>)method.Invoke(null, [])!;
        Assert.Equal(3, result.Length);
    }

    [Fact]
    public void TwoHeadCalls_EvaluateIndependently()
    {
        var asm = CompileToAssembly("""
            module Test.Heads

            pure SameHead(a: List<Integer>, b: List<Integer>): Boolean {
              return a.FirstOrNone == b.FirstOrNone
            }
            """);

        var method = GetFunction(asm, "Test.Heads", "SameHead");
        var xs = TrulicList.Of(1L, 2L);
        var ys = TrulicList.Of(1L, 9L);
        var zs = TrulicList.Of(5L);
        Assert.True((bool)method.Invoke(null, [xs, ys])!);
        Assert.False((bool)method.Invoke(null, [xs, zs])!);
    }

    [Fact]
    public void WithExpressionOperand_ComparesAgainstWithResult()
    {
        // `q == (p with { X: 1 })` — the regrouped emission compared
        // (q == p) first and then applied `with` to a bool.
        var asm = CompileToAssembly("""
            module Test.WithRt

            shape Pt {
              X: Integer
            }

            pure MatchesBumped(p: Pt, q: Pt): Boolean {
              return q == (p with { X: 1 })
            }
            """);

        var ptType = asm.GetType("Test.WithRt.Pt")!;
        var make = (long x) => Activator.CreateInstance(ptType, x)!;
        var method = GetFunction(asm, "Test.WithRt", "MatchesBumped");

        Assert.True((bool)method.Invoke(null, [make(7), make(1)])!);
        Assert.False((bool)method.Invoke(null, [make(7), make(7)])!);
    }

    // -----------------------------------------------------------------
    // #370 — a read model's error channel. A `handles` group that declares a
    // `rejects` contract folds as Result<State, E> and SHORT-CIRCUITS on the
    // first rejection: the events after it are never applied.
    // -----------------------------------------------------------------

    // A read model whose group declares a `rejects` contract (#744),
    // re-expressed from a rejecting projection (D5): each refusing fact is a
    // `check` that never passes.
    private const string ShortCircuitReadModel = """
        module Test.Proj

        error FoldError {
          SecondFailed
          ThirdFailed
        }

        union Tick {
          Add(N: Integer)
          Bad
          Worse
        }

        shape Counter {
          Total: Integer

          transitions {
            init { Total: 0 }

            Tick {
              Add evt: _ => with { Total: Total + evt.N }
              Bad: _ => unchanged
                check false rejects FoldError.SecondFailed
              Worse: _ => unchanged
                check false rejects FoldError.ThirdFailed
            }
          }
        }
        """;

    private static object InvokeReplay(Assembly asm, params object[] events)
    {
        var reducer = asm.GetType("Test.Proj.CounterTransitions")
            ?? throw new InvalidOperationException("CounterTransitions not emitted");
        var eventType = asm.GetType("Test.Proj.Tick")!;
        var replay = reducer.GetMethod("Replay", [typeof(IEnumerable<>).MakeGenericType(eventType)])
            ?? throw new InvalidOperationException("Replay(IEnumerable<Tick>) not emitted");
        var array = Array.CreateInstance(eventType, events.Length);
        for (var i = 0; i < events.Length; i++)
            array.SetValue(events[i], i);
        return replay.Invoke(null, [array])!;
    }

    [Fact]
    public void RejectingReadModel_Replay_ShortCircuitsOnTheFirstRejection()
    {
        var asm = CompileToAssembly(ShortCircuitReadModel);
        var tick = asm.GetType("Test.Proj.Tick")!;
        var add = (long n) => tick.GetMethod("Add")!.Invoke(null, [n])!;
        var bad = tick.GetField("Bad")!.GetValue(null)!;
        var worse = tick.GetField("Worse")!.GetValue(null)!;

        // 2nd of 3 events rejects: the fold must stop there. If the third were
        // still applied the error would be ThirdFailed, not SecondFailed.
        var outcome = InvokeReplay(asm, add(1), bad, worse);
        var type = outcome.GetType();
        Assert.True((bool)type.GetProperty("IsError")!.GetValue(outcome)!);
        var error = type.GetProperty("Error")!.GetValue(outcome)!;
        Assert.Equal("SecondFailed", error.GetType().Name);
    }

    [Fact]
    public void RejectingReadModel_Replay_FoldsEveryEventWhenNoneReject()
    {
        var asm = CompileToAssembly(ShortCircuitReadModel);
        var tick = asm.GetType("Test.Proj.Tick")!;
        var add = (long n) => tick.GetMethod("Add")!.Invoke(null, [n])!;

        var outcome = InvokeReplay(asm, add(1), add(10), add(100));
        var type = outcome.GetType();
        Assert.True((bool)type.GetProperty("IsOk")!.GetValue(outcome)!);
        var state = type.GetProperty("Value")!.GetValue(outcome)!;
        Assert.Equal(111L, state.GetType().GetProperty("Total")!.GetValue(state));
    }

    [Fact]
    public void RejectingReadModel_Apply_ReturnsResultPerStep()
    {
        var asm = CompileToAssembly(ShortCircuitReadModel);
        var reducer = asm.GetType("Test.Proj.CounterTransitions")!;
        var tick = asm.GetType("Test.Proj.Tick")!;
        var initial = reducer.GetProperty("Initial")!.GetValue(null)!;
        var apply = reducer.GetMethod("Apply")!;

        var ok = apply.Invoke(null, [initial, tick.GetMethod("Add")!.Invoke(null, [5L])!])!;
        Assert.True((bool)ok.GetType().GetProperty("IsOk")!.GetValue(ok)!);

        var err = apply.Invoke(null, [initial, tick.GetField("Bad")!.GetValue(null)!])!;
        Assert.True((bool)err.GetType().GetProperty("IsError")!.GetValue(err)!);
    }

    [Fact]
    public void TotalReadModel_KeepsBareStateSurface_AndGainsReplay()
    {
        // Without a contract the fold stays total: Apply returns the state
        // itself (no Result wrapper) and Replay is the plain left fold.
        // Re-expressed from a projection (#744, D5).
        var asm = CompileToAssembly("""
            module Test.Total

            union Tick {
              Add(N: Integer)
            }

            shape Counter {
              Total: Integer

              transitions {
                init { Total: 0 }

                Tick {
                  Add evt: _ => with { Total: Total + evt.N }
                }
              }
            }
            """);

        var reducer = asm.GetType("Test.Total.CounterTransitions")!;
        var counter = asm.GetType("Test.Total.Counter")!;
        var tick = asm.GetType("Test.Total.Tick")!;
        Assert.Equal(counter, reducer.GetMethod("Apply")!.ReturnType);

        var replay = reducer.GetMethod("Replay", [typeof(IEnumerable<>).MakeGenericType(tick)])!;
        Assert.Equal(counter, replay.ReturnType);

        var add = (long n) => tick.GetMethod("Add")!.Invoke(null, [n])!;
        var events = Array.CreateInstance(tick, 2);
        events.SetValue(add(3), 0);
        events.SetValue(add(4), 1);
        var state = replay.Invoke(null, [events])!;
        Assert.Equal(7L, counter.GetProperty("Total")!.GetValue(state));
    }
}
