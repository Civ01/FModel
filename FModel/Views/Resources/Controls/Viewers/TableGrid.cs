using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using FModel.ViewModels.Viewers;
using FModel.Viewers.Tables;

namespace FModel.Views.Resources.Controls.Viewers;

/// <summary>A cell that was clicked. Column -1 is the row's name.</summary>
public sealed class TableCellEventArgs(TableRow row, int column, bool onButton) : EventArgs
{
    public TableRow Row { get; } = row;
    public int Column { get; } = column;
    /// <summary>The button in front of the text rather than the text.</summary>
    public bool OnButton { get; } = onButton;
    public TableValue Value => Column >= 0 ? Row[Column] : default;
    public string Text => Column >= 0 ? Value.Text : Row.Name;
}

/// <summary>
/// Shows a <see cref="TableModel"/>. Only the rows on screen have controls (in wide tables also only the columns), which are reused while scrolling, and
/// a cell's text is made when it comes into view: size doesn't matter.
/// </summary>
public class TableGrid : DataGrid
{
    public static readonly DependencyProperty TableProperty = DependencyProperty.Register(
        nameof(Table), typeof(TableModel), typeof(TableGrid), new PropertyMetadata(null, (d, _) => ((TableGrid) d).BuildColumns()));

    public TableModel Table
    {
        get => (TableModel) GetValue(TableProperty);
        set => SetValue(TableProperty, value);
    }

    /// <summary>
    /// Up to this many columns, the rows on screen have controls for all of them: scrolling sideways then only moves them, which
    /// is some 20 times faster than making cells on the way. The price is paid once, on opening. Rows are always made on demand.
    /// </summary>
    private const int MaxLoadedColumns = 40;

    private TableCellEventArgs _pressed;

    public static readonly DependencyProperty HostProperty = DependencyProperty.Register(nameof(Host), typeof(TableHostViewModel), typeof(TableGrid));

    /// <summary>Carries out clicks and menu items.</summary>
    public TableHostViewModel Host
    {
        get => (TableHostViewModel) GetValue(HostProperty);
        set => SetValue(HostProperty, value);
    }

    /// <summary>Details open one level deeper instead of anew.</summary>
    public bool InPopup { get; set; }
    /// <summary>A cell of this grid is about to open the popup.</summary>
    public event Action PopupOpening;
    /// <summary>A header was clicked (column index, -1 = row name).</summary>
    public event EventHandler<int> HeaderClicked;
    private TableCellEventArgs _menuCell;

