using System.Text;
using ResonanceLang.Syntax;

namespace ResonanceLang.Ast;

/// <summary>Debug printer — shows node kinds and source spans.</summary>
public static class AstPrinter
{
    public static string Print(Expr expr) => PrintExpr(expr);

    public static string Print(ModuleSyntax module)
    {
        var sb = new StringBuilder();
        sb.Append("Module");
        if (module.Name != null) sb.Append(' ').Append(module.Name);
        sb.Append(" @ ").Append(module.Span).AppendLine();
        foreach (var import in module.Imports)
            sb.Append("  import ").Append(string.Join('.', import.Path)).Append(" @ ").AppendLine(import.Span.ToString());
        foreach (var decl in module.Declarations)
            sb.Append(PrintDecl(decl, "  "));
        return sb.ToString();
    }

    static string PrintDecl(Decl decl, string indent) => decl switch
    {
        EnumDecl e => $"{indent}enum {e.Name} @ {e.Span}\n",
        ClassDecl c =>
            $"{indent}class {c.Name}" +
            (c.ClrBaseName != null ? $" < C[{c.ClrBaseName}]" :
                c.BaseName != null ? $" < {c.BaseName}" : "") +
            $" @ {c.Span}\n" + string.Concat(c.Members.OfType<Decl>().Select(m => PrintDecl(m, indent + "  "))),
        FieldDecl f => $"{indent}field {(f.IsMut ? "mut " : "")}{f.Name} @ {f.Span}\n",
        PropertyDecl p => $"{indent}property {p.Name} @ {p.Span}\n",
        FuncDecl f =>
            $"{indent}func {f.Name}({f.Parameters.Count}) @ {f.Span}\n" +
            string.Concat(f.Body.Select(s => PrintStmt(s, indent + "  "))),
        ImportDecl i => $"{indent}import {string.Join('.', i.Path)} @ {i.Span}\n",
        _ => $"{indent}{decl.GetType().Name} @ {decl.Span}\n"
    };

    static string PrintStmt(Stmt stmt, string indent) => stmt switch
    {
        ExpressionStmt e => $"{indent}expr {PrintExpr(e.Expression)} @ {e.Span}\n",
        BindingStmt b => $"{indent}bind {(b.IsMut ? "mut " : "")}{b.Name} = {PrintExpr(b.Initializer)} @ {b.Span}\n",
        ReturnStmt r => $"{indent}return {PrintExpr(r.Value)} @ {r.Span}\n",
        ForeachStmt f =>
            $"{indent}foreach {(f.ElementTypeName != null ? f.ElementTypeName + " " : "")}{f.ItemName} in {PrintExpr(f.Collection)} @ {f.Span}\n" +
            string.Concat(f.Body.Select(s => PrintStmt(s, indent + "  "))),
        WhileStmt w =>
            $"{indent}while {PrintExpr(w.Condition)} @ {w.Span}\n" +
            string.Concat(w.Body.Select(s => PrintStmt(s, indent + "  "))),
        UiBlockStmt ui =>
            $"{indent}ui @ {ui.Span}\n" +
            string.Concat(ui.Elements.Select(el => PrintUiElement(el, indent + "  "))),
        _ => $"{indent}{stmt.GetType().Name} @ {stmt.Span}\n"
    };

    static string PrintUiElement(UiElementNode el, string indent)
    {
        var props = string.Join(", ", el.Props.Select(p =>
            p.Name == null ? PrintExpr(p.Value) : $"{p.Name}:{PrintExpr(p.Value)}"));
        var line = $"{indent}{el.Kind}";
        if (props.Length > 0) line += $" ({props})";
        line += $" @ {el.Span}\n";
        if (el.Children == null || el.Children.Count == 0)
            return line;
        return line + string.Concat(el.Children.Select(c => PrintUiElement(c, indent + "  ")));
    }

    static string PrintExpr(Expr? expr) => expr switch
    {
        null => "<null>",
        NumberExpr n => n.Literal,
        StringExpr s => "\"" + s.Value + "\"",
        BoolExpr b => b.Value ? "true" : "false",
        NullExpr => "null",
        NameExpr n => n.Name,
        SelfExpr s => s.Keyword,
        BaseExpr => "base",
        UnaryExpr u => $"({Op(u.Op)} {PrintExpr(u.Operand)})",
        BinaryExpr b => $"({PrintExpr(b.Left)} {Op(b.Op)} {PrintExpr(b.Right)})",
        AssignExpr a => $"({PrintExpr(a.Target)} {Op(a.Op)} {PrintExpr(a.Value)})",
        CallExpr c => $"{PrintExpr(c.Callee)}({string.Join(", ", c.Args.Select(PrintExpr))})",
        MemberExpr m => $"{PrintExpr(m.Target)}.{m.Name}",
        IndexExpr i => $"{PrintExpr(i.Target)}[{PrintExpr(i.Index)}]",
        ListLiteralExpr l => $"[{string.Join(", ", l.Elements.Select(PrintExpr))}]",
        NewExpr n => $"new {n.TypeName}({string.Join(", ", n.Args.Select(PrintExpr))})",
        AwaitExpr a => $"(await {PrintExpr(a.Expression)})",
        IsExpr i => $"({PrintExpr(i.Expression)} is {i.TypeName}" + (i.BindName != null ? $" {i.BindName}" : "") + ")",
        GroupedExpr g => PrintExpr(g.Inner),
        ErrorExpr => "<error>",
        _ => expr.GetType().Name
    };

    static string Op(UnaryOp op) => op switch
    {
        UnaryOp.Plus => "+",
        UnaryOp.Minus => "-",
        UnaryOp.Not => "not",
        _ => "?"
    };

    static string Op(BinaryOp op) => op switch
    {
        BinaryOp.Add => "+",
        BinaryOp.Sub => "-",
        BinaryOp.Mul => "*",
        BinaryOp.Div => "/",
        BinaryOp.Mod => "%",
        BinaryOp.Equal => "==",
        BinaryOp.NotEqual => "!=",
        BinaryOp.Less => "<",
        BinaryOp.LessEqual => "<=",
        BinaryOp.Greater => ">",
        BinaryOp.GreaterEqual => ">=",
        BinaryOp.And => "and",
        BinaryOp.Or => "or",
        _ => "?"
    };

    static string Op(AssignOp op) => op switch
    {
        AssignOp.Assign => "=",
        AssignOp.AddAssign => "+=",
        AssignOp.SubAssign => "-=",
        AssignOp.MulAssign => "*=",
        AssignOp.DivAssign => "/=",
        _ => "?"
    };
}
