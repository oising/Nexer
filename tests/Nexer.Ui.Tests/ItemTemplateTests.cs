using System.Collections.ObjectModel;
using System.ComponentModel;
using Nexer.Input;
using Nexer.Ui.Controls;
using Nexer.Ui.Data;
using Nexer.Ui.Testing;

namespace Nexer.Ui.Tests;

/// <summary><see cref="List.ItemTemplate"/>: rows of widgets, reused as the list scrolls.</summary>
public class ItemTemplateTests
{
    private sealed class Item(string name, int value = 0) : INotifyPropertyChanged
    {
        private PropertyChangedEventHandler? changed;

        public event PropertyChangedEventHandler? PropertyChanged
        {
            add { changed += value; Subscribers++; }
            remove { changed -= value; Subscribers--; }
        }

        public int Subscribers { get; private set; }

        public string Name { get; set; } = name;

        public int Value { get; set; } = value;

        public bool Done { get; set; }

        public void Raise(string? property = null) => changed?.Invoke(this, new PropertyChangedEventArgs(property));

        public override string ToString() => "item:" + Name;
    }

    private static CompiledBinding To<T>(string name, Func<Item, T> get, Action<Item, T>? set = null) =>
        new(new CompiledBindingPath(new PathNode(name, typeof(T), o => o is Item i ? get(i) : BindingOperations.UnsetValue,
            set == null ? null : (o, v) => set((Item)o, (T)v!), true)));

    private static Label NameLabel(int x = 0)
    {
        var label = new Label { X = x };
        BindingOperations.Bind(label, nameof(Label.Text), (o, v) => ((Label)o).Text = (string)v!, typeof(string), To("Name", i => i.Name));
        return label;
    }

    private static Label ValueLabel(int x, int y = 0)
    {
        var label = new Label { X = x, Y = y };
        BindingOperations.Bind(label, nameof(Label.Text), (o, v) => ((Label)o).Text = (string)v!, typeof(string), To("Value", i => i.Value));
        return label;
    }

    private static Widget Columns()
    {
        var row = new Widget { Height = 1 };
        row.Children.Add(NameLabel());
        row.Children.Add(ValueLabel(6));
        return row;
    }

    private static Widget TwoLines()
    {
        var row = new Widget { Height = 2 };
        row.Children.Add(NameLabel());
        row.Children.Add(ValueLabel(2, 1));
        return row;
    }

    // The list's first row is at screen (1, 2).
    private static UiDriver Start(List list)
    {
        var window = new Window { Width = 40, Height = 14, Title = "T" };
        window.Children.Add(list);
        var app = new Application { ConfirmExit = false };
        app.Windows.Add(window);
        var driver = new UiDriver(app, 40, 16);
        driver.Pump();
        return driver;
    }

    private static ObservableCollection<Item> Items(int count) => [.. Enumerable.Range(0, count).Select(i => new Item("n" + i, i))];

    // The rows are the children of the widget after the two scroll bars.
    private static Widget Host(List list) => list.Children[2];

    [Fact]
    public void DrawsBoundWidgetsAndKeepsTheItemText()
    {
        var list = new List { Width = 14, Height = 5, ItemsSource = Items(2), ItemTemplate = new DataTemplate(Columns) };
        var d = Start(list);

        Assert.Equal("n0    0", d.Row(2, 1, 7));
        Assert.Equal("n1    1", d.Row(3, 1, 7));
        Assert.Equal(["item:n0", "item:n1"], list.Items);
        list.SelectedIndex = 1;
        Assert.Equal("item:n1", list.SelectedText);

        list.ItemTemplate = null;
        d.Pump();
        Assert.Equal("item:n0", d.Row(2, 1, 7));
        Assert.Equal(1, list.SelectedIndex);
        Assert.Equal(2, list.Children.Count);
    }

    [Fact]
    public void LongListsBuildOnlyTheVisibleRowsAndReuseThem()
    {
        int built = 0;
        var items = Items(10_000);
        var list = new List
        {
            Width = 14,
            Height = 5,
            ItemsSource = items,
            ItemTemplate = new DataTemplate(() =>
            {
                built++;
                return Columns();
            }),
        };
        var d = Start(list);
        Assert.Equal(4, built);

        d.Key(Key.End);
        Assert.Equal("n9999 9999", d.Row(5, 1, 10));
        Assert.Same(items[^1], list.SelectedItem);
        d.Key(Key.Home);
        Assert.Equal("n0    0", d.Row(2, 1, 7));
        d.Key(Key.PageDown);
        d.Key(Key.PageDown);
        Assert.Equal(8, list.SelectedIndex);
        Assert.Equal(4, built);
        Assert.Equal(4, items.Count(i => i.Subscribers > 0));

        list.Height = 8;
        d.Pump();
        Assert.Equal(7, built);
        list.Height = 4;
        d.Pump();
        Assert.Equal(3, Host(list).Children.Count);
        Assert.Equal(3, items.Count(i => i.Subscribers > 0));
    }

