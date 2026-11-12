using System.Globalization;
using System.Text;
using ResonanceLang.Ast;
using ResonanceLang.Runtime;

namespace ResonanceLang.Gpu;

/// <summary>Lowers a <c>GClass</c> AST to a GLSL 450 compute shader.</summary>
public static class RlGpuGlslEmitter
{
    const int LocalSize = 256;

    public static string Emit(RlClassType gpuType, IReadOnlyDictionary<string, RlClassType> knownTypes)
    {
        if (!gpuType.IsGpu)
            throw new RlRuntimeException($"Type '{gpuType.Name}' is not a GClass");

        if (!gpuType.Methods.TryGetValue("Process", out var procs) || procs.Count == 0)
            throw new RlRuntimeException($"GClass '{gpuType.Name}' has no GProcess");

        var process = procs[0];
        var buffers = gpuType.Fields.Where(f => f.GpuAccess != RlGpuBufferAccess.None).ToList();
        var sb = new StringBuilder(2048);
        sb.AppendLine("#version 450");
        sb.AppendLine($"layout(local_size_x = {LocalSize}) in;");
        sb.AppendLine();

        // Structs referenced by buffers / helpers
        // Emit each struct after the structs it contains (GLSL needs members declared first).
        var emitted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var b in buffers)
        {
            if (!string.IsNullOrEmpty(b.ElementTypeName) && !IsBuiltinGpuType(b.ElementTypeName!))
                EmitStructWithDeps(sb, b.ElementTypeName!, knownTypes, emitted);
        }

        int binding = 0;
        foreach (var b in buffers)
        {
            string elem = MapType(b.ElementTypeName ?? "float");
            string qual = b.GpuAccess switch
            {
                RlGpuBufferAccess.Read => "readonly",
                RlGpuBufferAccess.Write => "writeonly",
                _ => ""
            };
            sb.AppendLine($"layout(std430, binding = {binding}) {qual} buffer Buf_{b.Name} {{");
            sb.AppendLine($"    {elem} items[];");
            sb.AppendLine($"}} {b.Name};");
            sb.AppendLine();
            binding++;
        }

        // Push constants: count + remaining Process params
        sb.AppendLine("layout(push_constant) uniform PushConstants {");
        sb.AppendLine("    uint count;");
        for (int p = 1; p < process.Parameters.Count; p++)
        {
            var prm = process.Parameters[p];
            string t = MapType(prm.TypeName ?? "float");
            // Flatten Vec/Matrix and simple GStruct / class into scalar members when possible
            if (IsVecOrMat(prm.TypeName))
                sb.AppendLine($"    {t} {prm.Name};");
            else if (!string.IsNullOrEmpty(prm.TypeName) &&
                     knownTypes.TryGetValue(prm.TypeName!, out var pt) &&
                     (pt.IsGStruct || IsSimpleDataClass(pt)))
            {
                foreach (var f in pt.Fields.Where(f => f.GpuAccess == RlGpuBufferAccess.None))
                    sb.AppendLine($"    {MapType(f.TypeName ?? "float")} {prm.Name}_{f.Name};");
            }
            else
                sb.AppendLine($"    {t} {prm.Name};");
        }
        sb.AppendLine("} pc;");
        sb.AppendLine();

        // Helper methods (all non-Process funcs on the GClass)
        foreach (var kv in gpuType.Methods)
        {
            if (kv.Key == "Process") continue;
            foreach (var fn in kv.Value)
                EmitHelper(sb, fn);
        }

