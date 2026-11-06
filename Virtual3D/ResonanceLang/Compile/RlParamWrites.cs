using System;
using System.Collections.Generic;
using System.Linq;
using ResonanceLang.Ast;

namespace ResonanceLang.Compile;

/// <summary>
/// Decides whether a function must copy a struct parameter on entry. The copy is needed unless the body is known
/// not to change or keep the value. The analysis is conservative: anything it does not recognise, or any call,
/// object creation, or write that does not start at a local, counts as "may write or escape" and keeps the copy.
/// </summary>
internal static class RlParamWrites
{
    /// <summary>True when the parameter <paramref name="name"/> must be copied before the body runs.</summary>
    public static bool NeedsCopy(string name, FuncDecl decl)
    {
        if (decl.Guards.Count > 0)
            return true;
        foreach (var s in decl.Body)
            if (Stmt(s, name))
                return true;
        return false;
    }

    static bool Body(IReadOnlyList<Stmt>? body, string n)
    {
        if (body == null) return false;
        foreach (var s in body)
            if (Stmt(s, n)) return true;
        return false;
    }

    static bool Stmt(Stmt s, string n) => s switch
    {
        ExpressionStmt e => Expr(e.Expression, n),
        ForeachStmt f => f.ItemName == n || Expr(f.Collection, n) || Body(f.Body, n),
        WhileStmt w => Expr(w.Condition, n) || Body(w.Body, n),
        ReturnStmt r => r.Value != null && Expr(r.Value, n),
        ThrowStmt t => Expr(t.Value, n),
        BindingStmt b => b.Name == n || (b.Initializer != null && Expr(b.Initializer, n)),
        IfStmt i => Expr(i.Condition, n) || Body(i.ThenBody, n)
            || i.Elifs.Any(x => Expr(x.Condition, n) || Body(x.Body, n))
            || Body(i.ElseBody, n),
        MatchStmt m => Expr(m.Expression, n)
            || m.Arms.Any(a => a.BindName == n || (a.Guard != null && Expr(a.Guard, n)) || Body(a.Body, n))
            || Body(m.ElseBody, n),
        TryStmt t => Body(t.Body, n) || t.CatchName == n || Body(t.CatchBody, n) || Body(t.FinallyBody, n),
        _ => true, // ErrorStmt, UiBlockStmt, and anything not listed here
    };

    static bool Expr(Expr e, string n) => e switch
    {
        NumberExpr or StringExpr or BoolExpr or NullExpr or SelfExpr or BaseExpr => false,
        NameExpr nm => nm.Name == n,            // a bare reference could be stored or passed on
        UnaryExpr u => Expr(u.Operand, n),
        BinaryExpr b => Expr(b.Left, n) || Expr(b.Right, n),
        // Only assignments to a plain local name are known not to reach caller-owned values.
        AssignExpr a => a.Target is not NameExpr tn || tn.Name == n || Expr(a.Value, n),
        CallExpr => true,                       // a call may change caller-owned state reachable from the argument
        MemberExpr m => Read(m, n),
        IndexExpr ix => Expr(ix.Target, n) || Expr(ix.Index, n),
        GroupedExpr g => Expr(g.Inner, n),
        ListLiteralExpr l => l.Elements.Any(x => Expr(x, n)),
        _ => true,                              // NewExpr, IsExpr, AwaitExpr, ErrorExpr, and anything not listed here
    };

    // A read of a member of the parameter (p.x) is safe; any other use of the parameter is not.
    static bool Read(MemberExpr m, string n)
    {
        if (m.Target is NameExpr nm && nm.Name == n) return false;
        return Expr(m.Target, n);
    }

    // The local name an access chain starts from (p in p.x.y or p[0]), or null when it does not start at a name.
    static string? Root(Expr e) => e switch
    {
        NameExpr nm => nm.Name,
        MemberExpr m => Root(m.Target),
        IndexExpr ix => Root(ix.Target),
        GroupedExpr g => Root(g.Inner),
        _ => null,
    };
}
