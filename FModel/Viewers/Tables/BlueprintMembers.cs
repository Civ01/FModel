using System;
using System.Collections.Generic;
using System.Linq;
using CUE4Parse.MappingsProvider;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Component;
using CUE4Parse.UE4.Assets.Exports.Engine;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Objects.Properties;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Versions;
using FModel.Viewers.BlueprintGraph;

namespace FModel.Viewers.Tables;

public enum BlueprintMemberKind { Variables, Components, Inherited, Generated }

/// <summary>One of a Blueprint's member lists.</summary>
public sealed record BlueprintMemberList(BlueprintMemberKind Kind, TableModel Table)
{
    /// <summary>With the inherited members, which are faint.</summary>
    public bool IsAll { get; init; }
    public string Title => Kind switch
    {
        BlueprintMemberKind.Variables => IsAll ? "All Properties" : "Own Properties",
        BlueprintMemberKind.Components => IsAll ? "All Components" : "Own Components",
        BlueprintMemberKind.Inherited => "Changed Inherited",
        _ => Kind.ToString(),
    };
    public string Header => $"{Title} ({Table.Rows.Count:N0})";
}

/// <summary>
/// What a Blueprint class itself adds and changes, read from its class and default object: variables, components, and other values
/// than its parent has. The rows only point at the parsed package.
/// </summary>
public sealed class BlueprintMembers
{
    private const int MaxDepth = 64;

    /// <summary>"BP_Hero", without the class's "_C".</summary>
    public string Name { get; private init; }
    public string Parent { get; private init; }
    /// <summary>The three lists; <see cref="BlueprintMemberKind.Generated"/> only if there is something in it.</summary>
    public IReadOnlyList<BlueprintMemberList> Lists { get; private init; }
    /// <summary>What couldn't be read, for the log. The lists have everything else.</summary>
    public IReadOnlyList<string> Problems { get; private init; }

    private Reader _reader;

    /// <summary>
    /// The same lists, with inherited variables and components added to the own ones. Reads the parents, so better not on the UI thread.
    /// </summary>
    public (IReadOnlyList<BlueprintMemberList> Lists, IReadOnlyList<string> Problems) ReadInherited() => _reader.ReadAll(Lists);

    /// <summary>Whether some values are still "(C++ default)".</summary>
    public bool NeedsCppDefaults => _reader.NeedsCppDefaults;

    /// <summary>Puts the actual values in place of "(C++ default)", in the rows that are already there. Returns why it can't, or null.</summary>
    public string FillCppDefaults(CppDefaults defaults) => _reader.FillCppDefaults(defaults);

    /// <summary>The Blueprint class of a package, or null.</summary>
    public static UBlueprintGeneratedClass ClassOf(IPackage package)
    {
        for (var i = 0; i < package.ExportMapLength; i++)
        {
            // Asks for the class's name first: other exports don't have to be read.
            if (new FPackageIndex(package, i + 1).ResolvedObject is { } export && export.Class?.Name.Text.EndsWith("GeneratedClass", StringComparison.Ordinal) == true &&
                export.Load() is UBlueprintGeneratedClass type) return type;
        }
        return null;
    }

    /// <summary>Whether the Blueprint graph would have anything to show: an event graph or a function.</summary>
    public static bool HasGraphs(UBlueprintGeneratedClass type) =>
        type.FuncMap.Values.Any(f => f?.Load() is UFunction function && !function.FunctionFlags.HasFlag(EFunctionFlags.FUNC_Delegate));

    /// <param name="mappings">Tells which C++ class an inherited property is from, and the names of C++ enum entries.</param>
    public static BlueprintMembers Read(UBlueprintGeneratedClass type, EGame game, TypeMappings mappings, Func<string, bool> packageExists) =>
        new Reader(type, mappings, new TableFormat(game) { PackageExists = packageExists }).Read();

    private sealed class Reader(UBlueprintGeneratedClass type, TypeMappings mappings, TableFormat format)
    {
        private readonly List<string> _problems = [];

