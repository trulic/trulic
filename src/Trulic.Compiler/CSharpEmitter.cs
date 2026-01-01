using System;
using System.Linq;
using System.Text;
using Trulic.CodeAnalysis.Syntax;

namespace Trulic.Compiler
{
    /// <summary>
    /// Emits C# code from a Trulic AST.
    /// Implements the "Dual Exposure" pattern with interface facade and static core.
    /// 
    /// Thread Safety: This class is NOT thread-safe and should not be shared across threads.
    /// However, source generators process files sequentially within their context, so this is safe.
    /// 
    /// Performance: Reuses a single StringBuilder instance for optimal performance in single-threaded
    /// source generation scenarios. The StringBuilder is cleared and reused for each EmitModule call.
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
            
            // Type aliases - generated from single source of truth (TypeAliasDefinitions)
            // to match Trulic.Runtime.Primitives.cs and avoid maintenance burden
            foreach (var typeAlias in TypeAliasDefinitions.GetTypeAliasUsings())
            {
                AppendLine(typeAlias);
            }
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
        /// Emits a static method.
        /// Pure functions have no context or capability parameters.
        /// Contextual functions have only the declared capability parameters.
        /// </summary>
        private void EmitStaticMethod(FunctionDecl func)
        {
            var returnType = MapType(func.ReturnType);
            var userParams = string.Join(", ", func.Parameters.Select(p => $"{MapType(p.Type)} {p.Name}"));
            
            string allParams;
            if (func.Kind == FunctionKind.Pure)
            {
                // Pure functions: no context, just user parameters
                allParams = userParams;
            }
            else
            {
                // Contextual functions: only declared capabilities + user parameters
                // Validate that contextual functions have at least one capability
                if (func.Capabilities.Length == 0)
                {
                    throw new InvalidOperationException(
                        $"Contextual function '{func.Name}' must declare at least one capability using the 'using [...]' clause. " +
                        "Every contextual function must declare which capabilities it requires.");
                }
                
                var capabilityParams = string.Join(", ", func.Capabilities.Select(cap => $"{MapCapabilityType(cap)} {ToCamelCase(cap)}"));
                
                if (string.IsNullOrEmpty(userParams))
                {
                    allParams = capabilityParams;
                }
                else
                {
                    allParams = $"{capabilityParams}, {userParams}";
                }
            }
            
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
        /// Maps a capability name to its C# type.
        /// </summary>
        private string MapCapabilityType(string capability)
        {
            return capability switch
            {
                "Moment" => "DateTimeOffset",
                "CauseId" => "Guid",
                "Seed" => "TrulicSeed",
                _ => throw new NotSupportedException($"Unknown capability: {capability}")
            };
        }

        /// <summary>
        /// Converts a capability name to camelCase for parameter naming.
        /// </summary>
        private string ToCamelCase(string value)
        {
            if (string.IsNullOrEmpty(value) || char.IsLower(value[0]))
            {
                return value;
            }
            
            if (value.Length == 1)
            {
                return char.ToLower(value[0]).ToString();
            }
            
            return char.ToLower(value[0]) + value.Substring(1);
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
                    
                    // Check if it looks like an identifier (starts with letter or underscore, contains only alphanumerics/underscores)
                    // This is a heuristic: identifiers are parsed without quotes, string literals are parsed with quotes
                    // Since the parser stores the actual string value (without quotes for string literals),
                    // we need to distinguish. If it looks like a valid identifier, treat it as one.
                    if (IsValidIdentifier(str))
                    {
                        return str;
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
        /// Checks if a string is a valid C# identifier.
        /// </summary>
        private bool IsValidIdentifier(string str)
        {
            if (string.IsNullOrEmpty(str))
            {
                return false;
            }

            // Check if it's a C# reserved keyword
            if (IsCSharpKeyword(str))
            {
                return false;
            }

            // First character must be letter or underscore
            if (!char.IsLetter(str[0]) && str[0] != '_')
            {
                return false;
            }

            // Rest must be letter, digit, or underscore
            for (int i = 1; i < str.Length; i++)
            {
                if (!char.IsLetterOrDigit(str[i]) && str[i] != '_')
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Checks if a string is a C# reserved keyword.
        /// </summary>
        private bool IsCSharpKeyword(string str)
        {
            // C# keywords that would cause compilation errors if used as identifiers
            return str switch
            {
                "abstract" or "as" or "base" or "bool" or "break" or "byte" or "case" or "catch" or
                "char" or "checked" or "class" or "const" or "continue" or "decimal" or "default" or
                "delegate" or "do" or "double" or "else" or "enum" or "event" or "explicit" or
                "extern" or "false" or "finally" or "fixed" or "float" or "for" or "foreach" or
                "goto" or "if" or "implicit" or "in" or "int" or "interface" or "internal" or "is" or
                "lock" or "long" or "namespace" or "new" or "null" or "object" or "operator" or "out" or
                "override" or "params" or "private" or "protected" or "public" or "readonly" or "ref" or
                "return" or "sbyte" or "sealed" or "short" or "sizeof" or "stackalloc" or "static" or
                "string" or "struct" or "switch" or "this" or "throw" or "true" or "try" or "typeof" or
                "uint" or "ulong" or "unchecked" or "unsafe" or "ushort" or "using" or "virtual" or
                "void" or "volatile" or "while" => true,
                _ => false
            };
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
                        break;
                    case '\b':
                        sb.Append(@"\b");
                        break;
                    case '\f':
                        sb.Append(@"\f");
                        break;
                    case '\v':
                        sb.Append(@"\v");
                        break;
                    default:
                        // Handle other control characters and non-printable characters with Unicode escapes
                        if (char.IsControl(ch) && ch != '\n' && ch != '\r' && ch != '\t')
                        {
                            sb.Append($"\\u{((int)ch):x4}");
                        }
                        else
                        {
                            sb.Append(ch);
                        }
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
