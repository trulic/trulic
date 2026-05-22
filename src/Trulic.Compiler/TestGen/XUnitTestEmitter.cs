using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;

namespace Trulic.Compiler.TestGen;

/// <summary>
/// Generates xUnit test classes from verify blocks in a Trulic module.
/// Each function with verify blocks produces a test class; each assertion becomes a [Fact] method.
/// </summary>
public static class XUnitTestEmitter
{
    public static IEnumerable<(string HintName, string SourceText)> Emit(ModuleDecl module)
    {
        module = UfcsRewriter.RewriteModule(module);
        var ns = module.Name.Replace(".", "_");
        var functionsClass = module.Name.Split('.').Last() + "Functions";
        var functions = module.Declarations.OfType<FunctionDecl>()
            .Where(f => f.VerifyBlocks.Count > 0);

        foreach (var func in functions)
        {
            var sb = new StringBuilder();
            EmitFileHeader(sb, ns, module);
            EmitTestClass(sb, func, module, functionsClass);
            sb.AppendLine("}");

            var hintName = $"{ns}.{func.Name}Tests.g.cs";
            yield return (hintName, sb.ToString());
        }
    }

    private static void EmitFileHeader(StringBuilder sb, string ns, ModuleDecl module)
    {
        sb.AppendLine("using System;");
        sb.AppendLine("using System.Collections.Generic;");
        sb.AppendLine("using Xunit;");
        sb.AppendLine("using Trulic.Runtime;");
        // The host code lives in the module namespace: `using` it for the
        // emitted domain types (errors, events) that assertions reference,
        // and `using static` the <LastSegment>Functions class so the bare
        // function calls resolve.
        var functionsClass = module.Name.Split('.').Last() + "Functions";
        sb.AppendLine($"using {module.Name};");
        sb.AppendLine($"using static {module.Name}.{functionsClass};");
        sb.AppendLine();
        sb.AppendLine($"namespace {ns}.Tests;");
        sb.AppendLine();
    }

    private static void EmitTestClass(
        StringBuilder sb, FunctionDecl func, ModuleDecl module, string functionsClass)
    {
        sb.AppendLine($"public class {func.Name}Tests");
        sb.AppendLine("{");

        foreach (var block in func.VerifyBlocks)
        {
            for (int i = 0; i < block.Assertions.Count; i++)
            {
                var assertion = block.Assertions[i];
                var testName = SanitizeTestName(block.Name);
                if (block.Assertions.Count > 1)
                    testName += $"_Case{i + 1}";

                EmitTestMethod(sb, func, assertion, testName, module, functionsClass);
            }
        }
    }

    private static void EmitTestMethod(
        StringBuilder sb,
        FunctionDecl func,
        VerifyAssertion assertion,
        string testName,
        ModuleDecl module,
        string functionsClass)
    {
        sb.AppendLine("    [Fact]");
        sb.AppendLine($"    public void {testName}()");
        sb.AppendLine("    {");

        // Build argument list from inputs
        var args = new List<string>();
        var capabilityArgs = new List<(string Name, string Value)>();

        foreach (var input in assertion.Inputs)
        {
            switch (input)
            {
                case FieldAssignment fa:
                    // Capability input like Moment: "2026-01-20T12:00:00Z"
                    capabilityArgs.Add((fa.Path[0], EmitValue(fa.Value)));
                    break;
                default:
                    args.Add(EmitValue(input));
                    break;
            }
        }

        // Emit capability variable declarations
        foreach (var (name, value) in capabilityArgs)
        {
            sb.AppendLine($"        var {CommonEmitter.ToCamelCase(name)} = {value};");
        }

        // Build the function call
        var allArgs = new List<string>(args);
        foreach (var (name, _) in capabilityArgs)
            allArgs.Add(CommonEmitter.ToCamelCase(name));

        // Qualify the call with the declaring class: functions are emitted
        // as C# extension methods, which `using static` does not import as
        // plain static names — `ClassName.Method(...)` resolves regardless.
        var callExpr = $"{functionsClass}.{func.Name}({string.Join(", ", allArgs)})";

        // Determine if function returns a Result (has rejects)
        var returnsResult = func.Rejects is not null;
        var expected = assertion.Expected;

        if (expected.RejectsValue is not null)
        {
            EmitRejectsAssertion(sb, callExpr, expected.RejectsValue, func);
        }
        else if (expected.EmitsValues is not null)
        {
            EmitEmitsAssertion(sb, callExpr, expected, func, returnsResult);
        }
        else if (expected.EqualityValue is not null && expected.TaggedWith is not null)
        {
            EmitTaggedAssertion(sb, callExpr, expected.EqualityValue, expected.TaggedWith, returnsResult);
        }
        else if (expected.EqualityValue is not null)
        {
            EmitEqualityAssertion(sb, callExpr, expected.EqualityValue, returnsResult);
        }
        else if (expected.PatternFields is not null)
        {
            EmitPatternAssertion(sb, callExpr, expected.PatternFields, returnsResult);
        }

        sb.AppendLine("    }");
        sb.AppendLine();
    }

