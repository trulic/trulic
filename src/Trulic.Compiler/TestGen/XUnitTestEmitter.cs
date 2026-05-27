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
    /// <summary>
    /// Emit xUnit test files for the verify blocks in <paramref name="module"/>.
    /// When <paramref name="allModules"/> is provided, cross-module symbol
    /// resolution kicks in — currently used by projection verify generation
    /// to resolve event variants declared in an imported module and to emit
    /// the imported namespace as a <c>using</c> directive so the generated
    /// tests compile. When omitted, only declarations in <paramref name="module"/>
    /// are visible (back-compat for single-module callers).
    /// </summary>
    public static IEnumerable<(string HintName, string SourceText)> Emit(
        ModuleDecl module, IReadOnlyList<ModuleDecl>? allModules = null)
    {
        module = UfcsRewriter.RewriteModule(module);
        var ns = module.Name.Replace(".", "_");
        var functionsClass = module.Name.Split('.').Last() + "Functions";
        var functions = module.Declarations.OfType<FunctionDecl>()
            .Where(f => f.VerifyBlocks.Count > 0);
        var importedModules = ResolveImportedModules(module, allModules);

        foreach (var func in functions)
        {
            var sb = new StringBuilder();
            EmitFileHeader(sb, ns, module, importedModules);
            EmitTestClass(sb, func, module, functionsClass);
            sb.AppendLine("}");

            var hintName = $"{ns}.{func.Name}Tests.g.cs";
            yield return (hintName, sb.ToString());
        }

        foreach (var (declName, transitions) in TransitionDeclsWithVerify(module))
        {
            var sb = new StringBuilder();
            EmitFileHeader(sb, ns, module, importedModules);
            EmitTransitionTestClass(sb, declName, transitions, module);
            sb.AppendLine("}");

            yield return ($"{ns}.{declName}TransitionsTests.g.cs", sb.ToString());
        }

        foreach (var projection in module.Declarations.OfType<ProjectionDecl>()
            .Where(p => p.VerifyBlocks.Count > 0))
        {
            var sb = new StringBuilder();
            EmitFileHeader(sb, ns, module, importedModules);
            EmitProjectionTestClass(sb, projection, module, importedModules);
            sb.AppendLine("}");

            yield return ($"{ns}.{projection.Name}ProjectionTests.g.cs", sb.ToString());
        }
    }

    /// <summary>
    /// Resolve the subset of <paramref name="allModules"/> referenced by
    /// <paramref name="module"/>'s import list. Returns an empty list when
    /// <paramref name="allModules"/> is null (single-module compilation).
    /// </summary>
    private static IReadOnlyList<ModuleDecl> ResolveImportedModules(
        ModuleDecl module, IReadOnlyList<ModuleDecl>? allModules)
    {
        if (allModules is null || module.Imports.Count == 0)
            return Array.Empty<ModuleDecl>();
        var lookup = allModules
            .Where(m => !ReferenceEquals(m, module))
            .ToDictionary(m => m.Name);
        return module.Imports
            .Select(i => lookup.TryGetValue(i.ModulePath, out var m) ? m : null)
            .Where(m => m is not null)
            .Select(m => m!)
            .ToList();
    }

    /// <summary>Shapes and entities whose transitions block carries verify blocks.</summary>
    private static IEnumerable<(string Name, TransitionsBlock Transitions)> TransitionDeclsWithVerify(
        ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
        {
            var (name, transitions) = decl switch
            {
                ShapeDecl s => (s.Name, s.Transitions),
                EntityDecl e => (e.Name, e.Transitions),
                _ => (null, null),
            };
            if (name is not null && transitions is { VerifyBlocks.Count: > 0 })
                yield return (name, transitions);
        }
    }

    private static void EmitTransitionTestClass(
        StringBuilder sb, string declName, TransitionsBlock transitions, ModuleDecl module)
    {
        sb.AppendLine($"public class {declName}TransitionsTests");
        sb.AppendLine("{");

        foreach (var block in transitions.VerifyBlocks)
        {
            for (int i = 0; i < block.Assertions.Count; i++)
            {
                var testName = SanitizeTestName(block.Name);
                if (block.Assertions.Count > 1)
                    testName += $"_Case{i + 1}";
                EmitTransitionTestMethod(sb, declName, transitions, block.Assertions[i], testName, module);
            }
        }
    }

    /// <summary>
    /// A transition verify case is a call to a <c>{Decl}Transitions</c> method
    /// (which returns <c>Result&lt;Decl, object&gt;</c>), followed by an
    /// equality, pattern, or rejection expectation against that result.
    /// </summary>
    private static void EmitTransitionTestMethod(
        StringBuilder sb, string declName, TransitionsBlock transitions,
        VerifyAssertion assertion, string testName, ModuleDecl module)
    {
        sb.AppendLine("    [Fact]");
        sb.AppendLine($"    public void {testName}()");
        sb.AppendLine("    {");

        var call = (CallExpr)assertion.Inputs[0];
        var transitionName = ((IdentifierExpr)call.Target).Name;
        var entry = transitions.Entries.FirstOrDefault(e => e.Name == transitionName);
        var emittedArgs = new List<string>();
        var positionalIndex = 0;
        foreach (var arg in call.Arguments)
        {
            if (arg is FieldAssignment fa)
            {
                emittedArgs.Add($"{CommonEmitter.ToCamelCase(fa.Path[0])}: {CoerceValue(fa.Value, CapabilityTypeRef(fa.Path[0]))}");
            }
            else
            {
                var paramType = ResolveTransitionPositionalType(positionalIndex, declName, entry, transitions);
                emittedArgs.Add(CoerceValue(arg, paramType));
                positionalIndex++;
            }
        }
        var args = string.Join(", ", emittedArgs);
        var callExpr = $"{declName}Transitions.{transitionName}({args})";

        var expected = assertion.Expected;
        if (expected.RejectsValue is not null)
        {
            EmitRejectsAssertion(sb, callExpr, expected.RejectsValue);
        }
        else if (expected.PatternFields is not null)
        {
            sb.AppendLine($"        var result = {callExpr};");
            sb.AppendLine("        Assert.True(result.IsOk);");
            sb.AppendLine("        var value = result.Value;");
            foreach (var field in expected.PatternFields)
            {
                var fieldType = ResolvePathType(module, declName, field.Path);
                sb.AppendLine($"        {EmitEqual(field.Value, fieldType, $"value.{MapPath(field.Path)}")}");
            }
        }
        else if (expected.EqualityValue is not null)
        {
            sb.AppendLine($"        var result = {callExpr};");
            sb.AppendLine("        Assert.True(result.IsOk);");
            sb.AppendLine($"        {EmitEqual(expected.EqualityValue, null, "result.Value")}");
        }

        sb.AppendLine("    }");
        sb.AppendLine();
    }

    /// <summary>
    /// Resolves the declared type of a positional argument to an emitted
    /// transition method. Position 0 is the entity itself; positions
    /// 1..(N+M) cover the transition's declared parameters followed by the
    /// trailing capability parameters in declaration order. Returns null
    /// when no entry matches or the position is out of range (the caller
    /// then falls back to uncoerced emission).
    /// </summary>
    private static TypeRef? ResolveTransitionPositionalType(
        int positionalIndex, string declName, TransitionEntry? entry, TransitionsBlock transitions)
    {
        if (positionalIndex == 0)
            return TypeRef.Simple(declName);
        if (entry is null)
            return null;
        var paramOffset = positionalIndex - 1;
        if (paramOffset < entry.Params.Count)
            return entry.Params[paramOffset].Type;
        var capOffset = paramOffset - entry.Params.Count;
        return capOffset < transitions.Capabilities.Count
            ? CapabilityTypeRef(transitions.Capabilities[capOffset])
            : null;
    }

    private static void EmitProjectionTestClass(
        StringBuilder sb, ProjectionDecl projection, ModuleDecl module,
        IReadOnlyList<ModuleDecl> importedModules)
    {
        sb.AppendLine($"public class {projection.Name}ProjectionTests");
        sb.AppendLine("{");

        foreach (var block in projection.VerifyBlocks)
        {
            for (int i = 0; i < block.Assertions.Count; i++)
            {
                var testName = SanitizeTestName(block.Name);
                if (block.Assertions.Count > 1)
                    testName += $"_Case{i + 1}";
                EmitProjectionTestMethod(
                    sb, projection.Name, block.Assertions[i], testName, module, importedModules);
            }
        }
    }

    /// <summary>
    /// A projection verify case folds an event list from the projection's
    /// <c>Initial</c> state through <c>Apply</c>, then asserts the resulting
    /// state with an equality or pattern expectation.
    /// </summary>
    private static void EmitProjectionTestMethod(
        StringBuilder sb, string projectionName, VerifyAssertion assertion, string testName,
        ModuleDecl module, IReadOnlyList<ModuleDecl> importedModules)
    {
        sb.AppendLine("    [Fact]");
        sb.AppendLine($"    public void {testName}()");
        sb.AppendLine("    {");

        var events = ((ListExpr)assertion.Inputs[0]).Elements;
        sb.AppendLine($"        var state = {projectionName}Projection.Initial;");
        foreach (var evt in events)
            sb.AppendLine(
                $"        state = {projectionName}Projection.Apply(state, {EmitProjectionEvent(evt, module, importedModules)});");

        var expected = assertion.Expected;
        if (expected.PatternFields is not null)
        {
            foreach (var field in expected.PatternFields)
            {
                var fieldType = ResolvePathType(module, projectionName, field.Path);
                sb.AppendLine($"        {EmitEqual(field.Value, fieldType, $"state.{MapPath(field.Path)}")}");
            }
        }
        else if (expected.EqualityValue is not null)
        {
            sb.AppendLine($"        {EmitEqual(expected.EqualityValue, null, "state")}");
        }

        sb.AppendLine("    }");
        sb.AppendLine();
    }

    /// <summary>
    /// Emits an event value for a projection fold. A braced event literal
    /// (<c>OrderEvent.OrderSubmitted { ... }</c>) is lowered to the union's
    /// positional factory, with each field ordered by its declaration and
    /// coerced to its declared type; other forms are emitted as written.
    /// The variant lookup walks the local module first, then falls back to
    /// imported modules so a cross-module event union still emits a valid
    /// factory call.
    /// </summary>
    private static string EmitProjectionEvent(
        AstNode evt, ModuleDecl module, IReadOnlyList<ModuleDecl> importedModules)
    {
        if (evt is not ConstructExpr construct)
            return EmitValue(evt);

        var typeName = CommonEmitter.ResolveType(construct.Type);
        var parts = typeName.Split('.');
        var variant = parts.Length >= 2
            ? ResolveVariant(module, importedModules, parts[0], parts[^1])
            : null;
        if (variant is null)
            return EmitConstruct(construct);

        var byName = construct.Assignments
            .Where(a => a.Path.Count == 1)
            .ToDictionary(a => a.Path[0], a => a);
        var args = variant.Fields.Select(f =>
            byName.TryGetValue(f.Name, out var a) ? CoerceValue(a.Value, f.Type) : "default");
        return $"{typeName}({string.Join(", ", args)})";
    }

    /// <summary>
    /// Resolves a union or error variant declaration in <paramref name="module"/>
    /// first, then falls back to <paramref name="importedModules"/> so a
    /// cross-module event union (e.g. a projection in <c>Foo</c> that
    /// <c>handles Bar.OrderEvent</c>) still resolves its variants.
    /// </summary>
    private static UnionVariant? ResolveVariant(
        ModuleDecl module, IReadOnlyList<ModuleDecl> importedModules,
        string unionName, string variantName)
    {
        var local = ResolveVariantIn(module, unionName, variantName);
        if (local is not null)
            return local;
        foreach (var imported in importedModules)
        {
            var found = ResolveVariantIn(imported, unionName, variantName);
            if (found is not null)
                return found;
        }
        return null;
    }

    private static UnionVariant? ResolveVariantIn(ModuleDecl module, string unionName, string variantName)
    {
        foreach (var decl in module.Declarations)
        {
            var variants = decl switch
            {
                UnionDecl u when u.Name == unionName => u.Variants,
                ErrorDecl e when e.Name == unionName => e.Variants,
                _ => null,
            };
            if (variants is not null)
                return variants.FirstOrDefault(v => v.Name == variantName);
        }
        return null;
    }

    private static void EmitFileHeader(
        StringBuilder sb, string ns, ModuleDecl module,
        IReadOnlyList<ModuleDecl> importedModules)
    {
        sb.AppendLine("using System;");
        sb.AppendLine("using System.Collections.Generic;");
        sb.AppendLine("using Xunit;");
        sb.AppendLine("using Trulic.Runtime;");
        // The host code lives in the module namespace: `using` it for the
        // emitted domain types (errors, events) that assertions reference.
        // Function calls are class-qualified, so no `using static` is needed.
        sb.AppendLine($"using {module.Name};");
        // Imported modules contribute domain types (event unions, errors)
        // that verify blocks can reference unqualified, so add a `using`
        // for each so the generated test compiles.
        foreach (var imported in importedModules)
            sb.AppendLine($"using {imported.Name};");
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

        var paramIndex = 0;
        foreach (var input in assertion.Inputs)
        {
            switch (input)
            {
                case FieldAssignment fa:
                    // Capability input like Moment: "2026-01-20T12:00:00Z"
                    capabilityArgs.Add((fa.Path[0], CoerceValue(fa.Value, CapabilityTypeRef(fa.Path[0]))));
                    break;
                default:
                    // Positional inputs cover the declared parameters first,
                    // then the trailing capability parameters in order.
                    TypeRef? paramType = paramIndex < func.Params.Count
                        ? func.Params[paramIndex].Type
                        : paramIndex - func.Params.Count < func.Capabilities.Count
                            ? CapabilityTypeRef(func.Capabilities[paramIndex - func.Params.Count])
                            : null;
                    args.Add(CoerceValue(input, paramType));
                    paramIndex++;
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
            EmitRejectsAssertion(sb, callExpr, expected.RejectsValue);
        }
        else if (expected.EmitsValues is not null)
        {
            EmitEmitsAssertion(sb, callExpr, expected, func, returnsResult, module);
        }
        else if (expected.EqualityValue is not null && expected.TaggedWith is not null)
        {
            EmitTaggedAssertion(sb, callExpr, expected.EqualityValue, expected.TaggedWith, returnsResult, func);
        }
        else if (expected.EqualityValue is not null)
        {
            EmitEqualityAssertion(sb, callExpr, expected.EqualityValue, returnsResult, func);
        }
        else if (expected.PatternFields is not null)
        {
            EmitPatternAssertion(sb, callExpr, expected.PatternFields, returnsResult, func, module);
        }

        sb.AppendLine("    }");
        sb.AppendLine();
    }

    private static void EmitEqualityAssertion(
        StringBuilder sb, string callExpr, AstNode expectedValue, bool returnsResult, FunctionDecl func)
    {
        if (returnsResult)
        {
            sb.AppendLine($"        var result = {callExpr};");
            sb.AppendLine("        Assert.True(result.IsOk);");
            sb.AppendLine($"        {EmitEqual(expectedValue, func.ReturnType, "result.Value")}");
        }
        else
        {
            sb.AppendLine($"        var result = {callExpr};");
            sb.AppendLine($"        {EmitEqual(expectedValue, func.ReturnType, "result")}");
        }
    }

    private static void EmitPatternAssertion(
        StringBuilder sb, string callExpr, IReadOnlyList<FieldAssignment> fields,
        bool returnsResult, FunctionDecl func, ModuleDecl module)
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
            var path = MapPath(field.Path);
            var fieldType = ResolvePathType(module, func.ReturnType.Name, field.Path);
            sb.AppendLine($"        {EmitEqual(field.Value, fieldType, $"value.{path}")}");
        }
    }

    // Union/error variants emit as nested records suffixed `_` (e.g.
    // `OrderError.NotFound_`); the unsuffixed name is the static factory
    // member, so `Assert.IsType<...>` must target the suffixed record type.
    private static string VariantRecordType(string variantTypeName) => variantTypeName + "_";

    private static void EmitRejectsAssertion(
        StringBuilder sb, string callExpr, AstNode rejectsValue)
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
        StringBuilder sb, string callExpr, VerifyExpectation expected, FunctionDecl func,
        bool returnsResult, ModuleDecl module)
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
            sb.AppendLine($"        {EmitEqual(expected.EqualityValue, func.ReturnType, "result")}");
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

                // `typeName` is the qualified variant (e.g. OrderEvent.OrderSubmitted);
                // its first/last parts name the union and variant.
                var parts = typeName.Split('.');
                foreach (var field in construct.Assignments)
                {
                    var path = MapPath(field.Path);
                    var fieldType = parts.Length >= 2 && field.Path.Count == 1
                        ? ResolveVariantFieldType(module, parts[0], parts[^1], field.Path[0])
                        : null;
                    sb.AppendLine($"        {EmitEqual(field.Value, fieldType, $"evt{i}.{path}")}");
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
        IReadOnlyList<TagApplication> tags, bool returnsResult, FunctionDecl func)
    {
        sb.AppendLine($"        var result = {callExpr};");
        if (returnsResult)
        {
            sb.AppendLine("        Assert.True(result.IsOk);");
            sb.AppendLine($"        {EmitEqual(expectedValue, func.ReturnType, "result.Value")}");
        }
        else
        {
            sb.AppendLine($"        {EmitEqual(expectedValue, func.ReturnType, "result")}");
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
            MemberAccessExpr member => $"{EmitValue(member.Object)}.{MapMemberName(member.MemberName)}",
            _ => node.ToString() ?? "/* unsupported */"
        };
    }

    /// <summary>Maps a Trulic intrinsic member name to its C# equivalent.</summary>
    private static string MapMemberName(string name) => name == "length" ? "Length" : name;

    /// <summary>Joins a field path, mapping each segment's intrinsic names.</summary>
    private static string MapPath(IReadOnlyList<string> path) =>
        string.Join(".", path.Select(MapMemberName));

    /// <summary>
    /// Coerces a value whose target type is a built-in with no implicit C#
    /// conversion from the value's emitted type — a string literal into a
    /// <c>Uuid</c>/<c>DateTime</c>/<c>Date</c>/<c>Time</c>, or a list literal
    /// into <c>Bytes</c>. Other values are emitted unchanged (constrained
    /// aliases convert implicitly).
    /// </summary>
    private static string CoerceValue(AstNode value, TypeRef? targetType)
    {
        if (targetType is { Name: "Bytes" } && value is ListExpr bytesList)
            return $"new byte[] {{ {string.Join(", ", bytesList.Elements.Select(EmitValue))} }}";

        var emitted = EmitValue(value);
        if (targetType is not null && value is LiteralExpr { Kind: LiteralKind.String })
        {
            return targetType.Name switch
            {
                "Uuid" => $"new Guid({emitted})",
                "DateTime" => $"DateTimeOffset.Parse({emitted})",
                "Date" => $"DateOnly.Parse({emitted})",
                "Time" => $"TimeOnly.Parse({emitted})",
                _ => emitted,
            };
        }
        return emitted;
    }

    /// <summary>
    /// Emits an <c>Assert.Equal</c>. The expected literal is coerced to the
    /// actual's type when needed, and both sides are cast to a common
    /// primitive so xUnit's generic <c>Assert.Equal&lt;T&gt;</c> resolves and
    /// a constrained-alias actual compares through its base type.
    /// </summary>
    private static string EmitEqual(AstNode expectedNode, TypeRef? targetType, string actualExpr)
    {
        var coerced = CoerceValue(expectedNode, targetType);
        if (expectedNode is not LiteralExpr lit)
            return $"Assert.Equal({coerced}, {actualExpr});";

        var castType = lit.Kind switch
        {
            LiteralKind.Decimal => "decimal",
            // Cast integer literals to decimal too: a `Decimal`-typed actual
            // compared against an integer literal must not be truncated.
            LiteralKind.Integer => "decimal",
            LiteralKind.Boolean => "bool",
            LiteralKind.String => targetType?.Name switch
            {
                "Uuid" => "Guid",
                "DateTime" => "DateTimeOffset",
                "Date" => "DateOnly",
                "Time" => "TimeOnly",
                _ => "string",
            },
            _ => null,
        };
        return castType is null
            ? $"Assert.Equal({coerced}, {actualExpr});"
            : $"Assert.Equal(({castType})({coerced}), ({castType})({actualExpr}));";
    }

    /// <summary>Resolves a shape or entity field's declared type within the module.</summary>
    private static TypeRef? ResolveFieldType(ModuleDecl module, string typeName, string fieldName)
    {
        foreach (var decl in module.Declarations)
        {
            var fields = decl switch
            {
                ShapeDecl s when s.Name == typeName => s.Fields,
                EntityDecl e when e.Name == typeName => e.Fields,
                _ => null,
            };
            if (fields is not null)
                return fields.FirstOrDefault(f => f.Name == fieldName)?.Type;
        }
        return null;
    }

    /// <summary>
    /// Resolves the type of a (possibly nested) field path against a root
    /// shape/entity. Each segment must resolve to a known field; if any
    /// segment fails to resolve (e.g. the intermediate type is not a
    /// shape/entity in this module), returns null and the caller falls back
    /// to uncoerced emission.
    /// </summary>
    private static TypeRef? ResolvePathType(
        ModuleDecl module, string rootTypeName, IReadOnlyList<string> path)
    {
        var currentType = rootTypeName;
        TypeRef? lastResolved = null;
        foreach (var segment in path)
        {
            lastResolved = ResolveFieldType(module, currentType, segment);
            if (lastResolved is null)
                return null;
            currentType = lastResolved.Name;
        }
        return lastResolved;
    }

    /// <summary>Resolves a union/error variant field's declared type within the module.</summary>
    private static TypeRef? ResolveVariantFieldType(
        ModuleDecl module, string unionName, string variantName, string fieldName)
    {
        foreach (var decl in module.Declarations)
        {
            var variants = decl switch
            {
                UnionDecl u when u.Name == unionName => u.Variants,
                ErrorDecl e when e.Name == unionName => e.Variants,
                _ => null,
            };
            if (variants is null) continue;
            var variant = variants.FirstOrDefault(v => v.Name == variantName);
            return variant?.Fields.FirstOrDefault(f => f.Name == fieldName)?.Type;
        }
        return null;
    }

    /// <summary>
    /// The TypeRef a contextual capability resolves to. The capability name
    /// is matched case-insensitively — a verify block labels its capability
    /// inputs in camelCase (<c>moment:</c>), the declaration in PascalCase.
    /// </summary>
    private static TypeRef CapabilityTypeRef(string capability)
    {
        if (string.Equals(capability, "Moment", StringComparison.OrdinalIgnoreCase))
            return TypeRef.Simple("DateTime");
        if (string.Equals(capability, "CauseId", StringComparison.OrdinalIgnoreCase))
            return TypeRef.Simple("Uuid");
        return TypeRef.Simple(capability);
    }

    private static string EmitLiteral(LiteralExpr lit)
    {
        return lit.Kind switch
        {
            LiteralKind.String => $"\"{CommonEmitter.EscapeStringLiteral(lit.RawValue)}\"",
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
        // Trulic lists are TrulicList<T>; emit the runtime factory so a list
        // literal flows into a List<T>-typed parameter or field.
        return $"TrulicList.Of({elements})";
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
        // A C# identifier may not start with a digit (e.g. a verify block
        // named "10% off" sanitizes to "10_off").
        if (sb.Length == 0 || char.IsDigit(sb[0]))
            sb.Insert(0, '_');
        return sb.ToString();
    }
}
