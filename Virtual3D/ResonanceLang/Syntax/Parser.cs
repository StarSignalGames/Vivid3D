using ResonanceLang.Ast;

namespace ResonanceLang.Syntax;

/// <summary>Recursive-descent parser. Expression grammar supports <c>x = 5 + -2</c>, calls, members, etc.</summary>
public sealed class Parser
{
    readonly string _source;
    readonly List<Token> _tokens;
    readonly List<Diagnostic> _diagnostics = new();
    readonly string? _filePath;
    int _current;

    public Parser(string source, List<Token> tokens, string? filePath = null)
    {
        _source = source;
        _tokens = tokens;
        _filePath = filePath;
    }

    public IReadOnlyList<Diagnostic> Diagnostics => _diagnostics;

    public ModuleSyntax ParseModule()
    {
        var start = Peek().Span;
        string? moduleName = null;
        var nameSpan = SourceSpan.None;

        if (Match(TokenKind.Module))
        {
            var nameTok = Expect(TokenKind.Identifier, "module name");
            moduleName = nameTok.Text;
            nameSpan = nameTok.Span;
            OptionalSemicolon();
        }

        var imports = new List<ImportDecl>();
        while (Check(TokenKind.Import))
            imports.Add(ParseImport());

        var decls = new List<Decl>();
        while (!IsAtEnd())
        {
            if (Check(TokenKind.EndOfFile)) break;
            try
            {
                decls.Add(ParseDeclaration());
            }
            catch (ParseBail)
            {
                SynchronizeDeclaration();
            }
        }

        var end = Previous().Span;
        var span = SourceSpan.Combine(start, end);
        return new ModuleSyntax(moduleName, nameSpan, imports, decls, span, _filePath);
    }

    /// <summary>Parse a single expression (useful for tests / REPL).</summary>
    public Expr ParseExpression() => ParseAssign();

    ImportDecl ParseImport()
    {
        var start = Advance().Span; // import
        var path = new List<string> { Expect(TokenKind.Identifier, "import path").Text };
        while (Match(TokenKind.Dot))
            path.Add(Expect(TokenKind.Identifier, "import path segment").Text);

        string? alias = null;
        if (Match(TokenKind.As))
            alias = Expect(TokenKind.Identifier, "import alias").Text;

        OptionalSemicolon();
        return new ImportDecl(path, alias, SourceSpan.Combine(start, Previous().Span));
    }

    Decl ParseDeclaration()
    {
        if (Check(TokenKind.Enum)) return ParseEnum();
        if (Check(TokenKind.GStruct)) return ParseGStruct();
        if (Check(TokenKind.GClass)) return ParseGClass();
        if (Check(TokenKind.Class) || Check(TokenKind.Virtual) || Check(TokenKind.Struct)) return ParseClass();
        if (IsFuncStart()) return ParseFunc();
        // Module-level bindings: `int SettingId = 0` / `mut counter = 0`
        if (IsBindingStart() || IsBareFieldAssignStart())
            return ParseField(isStatic: true);

        Error(Peek(), "Expected declaration (enum, class, gstruct, gclass, func, or binding)");
        Advance();
        throw new ParseBail();
    }

    /// <summary>
    /// <c>GStruct Name  float x, y, z  end</c> or field-per-line bindings.
    /// </summary>
    ClassDecl ParseGStruct()
    {
        var start = Advance().Span; // gstruct
        var name = Expect(TokenKind.Identifier, "gstruct name");
        var members = new List<AstNode>();
        while (!Check(TokenKind.End) && !IsAtEnd())
        {
            if (IsGpuCompactFieldList(out var compactFields))
            {
                members.AddRange(compactFields);
                continue;
            }
            if (IsBindingStart())
                members.Add(ParseField());
            else
            {
                Error(Peek(), "Expected gstruct field");
                Advance();
            }
        }
        Expect(TokenKind.End, "'end'");
        return new ClassDecl(false, name.Text, null, null, Array.Empty<string>(), members,
            SourceSpan.Combine(start, Previous().Span), isGpu: false, isGStruct: true);
    }

    /// <summary>
    /// <c>GClass Name … List T Buf Read|Write … GProcess(…) … func helpers … end</c>
    /// </summary>
    ClassDecl ParseGClass()
    {
        var start = Advance().Span; // gclass
        var name = Expect(TokenKind.Identifier, "gclass name");
        var members = new List<AstNode>();
        while (!Check(TokenKind.End) && !IsAtEnd())
        {
            if (Check(TokenKind.GProcess))
                members.Add(ParseGProcess());
            else if (IsFuncStart())
                members.Add(ParseFunc());
            else if (IsGpuBufferFieldStart())
                members.Add(ParseGpuBufferField());
            else if (IsBindingStart())
                members.Add(ParseField());
            else
            {
                Error(Peek(), "Expected gclass member (buffer, GProcess, or func)");
                Advance();
            }
        }
        Expect(TokenKind.End, "'end'");
        return new ClassDecl(false, name.Text, null, null, Array.Empty<string>(), members,
            SourceSpan.Combine(start, Previous().Span), isGpu: true, isGStruct: false);
    }

    FuncDecl ParseGProcess()
    {
        var start = Advance().Span; // gprocess
        Expect(TokenKind.LParen, "'('");
        var parameters = ParseParameterList();
        Expect(TokenKind.RParen, "')'");
        var body = ParseStatementBlockUntil(TokenKind.End);
        Expect(TokenKind.End, "'end'");
        // Exposed to CPU RL as Process(...)
        return new FuncDecl(false, false, false, false, "Process", null, Array.Empty<string>(),
            parameters, Array.Empty<FuncGuard>(), body, SourceSpan.Combine(start, Previous().Span));
    }