    [Fact]
    public void ScrollingByALineKeepsTheOtherRows()
    {
        var list = new List { Width = 14, Height = 5, ItemsSource = Items(20), ItemTemplate = new DataTemplate(Columns) };
        var d = Start(list);
        var before = Host(list).Children.ToDictionary(r => r.DataContext!);

        list.VerticalValue = 1;
        d.Pump();

        Assert.Equal(3, Host(list).Children.Count(r => before.TryGetValue(r.DataContext!, out var row) && row == r));
        Assert.Equal(["n1", "n2", "n3", "n4"], Enumerable.Range(2, 4).Select(y => d.Row(y, 1, 2)));
    }

    [Fact]
    public void FollowsItemAndCollectionChanges()
    {
        var items = Items(3);
        var list = new List { Width = 14, Height = 6, ItemsSource = items, ItemTemplate = new DataTemplate(Columns) };
        var d = Start(list);
        list.SelectedItem = items[1];
        string[] Names() => [.. Enumerable.Range(2, 5).Select(y => d.Row(y, 1, 3).Trim()).TakeWhile(s => s.Length > 0)];

        items[0].Value = 42;
        items[0].Raise(nameof(Item.Value));
        d.Pump();
        Assert.Equal("n0    42", d.Row(2, 1, 8));

        items.Insert(0, new Item("new"));
        d.Pump();
        Assert.Equal(["new", "n0", "n1", "n2"], Names());
        Assert.Equal(2, list.SelectedIndex);
        items.Move(3, 0);
        d.Pump();
        Assert.Equal(["n2", "new", "n0", "n1"], Names());
        items.RemoveAt(1);
        items[0] = new Item("rep");
        d.Pump();
        Assert.Equal(["rep", "n0", "n1"], Names());

        // A Replace with the same instance re-reads an item that did not notify.
        items[1].Name = "abc";
        d.Pump();
        Assert.Equal(["rep", "n0", "n1"], Names());
        items[1] = items[1];
        d.Pump();
        Assert.Equal(["rep", "abc", "n1"], Names());

        items.Clear();
        d.Pump();
        Assert.Empty(Names());
        Assert.Empty(Host(list).Children);
    }

    [Fact]
    public void ChangesOnAnotherThreadAreMarshalled()
    {
        var items = Items(1);
        var d = Start(new List { Width = 14, Height = 4, ItemsSource = items, ItemTemplate = new DataTemplate(Columns) });

        var thread = new Thread(() =>
        {
            items[0].Value = 7;
            items[0].Raise(nameof(Item.Value));
            items.Add(new Item("bg", 8));
        });
        thread.Start();
        thread.Join();
        d.Pump();

        Assert.Equal("n0    7", d.Row(2, 1, 7));
        Assert.Equal("bg    8", d.Row(3, 1, 7));
    }

    [Fact]
    public void SelectionRecoloursTheWholeRow()
    {
        var list = new List
        {
            Width = 14,
            Height = 5,
            ItemsSource = Items(2),
            ItemTemplate = new DataTemplate(() =>
            {
                var row = Columns();
                ((Label)row.Children[1]).ColorKey = "ttreeview.expandbutton";
                return row;
            }),
        };
        var d = Start(list);
        list.SelectedIndex = 0;
        d.Pump();

        for (int x = 1; x <= 13; x++) Assert.Equal(d.Theme("tlist.selected"), d.Style(x, 2));
        Assert.Equal(d.Theme("tlist"), d.Style(1, 3));
        Assert.Equal(d.Theme("ttreeview.expandbutton").Foreground, d.Style(7, 3).Foreground);
        Assert.Equal(d.Theme("tlist").Background, d.Style(7, 3).Background);
    }

