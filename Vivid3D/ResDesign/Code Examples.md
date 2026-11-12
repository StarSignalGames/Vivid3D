# ResonanceLang â€” Code Examples

Purpose: one explained, self-contained snippet per language feature.  
Audience: designer reference + seed material for the user guide.

**Maintenance rule (mandatory):** when any language feature is added or changed, add or update the matching entry here in the same change.

**File roles**

| Ext | Role |
| --- | --- |
| `.rl` | End-user / game / tool scripts (what you `ResonanceRT.Run`) |
| `.mod` | Reusable library packages under `mods/<PackageName>/` |

**Runtime:** `new ResonanceRT(modsPath)` loads **every** `mods/*/*.mod` package at construction. Scripts can then use exports by short name (`Hero`) or package path (`Combat.Hero`). Optional `import` binds aliases / documents intent.

Format per entry:

### FeatureName
**What** â€” one-line definition  
**Why** â€” when you use it  
Then a code fence, then **Notes** if needed.

```rl
...snippet...
```

---

## Packages & scripts

### ModPackageLayout
**What** â€” Each library is a folder under `mods/`, containing one or more `.mod` files.  
**Why** â€” Share combat, UI helpers, math, etc. across many `.rl` scripts without copy-paste.

```text
mods/
  Combat/
    combat.mod        # recommended primary name (lowercase folder)
    weapons.mod       # optional extra units (loaded Aâ†’Z)
  Items/
    items.mod
```

**Notes:** Folder name = package name (`Combat`). All `*.mod` in that folder load when the runtime is created. `.mod` syntax is the same language as `.rl`.

---

### ResonanceRTPreload
**What** â€” Constructing a runtime preloads the whole mods tree.  
**Why** â€” Any script run on that instance can call into library code immediately.

```csharp
var rt = new ResonanceRT(@"C:\MyGame\mods");
// rt.LoadedPackages includes Combat, Items, ...
var result = rt.Run(@"C:\MyGame\scripts\play.rl");
```

**Notes:** Each `ResonanceRT` instance is independent. Create a new one for a clean environment (as ResonanceTests does per demo).

---

### ModuleDeclaration
**What** â€” Names the current compilation unit (`module X`).  
**Why** â€” Clear identity for scripts and `.mod` packages; defaults to file name if omitted.

```rl
module Combat
```

**Notes:** In a `.mod` under `mods/Combat/`, prefer `module Combat` to match the folder.

---

### ImportModule
**What** â€” Brings a whole preloaded package into a local name.  
**Why** â€” Document dependency, or alias the package. Types are already usable without import after preload.

```rl
module Demo
import Combat

func main()
    mut h = new Combat.Hero()
    return 1
end
```

**Notes:** After preload, `new Hero()` also works (short export name). `import Combat` is useful for clarity and `Combat.Type` style access.

---

### ImportType
**What** â€” Binds one export from a package into the current script.  
**Why** â€” Explicit dependency on a single type/function.

```rl
module Demo
import Combat.Hero

func main()
    mut h = new Hero()
    return 1
end
```

**Notes:** Requires package folder `mods/Combat/` with that export. Failures list available exports.

---

### ImportAlias
**What** â€” Same as import type/package, with a local rename.  
**Why** â€” Avoid name clashes or shorten long names.

```rl
module Demo
import Combat.MedKit as Kit

func main()
    mut k = new Kit()
    return k.charges
end
```

---

## Comments

### LineComment
**What** â€” `#` comments out the rest of the line.  
**Why** â€” Quick notes; ignored by the lexer.

```rl
module Demo
# This is a line comment
func main()
    return 0
end
```

---

### BlockComment
**What** â€” `## ... ##` multi-line comment (non-nesting in v1).  
**Why** â€” Longer explanations or temporarily disable a region.

```rl
module Demo
##
  Block comment for longer notes.
##
func main()
    return 0
end
```

---

## Types & OOP

