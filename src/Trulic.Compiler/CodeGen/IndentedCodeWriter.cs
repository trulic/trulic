using System;
using System.Text;

namespace Trulic.Compiler.CodeGen;

/// <summary>Writes C# line by line at the current indentation. A scope from <see cref="Indent"/> or
/// <see cref="Block"/> restores the level when disposed, so no emitter re-indents text it already wrote.</summary>
internal sealed class IndentedCodeWriter
{
    private readonly StringBuilder _text = new();
    private readonly string _unit;
    private readonly string _newLine;
    private bool _atLineStart = true;

    /// <param name="level">The indentation level the first line starts at.</param>
    /// <param name="unit">The text of one indentation level.</param>
    /// <param name="newLine">The line terminator; the emitters end lines with the platform's.</param>
    public IndentedCodeWriter(int level = 0, string unit = "    ", string? newLine = null)
    {
        if (level < 0)
            throw new ArgumentOutOfRangeException(nameof(level));
        Level = level;
        _unit = unit;
        _newLine = newLine ?? Environment.NewLine;
    }

    public int Level { get; private set; }

    /// <summary>Appends <paramref name="text"/> to the current line, indenting it when it starts the line.</summary>
    public IndentedCodeWriter Write(string text)
    {
        if (text.Length == 0)
            return this;
        if (text.IndexOf('\n') >= 0)
            throw new ArgumentException("write one line at a time; a line break belongs to WriteLine", nameof(text));
        if (_atLineStart)
            WriteIndent();
        _text.Append(text);
        _atLineStart = false;
        return this;
    }

    /// <summary>Ends the current line with <paramref name="text"/>. An empty line carries no indentation.</summary>
    public IndentedCodeWriter WriteLine(string text = "")
    {
        Write(text);
        _text.Append(_newLine);
        _atLineStart = true;
        return this;
    }

    /// <summary>Writes a preprocessor line such as <c>#line 12</c> at column zero, as C# reads it at any level.</summary>
    public IndentedCodeWriter WriteDirective(string directive)
    {
        if (!_atLineStart)
            throw new InvalidOperationException("a directive starts its own line");
        if (!directive.StartsWith("#", StringComparison.Ordinal))
            throw new ArgumentException("a directive starts with '#'", nameof(directive));
        _text.Append(directive).Append(_newLine);
        return this;
    }

    /// <summary>One level deeper until the scope is disposed.</summary>
    public Scope Indent()
    {
        Level++;
        return new Scope(this, closing: null);
    }

    /// <summary>Writes <paramref name="header"/> when given, then <c>{</c>, one level deeper until the scope is disposed,
    /// which writes <c>}</c> followed by <paramref name="closingSuffix"/>.</summary>
    public Scope Block(string? header = null, string closingSuffix = "")
    {
        if (header is not null)
            WriteLine(header);
        WriteLine("{");
        Level++;
        return new Scope(this, "}" + closingSuffix);
    }

    public override string ToString() => _text.ToString();

    private void WriteIndent()
    {
        for (var i = 0; i < Level; i++)
            _text.Append(_unit);
    }

    /// <summary>Restores the level an <see cref="Indent"/> or a <see cref="Block"/> raised, closing the block.</summary>
    public readonly struct Scope : IDisposable
    {
        private readonly IndentedCodeWriter _writer;
        private readonly string? _closing;

        internal Scope(IndentedCodeWriter writer, string? closing)
        {
            _writer = writer;
            _closing = closing;
        }

        public void Dispose()
        {
            _writer.Level--;
            if (_closing is not null)
                _writer.WriteLine(_closing);
        }
    }
}