    [Fact]
    public void RowsAreAsHighAsTheTemplate()
    {
        var items = Items(6);
        var list = new List { Width = 14, Height = 6, ItemsSource = items, ItemTemplate = new DataTemplate(TwoLines) };
        var d = Start(list);
        int activated = 0;
        list.ItemActivated += (_, _) => activated++;

        Assert.Equal(["n0", "  0", "n1", "  1", ""], Enumerable.Range(2, 5).Select(y => d.Row(y, 1, 13).TrimEnd()));
        d.Click(2, 5);
        Assert.Equal(1, list.SelectedIndex);
        d.Click(2, 6);
        Assert.Equal(1, list.SelectedIndex);
        Assert.Equal(d.Theme("tlist.selected"), d.Style(1, 4));
        Assert.Equal(d.Theme("tlist.selected"), d.Style(1, 5));

        d.Key(Key.Down);
        Assert.Equal(1, list.VerticalValue);
        Assert.Equal("n2", d.Row(4, 1, 2));
        d.Key(Key.End);
        Assert.Equal(["n4", "n5"], new[] { d.Row(2, 1, 2), d.Row(4, 1, 2) });
        d.DoubleClick(2, 3);
        Assert.Same(items[4], list.SelectedItem);
        Assert.Equal(1, activated);
    }

    [Fact]
    public void RowsTakeNoInput()
    {
        var items = Items(3);
        var list = new List
        {
            Width = 14,
            Height = 5,
            ItemsSource = items,
            ItemTemplate = new DataTemplate(() =>
            {
                var box = new CheckBox();
                BindingOperations.Bind(box, nameof(CheckBox.Checked), o => ((CheckBox)o).Checked, (o, v) => ((CheckBox)o).Checked = (bool)v!,
                    typeof(bool), new CompiledBinding(To("Done", i => i.Done, (i, v) => i.Done = v).Path!) { Mode = BindingMode.TwoWay });
                return box;
            }),
        };
        items[1].Done = true;
        var d = Start(list);

        Assert.Equal(["[ ]", "[" + GraphicsChars.Check + "]", "[ ]"], Enumerable.Range(2, 3).Select(y => d.Row(y, 1, 3)));
        d.Click(2, 2);
        d.Type(" ");
        d.Key(Key.Down);
        Assert.Equal(1, list.SelectedIndex);
        Assert.True(list.IsActive);
        Assert.Equal([false, true, false], items.Select(i => i.Done));
    }

    [Fact]
    public void ReusingRowsDoesNotWriteTwoWayValuesIntoOtherItems()
    {
        var items = Items(30);
        for (int i = 0; i < items.Count; i++) items[i].Done = i % 3 == 0;
        var list = new List
        {
            Width = 14,
            Height = 5,
            ItemsSource = items,
            ItemTemplate = new DataTemplate(() =>
            {
                var box = new CheckBox();
                BindingOperations.Bind(box, nameof(CheckBox.Checked), o => ((CheckBox)o).Checked, (o, v) => ((CheckBox)o).Checked = (bool)v!,
                    typeof(bool), new CompiledBinding(To("Done", i => i.Done, (i, v) => i.Done = v).Path!) { Mode = BindingMode.TwoWay });
                return box;
            }),
        };
        var d = Start(list);

        for (int i = 0; i < 40; i++) d.Key(Key.Down);
        for (int i = 0; i < 4; i++) d.Key(Key.PageUp);

        Assert.Equal(Enumerable.Range(0, 30).Select(i => i % 3 == 0), items.Select(i => i.Done));
    }

    [Fact]
    public void NullAndDuplicateItemsHaveTheirOwnRows()
    {
        var same = new Item("dup", 1);
        var list = new List { Width = 14, Height = 6, ItemsSource = new Item?[] { same, null, same }, ItemTemplate = new DataTemplate(Columns) };

        // The list's own data context must not show through in the empty row.
        list.DataContext = new Item("ctx");
        var d = Start(list);

        Assert.Equal(["dup   1", "", "dup   1", ""], Enumerable.Range(2, 4).Select(y => d.Row(y, 1, 13).TrimEnd()));
    }

    [Fact]
    public void PlainStringItemsAreTheDataContext()
    {
        var list = new List
        {
            Width = 14,
            Height = 4,
            ItemTemplate = new DataTemplate(() =>
            {
                var label = new Label { X = 2 };
                BindingOperations.Bind(label, "Text", (o, v) => ((Label)o).Text = (string)v!, typeof(string), new CompiledBinding(new CompiledBindingPath()));
                return label;
            }),
        };
        list.Items.Add("R&D");
        list.Items.Add("b");
        var d = Start(list);

        Assert.Equal("  R&D", d.Row(2, 1, 5));
        Assert.Equal("  b", d.Row(3, 1, 3));
    }

