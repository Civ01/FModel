using System;
using System.Collections.Generic;
using System.Linq;
using SkiaSharp;

namespace FModel.Viewers.Widgets;

/// <summary>
/// Slate's layout: first every widget says what size it wants (children first), then each parent gives its children their place.
/// Follows ComputeDesiredSize and OnArrangeChildren of the engine's widgets. Units are Slate units, before the screen's UI scale.
/// </summary>
public sealed class WidgetLayout(WidgetResources resources, bool showHidden)
{
    private const float ScrollBarWidth = 12;

    public void Run(WidgetNode root, SKSize? screen)
    {
        AtScreen = screen != null;
        // Wrapping depends on the width a widget got, which is known only after arranging. The engine takes several frames too.
        for (var pass = 0; pass < 3; pass++)
        {
            Reset(root);
            Measure(root);
            Arrange(root, SKMatrix.Identity, screen ?? root.Desired);
        }
    }

    private static void Reset(WidgetNode node)
    {
        node.Arranged = false;
        node.Desired = default;
        foreach (var child in node.Children) Reset(child);
    }

    /// <summary>Laid out for a whole screen, not at a size of its own.</summary>
    public bool AtScreen { get; private set; }

    /// <summary>Also shows what starts hidden.</summary>
    public bool ShowHidden => showHidden;

    /// <summary>Takes no space at all.</summary>
    private bool Collapsed(WidgetNode node) => node.IsVariant || !showHidden && node.Visibility == "Collapsed";
    /// <summary>Isn't drawn; may still take its space.</summary>
    public bool Hidden(WidgetNode node) => node.IsVariant || !showHidden && HiddenByDefault(node);
    public static bool HiddenByDefault(WidgetNode node) => node.Visibility is ("Collapsed" or "Hidden");

    private IEnumerable<WidgetNode> Taking(WidgetNode node) => node.Children.Where(c => !Collapsed(c));

    // ---- what size does it want? ----

    private void Measure(WidgetNode node)
    {
        foreach (var child in node.Children) Measure(child);
        if (Collapsed(node)) return;
        if (resources != null) resources.Widget = node.Name;
        var size = Wanted(node);
        node.Desired = new SKSize(Clean(size.Width), Clean(size.Height));
    }

    private static float Clean(float value) => float.IsFinite(value) ? Math.Clamp(value, 0, 100_000) : 0;