        public BlueprintMembers Read()
        {
            TableModel.ReadEnumNames(type, format);
            var defaults = Defaults(type);
            var components = (Try("the components", () => ReadComponents(type, (_, template) => Values(template()))) ?? []).Select(r => With(r, false, IsRoot(r.Name))).ToList();
            var componentNames = components.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var stored = Levels[0];
            var properties = (type.ChildProperties ?? []).OfType<FProperty>().Where(p => !componentNames.Contains(p.Name.Text)).ToList();
            if (type.ChildProperties is not { Length: > 0 } && format.IsBeforeFieldProperties) _problems.Add("variables of games before UE 4.25 can't be listed");
            var own = (type.ChildProperties ?? []).Select(p => p.Name.Text).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var inherited = Try("the inherited values", () => ReadInherited(defaults, own)) ?? [];
            List<BlueprintMemberList> lists =
            [
                new(BlueprintMemberKind.Variables, Variables(properties.Where(IsUserVariable))),
                new(BlueprintMemberKind.Components, new TableModel(type.Name, "Components", "Component", ComponentColumns, components, format)),
                new(BlueprintMemberKind.Inherited, new TableModel(type.Name, "Changed inherited values", "Name", ["Value", "Parent's Value", "Declared In"], inherited, format)),
            ];
            var generated = Variables(properties.Where(p => !IsUserVariable(p)));
            if ((Try("the sparse class data", () => SparseData(defaults)) ?? []) is { Count: > 0 } sparse)
                generated = new TableModel(type.Name, generated.Description, generated.NameHeader, generated.Columns, [..generated.Rows, ..sparse], format);
            if (generated.Rows.Count > 0) lists.Add(new BlueprintMemberList(BlueprintMemberKind.Generated, generated));

            return new BlueprintMembers { Name = WithoutSuffix(type.Name), Parent = WithoutSuffix(type.SuperStruct?.Name ?? "None"), Lists = lists, Problems = _problems.ToList(), _reader = this };

            TableModel Variables(IEnumerable<FProperty> variables) => new(type.Name, "Variables", "Name", VariableColumns,
                variables.Select(p => new TableRow(TableFormat.MemberName(p.Name.Text), Variable(p, stored[p.Name.Text].FirstOrDefault()))).ToList(), format);
        }

        private static readonly string[] VariableColumns = ["Type", "Default", "Flags"], ComponentColumns = ["Class", "Attached To", "Changed Values"];

        private TableValue[] Variable(FProperty property, object stored) =>
        [
            new TableValue(TypeLayout.Link(property, format), format),
            new TableValue(stored ?? ZeroValue(property), format),
            new TableValue(string.Join(" · ", BlueprintGraphFlags.Describe(property.PropertyFlags)), format),
        ];

        /// <summary>Values the class keeps apart from its default object, as all of its objects share them: the nodes' settings of an animation Blueprint.</summary>
        private List<TableRow> SparseData(UObject defaults)
        {
            var types = (defaults?.SerializedSparseClassDataStruct?.ChildProperties ?? []).OfType<FProperty>().ToLookup(p => p.Name.Text);
            return TableFormat.Group(defaults?.SerializedSparseClassData?.Properties ?? []).Select(p => new TableRow(TableFormat.MemberName(p.Name),
                [types[p.Name].FirstOrDefault() is { } property ? new TableValue(TypeLayout.Link(property, format), format) : default, new TableValue(p.Value, format), new TableValue("Sparse Class Data", format)])).ToList();
        }

        private UObject Defaults(UClass owner) => Try($"the default values of {owner.Name}", () => owner.ClassDefaultObject?.Load());

        private HashSet<string> _blueprintNames;
        private List<ILookup<string, object>> _levels;
        /// <summary>What each class stores itself: this one, then its parents.</summary>
        private List<ILookup<string, object>> Levels => _levels ??= ParentDefaults.Select(Stored).Prepend(Stored(Defaults(type))).ToList();

