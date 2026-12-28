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
    private Widget? prototype;
    private int selectedY = -1;
    private int version;
    private CellStyle normal, highlight;

    public ItemRowsHost(DataTemplate template)
    {
        this.template = template;
        Enabled = false;
        TabStop = false;

        // The first instance gives the height of every row; it becomes the first row.
        prototype = template.Build();
        RowHeight = Math.Max(1, prototype.Y + prototype.Height);
    }

    /// <summary>The height of every row.</summary>
    public int RowHeight { get; }

    /// <summary>The widest row shown since the last <see cref="ResetExtent"/>.</summary>
    public int Extent { get; private set; }

    /// <inheritdoc/>
    protected internal override bool CanBeActivated => false;

    /// <summary>Forgets the widest row (the items were replaced).</summary>
    public void ResetExtent() => Extent = 0;

    /// <summary>Makes the rows re-read their items at the next <see cref="Sync"/>, even items that are still shown.</summary>
    public void Refresh() => version++;

    /// <summary>Shows <paramref name="visible"/> rows from item <paramref name="first"/> on.</summary>
    public void Sync(int first, int visible, int count, Func<int, object?> item, int selected, int scrollX, CellStyle normalStyle, CellStyle highlightStyle)
    {
        normal = normalStyle;
        highlight = highlightStyle;
        int needed = Math.Clamp(visible, 0, count);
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
            var value = ItemAt(first + SlotOf(rows.Count - first));
            var row = new ItemRow(value, prototype ?? template.Build(), version);
            prototype = null;
            rows.Add(row);
            Children.Add(row);
        }

        selectedY = -1;
        for (int i = 0; i < needed; i++)
        {
            int index = first + i;
            var row = rows[SlotOf(index)];
            row.Show(ItemAt(index), version);
            row.IsSelected = index == selected;
            row.Style = row.IsSelected ? highlight : normal;
            row.Arrange(i * RowHeight, Width, RowHeight, scrollX);
            Extent = Math.Max(Extent, row.Extent);
            if (row.IsSelected) selectedY = i * RowHeight;
        }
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
        stretches = root is not Label && (root.Width == 0 || root.Layout != null);
        DataContext = item ?? NoItem;
        Visible = item != null;
        Children.Add(root);
    }

    /// <summary>The colours of the row.</summary>
    public CellStyle Style { get; set; }

    public bool IsSelected { get; set; }

    /// <summary>The width needed to show the whole row.</summary>
    public int Extent => !Visible ? 0 : root.Layout == null && stretches ? root.X + ContentWidth : root.X + root.Width;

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
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++) context.PutAttr(x, y, Style);
        }
    }
}
