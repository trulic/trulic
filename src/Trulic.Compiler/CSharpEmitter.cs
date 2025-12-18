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

            foreach (var member in module.Members)
            {
                if (member is FunctionDecl func)
                {
                    EmitInterfaceMethod(func);
                }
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

            foreach (var member in module.Members)
            {
                if (member is FunctionDecl func)
                {
                    EmitStaticMethod(func);
                    AppendLine();
                }
                else if (member is AliasDecl alias)
                {
                    EmitTypeAlias(alias);
                    AppendLine();
                }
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

            // Emit function body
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
                if (statement is ReturnStatement ret)
                {
                    EmitReturnStatement(ret);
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
            if (expr is LiteralExpression lit)
            {
                if (lit.Value is string str)
                {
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
                    
                    // Otherwise treat as string literal
                    return $"\"{str}\"";
                }
                return lit.Value?.ToString() ?? "null";
            }
            return "null";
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