        /// <summary>
        /// A property's value in the class at a level (0 = this one), put together if the classes store only what they changed about it. Null
        /// if none stores one; a <see cref="PartialValue"/> if the rest is a C++ default.
        /// </summary>
        private object ValueAt(string name, int level)
        {
            object result = null;
            var parts = new Stack<object>();
            for (var i = level; i < Levels.Count; i++)
            {
                if (Levels[i][name].FirstOrDefault() is not { } stored) continue;
                parts.Push(stored);
                if (!StoredDifference.IsPart(stored)) break;
            }
            if (parts.Count == 0) return null;
            // A Blueprint that declares it starts from nothing, so there the value is whole.
            _blueprintNames ??= Parents.Blueprints.SelectMany(b => b.ChildProperties ?? []).Select(p => p.Name.Text).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var isWhole = !StoredDifference.IsPart(parts.Peek()) || _blueprintNames.Contains(name);
            while (parts.TryPop(out var part)) result = result == null ? part : StoredDifference.Apply(part, result, format);
            return isWhole ? result : new PartialValue(result);
        }

        /// <summary>A cell that has to wait for the C++ default, whole or in part.</summary>
        private void AwaitCppDefault(PropertyInfo property, TableValue[] cells, int column, object value)
        {
            cells[column] = new TableValue(value ?? CppDefault, format);
            lock (_cppDefaults) _cppDefaults.Add((property.Name, property.MappingType, whole => cells[column] = new TableValue(value is PartialValue part ? StoredDifference.Apply(part.Stored, whole, format) : whole, format)));
        }

        private PropertyInfo NativeProperty(string name) => Parents.Native.SelectMany(n => n.Properties.Values).FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

        private static ILookup<string, object> Stored(UObject defaults) =>
            TableFormat.Group(defaults?.Properties ?? []).ToLookup(p => p.Name, p => p.Value, StringComparer.OrdinalIgnoreCase);

        /// <summary>The compiler marks what the user made as visible to Blueprints; its own additions (animation nodes, the event graph's frame) aren't.</summary>
        private static bool IsUserVariable(FProperty property) => (property.PropertyFlags & (EPropertyFlags.BlueprintVisible | EPropertyFlags.BlueprintAssignable)) != 0;

        /// <summary>
        /// The value of a variable without a stored one. The engine compares a class's own variables with zero when it saves the defaults, and
        /// always saves structs.
        /// </summary>
        private object ZeroValue(FProperty property) => property switch
        {
            FBoolProperty => false,
            FEnumProperty { Enum: { IsNull: false } index } => FirstEntry(index),
            FByteProperty { Enum: { IsNull: false } index } => FirstEntry(index),
            FFloatProperty or FDoubleProperty => 0d,
            FNumericProperty => 0,
            FNameProperty => "None",
            FObjectProperty or FInterfaceProperty => TableReference.None,
            _ => null, // empty
        };

        private object FirstEntry(FPackageIndex index)
        {
            try
            {
                if (index.TryLoad<UEnum>(out var type) && type.Names?.FirstOrDefault(n => n.Item2 == 0) is { } entry && !string.IsNullOrEmpty(entry.Item1.Text))
                    return new EnumValue(index.Name, EnumValue.Parse(entry.Item1.Text).Entry);
            }
            catch (Exception)
            {
                // Not in the archives: the number has to do.
            }
            return mappings?.Enums.GetValueOrDefault(index.Name)?.GetValueOrDefault(0) is { } name ? EnumValue.Parse(name) : 0;
        }

        // ---- components ----

        /// <param name="values">Makes the last cell from a component's name and its template, which is loaded only if asked for.</param>
        private List<TableRow> ReadComponents(UBlueprintGeneratedClass owner, Func<string, Func<UObject>, TableValue> values)
        {
            var rows = new List<TableRow>();
            if (owner.SimpleConstructionScript?.Load() is not USimpleConstructionScript script) return rows;
            var seen = new HashSet<USCS_Node>(ReferenceEqualityComparer.Instance);
            foreach (var root in script.RootNodes) Add(root, null, 0);
            foreach (var node in script.AllNodes) Add(node, null, 0); // all that isn't in the tree
            return rows;

            void Add(FPackageIndex index, string parent, int depth)
            {
                if (index is not { IsNull: false } || depth > MaxDepth) return;
                var node = Try($"component {index.Name}", () => index.Load() as USCS_Node);
                if (node == null || !seen.Add(node)) return;
                var name = node.InternalVariableName.Text;
                if (parent == null && node.TryGetValue(out FName inherited, "ParentComponentOrVariableName") && !inherited.IsNone) parent = inherited.Text;
                var socket = node.TryGetValue(out FName attach, "AttachToName") && !attach.IsNone ? $" (socket {attach.Text})" : "";
                node.TryGetValue(out FPackageIndex componentClass, "ComponentClass");
                var cell = values(name, () => Try($"the values of component {name}", () => node.ComponentTemplate?.Load()));
                rows.Add(new TableRow(name, [ClassCell(componentClass), new TableValue(parent + socket, format), cell]) { Depth = depth });
                foreach (var child in node.ChildNodes) Add(child, name, depth + 1);
            }
        }