    public TableGrid()
    {
        SetResourceReference(StyleProperty, typeof(DataGrid)); // the theme's style isn't found for a derived class
        AutoGenerateColumns = false;
        IsReadOnly = true;
        CanUserAddRows = false;
        CanUserDeleteRows = false;
        CanUserResizeRows = false;
        SelectionUnit = DataGridSelectionUnit.FullRow; // with many columns it helps to see the row
        SelectionMode = DataGridSelectionMode.Single;
        // An almost invisible row header: without one, WPF bug with a frozen column. If the grid is scrolled by a fraction of a
        // pixel, it takes the frozen column for hidden and scrolls back by that fraction, thousands of times (keyboard, ScrollIntoView).
        HeadersVisibility = DataGridHeadersVisibility.All;
        RowHeaderWidth = 2;
        GridLinesVisibility = DataGridGridLinesVisibility.All;
        ClipboardCopyMode = DataGridClipboardCopyMode.None;
        FrozenColumnCount = 1;
        RowHeight = 24;
        BorderThickness = new Thickness(0);
        EnableRowVirtualization = true;
        VirtualizingPanel.SetVirtualizationMode(this, VirtualizationMode.Recycling);
        AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            if (e.ViewportWidthChange != 0 && e.OriginalSource == ScrollHost) FillWidth(e.ViewportWidth);
        }));
        BuildMenu();
    }

    private void BuildColumns()
    {
        Columns.Clear();
        ScrollHost?.ScrollToHorizontalOffset(0);
        if (Table == null) return;
        // String tables and what the popup shows have few columns: one takes the space that's left: the one with the most text cut off, else the last.
        // If they need more than there is, the grid scrolls sideways.
        var fill = Table.Columns.Count == 1 || !Table.HasCsv;
        var max = fill && Table.Columns.Count > 1 ? 260 : 340;
        EnableColumnVirtualization = Table.Columns.Count > MaxLoadedColumns;
        _stretched = null;
        var cutOff = 0d;
        Columns.Add(new TableColumn(-1, Table.NameHeader) { Width = Fit(Table.NameHeader, Table.Rows.Select(r => (r.Name, 14d * r.Depth)), true, Math.Min(max, 300)).Width });
        for (var i = 0; i < Table.Columns.Count; i++)
        {
            var index = i;
            // From some of the rows: measuring all cells would defeat the virtualization.
            var step = Math.Max(1, Table.Rows.Count / 40);
            var sample = Table.Rows.Where((_, row) => row % step == 0).Select(r => (r[index].Start(80), r[index].Kind == TableValueKind.Text ? 0d : TableCellView.ButtonWidth));
            var (width, wanted) = Fit(Table.Columns[i], sample, false, max);
            var column = new TableColumn(i, Table.Columns[i]) { Width = width };
            Columns.Add(column);
            if (!fill || wanted - width < cutOff) continue;
            cutOff = wanted - width;
            _stretched = (column, width, width);
        }
        FillWidth(ScrollHost?.ViewportWidth ?? 0);
    }

    private (DataGridColumn Column, double Needed, double Set)? _stretched;

    /// <summary>
    /// Stretches one column over the space that's left. Not with a star width: WPF then squeezes the other columns before it scrolls.
    /// </summary>
    private void FillWidth(double viewport)
    {
        if (_stretched is not var (column, needed, set) || viewport <= 0) return;
        if (Math.Abs(column.Width.DisplayValue - set) > 1) return; // the user dragged it (false for NaN: not laid out yet)
        var others = Columns.Where(c => c != column).Sum(c => double.IsNaN(c.Width.DisplayValue) ? c.Width.Value : c.Width.DisplayValue);
        var width = Math.Max(needed, Math.Floor(viewport - others - RowHeaderWidth));
        _stretched = (column, needed, width);
        column.Width = width;
    }

    private (double Width, double Wanted) Fit(string header, IEnumerable<(string Text, double Extra)> cells, bool isName, double max)
    {
        // Measuring is slow, so only the longest few. The header needs room for its sort arrow.
        var typeface = new Typeface(FontFamily, FontStyles.Normal, isName ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal);
        var width = cells.OrderByDescending(c => c.Text.Length + c.Extra / 6).Take(5).Select(c => Measure(c.Text, 11) + c.Extra).Append(Measure(header + "  ▼", 12)).Max();
        width = Math.Max(Math.Ceiling(width) + 16, 60);
        return (Math.Min(width, max), width);

        double Measure(string text, double size) => new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, size, Brushes.Black, 1).WidthIncludingTrailingWhitespace;
    }

    /// <summary>Shows values that have come in since: measures and fills the columns anew, and stays where it is.</summary>
    public void Reload()
    {
        var scroll = Scroll;
        BuildColumns();
        Scroll = scroll;
    }

    /// <summary>Shows the sort arrow. In the header's text, because the theme's headers don't draw one.</summary>
    public void ShowSort(int? column, bool descending)
    {
        foreach (var c in Columns.OfType<TableColumn>())
            c.Header = c.Title + (c.Index != column ? "" : descending ? "  ▼" : "  ▲");
    }

    private ScrollViewer ScrollHost => Template?.FindName("DG_ScrollViewer", this) as ScrollViewer;

    public Point Scroll
    {
        get => ScrollHost is { } scroll ? new Point(scroll.HorizontalOffset, scroll.VerticalOffset) : default;
        set
        {
            ScrollHost?.ScrollToHorizontalOffset(value.X);
            ScrollHost?.ScrollToVerticalOffset(value.Y);
        }
    }

    public void ShowRow(TableRow row)
    {
        var index = Items.IndexOf(row);
        if (Columns.Count == 0 || index < 0) return;
        // Not ScrollIntoView: it needs the new rows' controls, which may not exist yet. All rows have the same height.
        if (ScrollHost is { } scroll)
        {
            var perRow = scroll.ExtentHeight / Items.Count;
            var (top, visible) = (index * perRow, scroll.ViewportHeight);
            if (top < scroll.VerticalOffset || top + perRow > scroll.VerticalOffset + visible) scroll.ScrollToVerticalOffset(top - visible / 2);
        }
        SelectedItem = row;
        CurrentCell = new DataGridCellInfo(row, Columns[0]);
        Focus();
    }

    protected override void OnSorting(DataGridSortingEventArgs e)
    {
        e.Handled = true; // the view model sorts
        if (e.Column is TableColumn column) HeaderClicked?.Invoke(this, column.Index);
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonDown(e);
        _pressed = CellAt(e.OriginalSource);
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonUp(e);
        var (pressed, released) = (_pressed, CellAt(e.OriginalSource));
        _pressed = null;
        if (pressed != null && released != null && pressed.Row == released.Row && pressed.Column == released.Column && pressed.OnButton == released.OnButton)
            OnCellClicked(released);
    }

    protected override void OnContextMenuOpening(ContextMenuEventArgs e)
    {
        // By mouse: the cell under it. By keyboard: the selected one.
        _menuCell = e.CursorLeft >= 0 ? CellAt(e.OriginalSource) : Selected();
        if (_menuCell == null)
        {
            e.Handled = true;
            return;
        }
        UpdateMenu(_menuCell);
        base.OnContextMenuOpening(e);
    }

    // ---- what clicks and menu items do ----

    private void OnCellClicked(TableCellEventArgs cell)
    {
        if (!cell.OnButton) Host?.Copy(cell.Text);
        else if (cell.Value.Kind == TableValueKind.Details) ShowDetails(cell);
        else if (cell.Value.CanOpen) Host?.GoTo(cell.Value.Reference);
    }

    private void ShowDetails(TableCellEventArgs cell)
    {
        // From the table: "Row_1 · Stats". Inside the popup the path already says where we are.
        var title = InPopup ? cell.Row.Name : $"{cell.Row.Name} · {Table.Columns[cell.Column]}";
        PopupOpening?.Invoke();
        Host?.ShowDetails(title, cell.Value, InPopup);
    }

    private readonly MenuItem _find = new() { Header = "Find in Graph" }, _goTo = new(), _details = new(), _preview = new() { Header = "Preview" }, _copy = new() { Header = "Copy", InputGestureText = "Ctrl+C" }, _copyRow = new() { Header = "Copy Row as CSV" };
    private readonly Separator _separator = new();

    private void BuildMenu()
    {
        _goTo.Click += (_, _) =>
        {
            if (_menuCell?.Value.RowHandle is { } handle) Host?.GoTo(handle.Table, handle.Row);
            else if (_menuCell?.Value.Reference is { } reference) Host?.GoTo(reference);
        };
        _details.Click += (_, _) => { if (_menuCell != null) ShowDetails(_menuCell); };
        _preview.Click += (_, _) =>
        {
            if (_menuCell?.Value.Reference is not { } reference) return;
            PopupOpening?.Invoke();
            Host?.ShowPage(new TablePreviewPage(reference), InPopup);
        };
        _find.Click += (_, _) => { if (_menuCell != null) Host?.FindInGraph(_menuCell.Row); };
        _copy.Click += (_, _) => { if (_menuCell != null) Host?.Copy(_menuCell.Text); };
        _copyRow.Click += (_, _) => { if (_menuCell != null) Host?.CopyRow(Table, _menuCell.Row); };
        ContextMenu = new ContextMenu { ItemsSource = new Control[] { _find, _goTo, _details, _preview, _separator, _copy, _copyRow } };
    }

    private void UpdateMenu(TableCellEventArgs cell)
    {
        var value = cell.Value;
        var row = value.RowHandle;
        _goTo.Header = row is { } handle ? $"Go To Row {handle.Row.Replace("_", "__")}" : "Go To";
        _details.Header = value.TypeName != null ? "Show Layout" : "Show Details";
        Show(_goTo, value.CanOpen || row != null);
        Show(_details, value.Kind == TableValueKind.Details);
        Show(_preview, value.CanOpen && value.TypeName == null && TablePreviewPage.Supports(value.Reference));
        Show(_find, Host?.CanFind(Table) == true);
        Show(_separator, new[] { _find, _goTo, _details, _preview }.Any(i => i.Visibility == Visibility.Visible));
        Show(_copyRow, Table.HasCsv);

        static void Show(UIElement item, bool visible) => item.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Shift+wheel scrolls sideways.</summary>
    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        base.OnPreviewMouseWheel(e);
        if (e.Handled || Keyboard.Modifiers != ModifierKeys.Shift || ScrollHost is not { ScrollableWidth: > 0 } scroll) return;
        scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset - e.Delta / 2d);
        e.Handled = true;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && Selected() is { } cell)
        {
            OnCellClicked(cell);
            e.Handled = true;
            return;
        }
        base.OnPreviewKeyDown(e);
    }

    private TableCellEventArgs Selected() => CurrentCell is { IsValid: true, Item: TableRow row, Column: TableColumn column } ? new TableCellEventArgs(row, column.Index, false) : null;

    private static TableCellEventArgs CellAt(object source)
    {
        var onButton = false;
        for (var element = source as DependencyObject; element != null; element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
        {
            if (element is Border { Tag: TableCellView.ButtonTag }) onButton = true;
            if (element is DataGridCell { Column: TableColumn column, DataContext: TableRow row }) return new TableCellEventArgs(row, column.Index, onButton);
            if (element is DataGridColumnHeader or TableGrid) return null;
        }
        return null;
    }
}