    private SKSize Wanted(WidgetNode node)
    {
        var props = node.Props;
        switch (node.Kind)
        {
            case "CanvasPanel":
            {
                var size = new SKSize();
                foreach (var child in Taking(node))
                {
                    var (offset, min, max, _) = Anchors(child);
                    var wanted = child.Slot?.Bool("bAutoSize") == true ? child.Desired : new SKSize(offset.Right, offset.Bottom);
                    var dockedX = min.X == max.X && min.X is (0 or 1);
                    var dockedY = min.Y == max.Y && min.Y is (0 or 1);
                    size = Max(size, new SKSize(wanted.Width + (dockedX ? Math.Abs(offset.Left) : 0), wanted.Height + (dockedY ? Math.Abs(offset.Top) : 0)));
                }
                return size;
            }
            case "HorizontalBox": return Along(node, true);
            case "VerticalBox": return Along(node, false);
            case "StackBox": return Along(node, props.Enum("Orientation") == "Orient_Horizontal");
            case "ScrollBox":
            {
                var horizontal = props.Enum("Orientation") == "Orient_Horizontal";
                var size = Along(node, horizontal);
                if (props.Enum("ScrollBarVisibility", "Visible") == "Visible" && props.Bool("AlwaysShowScrollbar"))
                    size = horizontal ? new SKSize(size.Width, size.Height + ScrollBarWidth) : new SKSize(size.Width + ScrollBarWidth, size.Height);
                return size;
            }
            case "GridPanel":
            {
                var (columns, rows) = GridCells(node);
                return new SKSize(columns.Sum(), rows.Sum());
            }
            case "UniformGridPanel":
            {
                var (cell, columns, rows) = UniformGrid(node);
                return new SKSize(cell.Width * columns, cell.Height * rows);
            }
            case "WrapBox": return Wrap(node, node.WrapWidth, null);
            case "WidgetSwitcher": return Active(node) is { } active ? Padded(active) : default;
            case "SizeBox":
            {
                var size = Largest(node);
                float Side(string name, float own)
                {
                    if (props.Bool($"bOverride_{name}Override")) return props.Number($"{name}Override");
                    if (props.Bool($"bOverride_MinDesired{name}")) own = Math.Max(own, props.Number($"MinDesired{name}"));
                    if (props.Bool($"bOverride_MaxDesired{name}")) own = Math.Min(own, props.Number($"MaxDesired{name}"));
                    return own;
                }
                return new SKSize(Side("Width", size.Width), Side("Height", size.Height));
            }
            case "ScaleBox":
            {
                var size = Largest(node);
                return props.Enum("Stretch") is "UserSpecified" or "UserSpecifiedWithClipping" ? Scale(size, props.Number("UserSpecifiedScale", 1)) : size;
            }
            case "Button":
            {
                var style = props.Struct("WidgetStyle");
                if (!Taking(node).Any()) return ImageSize(style.Struct("Normal"));
                return Grow(Largest(node), style.Margin("NormalPadding"));
            }
            case "CheckBox":
            {
                var style = props.Struct("WidgetStyle");
                var image = ImageSize(style.Struct(CheckBoxImage(node)));
                var content = Largest(node);
                return new SKSize(image.Width + content.Width, Math.Max(image.Height, content.Height));
            }
            case "Image": return ImageSize(props.Struct("Brush"));
            case "Spacer": return new SKSize(props.Vector("Size").X, props.Vector("Size").Y);
            case "TextBlock" or "RichTextBlock":
            {
                var text = resources.Layout(node, WrapAt(node));
                return new SKSize(Math.Max(text.Size.Width, props.Number("MinDesiredWidth")), text.Size.Height);
            }
            case "EditableText" or "EditableTextBox" or "MultiLineEditableText" or "MultiLineEditableTextBox":
            {
                var text = resources.Layout(node, 0).Size;
                var padding = node.Kind.EndsWith("Box") ? props.Struct("WidgetStyle").Margin("Padding") : default;
                var width = props.Number("MinimumDesiredWidth", props.Number("MinDesiredWidth"));
                return Grow(new SKSize(Math.Max(text.Width, width), text.Height), padding);
            }
            case "ProgressBar": return ImageSize(props.Struct("WidgetStyle").Struct("MarqueeImage"));
            case "Slider":
            {
                var thumb = ImageSize(props.Struct("WidgetStyle").Struct("NormalThumbImage"));
                var thickness = Math.Max(props.Struct("WidgetStyle").Number("BarThickness"), thumb.Height);
                return props.Enum("Orientation") == "Orient_Vertical" ? new SKSize(thickness, thumb.Width) : new SKSize(thumb.Width, thickness);
            }
            case "SpinBox": return new SKSize(Math.Max(60, props.Number("MinDesiredWidth")), 22);
            case "ComboBox" or "ComboBoxString" or "ComboBoxKey": return new SKSize(resources.Layout(node, 0).Size.Width + 34, Math.Max(resources.Layout(node, 0).Size.Height + 8, 24));
            case "Throbber":
            {
                var piece = ImageSize(props.Struct("Image"));
                return new SKSize(piece.Width * props.Number("NumberOfPieces", 3), piece.Height);
            }
            case "CircularThrobber": return new SKSize(props.Number("Radius", 16) * 2, props.Number("Radius", 16) * 2);
            case "Widget": return props.ContainsKey("Brush") ? ImageSize(props.Struct("Brush")) : Largest(node);
            default: return Largest(node); // things that lie on top of each other
        }
    }

    private static SKSize ImageSize(WidgetProps brush)
    {
        if (brush.Enum("DrawAs") == "NoDrawType") return default;
        var size = brush.Vector("ImageSize", 32, 32);
        return new SKSize(size.X, size.Y);
    }

    private SKSize Along(WidgetNode node, bool horizontal)
    {
        var size = new SKSize();
        foreach (var child in Taking(node))
        {
            var wanted = Padded(child);
            size = horizontal
                ? new SKSize(size.Width + wanted.Width, Math.Max(size.Height, wanted.Height))
                : new SKSize(Math.Max(size.Width, wanted.Width), size.Height + wanted.Height);
        }
        return size;
    }