        private TableValue ClassCell(FPackageIndex index) => index is { IsNull: false }
            ? new TableValue(new TableLink(WithoutSuffix(index.Name), TableReference.To(index), null), format) : default;

        private TableValue Values(UObject component) => component is { Properties.Count: > 0 } ? new TableValue(new FStructFallback(component.Properties), format) : default;

        // ---- inherited values ----

        private List<TableRow> ReadInherited(UObject defaults, HashSet<string> own)
        {
            var rows = new List<TableRow>();
            if (defaults == null) return rows;
            var declared = InheritedProperties();
            var variables = ComponentVariables(defaults);
            var shown = new HashSet<UObject>(ReferenceEqualityComparer.Instance);
            foreach (var (name, value) in TableFormat.Group(defaults.Properties))
            {
                if (own.Contains(name)) continue;
                // Components and other objects made by the parent: what matters is what's inside.
                if (value is FPropertyTagType { GenericValue: FPackageIndex { IsExport: true } index } && Try($"object {name}", () => index.Load()) is { } inner && IsPart(inner))
                {
                    shown.Add(inner);
                    if (inner.Properties.Count == 0) continue;
                    // The same object under a second name, as an actor's root is: just say which one.
                    if (variables[inner] == name) Add(name, Values(inner), ParentPart(inner), IsRoot(inner));
                    else Add(name, new TableValue(variables[inner], format), default);
                }
                else rows.Add(WithParentValue(name, new TableValue(value, format)));
            }
            foreach (var inner in type.Owner?.GetExports().Where(e => IsPart(e) && e.Properties.Count > 0 && !shown.Contains(e)) ?? []) Add(inner.Name, Values(inner), ParentPart(inner), IsRoot(inner));
            // Components of a parent Blueprint are kept apart.
            foreach (var (name, template, owner) in ChangedParentComponents())
                if (template is { Properties.Count: > 0 }) rows.Add(new TableRow(name, [Values(template), ParentTemplate(name, owner, template), owner != null ? Origin(owner) : default]) { IsRoot = IsRoot(name) });
            return rows;

            bool IsPart(UObject o) => IsPartOf(o, defaults);
            void Add(string name, TableValue value, TableValue parent, bool root = false) => rows.Add(new TableRow(TableFormat.MemberName(name), [value, parent, declared.GetValueOrDefault(name)]) { IsRoot = root });

            TableRow WithParentValue(string name, TableValue value)
            {
                TableValue[] cells = [value, default, declared.GetValueOrDefault(name)];
                var member = NativeProperty(name);
                for (var level = 0; level < 2; level++)
                {
                    var known = ValueAt(name, level);
                    if (known is not (null or PartialValue)) cells[level] = new TableValue(known, format);
                    else if (known == null && Parents.Blueprints.SelectMany(b => b.ChildProperties ?? []).OfType<FProperty>().FirstOrDefault(p => p.Name.Text.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } property)
                        cells[level] = new TableValue(ZeroValue(property), format);
                    else if (member != null) AwaitCppDefault(member, cells, level, known);
                    else if (known != null) cells[level] = new TableValue(known, format);
                }
                return new TableRow(TableFormat.MemberName(name), cells);
            }

            // What the nearest parents have for the members changed here.
            TableValue ParentPart(UObject part) => ParentMembers(part, ParentDefaults.Where(d => d != null).Select(d => d.Owner?.GetExports().FirstOrDefault(e => e.Name == part.Name && IsPartOf(e, d))));
        }

