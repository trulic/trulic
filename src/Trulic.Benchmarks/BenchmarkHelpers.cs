using System.Text;

namespace Trulic.Benchmarks;

/// <summary>
/// Shared synthetic module generators for benchmarks.
/// Generates MVP-parseable Trulic source with realistic complexity.
/// </summary>
internal static class BenchmarkHelpers
{
    internal static string GenerateModule(
        string name,
        int types = 0,
        int shapes = 0,
        int unions = 0,
        int errors = 0,
        int traits = 0,
        int tags = 0,
        int functions = 0,
        bool withVerify = false)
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
            if (withVerify && errors > 0)
            {
                sb.AppendLine($"pure Compute{i}(a: Integer, b: Integer): Integer");
                sb.AppendLine($"  rejects Err{i % errors}");
                sb.AppendLine($"  verify \"happy path\" {{");
                sb.AppendLine($"    (1, 2) == 3");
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