    private SKSize Largest(WidgetNode node)
    {
        var size = new SKSize();
        foreach (var child in Taking(node)) size = Max(size, Padded(child));
        return size;
    }

    private static SKSize Max(SKSize a, SKSize b) => new(Math.Max(a.Width, b.Width), Math.Max(a.Height, b.Height));
    private static SKSize Scale(SKSize size, float scale) => new(size.Width * scale, size.Height * scale);
    private static SKSize Grow(SKSize size, SKRect margin) => new(size.Width + margin.Left + margin.Right, size.Height + margin.Top + margin.Bottom);
    private static SKSize Padded(WidgetNode child) => Grow(child.Desired, Padding(child));

    /// <summary>Where the padding is kept differs: borders, boxes with one child, etc. also have it on themselves, with the same value.</summary>
    private static SKRect Padding(WidgetNode child) => child.Slot?.Margin("Padding") ?? default;

    private static float WrapAt(WidgetNode node)
    {
        var at = node.Props.Number("WrapTextAt");
        return node.Props.Bool("AutoWrapText") && node.WrapWidth > 0 ? at > 0 ? Math.Min(at, node.WrapWidth) : node.WrapWidth : at;
    }

    // ---- who goes where? ----

    private void Arrange(WidgetNode node, SKMatrix parent, SKSize size)
    {
        if (Collapsed(node)) return;
        node.Size = new SKSize(Clean(size.Width), Clean(size.Height));
        node.WrapWidth = node.Size.Width;
        node.Matrix = parent.PreConcat(RenderTransform(node));
        node.Arranged = true;
        size = node.Size;
        var props = node.Props;

        switch (node.Kind)
        {
            case "CanvasPanel":
                foreach (var child in Taking(node))
                {
                    var (offset, min, max, alignment) = Anchors(child);
                    var wanted = child.Slot?.Bool("bAutoSize") == true ? child.Desired : new SKSize(offset.Right, offset.Bottom);
                    var (x, width) = Axis(min.X * size.Width, max.X * size.Width, min.X != max.X, offset.Left, offset.Right, wanted.Width, alignment.X);
                    var (y, height) = Axis(min.Y * size.Height, max.Y * size.Height, min.Y != max.Y, offset.Top, offset.Bottom, wanted.Height, alignment.Y);
                    Place(node, child, x, y, new SKSize(width, height));
                }
                break;

                static (float At, float Size) Axis(float from, float to, bool stretched, float before, float after, float wanted, float alignment) =>
                    stretched ? (from + before, to - from - before - after) : (from + before - wanted * alignment, wanted);

            case "HorizontalBox": ArrangeAlong(node, true); break;
            case "VerticalBox": ArrangeAlong(node, false); break;
            case "StackBox": ArrangeAlong(node, props.Enum("Orientation") == "Orient_Horizontal"); break;
            case "ScrollBox": ArrangeAlong(node, props.Enum("Orientation") == "Orient_Horizontal", endless: true); break;

            case "GridPanel":
            {
                var (columns, rows) = GridCells(node);
                var x = Starts(Stretch(columns, props.List("ColumnFill"), size.Width));
                var y = Starts(Stretch(rows, props.List("RowFill"), size.Height));
                foreach (var child in Taking(node).OrderBy(c => c.Slot?.Number("Layer")))
                {
                    var (column, row, columnSpan, rowSpan) = Cell(child);
                    var nudge = child.Slot?.Vector("Nudge") ?? default;
                    PlaceIn(node, child, new SKRect(x[column] + nudge.X, y[row] + nudge.Y, x[column + columnSpan] + nudge.X, y[row + rowSpan] + nudge.Y));
                }
                break;
            }
            case "UniformGridPanel":
            {
                var (_, columns, rows) = UniformGrid(node);
                if (columns == 0 || rows == 0) break;
                var (width, height) = (size.Width / columns, size.Height / rows);
                var padding = props.Margin("SlotPadding");
                foreach (var child in Taking(node))
                {
                    var (column, row, _, _) = Cell(child);
                    PlaceIn(node, child, SKRect.Create(column * width, row * height, width, height), padding);
                }
                break;
            }
            case "WrapBox": Wrap(node, size.Width, (child, cell) => PlaceIn(node, child, cell)); break;
            case "WidgetSwitcher":
                if (Active(node) is { } active) PlaceIn(node, active, SKRect.Create(size));
                break;

            case "ScaleBox":
                foreach (var child in Taking(node))
                {
                    var scale = ContentScale(node, child);
                    if (scale <= 0) continue;
                    var fill = props.Enum("Stretch") == "Fill";
                    var (x, width) = Align(child.Slot?.Enum("HorizontalAlignment") ?? "", size.Width, child.Desired.Width * scale, Padding(child).Left, Padding(child).Right, clamp: false);
                    var (y, height) = Align(child.Slot?.Enum("VerticalAlignment") ?? "", size.Height, child.Desired.Height * scale, Padding(child).Top, Padding(child).Bottom, clamp: false);
                    Arrange(child, node.Matrix.PreConcat(SKMatrix.CreateTranslation(x, y)).PreConcat(SKMatrix.CreateScale(scale, scale)),
                        fill ? size : new SKSize(width / scale, height / scale));
                }
                break;

            case "Button":
            {
                var padding = props.Struct("WidgetStyle").Margin("NormalPadding");
                var inner = new SKRect(padding.Left, padding.Top, Math.Max(padding.Left, size.Width - padding.Right), Math.Max(padding.Top, size.Height - padding.Bottom));
                foreach (var child in Taking(node)) PlaceIn(node, child, inner);
                break;
            }
            case "CheckBox":
            {
                var image = ImageSize(props.Struct("WidgetStyle").Struct(CheckBoxImage(node)));
                foreach (var child in Taking(node)) PlaceIn(node, child, new SKRect(image.Width, 0, Math.Max(image.Width, size.Width), size.Height));
                break;
            }
            default:
                foreach (var child in Taking(node)) PlaceIn(node, child, SKRect.Create(size));
                break;
        }
    }

