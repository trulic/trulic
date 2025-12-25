using System;
using System.Linq;
using System.Text;
using Trulic.CodeAnalysis.Syntax;

namespace Trulic.Compiler
{
    /// <summary>
    /// Emits C# code from a Trulic AST.
    /// Implements the "Dual Exposure" pattern with interface facade and static core.
    /// </summary>
    public class CSharpEmitter
    {
        private readonly StringBuilder _sb;
        private int _indentLevel;

        public CSharpEmitter()
        {
            _sb = new StringBuilder();
            _indentLevel = 0;
        }

        /// <summary>
        /// Maps a Trulic type name to a C# type.
        /// Supports configurable backends (System vs NodaTime for date/time types).
        /// </summary>
        public string MapType(string trulicType)
        {
            return trulicType switch
            {
                // Core primitives
                "String" => "TrulicString",
                "Integer" => "TrulicInteger",
                "Decimal" => "TrulicDecimal",
                "Boolean" => "TrulicBoolean",
                "Byte" => "TrulicByte",
                
                // Date/Time types (System backend - configurable)
                "Date" => "TrulicDate",
                "Time" => "TrulicTime",
                "DateTime" => "TrulicDateTime",
                "ZonedDate" => "TrulicZonedDate",
                "Duration" => "TrulicDuration",
                
                // Identity types
                "Uuid" => "TrulicUuid",
                "Seed" => "TrulicSeed",
                
                // Physical unit types (backed by UnitsNet when available)
                "Weight" => "TrulicWeight",
                "Length" => "TrulicLength",
                "Volume" => "TrulicVolume",
                
                _ => trulicType // Custom type or already C# type
            };
        }

        /// <summary>
        /// Emits a complete module with interface facade and static core.
        /// </summary>
        public string EmitModule(ModuleDecl module)
        {
            _sb.Clear();
            _indentLevel = 0;

            // Using directives
            AppendLine("using System;");
            AppendLine("using Trulic.Runtime;");
            AppendLine();
            
            // Type aliases (same as Trulic.Runtime.Primitives.cs but as regular using for source generation)
            // Core primitives
            AppendLine("using TrulicInteger = System.Int64;");
            AppendLine("using TrulicDecimal = System.Decimal;");
            AppendLine("using TrulicByte = System.Byte;");
            AppendLine("using TrulicBoolean = System.Boolean;");
            AppendLine("using TrulicString = System.String;");
            
            // Date/Time types (System backend - configurable)
            AppendLine("using TrulicDate = System.DateOnly;");
            AppendLine("using TrulicTime = System.TimeOnly;");
            AppendLine("using TrulicDateTime = System.DateTimeOffset;");
            AppendLine("using TrulicZonedDate = System.DateTimeOffset;");
            AppendLine("using TrulicDuration = System.TimeSpan;");
            
            // Identity types
            AppendLine("using TrulicUuid = System.Guid;");
            AppendLine("using TrulicSeed = Trulic.Runtime.TrulicSeed;");
            
            // Physical unit types
            AppendLine("using TrulicWeight = Trulic.Runtime.TrulicWeight;");
            AppendLine("using TrulicLength = Trulic.Runtime.TrulicLength;");
            AppendLine("using TrulicVolume = Trulic.Runtime.TrulicVolume;");
            AppendLine();

            // Namespace from module name
            var namespaceParts = module.Name.Split('.');
            var moduleName = namespaceParts[namespaceParts.Length - 1];
            var namespaceStr = string.Join(".", namespaceParts.Take(namespaceParts.Length - 1));
            
            if (!string.IsNullOrEmpty(namespaceStr))
            {
                AppendLine($"namespace {namespaceStr}");
                AppendLine("{");
                Indent();
            }

            // Emit interface facade
            EmitInterface(moduleName, module);
            AppendLine();

            // Emit static core
            EmitStaticCore(moduleName, module);

            if (!string.IsNullOrEmpty(namespaceStr))
            {
                Dedent();
                AppendLine("}");
            }

            return _sb.ToString();
        }

        /// <summary>
        /// Emits the public interface facade (I{ModuleName}).
        /// Interface methods do NOT include TrulicContext.
        /// </summary>
        private void EmitInterface(string moduleName, ModuleDecl module)
        {
            AppendLine($"public interface I{moduleName}");
            AppendLine("{");
            Indent();

            foreach (var func in module.Members.OfType<FunctionDecl>())
            {
                EmitInterfaceMethod(func);
            }

            Dedent();
            AppendLine("}");
        }

        /// <summary>
        /// Emits a method signature in the interface (without TrulicContext).
        /// </summary>
        private void EmitInterfaceMethod(FunctionDecl func)
        {
            var returnType = MapType(func.ReturnType);
            var parameters = string.Join(", ", func.Parameters.Select(p => $"{MapType(p.Type)} {p.Name}"));
            
            AppendLine($"{returnType} {func.Name}({parameters});");
        }

        /// <summary>
        /// Emits the static core implementation (public static partial class {ModuleName}).
        /// Static methods accept TrulicContext as the first argument.
        /// </summary>
        private void EmitStaticCore(string moduleName, ModuleDecl module)
        {
            AppendLine($"public static partial class {moduleName}");
            AppendLine("{");
            Indent();

            foreach (var func in module.Members.OfType<FunctionDecl>())
            {
                EmitStaticMethod(func);
                AppendLine();
            }

            foreach (var alias in module.Members.OfType<AliasDecl>())
            {
                EmitTypeAlias(alias);
                AppendLine();
            }

            Dedent();
            AppendLine("}");
        }

