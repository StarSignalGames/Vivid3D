namespace ResonanceTests;

public sealed record FeatureTest(string Name, string ScriptFile, string Description);

public static class FeatureCatalog
{
    /// <summary>Section 1 — one entry per language feature (ResDesign/Code Examples.md).</summary>
    public static IReadOnlyList<FeatureTest> Language { get; } =
    [
        new("ModuleDeclaration", "Language/01_ModuleDeclaration.rl", "Explicit module name"),
        new("ImportModule", "Language/02_ImportModule.rl", "Import a module namespace"),
        new("ImportType", "Language/03_ImportType.rl", "Import a single type"),
        new("ImportAlias", "Language/04_ImportAlias.rl", "Import with alias"),
        new("LineComment", "Language/05_LineComment.rl", "Line comments with #"),
        new("BlockComment", "Language/06_BlockComment.rl", "Block comments with ##"),
        new("Enum", "Language/07_Enum.rl", "Enum declaration and use"),
        new("Class", "Language/08_Class.rl", "Empty / basic class"),
        new("Inheritance", "Language/09_Inheritance.rl", "Single inheritance"),
        new("VirtualClass", "Language/10_VirtualClass.rl", "virtual class (open)"),
        new("ImmutableBinding", "Language/11_ImmutableBinding.rl", "Immutable bindings"),
        new("MutableBinding", "Language/12_MutableBinding.rl", "mut bindings"),
        new("DynamicBinding", "Language/13_DynamicBinding.rl", "Dynamic (untyped) binding"),
        new("Field", "Language/14_Field.rl", "Class fields"),
        new("Property", "Language/15_Property.rl", "Properties get/set"),
        new("Function", "Language/16_Function.rl", "Immutable function"),
        new("MutFunction", "Language/17_MutFunction.rl", "mut function writing state"),
        new("FunctionGuards", "Language/18_FunctionGuards.rl", "Function when-guards"),
        new("Overload", "Language/19_Overload.rl", "Function overloading"),
        new("Generics", "Language/20_Generics.rl", "Generics of T (parse + call)"),
        new("VirtualOverride", "Language/21_VirtualOverride.rl", "virtual / override methods"),
        new("OperatorOverload", "Language/22_OperatorOverload.rl", "operator + overload"),
        new("StructValueSemantics", "Language/39_StructValueSemantics.rl", "struct copies on assign and field store"),
        new("StructTypedArithmetic", "Language/40_StructTypedArithmetic.rl", "typed numeric locals and struct field reads"),
        new("ClassFieldTypedAccess", "Language/41_ClassFieldTypedAccess.rl", "slot-indexed numeric fields on classes"),
        new("MixedFieldSlots", "Language/42_MixedFieldSlots.rl", "typed numeric and object fields in one class"),
        new("BareFieldNames", "Language/43_BareFieldNames.rl", "bare field names read and written as self fields"),
        new("Dispose", "Language/23_Dispose.rl", "dispose method convention"),
        new("IfElifElse", "Language/24_IfElifElse.rl", "if / elif / else"),
        new("IfPatternGuard", "Language/25_IfPatternGuard.rl", "if pattern + when guard"),
        new("Match", "Language/26_Match.rl", "match / when"),
        new("ThrowCatch", "Language/27_ThrowCatch.rl", "throw / try / catch"),
        new("Null", "Language/28_Null.rl", "null checks"),
        new("NewAndCall", "Language/29_NewAndCall.rl", "new + method call"),
        new("SelfAndBase", "Language/30_SelfAndBase.rl", "self / this and base"),
        new("Await", "Language/31_Await.rl", "await (HOST — parse + note)"),
        new("CsharpInterop", "Language/32_CsharpInterop.rl", "Node pack + GameNode (bridge details in Host §4)"),
        new("SemicolonOptional", "Language/33_SemicolonOptional.rl", "Optional semicolons"),
        new("UnaryMinus", "Language/34_UnaryMinus.rl", "Unary minus: 5 + -2"),
        new("ComplexExpression", "Language/35_ComplexExpression.rl", "Grouped unary/binary assign"),
        new("ThisKeyword", "Language/36_ThisKeyword.rl", "this == self for fields/methods"),
        new("ListAndArray", "Language/37_ListAndArray.rl", "List / Array / indexing / Count"),
        new("Foreach", "Language/38_Foreach.rl", "foreach over List and Array"),
    ];