    private void Place(WidgetNode node, WidgetNode child, float x, float y, SKSize size) => Arrange(child, node.Matrix.PreConcat(SKMatrix.CreateTranslation(x, y)), size);

    /// <summary>Puts a child into a cell by its slot's padding and alignment.</summary>
    private void PlaceIn(WidgetNode node, WidgetNode child, SKRect cell, SKRect? slotPadding = null)
    {
        var padding = slotPadding ?? Padding(child);
        var (x, width) = Align(child.Slot?.Enum("HorizontalAlignment") ?? "", cell.Width, child.Desired.Width, padding.Left, padding.Right);
        var (y, height) = Align(child.Slot?.Enum("VerticalAlignment") ?? "", cell.Height, child.Desired.Height, padding.Top, padding.Bottom);
        Place(node, child, cell.Left + x, cell.Top + y, new SKSize(width, height));
    }

    private static (float At, float Size) Align(string alignment, float area, float wanted, float before, float after, bool clamp = true)
    {
        var free = Math.Max(area - before - after, 0);
        var size = clamp ? Math.Min(wanted, free) : wanted;
        return alignment switch
        {
            "HAlign_Left" or "VAlign_Top" => (before, size),
            "HAlign_Center" or "VAlign_Center" => ((area - size) / 2 + before - after, size),
            "HAlign_Right" or "VAlign_Bottom" => (area - size - after, size),
            _ => (before, free),
        };
    }