    bool IsGpuBufferFieldStart()
    {
        // List ElementType FieldName Read|Write
        if (!Check(TokenKind.Identifier) || !string.Equals(Peek().Text, "List", StringComparison.Ordinal))
            return false;
        if (PeekNext().Kind != TokenKind.Identifier) return false;
        if (_current + 2 >= _tokens.Count) return false;
        if (_tokens[_current + 2].Kind != TokenKind.Identifier) return false;
        if (_current + 3 >= _tokens.Count) return false;
        var acc = _tokens[_current + 3].Kind;
        return acc is TokenKind.Read or TokenKind.Write;
    }

    FieldDecl ParseGpuBufferField()
    {
        var start = Peek().Span;
        Expect(TokenKind.Identifier, "'List'"); // List
        var element = Expect(TokenKind.Identifier, "buffer element type");
        var name = Expect(TokenKind.Identifier, "buffer field name");
        RlGpuBufferAccess access;
        if (Match(TokenKind.Read))
            access = Match(TokenKind.Write) ? RlGpuBufferAccess.ReadWrite : RlGpuBufferAccess.Read;
        else if (Match(TokenKind.Write))
            access = Match(TokenKind.Read) ? RlGpuBufferAccess.ReadWrite : RlGpuBufferAccess.Write;
        else
        {
            Error(Peek(), "Expected Read or Write");
            access = RlGpuBufferAccess.Read;
        }
        OptionalSemicolon();
        return new FieldDecl("List", true, name.Text, null,
            SourceSpan.Combine(start, Previous().Span), element.Text, access);
    }

    /// <summary><c>float x, y, z</c> compact GStruct field list (same type).</summary>
    bool IsGpuCompactFieldList(out List<FieldDecl> fields)
    {
        fields = new List<FieldDecl>();
        if (!Check(TokenKind.Identifier)) return false;
        // float x, y, z   — type, name, comma...
        if (PeekNext().Kind != TokenKind.Identifier) return false;
        if (_current + 2 >= _tokens.Count || _tokens[_current + 2].Kind != TokenKind.Comma)
            return false;

        var start = Peek().Span;
        var typeName = Advance().Text;
        do
        {
            var fname = Expect(TokenKind.Identifier, "field name");
            fields.Add(new FieldDecl(typeName, true, fname.Text, null,
                SourceSpan.Combine(start, fname.Span)));
        } while (Match(TokenKind.Comma));
        OptionalSemicolon();
        return true;
    }

    bool IsFuncStart()
    {
        if (Check(TokenKind.Func) || Check(TokenKind.Override))
            return true;
        if (Check(TokenKind.Static) &&
            PeekNext().Kind is TokenKind.Func or TokenKind.Mut or TokenKind.Virtual or TokenKind.Override)
            return true;
        if (Check(TokenKind.Virtual) && PeekNext().Kind is TokenKind.Func or TokenKind.Mut or TokenKind.Override)
            return true;
        // `mut func` / `mut virtual` / `mut override` — not `mut fieldName`
        if (Check(TokenKind.Mut) && PeekNext().Kind is TokenKind.Func or TokenKind.Virtual or TokenKind.Override)
            return true;
        return false;
    }

    EnumDecl ParseEnum()
    {
        var start = Advance().Span; // enum
        var name = Expect(TokenKind.Identifier, "enum name");
        var members = new List<(string, SourceSpan)>();
        while (!Check(TokenKind.End) && !IsAtEnd())
        {
            var m = Expect(TokenKind.Identifier, "enum member");
            members.Add((m.Text, m.Span));
            OptionalSemicolon();
        }

        Expect(TokenKind.End, "'end'");
        return new EnumDecl(name.Text, members, SourceSpan.Combine(start, Previous().Span));
    }

    ClassDecl ParseClass()
    {
        var start = Peek().Span;
        bool isVirtual = Match(TokenKind.Virtual);
        // `struct` shares the class body grammar; it differs only in value semantics (copy on assign).
        bool isStruct = Check(TokenKind.Struct);
        if (isStruct) Advance();
        else Expect(TokenKind.Class, "'class'");
        var name = Expect(TokenKind.Identifier, isStruct ? "struct name" : "class name");
        var typeParams = ParseOptionalTypeParams();
        string? baseName = null;
        string? clrBaseName = null;
        if (Match(TokenKind.Less))
        {
            if (TryParseClrTypeName(out var clrName, out _))
                clrBaseName = clrName;
            else
                baseName = Expect(TokenKind.Identifier, "base class name").Text;
        }

        var members = new List<AstNode>();
        while (!Check(TokenKind.End) && !IsAtEnd())
        {
            if (Check(TokenKind.Property))
                members.Add(ParseProperty());
            else if (IsFuncStart())
                members.Add(ParseFunc());
            else if (Check(TokenKind.Static) || IsBindingStart() || IsBareFieldAssignStart())
                members.Add(ParseField());
            else
            {
                Error(Peek(), "Expected class member");
                Advance();
            }
        }

        Expect(TokenKind.End, "'end'");
        return new ClassDecl(isVirtual, name.Text, baseName, clrBaseName, typeParams, members,
            SourceSpan.Combine(start, Previous().Span), isStruct: isStruct);
    }

    FieldDecl ParseField(bool isStatic = false)
    {
        var start = Peek().Span;
        if (Match(TokenKind.Static))
            isStatic = true;
        var (typeName, isMut, name) = ParseBindingHeader();
        Expr? init = null;
        if (Match(TokenKind.Equal))
            init = ParseAssign();
        OptionalSemicolon();
        return new FieldDecl(typeName, isMut, name, init, SourceSpan.Combine(start, Previous().Span),
            isStatic: isStatic);
    }