        /// <summary>
        /// Emits a static method with TrulicContext as the first parameter.
        /// </summary>
        private void EmitStaticMethod(FunctionDecl func)
        {
            var returnType = MapType(func.ReturnType);
            var contextParam = "TrulicContext context";
            var userParams = string.Join(", ", func.Parameters.Select(p => $"{MapType(p.Type)} {p.Name}"));
            var allParams = string.IsNullOrEmpty(userParams) ? contextParam : $"{contextParam}, {userParams}";
            
            AppendLine($"public static {returnType} {func.Name}({allParams})");
            AppendLine("{");
            Indent();

            // Emit the function body block statements. Any additional function-body
            // processing (e.g., local variable declarations or a preamble) should
            // be added here before or after this call.
            EmitBlock(func.Body);

            Dedent();
            AppendLine("}");
        }

        /// <summary>
        /// Emits a type alias as a readonly record struct.
        /// </summary>
        private void EmitTypeAlias(AliasDecl alias)
        {
            var baseType = MapType(alias.BaseType);
            AppendLine($"// Type alias: {alias.Name} : {alias.BaseType}");
            AppendLine($"public readonly record struct {alias.Name}({baseType} Value);");
        }

        /// <summary>
        /// Emits a block of statements.
        /// </summary>
        private void EmitBlock(Block block)
        {
            foreach (var statement in block.Statements)
            {
                switch (statement)
                {
                    case ReturnStatement ret:
                        EmitReturnStatement(ret);
                        break;
                    default:
                        throw new NotSupportedException(
                            $"Unsupported statement type in block: {statement.GetType().Name}. " +
                            "Only ReturnStatement is currently supported in the MVP.");
                }
            }
        }

        /// <summary>
        /// Emits a return statement.
        /// </summary>
        private void EmitReturnStatement(ReturnStatement ret)
        {
            var expr = EmitExpression(ret.Expression);
            AppendLine($"return {expr};");
        }

        /// <summary>
        /// Emits an expression and returns its string representation.
        /// </summary>
        private string EmitExpression(Expression expr)
        {
            switch (expr)
            {
                case LiteralExpression lit when lit.Value is string str:
                    // Check if it's a boolean keyword (parsed as identifier for now)
                    if (str == "true" || str == "false")
                    {
                        return str;
                    }
                    
                    // Check if it's null keyword
                    if (str == "null")
                    {
                        return "null";
                    }
                    
                    // Otherwise treat as string literal with proper escaping
                    return $"\"{EscapeStringLiteral(str)}\"";
                
                case LiteralExpression lit:
                    return lit.Value?.ToString() ?? "null";
                
                default:
                    throw new NotSupportedException(
                        $"Unsupported expression type: {expr.GetType().Name}. " +
                        "Only LiteralExpression is currently supported in the MVP. " +
                        "Binary operations, function calls, and variable references are not yet implemented.");
            }
        }

        /// <summary>
        /// Escapes special characters in a string literal for C# code generation.
        /// </summary>
        private static string EscapeStringLiteral(string value)
        {
            if (value == null)
            {
                return string.Empty;
            }

            var sb = new StringBuilder(value.Length);
            foreach (var ch in value)
            {
                switch (ch)
                {
                    case '\\':
                        sb.Append(@"\\");
                        break;
                    case '\"':
                        sb.Append("\\\"");
                        break;
                    case '\n':
                        sb.Append(@"\n");
                        break;
                    case '\r':
                        sb.Append(@"\r");
                        break;
                    case '\t':
                        sb.Append(@"\t");
                        break;
                    case '\0':
                        sb.Append(@"\0");

                    // Check if it's null keyword
                    if (str == "null")
                    {
                        return "null";
                    }

                    // Otherwise treat as string literal
                    return $"\"{EscapeStringLiteral(str)}\"";
                }
                return lit.Value?.ToString() ?? "null";
            }
            return "null";
        }

        /// <summary>
        /// Escapes a string value so it can be safely used as a C# string literal body.
        /// Does not add surrounding quotes.
        /// </summary>
        private static string EscapeStringLiteral(string value)
        {
            if (value == null)
            {
                return string.Empty;
            }

            var sb = new StringBuilder(value.Length);
            foreach (var ch in value)
            {
                switch (ch)
                {
                    case '\\':
                        sb.Append(@"\\");
                        break;
                    case '\"':
                        sb.Append("\\\"");
                        break;
                    case '\n':
                        sb.Append(@"\n");
                        break;
                    case '\r':
                        sb.Append(@"\r");
                        break;
                    case '\t':
                        sb.Append(@"\t");
                        break;
                    case '\0':
                        sb.Append(@"\0");
                        break;
                    case '\b':
                        sb.Append(@"\b");
                        break;
                    case '\f':
                        sb.Append(@"\f");
                        break;
                    default:
                        sb.Append(ch);
                        break;
                }
            }

            return sb.ToString();
        }
        private void AppendLine(string line = "")
        {
            if (!string.IsNullOrEmpty(line))
            {
                _sb.Append(new string(' ', _indentLevel * 4));
            }
            _sb.AppendLine(line);
        }

        private void Indent()
        {
            _indentLevel++;
        }

        private void Dedent()
        {
            if (_indentLevel > 0)
                _indentLevel--;
        }
    }
}