    private static void EmitEqualityAssertion(
        StringBuilder sb, string callExpr, AstNode expectedValue, bool returnsResult)
    {
        var expected = EmitValue(expectedValue);

        if (returnsResult)
        {
            sb.AppendLine($"        var result = {callExpr};");
            sb.AppendLine("        Assert.True(result.IsOk);");
            sb.AppendLine($"        Assert.Equal({expected}, result.Value);");
        }
        else
        {
            sb.AppendLine($"        var result = {callExpr};");
            sb.AppendLine($"        Assert.Equal({expected}, result);");
        }
    }

    private static void EmitPatternAssertion(
        StringBuilder sb, string callExpr, IReadOnlyList<FieldAssignment> fields, bool returnsResult)
    {
        sb.AppendLine($"        var result = {callExpr};");

        if (returnsResult)
        {
            sb.AppendLine("        Assert.True(result.IsOk);");
            sb.AppendLine("        var value = result.Value;");
        }
        else
        {
            sb.AppendLine("        var value = result;");
        }

        foreach (var field in fields)
        {
            var path = string.Join(".", field.Path);
            var expected = EmitValue(field.Value);
            sb.AppendLine($"        Assert.Equal({expected}, value.{path});");
        }
    }

    // Union/error variants emit as nested records suffixed `_` (e.g.
    // `OrderError.NotFound_`); the unsuffixed name is the static factory
    // member, so `Assert.IsType<...>` must target the suffixed record type.
    private static string VariantRecordType(string variantTypeName) => variantTypeName + "_";

    private static void EmitRejectsAssertion(
        StringBuilder sb, string callExpr, AstNode rejectsValue, FunctionDecl func)
    {
        sb.AppendLine($"        var result = {callExpr};");
        sb.AppendLine("        Assert.True(result.IsError);");

        var errorType = EmitValue(rejectsValue);
        // If it's a qualified name like OrderError.InvalidPayment, check the variant type
        if (rejectsValue is QualifiedIdentifierExpr qid && qid.Parts.Count >= 2)
        {
            var variantName = qid.Parts[^1];
            var errorTypeName = string.Join(".", qid.Parts.Take(qid.Parts.Count - 1));
            sb.AppendLine($"        Assert.IsType<{errorTypeName}.{VariantRecordType(variantName)}>(result.Error);");
        }
        else if (rejectsValue is CallExpr call && call.Target is QualifiedIdentifierExpr callQid)
        {
            var variantName = callQid.Parts[^1];
            var errorTypeName = string.Join(".", callQid.Parts.Take(callQid.Parts.Count - 1));
            sb.AppendLine($"        Assert.IsType<{errorTypeName}.{VariantRecordType(variantName)}>(result.Error);");
        }
    }

    private static void EmitEmitsAssertion(
        StringBuilder sb, string callExpr, VerifyExpectation expected, FunctionDecl func, bool returnsResult)
    {
        // The intent-capable shape is DomainOutcome<T> on the success path,
        // wrapped in Result<DomainOutcome<T>, E> when the function rejects.
        // Verify blocks with `emits [...]` only describe the success path
        // (rejections are intent-free), so unwrap the Result first.
        sb.AppendLine($"        var __outcome = {callExpr};");
        string outcomeVar;
        if (returnsResult)
        {
            sb.AppendLine("        Assert.True(__outcome.IsOk);");
            outcomeVar = "__outcome.Value";
        }
        else
        {
            outcomeVar = "__outcome";
        }
        sb.AppendLine($"        var result = {outcomeVar}.Result;");
        // Materialize via the typed List<T> constructor so the generated
        // test file does not need a `using System.Linq;` directive — keeps
        // host projects with strict unused-using analyzers happy.
        sb.AppendLine($"        var events = new List<IDomainEvent>({outcomeVar}.Events);");

        if (expected.EqualityValue is not null)
        {
            var expectedVal = EmitValue(expected.EqualityValue);
            sb.AppendLine($"        Assert.Equal({expectedVal}, result);");
        }

        var emitsValues = expected.EmitsValues!;
        sb.AppendLine($"        Assert.Equal({emitsValues.Count}, events.Count);");

        for (int i = 0; i < emitsValues.Count; i++)
        {
            var evt = emitsValues[i];
            if (evt is ConstructExpr construct)
            {
                var typeName = CommonEmitter.ResolveType(construct.Type);
                sb.AppendLine($"        var evt{i} = Assert.IsType<{VariantRecordType(typeName)}>(events[{i}]);");

                foreach (var field in construct.Assignments)
                {
                    var path = string.Join(".", field.Path);
                    var value = EmitValue(field.Value);
                    sb.AppendLine($"        Assert.Equal({value}, evt{i}.{path});");
                }
            }
            else if (evt is QualifiedIdentifierExpr qid)
            {
                var typeName = string.Join(".", qid.Parts);
                sb.AppendLine($"        Assert.IsType<{VariantRecordType(typeName)}>(events[{i}]);");
            }
        }
    }