    PropertyDecl ParseProperty()
    {
        var start = Advance().Span; // property
        string? typeName = null;
        if (Check(TokenKind.Identifier) && PeekNext().Kind == TokenKind.Identifier)
            typeName = Advance().Text;

        var name = Expect(TokenKind.Identifier, "property name");
        IReadOnlyList<Stmt>? getter = null;
        IReadOnlyList<Stmt>? setter = null;
        bool setterMut = false;

        while (!Check(TokenKind.End) && !IsAtEnd())
        {
            if (Match(TokenKind.Get))
            {
                getter = ParseStatementBlockUntil(TokenKind.End);
                Expect(TokenKind.End, "'end'");
            }
            else if ((Check(TokenKind.Mut) && PeekNext().Kind == TokenKind.Set) || Check(TokenKind.Set))
            {
                setterMut = Match(TokenKind.Mut);
                Expect(TokenKind.Set, "'set'");
                setter = ParseStatementBlockUntil(TokenKind.End);
                Expect(TokenKind.End, "'end'");
            }
            else break;
        }

        Expect(TokenKind.End, "'end'");
        return new PropertyDecl(typeName, name.Text, getter, setterMut, setter,
            SourceSpan.Combine(start, Previous().Span));
    }

    FuncDecl ParseFunc()
    {
        var start = Peek().Span;
        bool isMut = false, isVirtual = false, isOverride = false, isStatic = false;

        // modifiers in any reasonable order
        while (true)
        {
            if (!isStatic && Match(TokenKind.Static)) { isStatic = true; continue; }
            if (!isMut && Match(TokenKind.Mut)) { isMut = true; continue; }
            if (!isVirtual && !isOverride && Match(TokenKind.Virtual)) { isVirtual = true; continue; }
            if (!isOverride && Match(TokenKind.Override)) { isOverride = true; continue; }
            break;
        }

        Expect(TokenKind.Func, "'func'");
        bool isOperator = false;
        string name;
        string? opLexeme = null;
        if (Match(TokenKind.Operator))
        {
            isOperator = true;
            var op = Peek();
            if (!IsOverloadableOperator(op.Kind))
            {
                Error(op, "Expected overloadable operator");
                Advance();
            }
            else
            {
                opLexeme = Advance().Lexeme;
            }

            name = "operator" + (opLexeme ?? "?");
        }
        else
        {
            name = Expect(TokenKind.Identifier, "function name").Text;
        }

        var typeParams = ParseOptionalTypeParams();
        Expect(TokenKind.LParen, "'('");
        var parameters = ParseParameterList();
        Expect(TokenKind.RParen, "')'");

        var guards = new List<FuncGuard>();
        while (Match(TokenKind.When))
            guards.Add(ParseFuncGuard());

        var body = ParseStatementBlockUntil(TokenKind.End);
        Expect(TokenKind.End, "'end'");
        return new FuncDecl(isMut, isVirtual, isOverride, isOperator, name, opLexeme, typeParams,
            parameters, guards, body, SourceSpan.Combine(start, Previous().Span), isStatic: isStatic);
    }

    FuncGuard ParseFuncGuard()
    {
        var start = Previous().Span;
        // Pattern: `when MedKit m [when cond]`  OR  boolean/call expr `when amount > 0`
        if (Check(TokenKind.Identifier) && PeekNext().Kind == TokenKind.Identifier)
        {
            var typeTok = Advance();
            var bindTok = Advance();
            Expr? extra = null;
            if (Match(TokenKind.When))
                extra = ParseOr();
            return new FuncGuard(extra, typeTok.Text, bindTok.Text,
                SourceSpan.Combine(start, Previous().Span));
        }

        var cond = ParseOr();
        return new FuncGuard(cond, null, null, SourceSpan.Combine(start, cond.Span));
    }

    List<ParameterSyntax> ParseParameterList()
    {
        var list = new List<ParameterSyntax>();
        if (Check(TokenKind.RParen)) return list;

        do
        {
            list.Add(ParseParameter());
        } while (Match(TokenKind.Comma));

        return list;
    }

    ParameterSyntax ParseParameter()
    {
        var start = Peek().Span;
        var (typeName, isMut, name) = ParseBindingHeader();
        Expr? def = null;
        if (Match(TokenKind.Equal))
            def = ParseAssign();
        return new ParameterSyntax(typeName, isMut, name, def, SourceSpan.Combine(start, Previous().Span));
    }

    List<string> ParseOptionalTypeParams()
    {
        var list = new List<string>();
        if (!Match(TokenKind.Of)) return list;
        list.Add(Expect(TokenKind.Identifier, "type parameter").Text);
        while (Match(TokenKind.Comma))
            list.Add(Expect(TokenKind.Identifier, "type parameter").Text);
        return list;
    }

    // ---- statements ----

    List<Stmt> ParseStatementBlockUntil(TokenKind terminator)
    {
        var list = new List<Stmt>();
        while (!CheckBlockTerminator(terminator) && !IsAtEnd() &&
               !Check(TokenKind.Else) && !Check(TokenKind.Elif) &&
               !Check(TokenKind.Catch) && !Check(TokenKind.Finally) &&
               !Check(TokenKind.When) && !Check(TokenKind.Get) && !Check(TokenKind.Set) &&
               !(Check(TokenKind.Mut) && PeekNext().Kind == TokenKind.Set))
        {
            list.Add(ParseStatement());
        }

        return list;
    }

