using System.Text;

namespace Trulic.Benchmarks;

/// <summary>
/// Shared synthetic module generators for benchmarks.
/// Generates MVP-parseable Trulic source with realistic complexity.
/// </summary>
internal static class BenchmarkHelpers
{
    /// <summary>
    /// Best-effort recursive delete for benchmark temp directories. Tolerates
    /// a null/empty path (setup failed before creating it) and transient
    /// IO / access errors, so cleanup never masks the original failure.
    /// </summary>
    internal static void DeleteDirectoryBestEffort(string? dir)
    {
        if (string.IsNullOrEmpty(dir)) return;
        try { Directory.Delete(dir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    internal static string GenerateModule(
        string name,
        int types = 0,
        int shapes = 0,
        int unions = 0,
        int errors = 0,
        int traits = 0,
        int tags = 0,
        int functions = 0,
        bool withVerify = false,
        bool deepBranching = false)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"module {name}");
        sb.AppendLine();

        for (int i = 0; i < tags; i++)
        {
            sb.AppendLine($"tag Tag{i} propagates");
            sb.AppendLine();
        }

        for (int i = 0; i < traits; i++)
        {
            sb.AppendLine($"trait Trait{i} {{");
            sb.AppendLine($"  Name: String");
            sb.AppendLine($"  Value: Integer");
            sb.AppendLine("}");
            sb.AppendLine();
        }

        for (int i = 0; i < types; i++)
        {
            sb.AppendLine($"type Alias{i}: String");
            sb.AppendLine();
        }

        for (int i = 0; i < errors; i++)
        {
            sb.AppendLine($"error Err{i} {{");
            sb.AppendLine($"  NotFound(Id: String)");
            sb.AppendLine($"  Invalid(Reason: String)");
            sb.AppendLine("}");
            sb.AppendLine();
        }

        for (int i = 0; i < unions; i++)
        {
            sb.AppendLine($"union Status{i} {{");
            sb.AppendLine("  Active");
            sb.AppendLine("  Inactive");
            sb.AppendLine("  Pending");
            sb.AppendLine("}");
            sb.AppendLine();
        }

        for (int i = 0; i < shapes; i++)
        {
            var traitImpl = traits > 0 ? $" : Trait{i % traits}" : "";
            sb.AppendLine($"shape Entity{i}{traitImpl} {{");
            sb.AppendLine("  Id: Uuid");
            sb.AppendLine("  Name: String");
            sb.AppendLine("  Value: Integer");
            sb.AppendLine("  Active: Boolean");
            if (tags > 0)
                sb.AppendLine($"  @Tag{i % tags} Label: String");
            else
                sb.AppendLine("  Label: String");
            sb.AppendLine();
            sb.AppendLine($"  example Default {{");
            sb.AppendLine($"    Id: \"00000000-0000-0000-0000-00000000000{i % 10}\"");
            sb.AppendLine($"    Name: \"Entity{i}\"");
            sb.AppendLine($"    Value: {i * 10}");
            sb.AppendLine($"    Active: true");
            sb.AppendLine($"    Label: \"label{i}\"");
            sb.AppendLine("  }");
            sb.AppendLine("}");
            sb.AppendLine();
        }

        for (int i = 0; i < functions; i++)
        {
            if (withVerify && deepBranching)
            {
                // TCC = 5 (four nested decisions) → RequiredDistinctTraces = 2,
                // so TraceCoverageChecker actually performs its fingerprinting
                // work (grouping, trace-sequence hashing, distinct counting)
                // instead of skipping the function at `required <= 1`. The two
                // rows exercise two distinct traces, so the check also passes.
                sb.AppendLine($"pure Compute{i}(a: Integer, b: Integer): Integer");
                sb.AppendLine($"  verify \"two distinct traces\" {{");
                sb.AppendLine($"    (50, 1) == 51");
                sb.AppendLine($"    (1, 2) == 2");
                sb.AppendLine("  }");
                sb.AppendLine("{");
                sb.AppendLine("  if (a > 40) {");
                sb.AppendLine("    return a + b;");
                sb.AppendLine("  } else {");
                sb.AppendLine("    if (a > 30) {");
                sb.AppendLine("      return a - b;");
                sb.AppendLine("    } else {");
                sb.AppendLine("      if (a > 20) {");
                sb.AppendLine("        return a * b + 1;");
                sb.AppendLine("      } else {");
                sb.AppendLine("        if (a > 10) {");
                sb.AppendLine("          return a + b + 2;");
                sb.AppendLine("        } else {");
                sb.AppendLine("          return a * b;");
                sb.AppendLine("        }");
                sb.AppendLine("      }");
                sb.AppendLine("    }");
                sb.AppendLine("  }");
                sb.AppendLine("}");
                sb.AppendLine();
                continue;
            }

            if (withVerify)
            {
                // The rows pass when actually executed ((3,1) hits the a>b
                // branch → 4; (1,2) hits the else branch → 2) and exercise
                // both branches, satisfying the TCC distinct-trace check —
                // so execution benchmarks (VerifyRunner, trace fingerprinting)
                // can reuse this corpus, not just parse/emit benchmarks.
                // No `rejects` clause: a declared-but-never-produced variant
                // fails the rejection-completeness module VC.
                sb.AppendLine($"pure Compute{i}(a: Integer, b: Integer): Integer");
                sb.AppendLine($"  verify \"both branches\" {{");
                sb.AppendLine($"    (3, 1) == 4");
                sb.AppendLine($"    (1, 2) == 2");
                sb.AppendLine("  }");
                sb.AppendLine("{");
            }
            else
            {
                sb.AppendLine($"pure Compute{i}(a: Integer, b: Integer): Integer {{");
            }
            sb.AppendLine("  if (a > b) {");
            sb.AppendLine("    return a + b;");
            sb.AppendLine("  } else {");
            sb.AppendLine("    return a * b;");
            sb.AppendLine("  }");
            sb.AppendLine("}");
            sb.AppendLine();
        }

        return sb.ToString();
    }

    internal static string GenerateModuleWithGenerics(int genericShapes = 3) =>
        GenerateModuleWithV03Features("Bench.Generics", genericShapes: genericShapes);

    internal static string GenerateModuleWithV03Features(
        string name,
        int genericShapes = 2,
        int implementBlocks = 2,
        bool withTable = true,
        bool withIndexedPaths = true,
        bool withEmits = true)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"module {name}");
        sb.AppendLine();

