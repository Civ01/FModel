using System;
using System.Collections.Generic;
using System.Linq;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Objects.Core.i18N;
using CUE4Parse.UE4.Objects.UObject;
using SkiaSharp;

namespace FModel.Viewers.Widgets;

/// <summary>A widget with all its properties (own, inherited and default) and, after layout, its place.</summary>
public sealed class WidgetNode
{
    public string Name { get; init; }
    /// <summary>Its own class: "WBP_Button_C".</summary>
    public string ClassName { get; init; }
    /// <summary>Closest engine class the preview knows: "Button". "Widget" if there's none.</summary>
    public string Kind { get; init; }
    public WidgetProps Props { get => _animatedProps ?? _props; init => _props = value; }
    /// <summary>Settings of the slot it sits in; null for the root and what has no slot.</summary>
    public WidgetProps Slot { get => _animatedSlot ?? _slot; set => _slot = value; }
    /// <summary>The widget tree it's saved in: that of its own Blueprint, also if it sits in a named slot of another.</summary>
    internal string Tree { get; init; }
    public string SlotClass { get; set; }
    /// <summary>Package of its Blueprint class, if it's one.</summary>
    public string BlueprintPath { get; init; }
    public WidgetNode Parent { get; set; }
    public List<WidgetNode> Children { get; } = [];
    /// <summary>What the preview had to guess or couldn't show.</summary>
    public string Note { get; set; }
    internal bool TextIsGuessed { get; set; }

    public string Visibility => Props.Enum("Visibility", "Visible");

    // Set by WidgetLayout.
    public SKSize Desired;
    public SKSize Size;
    public SKMatrix Matrix = SKMatrix.Identity;
    public bool Arranged;
    /// <summary>One of several texts for the same place, of which a script shows one: never drawn, not even with the hidden widgets.</summary>
    public bool IsVariant;
    /// <summary>Hidden by default and as large as the screen (a fade, a loading screen): drawn faint, or it would cover everything else.</summary>
    public bool Faint;
    /// <summary>A plain color over the whole screen on top of everything (a fade): not drawn, as a script hides it or an animation fades it.</summary>
    public bool IsCurtain;
    /// <summary>As large as the screen and over texts or controls, like a glass effect: hovering looks through it.</summary>
    public bool IsOverContent;
    /// <summary>Width given the last time, for what wraps.</summary>
    internal float WrapWidth;

    // ---- animation ----

    private readonly WidgetProps _props;
    private WidgetProps _slot;
    private WidgetProps _animatedProps;
    private WidgetProps _animatedSlot;
    private readonly List<string> _animated = [];

    /// <summary>Properties that have the value of an animation instead of their own.</summary>
    public IReadOnlyList<string> Animated => _animated;

    internal void Animate(bool slot, string property, IEnumerable<(string Path, object Value)> values)
    {
        foreach (var (path, value) in values)
        {
            if (slot) _animatedSlot = (Slot ?? new WidgetProps()).With(path, value);
            else _animatedProps = Props.With(path, value);
        }
        if (!_animated.Contains(property)) _animated.Add(property);
    }

    internal void ResetAnimation()
    {
        (_animatedProps, _animatedSlot) = (null, null);
        _animated.Clear();
    }
}

/// <summary>Builds the widget tree of a widget Blueprint, including those of widget Blueprints inside it.</summary>
public sealed class WidgetTreeLoader(IFileProvider provider, WidgetDefaults defaults)
{
    private const int MaxDepth = 64;
    private const int MaxNodes = 20_000;