    /// <summary>Section 2 — integrated demos combining many features.</summary>
    public static IReadOnlyList<FeatureTest> General { get; } =
    [
        new("RpgCombatRound", "General/01_RpgCombatRound.rl", "Hero vs goblin: classes, guards, props, inheritance"),
        new("InventoryShop", "General/02_InventoryShop.rl", "Buy/sell items: enums, match, mut, null, overload"),
        new("Vec2Physics", "General/03_Vec2Physics.rl", "SimVec2 + operator overload + nested math"),
        new("BankAccount", "General/04_BankAccount.rl", "Deposit/withdraw with guards + properties + try/catch"),
        new("ShapeAreas", "General/05_ShapeAreas.rl", "Virtual shapes: override area(), polymorphism"),
        new("QuestLog", "General/06_QuestLog.rl", "Quest states via enum match + class methods"),
        new("DamagePipeline", "General/07_DamagePipeline.rl", "Overloads + crit + armor formula"),
        new("PotionBelt", "General/08_PotionBelt.rl", "Pattern guards on MedKit / mana flask"),
        new("Fibonacci", "General/09_Fibonacci.rl", "Recursion + bindings + print table"),
        new("Scoreboard", "General/10_Scoreboard.rl", "Players, scores, ranking with if/elif"),
        new("DialogueTree", "General/11_DialogueTree.rl", "Branching dialogue with match + enums"),
        new("ResourceHandle", "General/12_ResourceHandle.rl", "Acquire / use / dispose lifecycle"),
        new("TempConverter", "General/13_TempConverter.rl", "C/F/K conversion overloads + expressions"),
        new("EnemyWave", "General/14_EnemyWave.rl", "Spawn overloads + wave loop + totals"),
        new("StatBlock", "General/15_StatBlock.rl", "RPG stats properties + derived power"),
        new("SafeDivide", "General/16_SafeDivide.rl", "try/catch around bad math + recovery"),
        new("LootTable", "General/17_LootTable.rl", "Weighted-ish loot via match + enums"),
        new("ClockTimer", "General/18_ClockTimer.rl", "Tick simulation, mut state, clamps"),
        new("StringBuilderStory", "General/19_StringBuilderStory.rl", "String concat narrative + conditions"),
        new("TripleInheritance", "General/20_TripleInheritance.rl", "A→B→C chain with base calls"),
        new("GuardFailCatch", "General/21_GuardFailCatch.rl", "Failed when-guard raised + caught"),
        new("MiniCalculator", "General/22_MiniCalculator.rl", "Ops enum + match evaluate expressions"),
        new("HealthRegen", "General/23_HealthRegen.rl", "DoT/HoT ticks with clamps + guards"),
        new("TeamRoster", "General/24_TeamRoster.rl", "Multiple objects, loops via recursion"),
        new("ExprStress", "General/25_ExprStress.rl", "Heavy unary/binary/grouping stress"),
    ];

    /// <summary>Section 3 — VirtualEngine Resonance packs (mods/Maths, …).</summary>
    public static IReadOnlyList<FeatureTest> Engine { get; } =
    [
        new("Vec2Ops", "Engine/01_Vec2Ops.rl", "Vec2 + - * / unary, scalar, component"),
        new("Vec3Chain", "Engine/02_Vec3Chain.rl", "Vec3 chain mul + cross/dot"),
        new("Vec4Scale", "Engine/03_Vec4Scale.rl", "Vec4 ops and scalar multiply"),
        new("Mat3Transform", "Engine/04_Mat3Transform.rl", "Matrix3 * Vec3 and Mat3 * Mat3"),
        new("Mat4Transform", "Engine/05_Mat4Transform.rl", "Matrix4 translate * Vec3/Vec4"),
        new("VecMatChain", "Engine/06_VecMatChain.rl", "vec1 * vec2 * mat (user expression style)"),
        new("ImportMaths", "Engine/07_ImportMaths.rl", "import Maths / Maths.Vec3 usage"),
    ];
}
