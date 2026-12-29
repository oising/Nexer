using Nexer.Core;
using Nexer.Ui.Data;

namespace Nexer.Ui.Controls;

/// <summary>
/// Shows the visible items of an item control through a <see cref="DataTemplate"/>: one <see cref="ItemRow"/> per
/// visible row, reused for other items as the control scrolls. It covers the control's viewport (without the scroll
/// bars), clips the rows to it and never takes input.
/// </summary>
internal sealed class ItemRowsHost : Widget
{
    private readonly DataTemplate template;
    private readonly List<ItemRow> rows = [];
    private bool measured, allNull, extentStale, syncing;
    private int selectedY = -1;
    private int version;
    private CellStyle normal, highlight;

    public ItemRowsHost(DataTemplate template)
    {
        this.template = template;
        Enabled = false;
        TabStop = false;
    }

    /// <summary>The height of every row: 1 until <see cref="Measure"/> has built the first one.</summary>
    public int RowHeight { get; private set; } = 1;

    /// <summary>The widest row shown since the last <see cref="InvalidateExtent"/>.</summary>
    public int Extent { get; private set; }

    /// <inheritdoc/>
    protected internal override bool CanBeActivated => false;

    /// <summary>Makes the next <see cref="Sync"/> forget the widest row, which may no longer be there.</summary>
    public void InvalidateExtent() => extentStale = true;

    /// <summary>Called when a property of a widget in <paramref name="row"/> changed.</summary>
    public void OnRowChanged(ItemRow row)
    {
        // Rows shown for other items keep the range of a wider one that was scrolled away. The widest row itself may
        // have become narrower.
        if (!syncing && row.ShownExtent >= Extent) InvalidateExtent();
        Invalidate();
    }

    /// <summary>
    /// Builds the first row for the first item that is not null, unless that was done before: its height is the height
    /// of every row. Waiting for an item and for the control to be drawn means that the height can be bound and that the
    /// resources of the application can be found. Returns whether <see cref="RowHeight"/> changed.
    /// </summary>
    public bool Measure(int count, Func<int, object?> item)
    {
        if (measured || allNull) return false;
        for (int i = 0; i < count; i++)
        {
            if (item(i) is not { } value) continue;
            var row = AddRow(value);
            measured = true;
            RowHeight = row.ContentHeight;
            return RowHeight != 1;
        }

        allNull = true; // Until the items change.
        return false;
    }

    private ItemRow AddRow(object? value)
    {
        var row = new ItemRow(value, template.Build(), version);
        rows.Add(row);
        Children.Add(row);
        return row;
    }

    /// <summary>Makes the rows re-read their items at the next <see cref="Sync"/>, even items that are still shown.</summary>
    public void Refresh()
    {
        version++;
        allNull = false;
    }

    /// <summary>Drops the rows (the control got another source), so that the next <see cref="Measure"/> starts again.</summary>
    public void Reset()
    {
        foreach (var row in rows) Children.Remove(row);
        rows.Clear();
        measured = allNull = false;
        RowHeight = 1;
        InvalidateExtent();
    }

    /// <summary>Shows <paramref name="visible"/> rows from item <paramref name="first"/> on.</summary>
    public void Sync(int first, int visible, int count, Func<int, object?> item, int selected, int scrollX, CellStyle normalStyle, CellStyle highlightStyle)
    {
        syncing = true;
        normal = normalStyle;
        highlight = highlightStyle;
        if (extentStale) Extent = 0;
        extentStale = false;

        // Without a measured row every item is null, and there is nothing to show but the selection.
        int needed = measured ? Math.Clamp(visible, 0, count) : 0;
        while (rows.Count > needed)
        {
            Children.Remove(rows[^1]);
            rows.RemoveAt(rows.Count - 1);
        }

        object? ItemAt(int index) => index >= 0 && index < count ? item(index) : null;

        // An item keeps its row while it stays visible, so scrolling by a line re-binds a single row.
        int SlotOf(int index) => ((index % needed) + needed) % needed;

        while (rows.Count < needed)
        {
            // Rows are created with their item, so their bindings never see the control's own data context.
            AddRow(ItemAt(first + SlotOf(rows.Count - first)));
        }

        selectedY = selected >= first && selected < Math.Min(count, first + visible) ? (selected - first) * RowHeight : -1;
        for (int i = 0; i < needed; i++)
        {
            int index = first + i;
            var row = rows[SlotOf(index)];
            row.Show(ItemAt(index), version);
            row.IsSelected = index == selected;
            row.Style = row.IsSelected ? highlight : normal;
            row.Arrange(i * RowHeight, Width, RowHeight, scrollX);
            row.ShownExtent = row.Extent;
            Extent = Math.Max(Extent, row.ShownExtent);
        }

        syncing = false;
    }