    /// <summary>Engine classes with rules of their own. Others count as the closest of these above them.</summary>
    private static readonly HashSet<string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        "UserWidget", "CanvasPanel", "HorizontalBox", "VerticalBox", "StackBox", "Overlay", "GridPanel", "UniformGridPanel", "WrapBox", "ScrollBox",
        "WidgetSwitcher", "SizeBox", "ScaleBox", "Border", "Button", "CheckBox", "Image", "TextBlock", "RichTextBlock", "Spacer", "ProgressBar", "Slider",
        "EditableText", "EditableTextBox", "MultiLineEditableText", "MultiLineEditableTextBox", "ComboBox", "ComboBoxString", "ComboBoxKey", "SpinBox",
        "Throbber", "CircularThrobber", "NamedSlot", "BackgroundBlur", "InvalidationBox", "RetainerBox", "SafeZone", "MenuAnchor", "ExpandableArea",
        "ListView", "TileView", "TreeView", "PanelWidget", "ContentWidget", "Widget",
    };

    private int _count;
    private readonly Dictionary<string, WidgetProps> _classProps = new();

    public WidgetNode Load(UObject widgetClass)
    {
        if (widgetClass is not UStruct type) throw new InvalidOperationException($"{widgetClass.Name} is not a widget Blueprint.");
        _count = 0;
        var root = UserWidget(type, new WidgetProps(), widgetClass.Name, null, 0);
        if (root.Children.Count == 0) root.Note = "This Blueprint has no widgets of its own: its content is made by code.";
        return root;
    }

    private WidgetNode UserWidget(UStruct type, WidgetProps own, string name, string textFromOutside, int depth, string inTree = null)
    {
        var props = ClassProps(type).With(own);
        var node = new WidgetNode { Name = name, ClassName = type.Name, Kind = "UserWidget", Props = props, Tree = inTree, BlueprintPath = PackageOf(type) };
        var (text, source) = TextFor(own);
        if (text == null && textFromOutside != null) (text, source) = (textFromOutside, null);
        if (text == null) (text, source) = TextFor(props);
        if (source != null) node.Note = $"Text taken from \"{source}\": normally a script puts it in.";

        // A Blueprint without a tree of its own shows its parent's.
        for (var current = type; current != null; current = Load<UStruct>(current.SuperStruct))
        {
            if (Load<UObject>(Reference(WidgetProps.From(current), "WidgetTree") ?? FindTree(current)) is not { } tree) continue;
            if (Load<UObject>(Reference(WidgetProps.From(tree), "RootWidget")) is not { } root) continue;
            Add(node, Widget(root, text, NamedSlots(props), depth + 1), null);
            break;
        }
        // Several texts for one: variants (fonts, states) of which a script shows one. Without knowing which: the topmost.
        var texts = Texts(node).ToList();
        var stacked = texts.Where(t => !t.TextIsGuessed && t.Parent.Kind is ("Overlay" or "CanvasPanel") && t.Props.Text("Text") == "Text Block")
            .GroupBy(t => (t.Parent, Place(t))).SelectMany(t => t.SkipLast(1));
        foreach (var other in texts.Where(t => t.TextIsGuessed).SkipLast(1).Concat(stacked))
        {
            other.IsVariant = true;
        }
        return node;
    }

    /// <summary>Where in a canvas; anywhere else siblings lie on top of each other.</summary>
    private static (SKPoint, SKPoint, float, float) Place(WidgetNode node)
    {
        var (anchors, offsets) = (node.Slot.Struct("LayoutData").Struct("Anchors"), node.Slot.Struct("LayoutData").Margin("Offsets"));
        return (anchors.Vector("Minimum"), anchors.Vector("Maximum"), offsets.Left, offsets.Top);
    }

    private static IEnumerable<WidgetNode> Texts(WidgetNode node) =>
        node.Children.Where(c => c.Kind != "UserWidget").SelectMany(c => c.Kind == "TextBlock" ? [c] : Texts(c));

    private static object FindTree(UStruct type) => type.Owner?.GetExports().FirstOrDefault(e => e.ExportType == "WidgetTree" && e.Outer?.Name.Text == type.Name);

    private static Dictionary<string, object> NamedSlots(WidgetProps props)
    {
        var slots = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        foreach (var binding in props.List("NamedSlotBindings").OfType<WidgetProps>())
            if (binding.Text("Name") is { } name) slots[name] = binding.GetValueOrDefault("Content");
        return slots;
    }

    private WidgetNode Widget(UObject export, string text, Dictionary<string, object> namedSlots, int depth)
    {
        if (depth > MaxDepth || ++_count > MaxNodes) throw new InvalidOperationException("This widget Blueprint is nested too deeply or contains itself.");
        var own = WidgetProps.From(export);
        var type = Load<UStruct>(export.Class);
        var native = NativeName(type) ?? export.ExportType;
        var kind = KindOf(native);
        if (kind == "UserWidget" && type is { SuperStruct: not null } && type is not UScriptClass)
        {
            // A text goes on into widgets that are for text, not into the icon next to them.
            var forText = export.Name.Contains("Text", StringComparison.OrdinalIgnoreCase) || type.Name.Contains("Text", StringComparison.OrdinalIgnoreCase)
                || export.Name.Contains("Label", StringComparison.OrdinalIgnoreCase);
            return UserWidget(type, own, export.Name, forText ? text : null, depth, export.Outer?.GetPathName());
        }

        var props = (type is { SuperStruct: not null } and not UScriptClass ? ClassProps(type) : Native(native)).With(own);
        var node = new WidgetNode
        {
            Name = export.Name, ClassName = export.ExportType, Kind = kind, Props = props, Tree = export.Outer?.GetPathName(),
            BlueprintPath = export.ExportType.EndsWith("_C", StringComparison.Ordinal) && type != null ? PackageOf(type) : null,
        };
        if (kind == "TextBlock" && text != null && IsPlaceholder(props.GetValueOrDefault("Text")))
        {
            props["Text"] = text;
            node.TextIsGuessed = true;
            node.Note = "Text set on the widget around it: normally a script puts it in.";
        }
        if (kind == "Widget") node.Note = "Drawn by the game's own code.";

        foreach (var reference in props.List("Slots"))
        {
            if (Load<UObject>(reference) is not { } slot) continue;
            var slotProps = Native(slot.ExportType).With(WidgetProps.From(slot));
            if (Load<UObject>(slotProps.GetValueOrDefault("Content")) is not { } content) continue;
            Add(node, Widget(content, text, namedSlots, depth + 1), slotProps, slot.ExportType);
        }
        if (kind == "NamedSlot" && namedSlots.TryGetValue(export.Name, out var filled) && Load<UObject>(filled) is { } inSlot)
        {
            node.Children.Clear();
            Add(node, Widget(inSlot, null, [], depth + 1), null);
        }
        return node;
    }

    private static void Add(WidgetNode parent, WidgetNode child, WidgetProps slot, string slotClass = null)
    {
        child.Parent = parent;
        child.Slot = slot;
        child.SlotClass = slotClass;
        parent.Children.Add(child);
    }

    /// <summary>Text a widget Blueprint was given through a variable of its own ("ButtonText"). Its script isn't run, so this is a guess by name.</summary>
    private static (string Text, string Source) TextFor(WidgetProps props)
    {
        var candidates = props.Where(p => p.Key.EndsWith("Text", StringComparison.OrdinalIgnoreCase) && !p.Key.Contains("ToolTip", StringComparison.OrdinalIgnoreCase)
                                          && p.Value is string or FText && !string.IsNullOrWhiteSpace(props.Text(p.Key)))
            .OrderBy(p => p.Key.Equals("Text", StringComparison.OrdinalIgnoreCase) ? 0 : 1).ToList();
        // Several without a plain "Text": no telling which one goes where.
        return candidates.Count == 0 || candidates.Count > 1 && !candidates[0].Key.Equals("Text", StringComparison.OrdinalIgnoreCase)
            ? (null, null) : (props.Text(candidates[0].Key), candidates[0].Key);
    }

    private static bool IsPlaceholder(object text) => text switch
    {
        FText value => value.Text is "" or "Text Block",
        string value => value is "" or "Text Block",
        _ => true,
    };

    // ---- classes ----

    /// <summary>Default values of a class: the engine's, then those of each Blueprint on the way down.</summary>
    private WidgetProps ClassProps(UStruct type)
    {
        var path = type.GetPathName();
        if (_classProps.TryGetValue(path, out var props)) return props;
        var parent = Load<UStruct>(type.SuperStruct);
        var basis = parent is null or UScriptClass ? Native(type.SuperStruct is { IsNull: false } super ? super.Name : null) : ClassProps(parent);
        var own = type is UClass { ClassDefaultObject: { IsNull: false } index } && Load<UObject>(index) is { } cdo ? WidgetProps.From(cdo) : null;
        return _classProps[path] = basis.With(own);
    }

    private WidgetProps Native(string className)
    {
        for (var name = className; name != null; name = NativeSuper(name))
            if (defaults.Get(name) is { } props) return props;
        return new WidgetProps();
    }

    private static string NativeName(UStruct type)
    {
        while (type is not null and not UScriptClass)
        {
            if (type.SuperStruct is not { IsNull: false } super) return null;
            if (Load<UStruct>(super) is not { } parent || parent is UScriptClass) return super.Name;
            type = parent;
        }
        return type?.Name;
    }

    private string NativeSuper(string name) =>
        provider.MappingsForGame?.Types.TryGetValue(name, out var type) == true ? type.SuperType : null;

    private string KindOf(string native)
    {
        for (var name = native; name != null; name = NativeSuper(name))
            if (Known.Contains(name)) return name;
        return "Widget";
    }

    // ---- references ----

    private static object Reference(WidgetProps props, string name) => props.GetValueOrDefault(name);

    private static string PackageOf(UObject export) => export.Owner?.Name;

    private static T Load<T>(object reference) where T : UObject
    {
        try
        {
            return reference switch
            {
                T export => export,
                FPackageIndex { IsNull: false } index => index.Load<T>(),
                ResolvedObject resolved => resolved.Load() as T,
                _ => null,
            };
        }
        catch
        {
            return null; // not in these archives
        }
    }
}