### Enum
**What** â€” Named set of constants (`EnemyKind.Grunt`).  
**Why** â€” Discrete states, item ids, dialogue replies, match arms.

```rl
module Demo
enum EnemyKind
    Grunt
    Elite
    Boss
end

func main()
    print(EnemyKind.Elite)
    return 1
end
```

**Notes:** Access with `EnumName.Member`. Match with `when EnemyKind.Elite`.

---

### Class
**What** â€” Reference type with fields, properties, and methods.  
**Why** â€” Primary user-defined type (no separate structs in v1).

```rl
module Demo
class Player
end

func main()
    mut p = new Player()
    print(p)
    return 1
end
```

---

### Inheritance
**What** â€” Single inheritance via `class Child < Parent`.  
**Why** â€” Share fields/methods; specialize behavior.

```rl
module Demo
virtual class Character
    float mut health = 100.0
end

class Player < Character
end

func main()
    mut p = new Player()
    print(p.health)
    return p.health
end
```

**Notes:** Parent should be `virtual class` (or otherwise open) because classes are **final by default**.

---

### VirtualClass
**What** â€” `virtual class` may be subclassed.  
**Why** â€” Opt-in extensibility; keeps most types sealed.

```rl
module Demo
virtual class Character
end

class Player < Character
end
```

---

### Field
**What** â€” Per-instance stored data on a class.  
**Why** â€” State: health, gold, flags.

```rl
module Demo
class Counter
    float mut value = 0.0
end

func main()
    mut c = new Counter()
    print(c.value)
    return c.value
end
```

**Notes:** Use `mut` on fields you assign after construction. Immutable fields are set once (typically at init).

---

### Property
**What** â€” `get` / `mut set` accessors with optional type.  
**Why** â€” Controlled reads/writes; inspector-friendly surface later.

```rl
module Demo
class Counter
    float mut _value = 0.0

    property float Value
        get
            return _value
        end
        mut set
            _value = value
        end
    end
end

func main()
    mut c = new Counter()
    c.Value = 42.0
    print(c.Value)
    return c.Value
end
```

**Notes:** Setter uses implicit parameter `value`. Keep a distinct backing field (`_value`).

---

### VirtualOverride
**What** â€” `virtual func` in a base; `override func` in a child.  
**Why** â€” Polymorphism (`shape.area()` runs the concrete type).

```rl
module Demo
virtual class Animal
    virtual func speak()
        return "..."
    end
end

class Cat < Animal
    override func speak()
        return "meow"
    end
end

func main()
    mut c = new Cat()
    print(c.speak())
    return 1
end
```

---

### SelfAndBase
**What** â€” `self` / `this` are the receiver (identical); `base` calls the parent implementation.  
**Why** â€” Extend parent behavior without copy-paste. With HostBridge, `this.Position` / `this.Move(...)` hit C# host members the same way.

```rl
module Demo
virtual class Character
    float mut health = 100.0
    virtual func name()
        return "char"
    end
end

class Hero < Character
    override func name()
        return base.name() + ":hero"
    end
    mut func hurt(n)
        this.health = this.health - n
    end
end

func main()
    mut h = new Hero()
    h.hurt(5.0)
    print(h.name(), h.health)
    return h.health
end
```

---

### Dispose
**What** â€” Convention: `mut func dispose()` releases resources.  
**Why** â€” Deterministic cleanup hook for handles / host objects.

```rl
module Demo
class Handle
    float mut closed = 0.0
    mut func dispose()
        closed = 1.0
        print("disposed")
    end
end

func main()
    mut h = new Handle()
    h.dispose()
    return h.closed
end
```

---