        private TableValue ParentMembers(UObject changed, IEnumerable<UObject> parents)
        {
            var known = parents.Where(p => p != null).ToList();
            var members = changed.Properties.Select(c => known.Select(p => p.Properties.FirstOrDefault(o => o.Name == c.Name && o.ArrayIndex == c.ArrayIndex)).FirstOrDefault(o => o != null)).Where(o => o != null).ToList();
            return new TableValue(members.Count > 0 ? new FStructFallback(members) : CppDefault, format);
        }

        /// <summary>A parent Blueprint's component: as the parents in between changed it, else as it was made.</summary>
        private TableValue ParentTemplate(string name, UStruct owner, UObject changed)
        {
            return ParentMembers(changed, Templates());

            IEnumerable<UObject> Templates()
            {
                foreach (var parent in Parents.Blueprints.OfType<UBlueprintGeneratedClass>())
                {
                    if (parent.Name != owner?.Name)
                    {
                        yield return ChangedParentComponents(parent).FirstOrDefault(c => c.Name == name && c.Owner?.Name == owner?.Name).Template;
                        continue;
                    }
                    yield return Try($"component {name} of {parent.Name}", () => ((parent.SimpleConstructionScript?.Load() as USimpleConstructionScript)?.AllNodes ?? [])
                        .Select(n => n.Load() as USCS_Node).FirstOrDefault(n => n?.InternalVariableName.Text == name)?.ComponentTemplate?.Load());
                    yield break;
                }
            }
        }

        private List<UObject> _parentDefaults;
        /// <summary>The default objects of the parent Blueprints, nearest first; null for one that can't be read.</summary>
        private List<UObject> ParentDefaults => _parentDefaults ??= Parents.Blueprints.Select(Defaults).ToList();

        /// <summary>The variables that hold the objects of a default object. Every actor also has its root as "RootComponent", which only counts if there's no other.</summary>
        private static Dictionary<UObject, string> ComponentVariables(UObject defaults)
        {
            var variables = new Dictionary<UObject, string>(ReferenceEqualityComparer.Instance);
            foreach (var property in defaults.Properties)
                if (property.Tag?.GenericValue is FPackageIndex { IsExport: true } index && index.TryLoad(out var inner) && IsPartOf(inner, defaults) &&
                    (!variables.TryGetValue(inner, out var known) || known == RootProperty)) variables[inner] = property.Name.Text;
            return variables;
        }

        // ---- the root ----

        private const string RootProperty = "RootComponent";

        /// <summary>For components made by Blueprints: their names are unique.</summary>
        private bool IsRoot(string blueprintComponent) => Root == blueprintComponent && _nativeRoot == null;
        /// <summary>For those made by C++: one can be called like another one's variable.</summary>
        private bool IsRoot(UObject nativeComponent) => Root.Length > 0 && _nativeRoot == nativeComponent;

        private static TableRow With(TableRow row, bool faint, bool root, params TableValue[] more) =>
            new(row.Name, [..row.Values, ..more]) { Depth = row.Depth, IsFaint = faint, IsRoot = root, Member = row.Member };

        private string _root;
        private UObject _nativeRoot;

        /// <summary>The variable (or, without one, the name) of the actor's root component; empty if there is none.</summary>
        private string Root => _root ??= Try("the root component", FindRoot) ?? "";