    [Fact]
    public void WideRowsScrollHorizontallyUnderTheScrollBars()
    {
        var items = new[] { new Item("a-very-long-name"), new Item("b") };
        var list = new List { Width = 9, Height = 4, ItemsSource = items, ItemTemplate = new DataTemplate(() => NameLabel()) };
        var d = Start(list);

        Assert.Equal("a-very-l", d.Row(2, 1, 8));
        Assert.Equal(GraphicsChars.CP437[0x1E].ToString(), d.Cell(9, 2));
        Assert.Equal(8, list.HorizontalScroller!.Maximum);
        list.HorizontalValue = 8;
        list.SelectedIndex = 0;
        d.Pump();
        Assert.Equal("ong-name", d.Row(2, 1, 8));
        Assert.Equal(d.Theme("tlist.selected"), d.Style(8, 2));
    }

    [Fact]
    public void RootsWithALayoutFollowTheListWidth()
    {
        var list = new List
        {
            Width = 14,
            Height = 4,
            ItemsSource = Items(1),
            ItemTemplate = new DataTemplate(() =>
            {
                var row = new Widget();
                row.BeginInit();
                row.Width = 10;
                row.Height = 1;
                row.Layout = new Layout.AnchorLayout();
                var right = new Label { Text = "R", X = 9 };
                Layout.AnchorLayout.SetAnchor(right, Layout.AnchorEdges.Right);
                row.Children.Add(right);
                row.EndInit();
                return row;
            }),
        };
        var d = Start(list);
        Assert.Equal("R", d.Cell(13, 2));
        list.Width = 20;
        d.Pump();
        Assert.Equal("R", d.Cell(19, 2));
        list.Width = 14;
        d.Pump();
        Assert.Equal("R", d.Cell(13, 2));
        Assert.Equal(0, list.HorizontalScroller!.Maximum);
    }

    private static Widget Bound<T>(Widget widget, string property, Action<Widget, T> set, Func<Item, T> get)
    {
        BindingOperations.Bind(widget, property, (o, v) => set((Widget)o, (T)v!), typeof(T), To("Value", get));
        return widget;
    }

    [Fact]
    public void RowsAreBuiltForTheFirstItemOnceDrawn()
    {
        int built = 0;
        var items = new ObservableCollection<Item?>();
        var list = new List
        {
            Width = 14,
            Height = 7,
            ItemsSource = items,
            ItemTemplate = new DataTemplate(() =>
            {
                built++;
                var row = new Widget();
                row.Children.Add(NameLabel());
                return Bound<int>(row, "Height", (w, v) => w.Height = v, i => i.Value);
            }),
        };
        var d = Start(list);
        Assert.Equal(0, built);

        items.Add(null);
        d.Pump();
        Assert.Equal(0, built);

        for (int i = 0; i < 5; i++) items.Add(new Item("n" + i, 2));
        list.SelectedIndex = 5;
        d.Pump();

        // Three rows of two lines, scrolled to the selected one.
        Assert.Equal(["n2", "", "n3", "", "n4", ""], Enumerable.Range(2, 6).Select(y => d.Row(y, 1, 13).TrimEnd()));
        Assert.Equal((3, 3), (list.VerticalValue, list.VerticalScroller!.Maximum));
        Assert.Equal(d.Theme("tlist.selected"), d.Style(1, 7));
        Assert.Equal(3, built);
    }

    [Fact]
    public void AnotherSourceIsMeasuredAgain()
    {
        var list = new List
        {
            Width = 14,
            Height = 7,
            ItemsSource = new[] { new Item("a", 1), new Item("b", 1) },
            ItemTemplate = new DataTemplate(() =>
            {
                var row = new Widget();
                row.Children.Add(NameLabel());
                return Bound<int>(row, "Height", (w, v) => w.Height = v, i => i.Value);
            }),
        };
        var d = Start(list);
        Assert.Equal(["a", "b", ""], Enumerable.Range(2, 3).Select(y => d.Row(y, 1, 13).TrimEnd()));

        list.ItemsSource = Enumerable.Range(0, 5).Select(i => new Item("n" + i, 2)).ToArray();
        d.Pump();
        Assert.Equal(["n0", "", "n1", "", "n2", ""], Enumerable.Range(2, 6).Select(y => d.Row(y, 1, 13).TrimEnd()));
        Assert.Equal((2, 3), (list.VerticalScroller!.Maximum, list.VerticalScroller.BigChange));

        list.ItemsSource = Enumerable.Range(0, 8).Select(i => new Item("m" + i, 1)).ToArray();
        d.Pump();
        Assert.Equal(["m0", "m1", "m2"], Enumerable.Range(2, 3).Select(y => d.Row(y, 1, 13).TrimEnd()));
        Assert.Equal((2, 6), (list.VerticalScroller.Maximum, list.VerticalScroller.BigChange));
    }