    private void ArrangeAlong(WidgetNode node, bool horizontal, bool endless = false)
    {
        var children = Taking(node).ToList();
        var (length, across) = horizontal ? (node.Size.Width, node.Size.Height) : (node.Size.Height, node.Size.Width);
        float Wanted(WidgetNode child) => horizontal ? Padded(child).Width : Padded(child).Height;
        float Share(WidgetNode child) => !endless && child.Slot?.Struct("Size") is { } size && size.Enum("SizeRule") == "Fill" ? Math.Max(size.Number("Value", 1), 0) : -1;
        var shares = children.Sum(c => Math.Max(Share(c), 0));
        // Paddings of the filling ones count as fixed.
        float Fixed(WidgetNode child) => Share(child) < 0 ? Wanted(child) : horizontal ? Padding(child).Left + Padding(child).Right : Padding(child).Top + Padding(child).Bottom;
        var free = Math.Max(length - children.Sum(Fixed), 0);

        var at = 0f;
        foreach (var child in children)
        {
            var share = Share(child);
            var size = share < 0 ? Wanted(child) : Fixed(child) + (shares > 0 ? free * share / shares : 0);
            PlaceIn(node, child, horizontal ? SKRect.Create(at, 0, size, across) : SKRect.Create(0, at, across, size));
            at += size;
        }
    }

    // ---- details of single panels ----

    private static (SKRect Offset, SKPoint Min, SKPoint Max, SKPoint Alignment) Anchors(WidgetNode child)
    {
        var layout = child.Slot?.Struct("LayoutData") ?? new WidgetProps();
        var anchors = layout.Struct("Anchors");
        return (layout.Margin("Offsets"), anchors.Vector("Minimum"), anchors.Vector("Maximum"), layout.Vector("Alignment"));
    }

    private static WidgetNode Active(WidgetNode node) => node.Children.Count == 0 ? null : node.Children[Math.Clamp((int) node.Props.Number("ActiveWidgetIndex"), 0, node.Children.Count - 1)];

    public static string CheckBoxImage(WidgetNode node) => node.Props.Enum("CheckedState") switch
    {
        "Checked" => "CheckedImage",
        "Undetermined" => "UndeterminedImage",
        _ => "UncheckedImage",
    };

    private static (int Column, int Row, int ColumnSpan, int RowSpan) Cell(WidgetNode child)
    {
        int Read(string name, int least, int fallback) => Math.Clamp((int) (child.Slot?.Number(name, fallback) ?? fallback), least, 1000);
        return (Read("Column", 0, 0), Read("Row", 0, 0), Read("ColumnSpan", 1, 1), Read("RowSpan", 1, 1));
    }

    private (float[] Columns, float[] Rows) GridCells(WidgetNode node)
    {
        var children = Taking(node).Select(c => (Child: c, Cell: Cell(c))).ToList();
        var columns = new float[Math.Max(children.Select(c => c.Cell.Column + c.Cell.ColumnSpan).DefaultIfEmpty(0).Max(), node.Props.List("ColumnFill").Count)];
        var rows = new float[Math.Max(children.Select(c => c.Cell.Row + c.Cell.RowSpan).DefaultIfEmpty(0).Max(), node.Props.List("RowFill").Count)];
        foreach (var (child, cell) in children)
        {
            var wanted = Padded(child);
            for (var i = 0; i < cell.ColumnSpan; i++) columns[cell.Column + i] = Math.Max(columns[cell.Column + i], wanted.Width / cell.ColumnSpan);
            for (var i = 0; i < cell.RowSpan; i++) rows[cell.Row + i] = Math.Max(rows[cell.Row + i], wanted.Height / cell.RowSpan);
        }
        return (columns, rows);
    }

    /// <summary>Cells with a fill share the space the others leave.</summary>
    private static float[] Stretch(float[] sizes, List<object> fill, float length)
    {
        float Fill(int i) => i < fill.Count && fill[i] is double value ? (float) value : 0;
        var total = Enumerable.Range(0, sizes.Length).Sum(Fill);
        if (total <= 0) return sizes;
        var free = Math.Max(length - Enumerable.Range(0, sizes.Length).Where(i => Fill(i) == 0).Sum(i => sizes[i]), 0);
        return Enumerable.Range(0, sizes.Length).Select(i => Fill(i) == 0 ? sizes[i] : free * Fill(i) / total).ToArray();
    }

    private static float[] Starts(float[] sizes)
    {
        var starts = new float[sizes.Length + 1];
        for (var i = 0; i < sizes.Length; i++) starts[i + 1] = starts[i] + sizes[i];
        return starts;
    }

