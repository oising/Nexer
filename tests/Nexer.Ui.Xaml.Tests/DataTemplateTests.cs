using System.Globalization;
using Nexer.Ui.Controls;
using Nexer.Ui.Data;
using Nexer.Ui.Markup;
using Nexer.Ui.Testing;
using Nexer.Ui.Xaml.Tests.Views;
using Nexer.Xaml;

namespace Nexer.Ui.Xaml.Tests;

/// <summary>Upper-cases strings (a resource used inside a template).</summary>
public sealed class UpperConverter : IValueConverter
{
    /// <inheritdoc/>
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value?.ToString()?.ToUpper(culture);

    /// <inheritdoc/>
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => BindingOperations.DoNothing;
}

/// <summary>The same document through the Cecil build step and the SRE loader.</summary>
public class DataTemplateTests
{
    private static TemplateWindow Create(bool compiled)
    {
        if (compiled) return new TemplateWindow();
        var window = new TemplateWindow(false);
        XamlLoader.Load(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Views", "TemplateWindow.xaml")), window);
        return window;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TemplatesResolveResourcesNamesAndHandlers(bool compiled)
    {
        var window = Create(compiled);
        var vm = new E2EViewModel { Name = "Vm" };
        vm.People.Add(new E2EPerson { Name = "Ann" });
        vm.People.Add(new E2EPerson { Name = "Bob" });
        window.DataContext = vm;
        var app = new Application { ConfirmExit = false };
        app.Windows.Add(window);
        var d = new UiDriver(app);

        // Converter from the window's resources, MaxWidth, ElementName in the row and in the window, ancestor data context.
        Assert.Equal("ANN   ANN   cap   Vm", d.Row(3, 1, 28).TrimEnd());
        Assert.Equal("BOB   BOB   cap   Vm", d.Row(4, 1, 28).TrimEnd());
        Assert.Equal(" ANN", d.Row(8, 1, 28).TrimEnd());
        Assert.Equal("  one", d.Row(13, 1, 28).TrimEnd());

        vm.People[0].Name = "Anabel";
        d.Pump();
        Assert.Equal("ANAB  ANABEL", d.Row(3, 1, 12));

        // Names of a template belong to each instance, not to the window.
        Assert.Null(NameScope.FindName(window, "RowName"));
        var row = NameScope.FindName<List>(window, "Shared")!.ItemTemplate!.Build();
        Assert.Same(row.Children[0], NameScope.FindName(row, "RowName"));

        Assert.IsType<Button>(row.Children[4]).Dispatch();
        Assert.Equal(1, window.Clicks);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AComponentAsTheRootKeepsItsNamesBesideThoseOfTheTemplate(bool compiled)
    {
        var window = Create(compiled);
        Assert.True(window.TryGetResource("PartRow", out var template));

        var part = Assert.IsType<CompiledPart>(((DataTemplate)template!).Build());

        Assert.Same(part.Caption, NameScope.FindName(part, "Caption"));
        Assert.Same(part, NameScope.FindName(part, "Part"));
        Assert.Same(part.Children[^1], NameScope.FindName(part, "Extra"));
        window.Children.Add(part);
        new Application().Windows.Add(window);
        Assert.Equal("Go", part.Echo.Text);
        Assert.Equal("cap", Assert.IsType<Label>(part.Children[^2]).Text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NestedTemplatesSeeTheNamesOfTheTemplateAroundThem(bool compiled)
    {
        var window = Create(compiled);
        Assert.True(window.TryGetResource("NestedRow", out var template));
        var part = ((DataTemplate)template!).Build();
        part.DataContext = new E2EPerson { Name = "Ann" };
        window.Children.Add(part);
        new Application().Windows.Add(window);

        var inner = Assert.IsType<List>(part.Children[^1]).ItemTemplate!.Build();
        part.Children.Add(inner);

        Assert.Equal("Ann", Assert.IsType<Label>(inner).Text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TemplatesUsedInAnotherWindowKeepTheNamesOfTheirDocument(bool compiled)
    {
        var declaring = Create(compiled);
        Assert.True(declaring.TryGetResource("PersonRow", out var template));
        var caption = new Label { Text = "other" };
        var window = new Window { Width = 60, Height = 20 };
        window.Children.Add(caption);
        NameScope.GetOrCreateNameScope(window).Register("Caption", caption);
        window.Children.Add(new List { Y = 1, Width = 29, Height = 4, ItemsSource = new[] { new E2EPerson { Name = "Ann" } }, ItemTemplate = (DataTemplate)template! });
        var app = new Application { ConfirmExit = false };
        app.Windows.Add(window);
        var d = new UiDriver(app);

        Assert.Equal("ANN   ANN   cap", d.Row(3, 1, 16).TrimEnd());
    }

    [Fact]
    public void ComponentsInTemplatesKeepTheirOwnNamesAndMnemonics()
    {
        var template = new DataTemplate(() =>
        {
            var root = new Widget();
            var component = new CompiledPart();
            root.Children.Add(component);
            return root;
        });

        var part = Assert.IsType<CompiledPart>(template.Build().Children[0]);

        Assert.Equal("Go", part.Caption.Text);
        Assert.True(part.Caption.Mnemonic.HasShortcut);
    }
}