    [Fact]
    public void ListsOfNullsAreBlankUntilAnItemArrives()
    {
        var items = new ObservableCollection<Item?> { null, null };
        int built = 0;
        var list = new List
        {
            Width = 14,
            Height = 5,
            ItemsSource = items,
            ItemTemplate = new DataTemplate(() =>
            {
                built++;
                return NameLabel();
            }),
        };
        var d = Start(list);
        list.SelectedIndex = 1;
        d.Pump();
        Assert.Equal(0, built);
        Assert.Equal(d.Theme("tlist.selected"), d.Style(1, 3));

        items[1] = new Item("x");
        d.Pump();
        Assert.Equal(["", "x"], Enumerable.Range(2, 2).Select(y => d.Row(y, 1, 13).TrimEnd()));
    }

    private sealed class LateRow : Widget
    {
        public CheckBox Box { get; } = new();

        protected override void OnAttachedToTree()
        {
            base.OnAttachedToTree();
            if (Box.Parent == null) Children.Add(Box);
        }
    }

    [Fact]
    public void WidgetsAddedToARowLaterAreRedrawnToo()
    {
        LateRow? row = null;
        var list = new List
        {
            Width = 14,
            Height = 4,
            ItemsSource = new[] { new Item("a") },
            ItemTemplate = new DataTemplate(() => row = new LateRow { Height = 1 }),
        };
        var d = Start(list);
        for (int i = 0; i < 3; i++) d.Application.ProcessPending();
        int frames = d.Host.PresentCount;

        row!.Box.Checked = true;
        d.Application.ProcessPending();
        Assert.Equal(frames + 1, d.Host.PresentCount);
        Assert.Equal("[" + GraphicsChars.Check + "]", d.Row(2, 1, 3));

        row.Children.Remove(row.Box);
        for (int i = 0; i < 3; i++) d.Application.ProcessPending();
        frames = d.Host.PresentCount;
        row.Box.Checked = false;
        d.Application.ProcessPending();
        Assert.Equal(frames, d.Host.PresentCount);
    }

    [Fact]
    public void RemovingTheWidestRowMovesTheOthersIntoView()
    {
        var items = new ObservableCollection<Item> { new("a-very-long-name") };
        var list = new List { Width = 9, Height = 4, ItemsSource = items, ItemTemplate = new DataTemplate(() => NameLabel()) };
        var d = Start(list);
        list.HorizontalValue = 8;
        d.Pump();

        items.Add(new Item("b"));
        d.Pump();
        Assert.Equal(8, list.HorizontalValue);

        items.RemoveAt(0);
        d.Pump();
        Assert.Equal("b", d.Row(2, 1, 8).TrimEnd());
        Assert.Equal((0, 0), (list.HorizontalValue, list.HorizontalScroller!.Maximum));
    }

    [Fact]
    public void ARowThatGetsNarrowerMovesTheOthersIntoView()
    {
        var items = new[] { new Item("a-very-long-name"), new Item("b") };
        var list = new List { Width = 9, Height = 4, ItemsSource = items, ItemTemplate = new DataTemplate(() => NameLabel()) };
        var d = Start(list);
        list.HorizontalValue = 8;
        d.Pump();

        // A row that is not the widest leaves the position alone.
        items[1].Name = "c";
        items[1].Raise();
        d.Pump();
        Assert.Equal(8, list.HorizontalValue);

        items[0].Name = "a";
        items[0].Raise();
        d.Pump();
        Assert.Equal(["a", "c"], new[] { d.Row(2, 1, 8).TrimEnd(), d.Row(3, 1, 8).TrimEnd() });
        Assert.Equal((0, 0), (list.HorizontalValue, list.HorizontalScroller!.Maximum));
    }