    /// <summary>
    /// Soft <c>end</c>: <c>end = x</c> / <c>end.y</c> / <c>end(…)</c> are statements/exprs, not block closers.
    /// </summary>
    bool CheckBlockTerminator(TokenKind terminator)
    {
        if (!Check(terminator)) return false;
        if (terminator != TokenKind.End) return true;
        var next = PeekNext().Kind;
        return next is not (
            TokenKind.Equal or TokenKind.PlusEqual or TokenKind.MinusEqual or
            TokenKind.Starequal or TokenKind.Slashequal or
            TokenKind.Dot or TokenKind.LParen or TokenKind.LBracket or
            TokenKind.Less or TokenKind.LessEqual or TokenKind.Greater or TokenKind.GreaterEqual or
            TokenKind.EqualEqual or TokenKind.BangEqual or
            TokenKind.Plus or TokenKind.Minus or TokenKind.Star or TokenKind.Slash or TokenKind.Percent or
            TokenKind.And or TokenKind.Or or TokenKind.Is);
    }

    Stmt ParseStatement()
    {
        if (Match(TokenKind.Return))
        {
            var start = Previous().Span;
            Expr? value = null;
            if (!CheckBlockTerminator(TokenKind.End) && !Check(TokenKind.Else) && !Check(TokenKind.Elif) &&
                !Check(TokenKind.Catch) && !Check(TokenKind.Finally) && !Check(TokenKind.When) &&
                !IsAtEnd() && !Check(TokenKind.Semicolon) && CanStartExpression(Peek().Kind))
            {
                value = ParseAssign();
            }

            OptionalSemicolon();
            return new ReturnStmt(value, SourceSpan.Combine(start, Previous().Span));
        }

        if (Match(TokenKind.Throw))
        {
            var start = Previous().Span;
            var value = ParseAssign();
            OptionalSemicolon();
            return new ThrowStmt(value, SourceSpan.Combine(start, Previous().Span));
        }

        if (Check(TokenKind.If)) return ParseIf();
        if (Check(TokenKind.Foreach)) return ParseForeach();
        if (Check(TokenKind.While)) return ParseWhile();
        if (Check(TokenKind.Match)) return ParseMatch();
        if (Check(TokenKind.Try)) return ParseTry();
        // Soft keyword: `ui … end` block only when not `ui.Member` / `ui = …`
        if (Check(TokenKind.Ui) && PeekNext().Kind is not (TokenKind.Dot or TokenKind.Equal or TokenKind.LParen
            or TokenKind.LBracket or TokenKind.PlusEqual or TokenKind.MinusEqual
            or TokenKind.Starequal or TokenKind.Slashequal))
            return ParseUiBlock();

        if (IsBindingStart())
        {
            var start = Peek().Span;
            var (typeName, isMut, name) = ParseBindingHeader();
            Expr? init = null;
            if (Match(TokenKind.Equal))
                init = ParseAssign();
            OptionalSemicolon();
            return new BindingStmt(typeName, isMut, name, init, SourceSpan.Combine(start, Previous().Span));
        }

        var expr = ParseAssign();
        OptionalSemicolon();
        return new ExpressionStmt(expr, expr.Span);
    }

    /// <summary>
    /// <c>foreach (Type? name in expr) … end</c> or <c>foreach Type? name in expr … end</c>.
    /// </summary>
    ForeachStmt ParseForeach()
    {
        var start = Advance().Span; // foreach
        bool paren = Match(TokenKind.LParen);

        string? typeName = null;
        string itemName;

        // Type name + item, or bare item name
        if (Check(TokenKind.Identifier) && PeekNext().Kind == TokenKind.Identifier)
        {
            typeName = Advance().Text;
            // dotted type: Game.Node — uncommon; keep simple Identifier for now
            while (Match(TokenKind.Dot))
                typeName += "." + Expect(TokenKind.Identifier, "type name segment").Text;
            itemName = Expect(TokenKind.Identifier, "foreach item name").Text;
        }
        else
        {
            itemName = Expect(TokenKind.Identifier, "foreach item name").Text;
        }

        Expect(TokenKind.In, "'in'");
        var collection = ParseAssign();
        if (paren)
            Expect(TokenKind.RParen, "')'");

        var body = ParseStatementBlockUntil(TokenKind.End);
        Expect(TokenKind.End, "'end'");
        return new ForeachStmt(typeName, itemName, collection, body,
            SourceSpan.Combine(start, Previous().Span));
    }

    WhileStmt ParseWhile()
    {
        var start = Advance().Span; // while
        var condition = ParseAssign();
        var body = ParseStatementBlockUntil(TokenKind.End);
        Expect(TokenKind.End, "'end'");
        return new WhileStmt(condition, body, SourceSpan.Combine(start, Previous().Span));
    }

    IfStmt ParseIf()
    {
        var start = Advance().Span; // if
        var cond = ParseOr();
        // optional pattern: if x is T n when …
        // already covered if user writes `item is MedKit m when …` as expression via IsExpr + and? 
        // Support `if item is MedKit m when m.charges > 0` by extending ParseOr for trailing when on IsExpr in ParseComparison — handled in ParseIs.

        // Also allow: if … when guard  after condition (expression guard)
        Expr condition = cond;
        if (Match(TokenKind.When))
        {
            var guard = ParseOr();
            condition = new BinaryExpr(cond, BinaryOp.And, guard, SourceSpan.Combine(cond.Span, guard.Span));
        }

        var thenBody = ParseStatementBlockUntilAny(TokenKind.Elif, TokenKind.Else, TokenKind.End);
        var elifs = new List<(Expr, IReadOnlyList<Stmt>)>();
        while (Match(TokenKind.Elif))
        {
            var econd = ParseOr();
            if (Match(TokenKind.When))
            {
                var g = ParseOr();
                econd = new BinaryExpr(econd, BinaryOp.And, g, SourceSpan.Combine(econd.Span, g.Span));
            }

            var ebody = ParseStatementBlockUntilAny(TokenKind.Elif, TokenKind.Else, TokenKind.End);
            elifs.Add((econd, ebody));
        }

        IReadOnlyList<Stmt>? elseBody = null;
        if (Match(TokenKind.Else))
            elseBody = ParseStatementBlockUntil(TokenKind.End);

        Expect(TokenKind.End, "'end'");
        return new IfStmt(condition, thenBody, elifs, elseBody, SourceSpan.Combine(start, Previous().Span));
    }