        private string FindRoot()
        {
            // One made by C++ stays the root. Else it's the first scene component of the topmost Blueprint (USimpleConstructionScript::ExecuteScriptOnActor).
            if (Defaults(type) is { } defaults && defaults.GetOrDefault<FPackageIndex>(RootProperty) is { IsExport: true } index && index.TryLoad(out var native) && IsPartOf(native, defaults))
            {
                _nativeRoot = native;
                return ComponentVariables(defaults).GetValueOrDefault(native) is { } variable and not RootProperty ? variable : native.Name;
            }
            // C++ made some and didn't say which is the root: the engine picks one "arbitrarily" (FixupNativeActorComponents).
            if (Defaults(type) is { } parts && type.Owner?.GetExports().Any(e => IsPartOf(e, parts) && IsA(e.Class, "SceneComponent") == true && e.GetOrDefault<FPackageIndex>("AttachParent") is not { IsNull: false }) == true) return null;
            foreach (var owner in Parents.Blueprints.AsEnumerable().Reverse().Append(type).OfType<UBlueprintGeneratedClass>())
            {
                if (owner.SimpleConstructionScript?.Load() is not USimpleConstructionScript script) continue;
                foreach (var root in script.RootNodes)
                    if (root.Load() is USCS_Node node && node.GetOrDefault<FName>("ParentComponentOrVariableName") is { IsNone: true } && node.TryGetValue(out FPackageIndex component, "ComponentClass") && component.ResolvedObject is { } made &&
                        IsA(made, "SceneComponent") is not false) return node.InternalVariableName.Text;
            }
            return null;
        }

        private static bool IsPartOf(UObject part, UObject defaults) => part != defaults && part.Outer?.Name.Text == defaults.Name;

        private IEnumerable<(string Name, UObject Template, UStruct Owner)> ChangedParentComponents() => ChangedParentComponents(type);
        private IEnumerable<(string Name, UObject Template, UStruct Owner)> ChangedParentComponents(UBlueprintGeneratedClass owner)
        {
            foreach (var record in (Try("the changed components of the parent", () => owner.InheritableComponentHandler?.Load()) as UInheritableComponentHandler)?.Records ?? [])
            {
                var name = record.ComponentKey.SCSVariableName.Text;
                yield return (name, Try($"component {name}", () => record.ComponentTemplate?.Load()), record.ComponentKey.OwnerClass);
            }
        }

        private TableValue Origin(UStruct owner) =>
            new(new TableLink(WithoutSuffix(owner.Name), TableReference.Soft(owner.GetPathName()), null), format);

        /// <summary>Every property of the parents, with a cell for the class that declares it.</summary>
        private Dictionary<string, TableValue> InheritedProperties()
        {
            var result = new Dictionary<string, TableValue>(StringComparer.OrdinalIgnoreCase);
            var (blueprints, native) = Parents;
            foreach (var parent in blueprints)
            {
                var origin = Origin(parent);
                foreach (var property in parent.ChildProperties ?? []) result.TryAdd(property.Name.Text, origin);
            }
            foreach (var parent in native)
            {
                var cell = new TableValue(parent.Name, format);
                foreach (var property in parent.Properties.Values) result.TryAdd(property.Name, cell);
            }
            return result;
        }

        private (List<UClass> Blueprints, List<Struct> Native)? _parents;
        /// <summary>"/Script/Engine.Character": the nearest C++ class.</summary>
        private string _nativeParent;

        /// <summary>The parents, nearest first: Blueprints from the archives, then C++ classes from the mappings.</summary>
        private (List<UClass> Blueprints, List<Struct> Native) Parents => _parents ??= ReadParents();

        private (List<UClass>, List<Struct>) ReadParents()
        {
            var blueprints = new List<UClass>();
            var index = type.SuperStruct;
            while (blueprints.Count < MaxDepth && index is { IsNull: false })
            {
                var current = index;
                if (current.ResolvedObject?.GetPathName() is { } path && path.StartsWith("/Script/", StringComparison.Ordinal))
                {
                    _nativeParent = path;
                    return (blueprints, NativeChain(current.Name));
                }
                var problems = _problems.Count;
                if (Try($"parent {current.Name}", () => current.Load()) is not UClass parent)
                {
                    if (_problems.Count == problems) _problems.Add($"parent {WithoutSuffix(current.Name)} isn't in the loaded archives, so what comes from it and above is missing");
                    break;
                }
                TableModel.ReadEnumNames(parent, format);
                blueprints.Add(parent);
                index = parent.SuperStruct;
            }
            return (blueprints, []);
        }

        private List<Struct> NativeChain(string name)
        {
            var chain = new List<Struct>();
            for (var native = mappings?.Types.GetValueOrDefault(name); native != null && chain.Count < MaxDepth; native = native.Super?.Value) chain.Add(native);
            return chain;
        }

        // ---- everything, inherited members included ----

        private const string CppDefault = "(C++ default)";

