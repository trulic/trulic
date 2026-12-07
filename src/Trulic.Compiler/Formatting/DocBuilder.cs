using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Formatting;

internal sealed partial class DocBuilder
{
    private readonly TriviaCursor _trivia;

    public DocBuilder(TriviaCursor trivia) => _trivia = trivia;

    public Doc BuildExpr(AstNode expr) => Expr(expr);

    public Doc BuildArmLine(MatchArm arm)
    {
        var guard = arm.Guard is null ? Doc.Nil : Doc.Concat(T(" when "), Expr(arm.Guard));
        var body = arm.Body is Block ? T(" { … }") : Doc.Concat(T(" "), BuildStatement(arm.Body, semicolon: false));
        return Doc.Concat(BuildPattern(arm.Pattern), guard, T(" =>"), body);
    }

    public Doc BuildPatternDoc(AstNode pattern) => BuildPattern(pattern);

    public Doc BuildBlockDoc(Block block) => BuildBlock(block);

    public Doc BuildArmBodyDoc(AstNode body) => body is Block block ? BuildBlock(block) : BuildStatement(body, semicolon: false);

    private static Doc T(string s) => Doc.Text(s);

    private static string PrivatePrefix(Visibility visibility) =>
        visibility == Visibility.Private ? "private " : "";

    private static bool IsBlankEntry(Doc d) => ReferenceEquals(d, Doc.Nil);

    public Doc BuildModule(ModuleDecl module)
    {
        var entries = new List<Doc>();

        entries.Add(BuildModuleHeader(module));

        if (module.Imports.Count > 0)
        {
            entries.Add(Doc.Nil); // exactly one blank between header and imports
            var sorted = module.Imports.OrderBy(i => i.ModulePath, StringComparer.Ordinal).ToList();
            foreach (var imp in sorted)
                entries.Add(BuildImport(imp));

        }

        var items = new List<(int Line, AstNode Node)>();
        if (module.Rationale is not null)
            items.Add((module.Rationale.Location.Line, module.Rationale));
        foreach (var d in module.Declarations)
            items.Add((EffectiveTopLine(d), d));
        items.Sort((a, b) => a.Line.CompareTo(b.Line));

        foreach (var (line, node) in items)
        {
            var leading = _trivia.TakeLeadingBefore(line);
            AppendTopLevelLeading(entries, leading);
            entries.Add(BuildTopLevelItem(node));
        }

        AppendModuleTail(entries);

        return Doc.Join(Doc.Hardline, entries);
    }

    private static Doc BuildModuleHeader(ModuleDecl module)
    {
        var sb = new StringBuilder();
        if (module.IsExtern)
            sb.Append("extern ");
        sb.Append("module ").Append(module.Name);
        if (module.ImplPaths.Count > 0)
        {
            sb.Append(" impl ");
            sb.Append(string.Join(", ", module.ImplPaths.Select(p => Quote(p))));
        }
        return T(sb.ToString());
    }

    private static Doc BuildImport(ImportDecl import)
    {
        var sb = new StringBuilder("import ");
        sb.Append(import.ModulePath);
        if (import.Alias is not null)
            sb.Append(" as ").Append(import.Alias);
        if (import.TypeList.Count > 0)
        {
            var types = import.TypeList.OrderBy(t => t, StringComparer.Ordinal);
            sb.Append(" { ").Append(string.Join(", ", types)).Append(" }");
        }
        return T(sb.ToString());
    }

    private static Doc BuildRationale(RationaleBlock rationale)
    {
        var lines = rationale.Text.Replace("\r\n", "\n").Split('\n');
        var body = new List<Doc>(lines.Length);
        foreach (var line in lines)
            body.Add(line.Length == 0 ? Doc.Nil : T(line));
        return Doc.Concat(
            T("rationale {"),
            Doc.Indent(Doc.Concat(Doc.Hardline, Doc.Join(Doc.Hardline, body))),
            Doc.Hardline,
            T("}"));
    }

    private Doc BuildTopLevelItem(AstNode node) => node switch
    {
        RationaleBlock r => BuildRationale(r),
        _ => BuildDeclaration(node),
    };

    private static void AppendTopLevelLeading(List<Doc> entries, List<LeadingLine> leading)
    {
        var trimmed = new List<LeadingLine>(leading);

        if (entries.Count > 0)
        {
            if (trimmed.Count > 0 && trimmed[0].IsBlank)
                trimmed.RemoveAt(0);
            entries.Add(Doc.Nil);
        }

        foreach (var l in trimmed)
            entries.Add(l.IsBlank ? Doc.Nil : l.Content);
    }

    private void AppendModuleTail(List<Doc> entries)
    {
        var tail = _trivia.TakeRemainingLeading();
        var hasComment = tail.Any(l => !l.IsBlank);
        if (!hasComment)
            return;

        entries.Add(Doc.Nil);
        var started = false;
        foreach (var l in tail)
        {
            if (!started && l.IsBlank)
                continue;
            started = true;
            entries.Add(l.IsBlank ? Doc.Nil : l.Content);
        }
    }

    private Doc BracedMembers(
        Doc header,
        int headerLine,
        List<MemberItem> items,
        int closingLine,
        bool blankBetween = false,
        bool spaceBeforeBrace = true)
    {
        var headerTrailing = headerLine > 0 ? _trivia.TakeTrailing(headerLine) : null;
        var entries = new List<Doc>();
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var leading = _trivia.TakeLeadingBefore(item.TopLine);
            if (blankBetween && i > 0)
            {
                while (leading.Count > 0 && leading[0].IsBlank)
                    leading.RemoveAt(0);
                entries.Add(Doc.Nil);
            }
            AppendMemberLeading(entries, leading, isFirst: entries.Count == 0);

            var doc = item.Build();
            var trailing = _trivia.TakeTrailing(item.SelfLine);
            entries.Add(trailing is null ? doc : Doc.Concat(doc, T("  "), trailing));
        }

        if (closingLine > 0)
            AppendMemberLeading(entries, _trivia.TakeLeadingBefore(closingLine), isFirst: entries.Count == 0);

        while (entries.Count > 0 && IsBlankEntry(entries[entries.Count - 1]))
            entries.RemoveAt(entries.Count - 1);

        if (entries.Count == 0 && headerTrailing is null)
            return Doc.Concat(header, T(spaceBeforeBrace ? " { }" : "{ }"));

        var opening = Doc.Concat(header, T(spaceBeforeBrace ? " {" : "{"));
        if (headerTrailing is not null)
            opening = Doc.Concat(opening, T("  "), headerTrailing);
        if (entries.Count == 0)
            return Doc.Concat(opening, Doc.Hardline, T("}"));

        var body = Doc.Indent(Doc.Concat(Doc.Hardline, Doc.Join(Doc.Hardline, entries)));
        return Doc.Concat(opening, body, Doc.Hardline, T("}"));
    }

    private static void AppendMemberLeading(List<Doc> entries, List<LeadingLine> leading, bool isFirst)
    {
        var start = 0;
        if (isFirst)
        {
            while (start < leading.Count && leading[start].IsBlank)
                start++;
        }
        for (var i = start; i < leading.Count; i++)
            entries.Add(leading[i].IsBlank ? Doc.Nil : leading[i].Content);
    }

    private readonly struct MemberItem
    {
        public readonly int TopLine;
        public readonly int SelfLine;
        public readonly Func<Doc> Build;

        public MemberItem(int topLine, int selfLine, Func<Doc> build)
        {
            TopLine = topLine;
            SelfLine = selfLine;
            Build = build;
        }
    }
}