    private (SKSize Cell, int Columns, int Rows) UniformGrid(WidgetNode node)
    {
        var (cell, columns, rows) = (new SKSize(node.Props.Number("MinDesiredSlotWidth"), node.Props.Number("MinDesiredSlotHeight")), 0, 0);
        var padding = node.Props.Margin("SlotPadding");
        foreach (var child in Taking(node))
        {
            var (column, row, _, _) = Cell(child);
            (columns, rows) = (Math.Max(columns, column + 1), Math.Max(rows, row + 1));
            cell = Max(cell, Grow(child.Desired, padding));
        }
        return (cell, columns, rows);
    }

    private SKSize Wrap(WidgetNode node, float width, Action<WidgetNode, SKRect> place)
    {
        var props = node.Props;
        if (props.Bool("bExplicitWrapSize")) width = props.Number("WrapSize", width);
        if (width <= 0) width = float.MaxValue;
        var gap = props.Vector("InnerSlotPadding");
        var (size, line) = (new SKSize(), new List<(WidgetNode Child, SKSize Size)>());
        var (y, used) = (0f, 0f);

        void EndLine()
        {
            if (line.Count == 0) return;
            var height = line.Max(c => c.Size.Height);
            var x = 0f;
            for (var i = 0; i < line.Count; i++)
            {
                var (child, wanted) = line[i];
                var last = i == line.Count - 1 && child.Slot?.Bool("bFillEmptySpace") == true && width < float.MaxValue;
                var childWidth = last ? Math.Max(width - x, wanted.Width) : wanted.Width;
                place?.Invoke(child, SKRect.Create(x, y, childWidth, height));
                x += childWidth + gap.X;
            }
            size = new SKSize(Math.Max(size.Width, x - gap.X), y + height);
            y += height + gap.Y;
            used = 0;
            line.Clear();
        }

        foreach (var child in Taking(node))
        {
            var wanted = Padded(child);
            var below = child.Slot?.Number("FillSpanWhenLessThan") ?? 0;
            if (below > 0 && width < below) wanted.Width = width;
            if (line.Count > 0 && used + wanted.Width > width + 0.01f) EndLine();
            line.Add((child, wanted));
            used += wanted.Width + gap.X;
        }
        EndLine();
        return size;
    }

    private static float ContentScale(WidgetNode node, WidgetNode child)
    {
        var props = node.Props;
        var stretch = props.Enum("Stretch", "ScaleToFit");
        if (stretch is "UserSpecified" or "UserSpecifiedWithClipping") return props.Number("UserSpecifiedScale", 1);
        if (child.Desired.Width <= 0 || child.Desired.Height <= 0) return 1;
        var (x, y) = (node.Size.Width / child.Desired.Width, node.Size.Height / child.Desired.Height);
        var scale = stretch switch
        {
            "ScaleToFit" => Math.Min(x, y),
            "ScaleToFitX" => x,
            "ScaleToFitY" => y,
            "ScaleToFill" => Math.Max(x, y),
            _ => 1,
        };
        return props.Enum("StretchDirection") switch { "DownOnly" => Math.Min(scale, 1), "UpOnly" => Math.Max(scale, 1), _ => scale };
    }

    private static SKMatrix RenderTransform(WidgetNode node)
    {
        var transform = node.Props.Struct("RenderTransform");
        if (transform.Count == 0) return SKMatrix.Identity;
        var (move, scale, shear, angle) = (transform.Vector("Translation"), transform.Vector("Scale", 1, 1), transform.Vector("Shear"), transform.Number("Angle"));
        if (move == default && scale is { X: 1, Y: 1 } && shear == default && angle == 0) return SKMatrix.Identity;
        var pivot = node.Props.Vector("RenderTransformPivot", 0.5f, 0.5f);
        var (x, y) = (pivot.X * node.Size.Width, pivot.Y * node.Size.Height);
        return SKMatrix.CreateTranslation(move.X + x, move.Y + y)
            .PreConcat(SKMatrix.CreateRotationDegrees(angle))
            .PreConcat(SKMatrix.CreateSkew((float) Math.Tan(shear.X * Math.PI / 180), (float) Math.Tan(shear.Y * Math.PI / 180)))
            .PreConcat(SKMatrix.CreateScale(scale.X, scale.Y))
            .PreConcat(SKMatrix.CreateTranslation(-x, -y));
    }
}