        /// <summary>Cells that say so, until <see cref="FillCppDefaults"/>. Locked: "Show all" can come while they're being filled.</summary>
        private readonly List<(string Name, PropertyType Type, Action<object> Fill)> _cppDefaults = [];

        public bool NeedsCppDefaults => _cppDefaults.Count > 0;

        public string FillCppDefaults(CppDefaults defaults)
        {
            List<(string Name, PropertyType Type, Action<object> Fill)> missing;
            lock (_cppDefaults)
            {
                missing = [.._cppDefaults];
                _cppDefaults.Clear();
            }
            if (missing.Count == 0) return null;
            var values = defaults.Read(_nativeParent, missing.DistinctBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(d => d.Name, d => d.Type, StringComparer.OrdinalIgnoreCase), mappings);
            if (values == null) return $"the .jmap has no default values of {_nativeParent}";
            foreach (var (name, _, fill) in missing)
                if (values.TryGetValue(name, out var value)) fill(value);
            return null;
        }

        public (IReadOnlyList<BlueprintMemberList>, IReadOnlyList<string>) ReadAll(IReadOnlyList<BlueprintMemberList> own)
        {
            var before = _problems.Count;
            var (blueprints, native) = Parents;
            var self = new TableValue(WithoutSuffix(type.Name), format);
            var declared = InheritedProperties();
            var ownNames = (type.ChildProperties ?? []).Select(p => p.Name.Text).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (native.Count == 0 && blueprints.Count == 0 || blueprints.Count > 0 && blueprints[^1].SuperStruct is { IsNull: false } && native.Count == 0)
                if (_problems.Count == before) _problems.Add("inherited C++ properties can't be listed: they need a mappings file that has the class");

            // Components made by C++ are part of the default object; those of parent Blueprints stay in the parents.
            var components = new List<TableRow>();
            var componentNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var changed = ChangedParentComponents().ToLookup(c => (c.Name, c.Owner?.Name), c => c.Template);
            foreach (var parent in blueprints.OfType<UBlueprintGeneratedClass>())
                foreach (var row in Try($"the components of {parent.Name}", () => ReadComponents(parent, (name, _) => Values(changed[(name, parent.Name)].FirstOrDefault()))) ?? [])
                    if (componentNames.Add(row.Name)) components.Add(With(row, true, IsRoot(row.Name), Origin(parent)));
            if (Defaults(type) is { } defaults) components.AddRange(Try("the components made by C++", () => NativeComponents(defaults, declared, componentNames)) ?? []);

            var properties = new List<TableRow>();
            var seen = new HashSet<string>(ownNames, StringComparer.OrdinalIgnoreCase);
            seen.UnionWith(componentNames);
            foreach (var parent in blueprints)
                foreach (var property in (parent.ChildProperties ?? []).OfType<FProperty>())
                    if (seen.Add(property.Name.Text) && IsUserVariable(property))
                        properties.Add(Faint(property.Name.Text, [..Variable(property, ValueAt(property.Name.Text, 0)), Origin(parent)]));
            foreach (var parent in native)
                foreach (var property in parent.Properties.OrderBy(p => p.Key).Select(p => p.Value))
                {
                    if (!seen.Add(property.Name)) continue;
                    // Stored as "BP_Hero.Default__BP_Hero_C:CollisionCylinder", or not at all if a Blueprint makes the root.
                    var value = property.Name == RootProperty && Root.Length > 0 ? Root : ValueAt(property.Name, 0);
                    var isEvent = property.MappingType?.Type?.EndsWith("DelegateProperty", StringComparison.Ordinal) == true; // empty, as in the own ones
                    TableValue[] cells = [new TableValue(TypeLayout.Describe(property.MappingType) + (property.ArraySize > 1 ? $" [{property.ArraySize}]" : ""), format),
                        new TableValue(value, format), default, declared.GetValueOrDefault(property.Name)];
                    if (value is PartialValue || value == null && !isEvent) AwaitCppDefault(property, cells, 1, value);
                    properties.Add(Faint(property.Name, cells));
                }

            return (own.Select(list => list.Kind switch
            {
                BlueprintMemberKind.Variables => All(list, VariableColumns, properties),
                BlueprintMemberKind.Components => All(list, ComponentColumns, components),
                _ => list,
            }).ToList(), _problems.Skip(before).ToList());

            TableRow Faint(string name, TableValue[] cells) => new(TableFormat.MemberName(name), cells) { IsFaint = true };
            BlueprintMemberList All(BlueprintMemberList list, string[] columns, List<TableRow> inherited) => new(list.Kind,
                new TableModel(type.Name, list.Table.Description, list.Table.NameHeader, [..columns, "Declared In"], [..list.Table.Rows.Select(r => With(r, false, r.IsRoot, self)), ..inherited], format)) { IsAll = true };
        }