public sealed class TableColumn : DataGridColumn
{
    public int Index { get; }
    public string Title { get; }

    public TableColumn(int index, string header)
    {
        Index = index;
        Header = Title = header.Replace("_", "__"); // a header's single underscore marks an access key
        SortMemberPath = "x";  // only so that the header can be clicked
        MinWidth = 40;
    }

    protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem) => new TableCellView(Index);
    protected override FrameworkElement GenerateEditingElement(DataGridCell cell, object dataItem) => throw new NotSupportedException();
}

/// <summary>A cell: a blue circle (reference) or cyan bar (struct, array, map) that can be clicked, and one line of text.</summary>
public sealed class TableCellView : DockPanel
{
    public const string ButtonTag = "TableCellButton";
    public const double ButtonWidth = 20;
    private const int MaxText = 300;      // enough for any column width
    private const int MaxToolTip = 1200;  // the popup is the place to read a big struct
    private const int MaxDetailsToolTip = 400;

    private static readonly Brush ReferenceBrush = Frozen(0, 168, 242); // the editor's object pin
    private static readonly Brush DetailsBrush = Frozen(0, 214, 230);
    private static readonly Brush DisabledBrush = Frozen(120, 120, 120);
    private static readonly Brush RootBrush = Frozen(255, 190, 120);