    MatchStmt ParseMatch()
    {
        var start = Advance().Span;
        var expr = ParseAssign();
        var arms = new List<MatchArm>();
        IReadOnlyList<Stmt>? elseBody = null;

        while (!Check(TokenKind.End) && !IsAtEnd())
        {
            if (Match(TokenKind.Else))
            {
                elseBody = ParseStatementBlockUntil(TokenKind.End);
                break;
            }

            Expect(TokenKind.When, "'when'");
            var armStart = Previous().Span;
            string? typeName = null;
            string? bind = null;
            if (Check(TokenKind.Identifier))
            {
                typeName = Advance().Text;
                var dotted = false;
                while (Match(TokenKind.Dot))
                {
                    dotted = true;
                    typeName += "." + Expect(TokenKind.Identifier, "pattern path").Text;
                }

                // Bind only for simple type patterns: `when MedKit m`
                // Not after enum paths like `when Kind.A` (next ident is usually a statement).
                if (!dotted && Check(TokenKind.Identifier) && PeekNext().Kind != TokenKind.Equal)
                    bind = Advance().Text;
            }

            Expr? guard = null;
            if (Match(TokenKind.When))
                guard = ParseOr();

            var body = ParseStatementBlockUntilAny(TokenKind.When, TokenKind.Else, TokenKind.End);
            arms.Add(new MatchArm(typeName, bind, guard, body, SourceSpan.Combine(armStart, Previous().Span)));
        }

        Expect(TokenKind.End, "'end'");
        return new MatchStmt(expr, arms, elseBody, SourceSpan.Combine(start, Previous().Span));
    }

    TryStmt ParseTry()
    {
        var start = Advance().Span;
        var body = ParseStatementBlockUntilAny(TokenKind.Catch, TokenKind.Finally, TokenKind.End);
        string? catchName = null;
        IReadOnlyList<Stmt>? catchBody = null;
        IReadOnlyList<Stmt>? finallyBody = null;

        if (Match(TokenKind.Catch))
        {
            if (Check(TokenKind.Identifier))
                catchName = Advance().Text;
            catchBody = ParseStatementBlockUntilAny(TokenKind.Finally, TokenKind.End);
        }

        if (Match(TokenKind.Finally))
            finallyBody = ParseStatementBlockUntil(TokenKind.End);

        Expect(TokenKind.End, "'end'");
        return new TryStmt(body, catchName, catchBody, finallyBody, SourceSpan.Combine(start, Previous().Span));
    }

    List<Stmt> ParseStatementBlockUntilAny(params TokenKind[] terminators)
    {
        var list = new List<Stmt>();
        while (!IsAtEnd() && !terminators.Any(t => CheckBlockTerminator(t)))
            list.Add(ParseStatement());
        return list;
    }

    // ---- declarative ui ----