    /// <summary>Rows only display data: motion is not forwarded to them.</summary>
    protected internal override void OnMouseMotion(UiMouseEvent mouse)
    {
    }

    /// <inheritdoc/>
    protected internal override void Draw(DrawContext context)
    {
        context.Clear(normal);
        if (selectedY >= 0) context.Fill(0, selectedY, Width, RowHeight, new System.Text.Rune(' '), highlight);
    }
}

/// <summary>One row of an <see cref="ItemRowsHost"/>: an instance of the template whose data context is the item.</summary>
internal sealed class ItemRow : Widget
{
    // Shown instead of a null item: a null data context would inherit the control's.
    private static readonly object NoItem = new();

    private readonly Widget root;
    private readonly bool stretches;
    private int version;

    public ItemRow(object? item, Widget root, int version)
    {
        this.root = root;
        this.version = version;
        bool boundWidth = BindingOperations.GetBindingExpression(root, nameof(Width)) != null ||
            BindingOperations.GetBindingExpression(root, nameof(Bounds)) != null;
        stretches = root is not Label && !boundWidth && (root.Width == 0 || root.Layout != null);
        DataContext = item ?? NoItem;
        Visible = item != null;
        Children.Add(root);
    }

    // Not every property asks for a redraw when it is set, and a binding can set one while the application is idle.
    private void OnWidgetChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => (Parent as ItemRowsHost)?.OnRowChanged(this);

    /// <inheritdoc/>
    private protected override void OnDescendantAdded(Widget widget)
    {
        Watch(widget, true);
        (Parent as ItemRowsHost)?.OnRowChanged(this);
    }

    /// <inheritdoc/>
    private protected override void OnDescendantRemoved(Widget widget)
    {
        Watch(widget, false);
        (Parent as ItemRowsHost)?.OnRowChanged(this);
    }

    private void Watch(Widget widget, bool watch)
    {
        if (watch) widget.PropertyChanged += OnWidgetChanged;
        else widget.PropertyChanged -= OnWidgetChanged;
        foreach (var child in widget.ChildList) Watch(child, watch);
    }

    /// <summary>The colours of the row.</summary>
    public CellStyle Style { get; set; }

    public bool IsSelected { get; set; }

    /// <summary>The width needed to show the whole row.</summary>
    public int Extent =>
        !Visible ? 0
        : !stretches ? root.X + root.Width
        : root.Layout == null ? root.X + ContentWidth
        : root.X; // A layout fits its content into the viewport.

    /// <summary>The <see cref="Extent"/> when the row was last arranged.</summary>
    public int ShownExtent { get; set; }

    /// <summary>The height needed to show the whole row, at least 1.</summary>
    public int ContentHeight => Math.Max(1, root.Y + root.Height);

    private int ContentWidth
    {
        get
        {
            int width = 0;
            foreach (var child in root.ChildList)
            {
                if (child.Visible) width = Math.Max(width, child.X + child.Width);
            }

            return width + 2 * root.ChildOffset;
        }
    }

    /// <inheritdoc/>
    protected internal override bool CanBeActivated => false;

    /// <inheritdoc/>
    internal override CellStyle? RowStyle => Style;

    /// <summary>Shows <paramref name="item"/> (null: an empty row), re-reading it when <paramref name="newVersion"/> differs.</summary>
    public void Show(object? item, int newVersion)
    {
        bool reread = version != newVersion;
        version = newVersion;
        Visible = item != null;
        item ??= NoItem;
        if (!ReferenceEquals(DataContext, item)) DataContext = item;
        else if (reread) OnDataContextChanged();
    }

    /// <summary>Places the row at <paramref name="y"/> in a viewport <paramref name="viewWidth"/> wide, scrolled by <paramref name="scrollX"/>.</summary>
    public void Arrange(int y, int viewWidth, int height, int scrollX)
    {
        if (stretches)
        {
            int available = Math.Max(0, viewWidth - root.X);
            root.SetDimensions(root.X, root.Y, root.Layout != null ? available : Math.Max(available, ContentWidth), Math.Max(root.Height, height - root.Y));
        }

        SetDimensions(-scrollX, y, Math.Max(viewWidth + scrollX, root.X + root.Width), height);
    }

    /// <inheritdoc/>
    protected internal override void AfterDrawChildren(DrawContext context)
    {
        // Widgets have their own colours: the selection replaces them all, so that every row stays readable.
        if (!IsSelected) return;
        var visible = context.Clip.Offset(-context.OffsetX, -context.OffsetY).Intersect(new Rect(0, 0, Width, Height));
        for (int y = visible.Y; y < visible.Bottom; y++)
        {
            for (int x = visible.X; x < visible.Right; x++) context.PutAttr(x, y, Style);
        }
    }
}