        sb.AppendLine("void main() {");
        sb.AppendLine("    uint index = gl_GlobalInvocationID.x;");
        sb.AppendLine("    if (index >= pc.count) return;");
        var locals = new HashSet<string>(StringComparer.Ordinal) { "index" };
        foreach (var prm in process.Parameters)
            locals.Add(prm.Name);
        foreach (var stmt in process.Body)
            EmitStmt(sb, stmt, "    ", locals, process, knownTypes);
        sb.AppendLine("}");
        return sb.ToString();
    }

    static bool IsBuiltinGpuType(string name) =>
        name is "float" or "int" or "bool" or "uint"
            or "Vec2" or "Vec3" or "Vec4"
            or "Matrix3" or "Matrix4"
            or "vec2" or "vec3" or "vec4" or "mat3" or "mat4";

    static bool IsVecOrMat(string? name) =>
        name is "Vec2" or "Vec3" or "Vec4" or "Matrix3" or "Matrix4"
            or "float" or "int" or "bool" or "uint";

    static bool IsSimpleDataClass(RlClassType t) =>
        t.Fields.Count > 0 &&
        t.Fields.All(f => f.GpuAccess == RlGpuBufferAccess.None &&
                          (f.TypeName is null or "float" or "int" or "bool" or "Vec2" or "Vec3" or "Vec4"));

    static void EmitStructWithDeps(StringBuilder sb, string name, IReadOnlyDictionary<string, RlClassType> known, HashSet<string> emitted)
    {
        if (IsBuiltinGpuType(name) || !emitted.Add(name))
            return;
        if (known.TryGetValue(name, out var type))
        {
            foreach (var f in InstanceFields(type))
            {
                string ft = f.TypeName ?? "float";
                if (!IsBuiltinGpuType(ft) && known.ContainsKey(ft))
                    EmitStructWithDeps(sb, ft, known, emitted);
            }
        }
        EmitStruct(sb, name, known);
    }

    /// <summary>Instance fields in declaration order. Static fields are not part of the buffer element.</summary>
    static IEnumerable<Ast.FieldDecl> InstanceFields(RlClassType type) => type.Fields.Where(f => !f.IsStatic);

    static void EmitStruct(StringBuilder sb, string name, IReadOnlyDictionary<string, RlClassType> known)
    {
        if (!known.TryGetValue(name, out var type))
        {
            // Unknown — emit empty placeholder; caller should have registered GStruct
            sb.AppendLine($"struct {name} {{ float _pad; }};");
            sb.AppendLine();
            return;
        }
        // Field order must match RlGpuRuntime.Std430StructOf, which packs the element bytes.
        sb.AppendLine($"struct {name} {{");
        foreach (var f in InstanceFields(type))
            sb.AppendLine($"    {MapType(f.TypeName ?? "float")} {f.Name};");
        sb.AppendLine("};");
        sb.AppendLine();
    }

    public static string MapType(string typeName) => typeName switch
    {
        "Vec2" or "vec2" => "vec2",
        "Vec3" or "vec3" => "vec3",
        "Vec4" or "vec4" => "vec4",
        "Matrix3" or "mat3" => "mat3",
        "Matrix4" or "mat4" => "mat4",
        "int" or "Int" => "int",
        "bool" or "Bool" => "bool",
        "uint" or "Uint" => "uint",
        "float" or "Float" or "number" => "float",
        _ => typeName
    };

    static void EmitHelper(StringBuilder sb, FuncDecl fn)
    {
        string ret = InferReturnType(fn);
        sb.Append($"{ret} {fn.Name}(");
        for (int i = 0; i < fn.Parameters.Count; i++)
        {
            if (i > 0) sb.Append(", ");
            var p = fn.Parameters[i];
            sb.Append($"{MapType(p.TypeName ?? "float")} {p.Name}");
        }
        sb.AppendLine(") {");
        var locals = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in fn.Parameters) locals.Add(p.Name);
        foreach (var stmt in fn.Body)
            EmitStmt(sb, stmt, "    ", locals, fn, null);
        sb.AppendLine("}");
        sb.AppendLine();
    }

    static string InferReturnType(FuncDecl fn)
    {
        foreach (var s in fn.Body)
        {
            if (s is ReturnStmt { Value: not null })
                return "float"; // good enough for Wave helpers; expand later
        }
        return "void";
    }

    static void EmitStmt(
        StringBuilder sb,
        Stmt stmt,
        string indent,
        HashSet<string> locals,
        FuncDecl owner,
        IReadOnlyDictionary<string, RlClassType>? known)
    {
        switch (stmt)
        {
            case BindingStmt b:
                locals.Add(b.Name);
                string ty = MapType(b.TypeName ?? "float");
                if (b.Initializer != null)
                    sb.AppendLine($"{indent}{ty} {b.Name} = {EmitExpr(b.Initializer, owner)};");
                else
                    sb.AppendLine($"{indent}{ty} {b.Name};");
                break;
            case ExpressionStmt e:
                sb.AppendLine($"{indent}{EmitExpr(e.Expression, owner)};");
                break;
            case ReturnStmt r:
                sb.AppendLine(r.Value == null
                    ? $"{indent}return;"
                    : $"{indent}return {EmitExpr(r.Value, owner)};");
                break;
            case IfStmt iff:
                sb.AppendLine($"{indent}if ({EmitExpr(iff.Condition, owner)}) {{");
                foreach (var s in iff.ThenBody)
                    EmitStmt(sb, s, indent + "    ", locals, owner, known);
                sb.Append($"{indent}}}");
                foreach (var elif in iff.Elifs)
                {
                    sb.AppendLine($" else if ({EmitExpr(elif.Condition, owner)}) {{");
                    foreach (var s in elif.Body)
                        EmitStmt(sb, s, indent + "    ", locals, owner, known);
                    sb.Append($"{indent}}}");
                }
                if (iff.ElseBody != null)
                {
                    sb.AppendLine(" else {");
                    foreach (var s in iff.ElseBody)
                        EmitStmt(sb, s, indent + "    ", locals, owner, known);
                    sb.Append($"{indent}}}");
                }
                sb.AppendLine();
                break;
            default:
                sb.AppendLine($"{indent}/* unsupported stmt {stmt.GetType().Name} */");
                break;
        }
    }

    static string EmitExpr(Expr expr, FuncDecl owner) => expr switch
    {
        NumberExpr n => NormalizeNumber(n.Literal),
        BoolExpr b => b.Value ? "true" : "false",
        NameExpr n => ResolveName(n.Name, owner),
        SelfExpr => "/*self*/",
        UnaryExpr u => u.Op switch
        {
            UnaryOp.Minus => $"-({EmitExpr(u.Operand, owner)})",
            UnaryOp.Plus => $"+({EmitExpr(u.Operand, owner)})",
            UnaryOp.Not => $"!({EmitExpr(u.Operand, owner)})",
            _ => $"/*unop*/({EmitExpr(u.Operand, owner)})"
        },
        BinaryExpr b => $"({EmitExpr(b.Left, owner)} {MapBin(b.Op)} {EmitExpr(b.Right, owner)})",
        GroupedExpr g => $"({EmitExpr(g.Inner, owner)})",
        MemberExpr m => $"{EmitExpr(m.Target, owner)}.{m.Name}",
        IndexExpr ix => EmitIndex(ix, owner),
        CallExpr c => EmitCall(c, owner),
        AssignExpr a => EmitAssign(a, owner),
        NewExpr n => EmitNew(n, owner),
        _ => $"/*expr:{expr.GetType().Name}*/0.0"
    };

    static string EmitIndex(IndexExpr ix, FuncDecl owner)
    {
        // Positions[index] → Positions.items[index]
        if (ix.Target is NameExpr buf)
            return $"{buf.Name}.items[{EmitExpr(ix.Index, owner)}]";
        return $"{EmitExpr(ix.Target, owner)}[{EmitExpr(ix.Index, owner)}]";
    }

    static string EmitAssign(AssignExpr a, FuncDecl owner)
    {
        string op = a.Op switch
        {
            AssignOp.AddAssign => "+=",
            AssignOp.SubAssign => "-=",
            AssignOp.MulAssign => "*=",
            AssignOp.DivAssign => "/=",
            _ => "="
        };
        return $"{EmitExpr(a.Target, owner)} {op} {EmitExpr(a.Value, owner)}";
    }

    static string EmitCall(CallExpr c, FuncDecl owner)
    {
        string callee = c.Callee switch
        {
            NameExpr n => MapBuiltinFn(n.Name),
            MemberExpr m => $"{EmitExpr(m.Target, owner)}.{m.Name}",
            _ => EmitExpr(c.Callee, owner)
        };
        var args = string.Join(", ", c.Args.Select(a => EmitExpr(a, owner)));
        return $"{callee}({args})";
    }

    static string EmitNew(NewExpr n, FuncDecl owner)
    {
        string t = MapType(n.TypeName);
        var args = string.Join(", ", n.Args.Select(a => EmitExpr(a, owner)));
        if (t is "vec2" or "vec3" or "vec4" or "mat3" or "mat4")
            return $"{t}({args})";
        return $"{t}({args})";
    }

    static string MapBuiltinFn(string name) => name switch
    {
        "sin" or "Sin" => "sin",
        "cos" or "Cos" => "cos",
        "tan" or "Tan" => "tan",
        "abs" or "Abs" => "abs",
        "sqrt" or "Sqrt" => "sqrt",
        "floor" or "Floor" => "floor",
        "ceil" or "Ceil" => "ceil",
        "min" or "Min" => "min",
        "max" or "Max" => "max",
        "pow" or "Pow" => "pow",
        "length" or "Length" => "length",
        "normalize" or "Normalize" => "normalize",
        "dot" or "Dot" => "dot",
        "cross" or "Cross" => "cross",
        "vec2" => "vec2",
        "vec3" => "vec3",
        "vec4" => "vec4",
        _ => name
    };

    static string MapBin(BinaryOp op) => op switch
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
        BinaryOp.And => "&&",
        BinaryOp.Or => "||",
        _ => "+"
    };

    static string ResolveName(string name, FuncDecl owner)
    {
        if (name == "index") return "index";
        // Only GProcess params live in the push-constant block. Helper params
        // (e.g. waveY's x/z/t) must stay as bare GLSL names — rewriting them to
        // pc.x broke SPIR-V (`'x' : no such field in structure 'pc'`).
        if (!string.Equals(owner.Name, "Process", StringComparison.Ordinal))
            return name;
        for (int p = 0; p < owner.Parameters.Count; p++)
        {
            if (owner.Parameters[p].Name == name)
                return p == 0 ? "pc.count" : $"pc.{name}";
        }
        return name;
    }

    static string NormalizeNumber(string literal)
    {
        if (double.TryParse(literal, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
            return d.ToString("G9", CultureInfo.InvariantCulture);
        return literal;
    }
}
