using System;
using System.Collections.Generic;
using System.Collections.Immutable;

namespace Trulic.CodeAnalysis.Syntax
{
    public abstract class TrulicNode
    {
    }

    public class ModuleDecl : TrulicNode
    {
        public string Name { get; }
        public ImmutableArray<TrulicNode> Members { get; }

        public ModuleDecl(string name, IEnumerable<TrulicNode> members)
        {
            Name = name;
            Members = members.ToImmutableArray();
        }
    }

    public class ImportDecl : TrulicNode
    {
        public string ModuleName { get; }
        public string Alias { get; }

        public ImportDecl(string moduleName, string alias = null)
        {
            ModuleName = moduleName;
            Alias = alias;
        }
    }

    public abstract class TypeDecl : TrulicNode
    {
        public string Name { get; }
        protected TypeDecl(string name)
        {
            Name = name;
        }
    }

    public class AliasDecl : TypeDecl
    {
        public string BaseType { get; }
        public AliasDecl(string name, string baseType) : base(name)
        {
            BaseType = baseType;
        }
    }

    public enum FunctionKind
    {
        Pure,
        Contextual
    }

    public class FunctionDecl : TrulicNode
    {
        public string Name { get; }
        public FunctionKind Kind { get; }
        public ImmutableArray<string> Capabilities { get; }
        public ImmutableArray<Parameter> Parameters { get; }
        public string ReturnType { get; }
        public Block Body { get; }

        public FunctionDecl(
            string name, 
            FunctionKind kind,
            IEnumerable<string> capabilities,
            IEnumerable<Parameter> parameters, 
            string returnType, 
            Block body)
        {
            Name = name;
            Kind = kind;
            Capabilities = capabilities?.ToImmutableArray() ?? ImmutableArray<string>.Empty;
            Parameters = parameters.ToImmutableArray();
            ReturnType = returnType;
            Body = body;
        }

        // Backward compatibility constructor (defaults to Pure with no capabilities)
        public FunctionDecl(string name, IEnumerable<Parameter> parameters, string returnType, Block body)
            : this(name, FunctionKind.Pure, null, parameters, returnType, body)
        {
        }
    }

    public class Parameter
    {
        public string Name { get; }
        public string Type { get; }

        public Parameter(string name, string type)
        {
            Name = name;
            Type = type;
        }
    }

    public class Block : TrulicNode
    {
        public ImmutableArray<TrulicNode> Statements { get; }

        public Block(IEnumerable<TrulicNode> statements)
        {
            Statements = statements.ToImmutableArray();
        }
    }

    public class ReturnStatement : TrulicNode
    {
        public Expression Expression { get; }
        public ReturnStatement(Expression expression)
        {
            Expression = expression;
        }
    }

    public abstract class Expression : TrulicNode
    {
    }

    public class LiteralExpression : Expression
    {
        public object Value { get; }
        public LiteralExpression(object value)
        {
            Value = value;
        }
    }
}