    static readonly HashSet<string> UiContainerKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "toolbar", "vbox", "hbox", "hsplit", "panel"
    };

    UiBlockStmt ParseUiBlock()
    {
        var start = Advance().Span; // ui
        var elements = new List<UiElementNode>();
        while (!Check(TokenKind.End) && !IsAtEnd())
            elements.Add(ParseUiElement());
        Expect(TokenKind.End, "'end'");
        return new UiBlockStmt(elements, SourceSpan.Combine(start, Previous().Span));
    }

    UiElementNode ParseUiElement()
    {
        var kindTok = Expect(TokenKind.Identifier, "ui element name");
        var kind = kindTok.Text;
        var props = ParseUiProps();
        IReadOnlyList<UiElementNode>? children = null;
        if (UiContainerKinds.Contains(kind))
        {
            var kids = new List<UiElementNode>();
            while (!Check(TokenKind.End) && !IsAtEnd())
                kids.Add(ParseUiElement());
            Expect(TokenKind.End, "'end'");
            children = kids;
        }

        return new UiElementNode(kind, props, children, SourceSpan.Combine(kindTok.Span, Previous().Span));
    }

    List<UiProp> ParseUiProps()
    {
        var props = new List<UiProp>();

        // Leading positional label: button "Run"
        if (Check(TokenKind.String))
        {
            var expr = ParsePrimary();
            props.Add(new UiProp(null, expr, expr.Span));
        }

        while (true)
        {
            if (Match(TokenKind.Comma))
            {
                if (Check(TokenKind.Identifier) && PeekNext().Kind == TokenKind.Colon)
                {
                    var nameTok = Advance();
                    Expect(TokenKind.Colon, "':'");
                    var value = ParseUiPropValue();
                    props.Add(new UiProp(nameTok.Text, value, SourceSpan.Combine(nameTok.Span, value.Span)));
                    continue;
                }

                if (Check(TokenKind.String))
                {
                    var expr = ParsePrimary();
                    props.Add(new UiProp(null, expr, expr.Span));
                    continue;
                }

                break;
            }

            // Named prop after kind (no comma required for the first): chrome title: "x"
            if (Check(TokenKind.Identifier) && PeekNext().Kind == TokenKind.Colon)
            {
                var nameTok = Advance();
                Expect(TokenKind.Colon, "':'");
                var value = ParseUiPropValue();
                props.Add(new UiProp(nameTok.Text, value, SourceSpan.Combine(nameTok.Span, value.Span)));
                continue;
            }

            break;
        }

        OptionalSemicolon();
        return props;
    }

    /// <summary>Prop values — assignment is not allowed; handlers stay as bare names.</summary>
    Expr ParseUiPropValue() => ParseOr();

    // ---- expressions (low → high) ----

    Expr ParseAssign()
    {
        var expr = ParseOr();
        if (Match(TokenKind.Equal) || Match(TokenKind.PlusEqual) || Match(TokenKind.MinusEqual) ||
            Match(TokenKind.Starequal) || Match(TokenKind.Slashequal))
        {
            var opTok = Previous();
            var value = ParseAssign();
            var op = opTok.Kind switch
            {
                TokenKind.Equal => AssignOp.Assign,
                TokenKind.PlusEqual => AssignOp.AddAssign,
                TokenKind.MinusEqual => AssignOp.SubAssign,
                TokenKind.Starequal => AssignOp.MulAssign,
                TokenKind.Slashequal => AssignOp.DivAssign,
                _ => AssignOp.Assign
            };
            return new AssignExpr(expr, op, value, SourceSpan.Combine(expr.Span, value.Span));
        }

        return expr;
    }

    Expr ParseOr()
    {
        var expr = ParseAnd();
        while (Match(TokenKind.Or))
        {
            var right = ParseAnd();
            expr = new BinaryExpr(expr, BinaryOp.Or, right, SourceSpan.Combine(expr.Span, right.Span));
        }

        return expr;
    }

    Expr ParseAnd()
    {
        var expr = ParseEquality();
        while (Match(TokenKind.And))
        {
            var right = ParseEquality();
            expr = new BinaryExpr(expr, BinaryOp.And, right, SourceSpan.Combine(expr.Span, right.Span));
        }

        return expr;
    }

    Expr ParseEquality()
    {
        var expr = ParseComparison();
        while (Match(TokenKind.EqualEqual) || Match(TokenKind.BangEqual))
        {
            var op = Previous().Kind == TokenKind.EqualEqual ? BinaryOp.Equal : BinaryOp.NotEqual;
            var right = ParseComparison();
            expr = new BinaryExpr(expr, op, right, SourceSpan.Combine(expr.Span, right.Span));
        }

        return expr;
    }

    Expr ParseComparison()
    {
        var expr = ParseIsAs();
        while (Match(TokenKind.Less) || Match(TokenKind.LessEqual) ||
               Match(TokenKind.Greater) || Match(TokenKind.GreaterEqual))
        {
            var op = Previous().Kind switch
            {
                TokenKind.Less => BinaryOp.Less,
                TokenKind.LessEqual => BinaryOp.LessEqual,
                TokenKind.Greater => BinaryOp.Greater,
                _ => BinaryOp.GreaterEqual
            };
            var right = ParseIsAs();
            expr = new BinaryExpr(expr, op, right, SourceSpan.Combine(expr.Span, right.Span));
        }

        return expr;
    }

    Expr ParseIsAs()
    {
        var expr = ParseTerm();
        if (Match(TokenKind.Is))
        {
            var typeTok = Expect(TokenKind.Identifier, "type name after 'is'");
            string? bind = null;
            // Only bind a name when followed by `when` — otherwise the next line's
            // identifier (e.g. GameManager.…) would be eaten as a bind name.
            if (Check(TokenKind.Identifier) && PeekNext().Kind == TokenKind.When)
                bind = Advance().Text;

            Expr result = new IsExpr(expr, typeTok.Text, bind, SourceSpan.Combine(expr.Span, Previous().Span));

            // `… is T n when guard`  (expression guard attached to is)
            if (Match(TokenKind.When))
            {
                var guard = ParseOr();
                result = new BinaryExpr(result, BinaryOp.And, guard, SourceSpan.Combine(result.Span, guard.Span));
            }

            return result;
        }

        if (Match(TokenKind.As))
        {
            // Treat `as Type` as a unary-ish cast via IsExpr-like call; use Member? Keep simple Name for now.
            var typeTok = Expect(TokenKind.Identifier, "type name after 'as'");
            // Represent as call to synthetic cast: keep IsExpr with bind null for now? Better: Unary not fit.
            // Use CallExpr on name "as_Type" — ugly. Dedicated later.
            return new IsExpr(expr, typeTok.Text, null, SourceSpan.Combine(expr.Span, typeTok.Span));
        }

        return expr;
    }

    Expr ParseTerm()
    {
        var expr = ParseFactor();
        while (Match(TokenKind.Plus) || Match(TokenKind.Minus))
        {
            var op = Previous().Kind == TokenKind.Plus ? BinaryOp.Add : BinaryOp.Sub;
            var right = ParseFactor();
            expr = new BinaryExpr(expr, op, right, SourceSpan.Combine(expr.Span, right.Span));
        }

        return expr;
    }

    Expr ParseFactor()
    {
        var expr = ParseUnary();
        while (Match(TokenKind.Star) || Match(TokenKind.Slash) || Match(TokenKind.Percent))
        {
            var op = Previous().Kind switch
            {
                TokenKind.Star => BinaryOp.Mul,
                TokenKind.Slash => BinaryOp.Div,
                _ => BinaryOp.Mod
            };
            var right = ParseUnary();
            expr = new BinaryExpr(expr, op, right, SourceSpan.Combine(expr.Span, right.Span));
        }

        return expr;
    }

    Expr ParseUnary()
    {
        if (Match(TokenKind.Not) || Match(TokenKind.Minus) || Match(TokenKind.Plus))
        {
            var opTok = Previous();
            var op = opTok.Kind switch
            {
                TokenKind.Not => UnaryOp.Not,
                TokenKind.Minus => UnaryOp.Minus,
                _ => UnaryOp.Plus
            };
            var operand = ParseUnary();
            return new UnaryExpr(op, operand, SourceSpan.Combine(opTok.Span, operand.Span));
        }

        if (Match(TokenKind.Await))
        {
            var start = Previous().Span;
            var operand = ParseUnary();
            return new AwaitExpr(operand, SourceSpan.Combine(start, operand.Span));
        }

        return ParsePostfix();
    }

    Expr ParsePostfix()
    {
        var expr = ParsePrimary();
        while (true)
        {
            if (Match(TokenKind.LParen))
            {
                var args = new List<Expr>();
                if (!Check(TokenKind.RParen))
                {
                    do { args.Add(ParseAssign()); }
                    while (Match(TokenKind.Comma));
                }

                var rp = Expect(TokenKind.RParen, "')'");
                expr = new CallExpr(expr, args, SourceSpan.Combine(expr.Span, rp.Span));
            }
            else if (Match(TokenKind.Dot))
            {
                var name = Expect(TokenKind.Identifier, "member name");
                expr = new MemberExpr(expr, name.Text, SourceSpan.Combine(expr.Span, name.Span));
            }
            else if (Match(TokenKind.LBracket))
            {
                var index = ParseAssign();
                var rb = Expect(TokenKind.RBracket, "']'");
                expr = new IndexExpr(expr, index, SourceSpan.Combine(expr.Span, rb.Span));
            }
            else break;
        }

        return expr;
    }

    Expr ParsePrimary()
    {
        if (Match(TokenKind.Number))
            return new NumberExpr(Previous().Text, Previous().Span);
        if (Match(TokenKind.String))
            return new StringExpr(Previous().Text, Previous().Span);
        if (Match(TokenKind.True))
            return new BoolExpr(true, Previous().Span);
        if (Match(TokenKind.False))
            return new BoolExpr(false, Previous().Span);
        if (Match(TokenKind.Null))
            return new NullExpr(Previous().Span);
        // [a, b, c] → List literal (mutable). new Array(...) for fixed arrays.
        if (Match(TokenKind.LBracket))
        {
            var start = Previous().Span;
            var elements = new List<Expr>();
            if (!Check(TokenKind.RBracket))
            {
                do { elements.Add(ParseAssign()); }
                while (Match(TokenKind.Comma));
            }
            var rb = Expect(TokenKind.RBracket, "']'");
            return new ListLiteralExpr(elements, isArray: false, SourceSpan.Combine(start, rb.Span));
        }
        if (Match(TokenKind.Self) || Match(TokenKind.This))
        {
            var tok = Previous();
            return new SelfExpr(tok.Span, tok.Text);
        }
        if (Match(TokenKind.Base))
            return new BaseExpr(Previous().Span);

        if (Match(TokenKind.New))
        {
            var start = Previous().Span;
            // C[Type] is inheritance-only — `new` always uses RL / imported type names.
            var typeName = Expect(TokenKind.Identifier, "type name after 'new'").Text;
            while (Match(TokenKind.Dot))
                typeName += "." + Expect(TokenKind.Identifier, "type name segment").Text;

            Expect(TokenKind.LParen, "'('");
            var args = new List<Expr>();
            if (!Check(TokenKind.RParen))
            {
                do { args.Add(ParseAssign()); }
                while (Match(TokenKind.Comma));
            }

            var rp = Expect(TokenKind.RParen, "')'");
            return new NewExpr(typeName, args, SourceSpan.Combine(start, rp.Span));
        }

        // C[Type] is not an expression — only valid as a class base (`class Foo < C[GameNode]`).
        if (Match(TokenKind.Identifier))
            return new NameExpr(Previous().Text, Previous().Span);

        // Soft keywords as names in expressions (`ui.Add`, `while i < end`, `self` param refs).
        if (Match(TokenKind.Ui))
            return new NameExpr("ui", Previous().Span);
        if (Match(TokenKind.End))
            return new NameExpr("end", Previous().Span);
        if (Match(TokenKind.Func))
            return new NameExpr("func", Previous().Span);

        if (Match(TokenKind.LParen))
        {
            var start = Previous().Span;
            var inner = ParseAssign();
            var rp = Expect(TokenKind.RParen, "')'");
            // Keep inner span? Prefer full paren span for tracing.
            return inner is ErrorExpr ? inner : new GroupedExpr(inner, SourceSpan.Combine(start, rp.Span));
        }

        Error(Peek(), "Expected expression");
        var errSpan = Peek().Span;
        if (!IsAtEnd()) Advance();
        return new ErrorExpr(errSpan);
    }

    // ---- binding helpers ----

    /// <summary>Class/module field: bare <c>Name = expr</c> (immutable, no type).</summary>
    bool IsBareFieldAssignStart() =>
        Check(TokenKind.Identifier) && PeekNext().Kind == TokenKind.Equal;

    bool IsBindingStart()
    {
        // mut name  (name may be the `ui` keyword — still a valid local)
        if (Check(TokenKind.Mut) && IsBindingNameKind(PeekNext().Kind))
            return true;

        // Type mut name  OR  Type name [=]
        if (Check(TokenKind.Identifier))
        {
            var n1 = PeekNext().Kind;
            if (n1 == TokenKind.Mut) return true;
            if (n1 == TokenKind.Identifier)
            {
                // Type name — could also be `foo bar` call? No, calls use `(`.
                // Could be `label describe` confusion — in statement position Type name is binding.
                return true;
            }

            // name =   → binding without type (immutable) if followed by = and not ==
            // But `name =` is also assignment expression. Prefer assignment expression for bare `name =`.
            // Binding without type requires `mut name` or `Type name`.
        }

        return false;
    }

    static bool IsBindingNameKind(TokenKind kind) =>
        kind is TokenKind.Identifier or TokenKind.Ui or TokenKind.Self or TokenKind.This
            or TokenKind.End or TokenKind.Func;

    string ExpectBindingName(string what)
    {
        if (Match(TokenKind.Ui))
            return "ui";
        if (Match(TokenKind.Self))
            return "self";
        if (Match(TokenKind.This))
            return "this";
        // Soft: `end` / `func` as parameter names (ConvSlice(text, start, end))
        if (Match(TokenKind.End))
            return "end";
        if (Match(TokenKind.Func))
            return "func";
        return Expect(TokenKind.Identifier, what).Text;
    }

    (string? typeName, bool isMut, string name) ParseBindingHeader()
    {
        if (Check(TokenKind.Mut))
        {
            Advance();
            var name = ExpectBindingName("binding name");
            return (null, true, name);
        }

        if (Check(TokenKind.Identifier) && PeekNext().Kind == TokenKind.Mut)
        {
            var typeName = Advance().Text;
            Expect(TokenKind.Mut, "'mut'");
            var name = ExpectBindingName("binding name");
            return (typeName, true, name);
        }

        if (Check(TokenKind.Identifier) && PeekNext().Kind == TokenKind.Identifier)
        {
            var typeName = Advance().Text;
            var name = Expect(TokenKind.Identifier, "binding name");
            return (typeName, false, name.Text);
        }

        // Bare `Name = expr` field (no type, immutable)
        if (Check(TokenKind.Identifier) && PeekNext().Kind == TokenKind.Equal)
        {
            var name = Advance().Text;
            return (null, false, name);
        }

        // Bare keyword-as-name: `self`, `end` (params)
        if (IsBindingNameKind(Peek().Kind) || Check(TokenKind.End) || Check(TokenKind.Func))
        {
            var name = ExpectBindingName("binding name");
            return (null, false, name);
        }

        var n = Expect(TokenKind.Identifier, "binding name");
        return (null, false, n.Text);
    }

    static bool IsOverloadableOperator(TokenKind kind) => kind is
        TokenKind.Plus or TokenKind.Minus or TokenKind.Star or TokenKind.Slash or TokenKind.Percent or
        TokenKind.EqualEqual or TokenKind.BangEqual or TokenKind.Less or TokenKind.LessEqual or
        TokenKind.Greater or TokenKind.GreaterEqual or TokenKind.PlusEqual or TokenKind.MinusEqual or
        TokenKind.Starequal or TokenKind.Slashequal;

    static bool CanStartExpression(TokenKind kind) => kind is
        TokenKind.Identifier or TokenKind.Number or TokenKind.String or TokenKind.True or TokenKind.False or
        TokenKind.Null or TokenKind.Self or TokenKind.This or TokenKind.Base or TokenKind.New or TokenKind.LParen or
        TokenKind.LBracket or TokenKind.Minus or TokenKind.Plus or TokenKind.Not or TokenKind.Await or
        TokenKind.Ui or TokenKind.End or TokenKind.Func;

    // ---- token utils ----

    void OptionalSemicolon() => Match(TokenKind.Semicolon);

    bool Match(TokenKind kind)
    {
        if (!Check(kind)) return false;
        Advance();
        return true;
    }

    bool Check(TokenKind kind) => Peek().Kind == kind;

    Token Advance()
    {
        if (!IsAtEnd()) _current++;
        return Previous();
    }

    bool IsAtEnd() => Peek().Kind == TokenKind.EndOfFile;

    Token Peek() => _tokens[Math.Min(_current, _tokens.Count - 1)];

    Token PeekNext()
    {
        int i = _current + 1;
        return i < _tokens.Count ? _tokens[i] : _tokens[^1];
    }

    Token Previous() => _tokens[Math.Max(0, _current - 1)];

    /// <summary>Parse <c>C[Type]</c> / <c>C[Namespace.Type]</c> without consuming on mismatch.</summary>
    bool TryParseClrTypeName(out string typeName, out SourceSpan span)
    {
        typeName = "";
        span = default;
        if (!Check(TokenKind.Identifier) || Peek().Text != "C")
            return false;
        if (PeekNext().Kind != TokenKind.LBracket)
            return false;

        var start = Advance().Span; // C
        Expect(TokenKind.LBracket, "'['");
        typeName = Expect(TokenKind.Identifier, "CLR type name").Text;
        while (Match(TokenKind.Dot))
            typeName += "." + Expect(TokenKind.Identifier, "CLR type name segment").Text;
        var end = Expect(TokenKind.RBracket, "']'");
        span = SourceSpan.Combine(start, end.Span);
        return true;
    }

    Token Expect(TokenKind kind, string expected)
    {
        if (Check(kind)) return Advance();
        Error(Peek(), $"Expected {expected}, found {Peek().Kind}");
        throw new ParseBail();
    }

    void Error(Token token, string message) =>
        _diagnostics.Add(Diagnostic.Error(message, token.Span, "RL0100"));

    void SynchronizeDeclaration()
    {
        while (!IsAtEnd())
        {
            if (Check(TokenKind.Enum) || Check(TokenKind.Class) || Check(TokenKind.Struct) || Check(TokenKind.Func) ||
                Check(TokenKind.Module) || Check(TokenKind.Import) ||
                (Check(TokenKind.Virtual) && PeekNext().Kind == TokenKind.Class) ||
                Check(TokenKind.Mut) || Check(TokenKind.Override))
                return;
            Advance();
        }
    }

    sealed class ParseBail : Exception;
}