    [Fact]
    public void BoundRootWidthsAreKept()
    {
        var items = new[] { new Item("a", 5), new Item("b", 3) };
        var list = new List
        {
            Width = 14,
            Height = 4,
            ItemsSource = items,
            ItemTemplate = new DataTemplate(() => Bound<int>(new Widget { Height = 1 }, "Width", (w, v) => w.Width = v, i => i.Value)),
        };
        var d = Start(list);
        d.Pump();

        Assert.Equal([5, 3], Host(list).Children.Select(r => r.Children[0].Width));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IdleApplicationsRedrawWhenABoundValueChanges(bool text)
    {
        var items = new[] { new Item("abcd") };
        var list = new List
        {
            Width = 14,
            Height = 4,
            ItemsSource = items,
            ItemTemplate = new DataTemplate(() =>
            {
                if (!text) return Bound<bool>(new CheckBox(), "Checked", (w, v) => ((CheckBox)w).Checked = v, i => i.Done);
                var label = NameLabel();
                label.MaxWidth = 3;
                return label;
            }),
        };
        var d = Start(list);
        for (int i = 0; i < 3; i++) d.Application.ProcessPending();
        int frames = d.Host.PresentCount;
        d.Application.ProcessPending();
        Assert.Equal(frames, d.Host.PresentCount);

        items[0].Name = "wxyzq";
        items[0].Done = true;
        items[0].Raise();
        d.Application.ProcessPending();

        Assert.True(d.Host.PresentCount > frames);
        Assert.Equal(text ? "wxy" : "[" + GraphicsChars.Check + "]", d.Row(2, 1, 3));
    }

    [Fact]
    public void ClosingTheWindowReleasesTheItems()
    {
        var items = Items(3);
        var list = new List { Width = 14, Height = 5, ItemsSource = items, ItemTemplate = new DataTemplate(Columns) };
        var d = Start(list);
        Assert.All(items, i => Assert.True(i.Subscribers > 0));
        var window = list.Window!;

        d.Application.Windows.Remove(window);
        Assert.All(items, i => Assert.Equal(0, i.Subscribers));

        items.RemoveAt(0);
        d.Application.Windows.Add(window);
        d.Pump();
        Assert.Equal("n1", d.Row(2, 1, 2));
    }

    [Fact]
    public void RedrawsSettle()
    {
        var d = Start(new List { Width = 14, Height = 5, ItemsSource = Items(9), ItemTemplate = new DataTemplate(Columns) });
        d.Key(Key.Down);
        d.Pump();
        int frames = d.Host.PresentCount;
        d.Pump();
        d.Pump();
        Assert.InRange(d.Host.PresentCount, frames, frames + 1);
    }

    [Fact]
    public void TemplatesRejectInvalidContent()
    {
        Assert.Throws<InvalidOperationException>(() => new DataTemplate().Build());
        Assert.Throws<InvalidOperationException>(() => new DataTemplate(() => new Window()).Build());
        Assert.Throws<ArgumentException>(() => new DataTemplate { Content = new Label() });
    }

    [Fact]
    public void LabelsRedrawWhenTheirTextChangesAtTheSameWidth()
    {
        var label = new Label { Text = "R&Dx", MaxWidth = 3 };
        var window = new Window { Width = 20, Height = 5 };
        window.Children.Add(label);
        var app = new Application { ConfirmExit = false };
        app.Windows.Add(window);
        var d = new UiDriver(app, 40, 16);
        for (int i = 0; i < 3; i++) app.ProcessPending();
        Assert.Equal("RDx", d.Row(2, 1, 3));

        label.UseMnemonic = false;
        app.ProcessPending();
        Assert.Equal("R&D", d.Row(2, 1, 3));

        label.Text = "abcd";
        app.ProcessPending();
        Assert.Equal("abc", d.Row(2, 1, 3));
    }

    [Fact]
    public void LabelMaxWidthAndMnemonicOptions()
    {
        var label = new Label { Text = "R&D", MaxWidth = 1 };
        Assert.Equal(("RD", 1), (label.Text, label.Width));
        label.UseMnemonic = false;
        label.MaxWidth = 0;
        Assert.Equal(("R&D", 3), (label.Text, label.Width));
        Assert.False(label.Mnemonic.HasShortcut);

        Assert.True(new Label().UseMnemonic);
        Assert.False(((Label)new DataTemplate(() => new Label()).Build()).UseMnemonic);
    }
}
