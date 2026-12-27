using System;
using System.Collections.Generic;
using System.Linq;
using CUE4Parse.MappingsProvider;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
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
    public string Title => Kind == BlueprintMemberKind.Inherited ? "Changed Inherited" : Kind.ToString();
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
            var defaults = Try("the default values", () => type.ClassDefaultObject?.Load());
            var components = Try("the components", ReadComponents) ?? [];
            var componentNames = components.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var stored = TableFormat.Group(defaults?.Properties ?? []).ToLookup(p => p.Name, p => p.Value, StringComparer.OrdinalIgnoreCase);
            var properties = (type.ChildProperties ?? []).OfType<FProperty>().Where(p => !componentNames.Contains(p.Name.Text)).ToList();
            if (type.ChildProperties is not { Length: > 0 } && format.IsBeforeFieldProperties) _problems.Add("variables of games before UE 4.25 can't be listed");
            var own = (type.ChildProperties ?? []).Select(p => p.Name.Text).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var inherited = Try("the inherited values", () => ReadInherited(defaults, own)) ?? [];
            List<BlueprintMemberList> lists =
            [
                new(BlueprintMemberKind.Variables, Variables(properties.Where(IsUserVariable))),
                new(BlueprintMemberKind.Components, new TableModel(type.Name, "Components", "Component", ["Class", "Attached To", "Changed Values"], components, format)),
                new(BlueprintMemberKind.Inherited, new TableModel(type.Name, "Changed inherited values", "Name", ["Value", "Declared In"], inherited, format)),
            ];
            if (properties.Exists(p => !IsUserVariable(p))) lists.Add(new BlueprintMemberList(BlueprintMemberKind.Generated, Variables(properties.Where(p => !IsUserVariable(p)))));

            return new BlueprintMembers { Name = WithoutSuffix(type.Name), Parent = WithoutSuffix(type.SuperStruct?.Name ?? "None"), Lists = lists, Problems = _problems };

            TableModel Variables(IEnumerable<FProperty> variables) => new(type.Name, "Variables", "Name", ["Type", "Default", "Flags"],
                variables.Select(p => new TableRow(TableFormat.MemberName(p.Name.Text),
                [
                    new TableValue(TypeLayout.Link(p, format), format),
                    new TableValue(stored[p.Name.Text].FirstOrDefault() ?? ZeroValue(p), format),
                    new TableValue(string.Join(" · ", BlueprintGraphFlags.Describe(p.PropertyFlags)), format),
                ])).ToList(), format);
        }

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

        private List<TableRow> ReadComponents()
        {
            var rows = new List<TableRow>();
            if (type.SimpleConstructionScript?.Load() is not USimpleConstructionScript script) return rows;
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
                var template = Try($"the values of component {name}", () => node.ComponentTemplate?.Load());
                rows.Add(new TableRow(name, [ClassCell(componentClass), new TableValue(parent + socket, format), Values(template)]) { Depth = depth });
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
            var shown = new HashSet<UObject>(ReferenceEqualityComparer.Instance);
            foreach (var (name, value) in TableFormat.Group(defaults.Properties))
            {
                if (own.Contains(name)) continue;
                // Components and other objects made by the parent: what matters is what's inside.
                if (value is FPropertyTagType { GenericValue: FPackageIndex { IsExport: true } index } && Try($"object {name}", () => index.Load()) is { } inner && IsPart(inner))
                {
                    shown.Add(inner);
                    if (inner.Properties.Count > 0) Add(name, Values(inner));
                }
                else Add(name, new TableValue(value, format));
            }
            foreach (var inner in type.Owner?.GetExports().Where(e => IsPart(e) && e.Properties.Count > 0 && !shown.Contains(e)) ?? []) Add(inner.Name, Values(inner));
            // Components of a parent Blueprint are kept apart.
            foreach (var record in (Try("the changed components of the parent", () => type.InheritableComponentHandler?.Load()) as UInheritableComponentHandler)?.Records ?? [])
                if (Try($"component {record.ComponentKey.SCSVariableName.Text}", () => record.ComponentTemplate?.Load()) is { Properties.Count: > 0 } template)
                    rows.Add(new TableRow(record.ComponentKey.SCSVariableName.Text, [Values(template), record.ComponentKey.OwnerClass is { } owner ? Origin(owner) : default]));
            return rows;

            bool IsPart(UObject o) => o != defaults && o.Outer?.Name.Text == defaults.Name;
            void Add(string name, TableValue value) => rows.Add(new TableRow(TableFormat.MemberName(name), [value, declared.GetValueOrDefault(name)]));
        }

        private TableValue Origin(UStruct owner) =>
            new(new TableLink(WithoutSuffix(owner.Name), TableReference.Soft(owner.GetPathName()), null), format);

        /// <summary>Every property of the parents, with a cell for the class that declares it.</summary>
        private Dictionary<string, TableValue> InheritedProperties()
        {
            var result = new Dictionary<string, TableValue>(StringComparer.OrdinalIgnoreCase);
            var parent = type.SuperStruct;
            for (var depth = 0; depth < MaxDepth && parent is { IsNull: false }; depth++)
            {
                var path = parent.ResolvedObject?.GetPathName() ?? "";
                var index = parent;
                if (path.StartsWith("/Script/", StringComparison.Ordinal))
                {
                    var native = mappings?.Types.GetValueOrDefault(parent.Name);
                    for (; native != null && depth < MaxDepth; native = native.Super?.Value, depth++)
                    {
                        var cell = new TableValue(native.Name, format);
                        foreach (var property in native.Properties.Values) result.TryAdd(property.Name, cell);
                    }
                    break;
                }
                if (Try($"parent {parent.Name}", () => index.Load()) is not UStruct ancestor) break;
                TableModel.ReadEnumNames(ancestor, format);
                var origin = Origin(ancestor);
                foreach (var property in ancestor.ChildProperties ?? []) result.TryAdd(property.Name.Text, origin);
                parent = ancestor.SuperStruct;
            }
            return result;
        }

        private static string WithoutSuffix(string name) => name.EndsWith("_C", StringComparison.Ordinal) ? name[..^2] : name;

        /// <summary>One unreadable object costs only its own row.</summary>
        private T Try<T>(string what, Func<T> read) where T : class
        {
            try
            {
                return read();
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