        /// <summary>Named as in the editor: "Mesh (CharacterMesh0)", the variable and the object in it.</summary>
        private List<TableRow> NativeComponents(UObject defaults, Dictionary<string, TableValue> declared, HashSet<string> names)
        {
            var variables = ComponentVariables(defaults);
            names.UnionWith(variables.Values);
            names.Remove(RootProperty);
            var rows = new List<TableRow>();
            foreach (var component in type.Owner?.GetExports().Where(e => IsPartOf(e, defaults)) ?? [])
            {
                var variable = variables.GetValueOrDefault(component);
                if (!IsComponent(component))
                {
                    if (variable != null) names.Remove(variable); // some other object: stays with the properties
                    continue;
                }
                var name = variable is null or RootProperty ? component.Name : variable;
                var parent = component.GetOrDefault<FPackageIndex>("AttachParent") is { IsNull: false } attached ? attached.Name : null;
                rows.Add(new TableRow(name == component.Name ? name : $"{name} ({component.Name})",
                    [ClassCell(component.Class), new TableValue(parent, format), Values(component), variable == null ? default : declared.GetValueOrDefault(variable)]) { IsFaint = true, IsRoot = IsRoot(component), Member = name });
            }
            return rows;
        }

        private TableValue ClassCell(ResolvedObject owner) => owner == null ? default
            : new TableValue(new TableLink(WithoutSuffix(owner.Name.Text), TableReference.Soft(owner.GetPathName()), null), format);

        private bool IsComponent(UObject part) => IsA(part.Class, "ActorComponent") ?? (part is UActorComponent || part.Class?.Name.Text.EndsWith("Component", StringComparison.Ordinal) == true);

        /// <summary>Whether a class is or derives from a C++ class; null if that can't be told without mappings.</summary>
        private bool? IsA(ResolvedObject owner, string native)
        {
            for (var depth = 0; depth < MaxDepth && owner != null; depth++)
            {
                if (owner.GetPathName().StartsWith("/Script/", StringComparison.Ordinal))
                {
                    var chain = NativeChain(owner.Name.Text);
                    return chain.Count > 0 ? chain.Exists(c => c.Name == native) : null;
                }
                owner = (owner.Load() as UStruct)?.SuperStruct?.ResolvedObject;
            }
            return null;
        }

        private static string WithoutSuffix(string name) => name.EndsWith("_C", StringComparison.Ordinal) ? name[..^2] : name;

        private readonly HashSet<UObject> _checked = new(ReferenceEqualityComparer.Instance);

        /// <summary>One unreadable object costs only its own row.</summary>
        private T Try<T>(string what, Func<T> read) where T : class
        {
            try
            {
                var result = read();
                // CUE4Parse keeps what it got if it can't read on.
                if (result is UObject half && _checked.Add(half))
                {
                    if (half.ReadError is { } error) _problems.Add($"{what} can only be read in part: {error.GetBaseException().Message.Split('\n')[0].Trim()}");
                    foreach (var unread in half.Properties.Where(p => p.Tag == null)) _problems.Add($"{unread.Name.Text} ({unread.PropertyType.Text}) in {what} can't be read");
                }
                return result;
            }
            catch (Exception e)
            {
                _problems.Add($"{what} can't be read: {e.Message.Split('\n')[0].Trim()}");
                Serilog.Log.Warning(e, "Blueprint members: {What} of {Class} can't be read", what, type.Name);
                return null;
            }
        }
    }
}