        // Generic shapes
        for (int i = 0; i < genericShapes; i++)
        {
            sb.AppendLine($"shape Page{i}<T> {{");
            sb.AppendLine("  Items: List<T>");
            sb.AppendLine("  PageNumber: Integer");
            sb.AppendLine("}");
            sb.AppendLine();
        }

        // Traits + shapes with implement blocks
        for (int i = 0; i < implementBlocks; i++)
        {
            sb.AppendLine($"trait Contract{i} {{");
            sb.AppendLine($"  Value{i}: Decimal");
            sb.AppendLine($"  Label{i}: String");
            sb.AppendLine("}");
            sb.AppendLine();

            sb.AppendLine($"shape Impl{i} : Contract{i} {{");
            sb.AppendLine($"  MyValue{i}: Decimal");
            sb.AppendLine($"  MyLabel{i}: String");
            sb.AppendLine($"  implement Contract{i} {{");
            sb.AppendLine($"    Value{i} = MyValue{i}");
            sb.AppendLine($"    Label{i} = MyLabel{i}");
            sb.AppendLine("  }");
            sb.AppendLine("}");
            sb.AppendLine();
        }

        // Decision table with intervals
        if (withTable)
        {
            sb.AppendLine("pure Classify(amount: Decimal): String {");
            sb.AppendLine("  return table (amount) {");
            sb.AppendLine("    (> 1000.00) => \"high\"");
            sb.AppendLine("    (> 100.00)  => \"medium\"");
            sb.AppendLine("    (_)         => \"low\"");
            sb.AppendLine("  };");
            sb.AppendLine("}");
            sb.AppendLine();
        }

        // Indexed path with-expression
        if (withIndexedPaths)
        {
            sb.AppendLine("shape LineItem { Quantity: Integer }");
            sb.AppendLine("shape Order { Items: List<LineItem> }");
            sb.AppendLine("pure UpdateQty(order: Order, idx: Integer, qty: Integer): Order {");
            sb.AppendLine("  return order with { Items[idx].Quantity: qty };");
            sb.AppendLine("}");
            sb.AppendLine();
        }

        // Emits function
        if (withEmits)
        {
            sb.AppendLine("union DomainEvent { Changed(Id: String) }");
            sb.AppendLine("pure Process(id: String): String {");
            sb.AppendLine("  emit DomainEvent.Changed(id);");
            sb.AppendLine("  return id;");
            sb.AppendLine("}");
            sb.AppendLine();
        }

        return sb.ToString();
    }

    internal static string[] GenerateModules(int count, int declsPerModule = 10)
    {
        var modules = new string[count];
        for (int i = 0; i < count; i++)
        {
            modules[i] = GenerateModule(
                $"Bench.Mod{i}",
                types: declsPerModule / 4,
                shapes: declsPerModule / 4,
                unions: declsPerModule / 8 + 1,
                functions: declsPerModule / 4,
                traits: 1,
                tags: 1);
        }
        return modules;
    }
}