    private readonly int _column;
    private readonly TextBlock _text = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(4, 0, 4, 0), FontSize = 11 };
    private Border _button;

    public TableCellView(int column)
    {
        _column = column;
        Background = Brushes.Transparent; // clickable beside the text
        Children.Add(_text);
        ToolTip = ""; // filled when it opens
        ToolTipOpening += OnToolTipOpening;
        DataContextChanged += (_, _) => Update();
        if (column < 0) _text.FontWeight = FontWeights.SemiBold;
    }

    private TableValue Value => DataContext is TableRow row && _column >= 0 ? row[_column] : default;

    private void Update()
    {
        if (DataContext is not TableRow row)
        {
            _text.Text = "";
            return;
        }
        Opacity = !row.IsFaint ? 1 : row.IsRoot && _column < 0 ? 0.8 : 0.55; // the root's color has to stay recognizable
        if (_column < 0)
        {
            _text.Text = row.Name;
            if (row.IsRoot) _text.Foreground = RootBrush;
            else _text.ClearValue(TextBlock.ForegroundProperty); // the control is reused for other rows
            _text.Margin = new Thickness(4 + 14 * row.Depth, 0, 4, 0);
            return;
        }

        var value = row[_column];
        _text.Text = value.Start(MaxText).ReplaceLineEndings(" ⏎ ");
        SetButton(value);
    }

    private void SetButton(TableValue value)
    {
        var kind = value.Kind;
        if (kind == TableValueKind.Text)
        {
            if (_button != null) _button.Visibility = Visibility.Collapsed;
            return;
        }
        if (_button == null)
        {
            _button = new Border { Tag = ButtonTag, Width = ButtonWidth, Background = Brushes.Transparent };
            SetDock(_button, Dock.Left);
            Children.Insert(0, _button);
        }
        var enabled = kind == TableValueKind.Details || value.CanOpen;
        _button.Visibility = Visibility.Visible;
        _button.Cursor = enabled ? Cursors.Hand : null;
        _button.Child = kind == TableValueKind.Reference
            ? new Ellipse { Width = 11, Height = 11, StrokeThickness = 3, Stroke = enabled ? ReferenceBrush : DisabledBrush, Fill = Brushes.Transparent }
            : new Rectangle { Width = 12, Height = 5, RadiusX = 1.5, RadiusY = 1.5, Fill = DetailsBrush };
    }

    private void OnToolTipOpening(object sender, ToolTipEventArgs e)
    {
        if (DataContext is not TableRow row) return;
        var value = Value;
        var lines = new List<string>();
        var text = _column < 0 ? row.Name : value.Start(value.Kind == TableValueKind.Details ? MaxDetailsToolTip : MaxToolTip);
        if (text.Length > 0) lines.Add(text);
        if (_column < 0 && row.IsRoot) lines.Add("The actor's root component");
        if (value.Reference is { IsSoft: false } reference) lines.Add($"Class: {reference.ClassName}");
        if (value.Note is { } note) lines.Add($"Internal name: {note}");
        if (value.Kind == TableValueKind.Reference && !value.CanOpen)
            lines.Add(value.Reference.IsScript ? "Engine or game code: nothing to open" : "Not in the loaded archives");
        if (lines.Count == 0) e.Handled = true;
        else ToolTip = new ToolTip { Content = new TextBlock { Text = string.Join("\n", lines), TextWrapping = TextWrapping.Wrap, MaxWidth = 600 } };
    }

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