### Generics
**What** â€” Type parameters with `of T` (C#-like).  
**Why** â€” Reuse algorithms/containers across types.

```rl
module Demo
func first of T(a, b)
    return a
end

class Box of T
    mut item = null
end

func main()
    print(first(7, 9))
    return first(7, 9)
end
```

**Notes:** Runtime is dynamic; generics are mainly structural for now.

---

### OperatorOverload
**What** â€” `func operator +(other)` (and similar) on a class.  
**Why** â€” Natural math for vectors, colors, etc.

```rl
module Demo
class Vec2
    float mut x = 0.0
    float mut y = 0.0
    func operator +(other)
        mut r = new Vec2()
        r.x = x + other.x
        r.y = y + other.y
        return r
    end
end

func main()
    mut a = new Vec2()
    a.x = 1.0
    a.y = 2.0
    mut b = new Vec2()
    b.x = 3.0
    b.y = 4.0
    mut c = a + b
    print(c.x, c.y)
    return c.x
end
```

---

## Bindings, functions, mutability

### ImmutableBinding
**What** â€” Bindings are immutable by default.  
**Why** â€” Safer defaults; accidental reassignment is an error.

```rl
module Demo
func main()
    float x = 25.5
    print(x)
    return x
end
```

---

### MutableBinding
**What** â€” `mut` allows reassignment (`float mut x = â€¦`).  
**Why** â€” Counters, accumulators, state machines.

```rl
module Demo
func main()
    float mut x = 25.5
    x = x + 1.0
    print(x)
    return x
end
```

**Notes:** Style `Type mut name = expr` or `mut name = expr`.

---

### DynamicBinding
**What** â€” Omit the type; values can change kind at runtime.  
**Why** â€” Rapid scripting; gradual typing later with annotations.

```rl
module Demo
func main()
    mut x = 10
    print("num", x)
    x = "ok"
    print("str", x)
    return 1
end
```

---

### Function
**What** â€” `func` is immutable by default (reads / pure-ish host reads).  
**Why** â€” Default safer surface; mark writers with `mut func`.

```rl
module Demo
func add(a, b)
    return a + b
end

func main()
    print(add(2, 3))
    return add(2, 3)
end
```

---

### MutFunction
**What** â€” `mut func` may write fields / call write-capable APIs.  
**Why** â€” State changes are visible at the signature.

```rl
module Demo
class Counter
    float mut value = 0.0
    mut func bump()
        value = value + 1.0
    end
end

func main()
    mut c = new Counter()
    c.bump()
    c.bump()
    print(c.value)
    return c.value
end
```

---

### FunctionGuards
**What** â€” `when` clauses before the body; all must succeed.  
**Why** â€” Preconditions (dose > 0, alive, enough gold). Failure raises `GuardError`.

```rl
module Demo
class Vial
    float mut amount = 10.0
    mut func drink(dose)
        when dose > 0.0
        when amount >= dose
        amount = amount - dose
    end
end

func main()
    mut v = new Vial()
    v.drink(3.0)
    print("left", v.amount)
    return v.amount
end
```

**Notes:** Catch with `try/catch` if you want soft failure (see ThrowCatch / GuardFailCatch demos).

---

### Overload
**What** â€” Same function name, different parameter lists.  
**Why** â€” `spawn()`, `spawn(hp)`, `damage(a, armor, crit)`, etc.

```rl
module Demo
func describe(x)
    return "one"
end

func describe(x, label)
    return label
end

func main()
    print(describe(1))
    print(describe(1, "two"))
    return 1
end
```

**Notes:** Demo resolver matches primarily by arity.

---

## Control flow & errors

### IfElifElse
**What** â€” Classic branching with `if` / `elif` / `else` / `end`.  
**Why** â€” Decisions and ranking logic.

```rl
module Demo
func sign(n)
    if n > 0
        return 1
    elif n < 0
        return -1
    else
        return 0
    end
end

func main()
    print(sign(5), sign(-2), sign(0))
    return sign(5)
end
```

---

### IfPatternGuard
**What** â€” `if x is Type name when condition` (expression guards only in if/match).  
**Why** â€” Safe downcast + extra check in one step (potions, interactables).

```rl
module Demo
class MedKit
    float mut charges = 1.0
    float heal = 25.0
end

mut func tryUse(item)
    if item is MedKit m when m.charges > 0.0
        m.charges = m.charges - 1.0
        return m.heal
    end
    return 0.0
end

func main()
    mut kit = new MedKit()
    print(tryUse(kit))
    print(tryUse(kit))
    return 1
end
```

---

### Match
**What** â€” Multi-way branch on a value with `when` arms.  
**Why** â€” Enums, simple state machines, calculators.

```rl
module Demo
enum Kind
    A
    B
end

func label(k)
    match k
        when Kind.A
            return "A"
        when Kind.B
            return "B"
        else
            return "?"
    end
end

func main()
    print(label(Kind.A))
    print(label(Kind.B))
    return 1
end
```

**Notes:** Prefer full `Enum.Member` in arms (not bare enum type name).

---

### ThrowCatch
**What** â€” `throw` + `try` / `catch` / `finally`.  
**Why** â€” Error path alongside guards (guards = expected gates; exceptions = failures).

```rl
module Demo
func parsePositive(n)
    if n <= 0
        throw "expected positive"
    end
    return n
end

func safe(n)
    try
        return parsePositive(n)
    catch e
        print("caught", e)
        return 0
    end
end

func main()
    print(safe(5))
    print(safe(-1))
    return 1
end
```

---

### Null
**What** â€” `null` is a value; compare with `==` / `!=`.  
**Why** â€” Optional references, empty slots.

```rl
module Demo
func orZero(x)
    if x == null
        return 0
    end
    return x
end

func main()
    print(orZero(null))
    print(orZero(9))
    return 1
end
```

---

## Objects & calls

### NewAndCall
**What** â€” `new Type()` constructs; `obj.method()` invokes.  
**Why** â€” Core gameplay object use.

```rl
module Demo
class Enemy
    float mut health = 100.0
    mut func take(amount)
        when amount > 0.0
        health = health - amount
    end
end

func main()
    mut e = new Enemy()
    e.take(10.0)
    print(e.health)
    return e.health
end
```

---

### SemicolonOptional
**What** â€” `;` may terminate statements but is never required.  
**Why** â€” C# familiarity without forcing noise.

```rl
module Demo
func sum(a, b)
    mut t = a + b;
    return t;
end

func main()
    print(sum(4, 6))
    return sum(4, 6)
end
```

---

## Expressions

### UnaryMinus
**What** â€” `-` before a value is unary (tokenized separate from the number).  
**Why** â€” Correct parsing of `5 + -2`, physics signs, etc.

```rl
module Demo
func main()
    mut x = 5 + -2
    print(x)
    return x
end
```

**Notes:** Lexer emits `Minus` + `Number`; parser builds `UnaryExpr`.

---

### ComplexExpression
**What** â€” Grouping, unary, and binary combine with normal precedence.  
**Why** â€” Real formulas without surprise associativity.

```rl
module Demo
func main()
    mut a = 0
    a = (1 + -2) * -3
    print(a)
    return a
end
```

**Notes:** Spans on every AST node cover the full expression for editor underlines.

---

## Host-dependent (later)

### Await
**What** â€” `await` suspends until a host delay/frame.  
**Why** â€” Coroutines / timed gameplay without OS threads.

```rl
module Demo
# HOST â€” needs engine scheduler
func main()
    print("Await is HOST-only until scheduler is wired")
    return 1
end
```

```rl
# Future form:
# mut func pulse()
#     await Host.nextFrame()
#     await Host.delay(0.25)
# end
```

---

### CsharpInterop
**What** — Call engine C# APIs through `CsReflectBridge` on `RlObject.Host`.  
**Why** — GameNode scripts use the same names as C# (`Position`, `Move`, `Children`) without `node_*` helpers.

```rl
module Demo
import Node
import Maths

class Spinner < GameNode
    override func OnInit()
        this.Position = new Vec3(1.0, 2.0, 3.0)
        this.AddTag("spin")
    end
    override func OnUpdate(dt)
        Move(new Vec3(0.0, 0.0, dt))
        mut e = this.EulerRotation
        this.EulerRotation = new Vec3(e.x, e.y + dt * 90.0, e.z)
    end
end
```

**Notes:** `self` / `this` are identical. After RL fields/methods miss, HostBridge handles get/set/invoke. Maths `Vec*` ↔ OpenTK only at that boundary. ResonanceTests section **4. Host / Bridge** covers Position, tags, Children foreach, and RlReflect.

---

### ListAndArray
**What** — Built-in mutable `List` and fixed `Array`, plus `[…]` literals.  
**Why** — Script-side collections without a .mod; index with `L[i]`, size via `Count`.

```rl
module Demo
func main()
    mut L = [1.0, 2.0, 3.0]
    L.add(4.0)
    mut A = new Array(10.0, 20.0)
    print(L.Count, A[1], A.IsArray)
    return L[0] + A[0]
end
```

**Notes:** `new Array(n)` with one number creates a fixed list of `n` nulls. `new List()` starts empty.

---

### Foreach
**What** — `foreach` iterates RL List/Array and any host `IEnumerable`.  
**Why** — Walk `this.Children`, custom `List<T>` properties, arrays, etc. in one syntax.

```rl
module Demo
import Node
import Maths

func nudge_children(node, dt)
    foreach(GameNode child in node.Children)
        child.Move(new Vec3(dt, 0.0, 0.0))
    end
end

func main()
    mut L = [1.0, 2.0, 3.0]
    mut s = 0.0
    foreach x in L
        s = s + x
    end
    return s
end
```

**Notes:** Optional type filter (`GameNode`) skips non-matching elements (e.g. mesh components on `Children`). Parens optional: `foreach(x in L)` or `foreach x in L`.

---

### ThisKeyword
**What** — `this` is an alias of `self` (same receiver).  
**Why** — Familiar C#/JS spelling; works for RL fields and HostBridge members.

```rl
module Demo
class Box
    float mut n = 0.0
    mut func bump()
        this.n = this.n + 1.0
    end
end

func main()
    mut b = new Box()
    b.bump()
    return b.n
end
```

---

### HostBridgeSequence
**What** — Any C# `IEnumerable` (not just `Children`) becomes an RL `Sequence` at the host boundary.  
**Why** — `foreach` over engine lists without copying into RL List first.

```csharp
// Host property (any IEnumerable)
public List<float> Values { get; set; }
```

```rl
foreach x in this.Values
    print(x)
end
```

**Notes:** Implemented in `CsReflectBridge.ToRl` → `RlHostSequence`. Count available when the CLR type implements `ICollection`.

---

### RlReflectEditor
**What** — `rt.Reflect` / `Resonance.Analyze` for IntelliSense and span diagnostics.  
**Why** — Script editor completions merge RL members with HostBridge catalogs.

```csharp
var rt = ResonanceEngine.CreateRuntime();
rt.HostBridge = CsReflectBridge.ForScene(rt);
var comps = rt.Reflect.GetCompletions("GameNode", "Pos", afterDot: true, hostClrType: typeof(GameNode));
var result = Resonance.Analyze(source, rt, path, preferredClass: "MyNode", hostClrType: typeof(GameNode));
// result.Diagnostics (RL2xxx), result.Symbols (outline)
```

---

## Quick engine usage

```csharp
// Create runtime → all mods/*/*.mod load immediately
var rt = new ResonanceRT(@"C:\MyGame\mods");
rt.HostBridge = CsReflectBridge.ForScene(rt); // editor / play host

// Run an end-user script (.rl)
var result = rt.Run(@"C:\MyGame\scripts\level1.rl");
if (!result.Success)
    Console.WriteLine(result.Message);
```