    private static void EmitTaggedAssertion(
        StringBuilder sb, string callExpr, AstNode expectedValue,
        IReadOnlyList<TagApplication> tags, bool returnsResult)
    {
        var expected = EmitValue(expectedValue);

        sb.AppendLine($"        var result = {callExpr};");
        if (returnsResult)
        {
            sb.AppendLine("        Assert.True(result.IsOk);");
            sb.AppendLine($"        Assert.Equal({expected}, result.Value);");
        }
        else
        {
            sb.AppendLine($"        Assert.Equal({expected}, result);");
        }

        // Tag propagation assertions (compile-time metadata — verified structurally)
        var tagNames = string.Join(", ", tags.Select(t => $"\"{t.Name}\""));
        sb.AppendLine($"        // Tagged: [{tagNames}]");
    }

    private static string EmitValue(AstNode node)
    {
        return node switch
        {
            LiteralExpr lit => EmitLiteral(lit),
            QualifiedIdentifierExpr qid => EmitQualifiedIdentifier(qid),
            IdentifierExpr id => id.Name,
            ConstructExpr construct => EmitConstruct(construct),
            WithExpr withExpr => EmitWithExpr(withExpr),
            CallExpr call => EmitCallExpr(call),
            SomeExpr some => $"Option.Some({EmitValue(some.Value)})",
            NoneExpr _ => "Option.None",
            ListExpr list => EmitListExpr(list),
            BinaryExpr bin => $"({EmitValue(bin.Left)} {CommonEmitter.MapOperator(bin.Operator)} {EmitValue(bin.Right)})",
            UnaryExpr unary => $"{CommonEmitter.MapOperator(unary.Operator)}{EmitValue(unary.Operand)}",
            MemberAccessExpr member => $"{EmitValue(member.Object)}.{member.MemberName}",
            _ => node.ToString() ?? "/* unsupported */"
        };
    }

    private static string EmitLiteral(LiteralExpr lit)
    {
        return lit.Kind switch
        {
            LiteralKind.String => $"\"{lit.RawValue}\"",
            LiteralKind.Integer => lit.RawValue,
            LiteralKind.Decimal => $"{lit.RawValue}m",
            LiteralKind.Boolean => lit.RawValue.ToLowerInvariant(),
            LiteralKind.None => "null",
            LiteralKind.HexByte => lit.RawValue,
            _ => lit.RawValue
        };
    }

    private static string EmitQualifiedIdentifier(QualifiedIdentifierExpr qid)
    {
        // Example references like Order.Draft become the static property name
        return string.Join(".", qid.Parts);
    }

    private static string EmitConstruct(ConstructExpr construct)
    {
        var typeName = CommonEmitter.ResolveType(construct.Type);
        if (construct.Assignments.Count == 0)
            return $"new {typeName}()";

        var fields = string.Join(", ",
            construct.Assignments.Select(a =>
                $"{string.Join(".", a.Path)}: {EmitValue(a.Value)}"));
        return $"new {typeName}({fields})";
    }

    private static string EmitWithExpr(WithExpr withExpr)
    {
        var baseExpr = EmitValue(withExpr.Base);
        var parts = new List<string>();
        foreach (var node in withExpr.Assignments)
        {
            if (node is FieldAssignment a)
                parts.Add($"{string.Join(".", a.Path)} = {EmitValue(a.Value)}");
            else if (node is IndexedFieldAssignment)
                throw new NotSupportedException(
                    "Indexed field updates in with-expressions are not yet supported by the xUnit test generator.");
        }
        return $"{baseExpr} with {{ {string.Join(", ", parts)} }}";
    }

    private static string EmitCallExpr(CallExpr call)
    {
        var target = EmitValue(call.Target);
        var callArgs = string.Join(", ", call.Arguments.Select(EmitValue));
        return $"{target}({callArgs})";
    }

    private static string EmitListExpr(ListExpr list)
    {
        var elements = string.Join(", ", list.Elements.Select(EmitValue));
        return $"new[] {{ {elements} }}";
    }

    private static string SanitizeTestName(string name)
    {
        var sb = new StringBuilder();
        foreach (var ch in name)
        {
            if (char.IsLetterOrDigit(ch))
                sb.Append(ch);
            else if (ch == ' ' && sb.Length > 0 && sb[^1] != '_')
                sb.Append('_');
        }
        return sb.ToString();
    }
}
