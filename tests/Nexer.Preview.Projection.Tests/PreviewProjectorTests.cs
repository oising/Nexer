using Nexer.Ui;
using Nexer.Ui.Controls;
using Nexer.Ui.Layout;
using Nexer.Ui.Menus;
using Nexer.Preview.Projection;
using Nexer.Xaml;
using System.Xml.Linq;

namespace Nexer.Preview.Projection.Tests;

public sealed class PreviewProjectorTests
{
    private const string Ui = "https://nexer.dev/ui";
    private const string Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void ProjectsWindowAndRemovesApplicationCodeBeforeLoader()
    {
        var result = PreviewProjector.Project($$"""
            <Window xmlns="{{Ui}}" xmlns:x="{{Xaml}}" x:Class="Example.MainWindow" Title="Safe" Bounds="0,0,50,16">
              <Window.Layout><AnchorLayout /></Window.Layout>
              <Label x:Name="Caption" Text="Preview" X="1" Y="1" />
              <Button Text="Run" Click="ExecuteUserCode" Command="{Binding DangerousCommand}" AnchorLayout.Anchor="Right, Bottom" />
            </Window>
            """);

        Assert.NotNull(result.Xaml);
        Assert.Contains("x:Name=\"Caption\"", result.Xaml);
        Assert.DoesNotContain("x:Class", result.Xaml);
        Assert.DoesNotContain("Click=", result.Xaml);
        Assert.DoesNotContain("Command=", result.Xaml);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Message.Contains("x:Class", StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Message.Contains("Event handler", StringComparison.Ordinal));
        var projected = XDocument.Parse(result.Xaml);
        AssertOnlyAllowlistedXaml(projected);
        Assert.Equal("Safe", projected.Root!.Attribute("Title")!.Value);
        Assert.Equal("Preview", projected.Root.Elements().First(element => element.Name.LocalName == "Label").Attribute("Text")!.Value);
        var loadedWindow = XamlLoader.Load<Window>(result.Xaml);
        Assert.Equal("Safe", loadedWindow.Title);
        Assert.Equal("Preview", Assert.IsType<Label>(loadedWindow.Children[0]).Text);
        Assert.IsType<Button>(loadedWindow.Children[1]);
    }

    [Fact]
    public void ProjectsSafeApplicationMenuAndRemovesCommandsAndHandlers()
    {
        var result = PreviewProjector.Project($$"""
            <Application xmlns="{{Ui}}" xmlns:x="{{Xaml}}" x:Class="Example.App" ConfirmExit="False">
              <Application.Menus>
                <Menu Title="&amp;File">
                  <MenuItem Text="&amp;Open" Shortcut="Ctrl+O" Click="OpenFile" Command="Exit" />
                </Menu>
              </Application.Menus>
            </Application>
            """);

        Assert.NotNull(result.Xaml);
        Assert.DoesNotContain("Click=", result.Xaml);
        Assert.DoesNotContain("Command=", result.Xaml);
        var projected = XDocument.Parse(result.Xaml);
        AssertOnlyAllowlistedXaml(projected);
        Assert.Equal("False", projected.Root!.Attribute("ConfirmExit")!.Value);
        Assert.Equal("&File", projected.Descendants().First(element => element.Name.LocalName == "Menu").Attribute("Title")!.Value);
        Assert.Equal("&Open", projected.Descendants().First(element => element.Name.LocalName == "MenuItem").Attribute("Text")!.Value);
        var loadedApp = XamlLoader.Load<Application>(result.Xaml);
        Assert.False(loadedApp.ConfirmExit);
        Assert.Equal("File", loadedApp.Menus[0].Title);
        Assert.Equal("Open", Assert.IsType<MenuItem>(loadedApp.Menus[0].Children[0]).Text);
    }

    [Theory]
    [InlineData("{Binding ProjectSpecificMember}")]
    [InlineData("{StaticResource SomeResource}")]
    [InlineData("literal {Binding LooksLikeMarkup}")]
    public void RemovesMarkupLikeAttributeValues(string value)
    {
        var result = PreviewProjector.Project($$"""
            <Window xmlns="{{Ui}}"><Label Text="{{value}}" /></Window>
            """);

        Assert.NotNull(result.Xaml);
        Assert.DoesNotContain(value, result.Xaml);
        Assert.Contains(result.Diagnostics, diagnostic =>
            diagnostic.Message.Contains("markup", StringComparison.OrdinalIgnoreCase) ||
            diagnostic.Message.Contains("StaticResource", StringComparison.Ordinal));
    }

    [Fact]
    public void InlinesSafeScopedResourcesIntoScrollableWindowAndLoadsIt()
    {
        var result = PreviewProjector.Project($$"""
            <ScrollableWindow xmlns="{{Ui}}" xmlns:x="{{Xaml}}" Title="Scrollable" Bounds="0,0,60,20"
                              VerticalValue="7" HasVerticalScroller="True" HorizontalValue="9" HasHorizontalScroller="True">
              <Panel>
                <Panel.Resources>
                  <x:String x:Key="panelText">Panel value</x:String>
                  <x:String x:Key="panelAnchor">Right, Bottom</x:String>
                </Panel.Resources>
                <Label Text="{StaticResource panelText}" X="1" Y="1" AnchorLayout.Anchor="{StaticResource panelAnchor}" />
                <Button Text="{StaticResource windowText}" X="1" Y="3" />
              </Panel>
              <ScrollableWindow.Resources>
                <x:String x:Key="windowText">&amp;Root value</x:String>
              </ScrollableWindow.Resources>
              <ScrollableWindow.Layout><AnchorLayout /></ScrollableWindow.Layout>
              <ScrollableWindow.StatusBar>
                <StatusBar Text="Ready">
                  <StatusKey Key="F1" Text="Help" Click="UnsafeHandler" Command="Exit" />
                </StatusBar>
              </ScrollableWindow.StatusBar>
            </ScrollableWindow>
            """);

        Assert.NotNull(result.Xaml);
        Assert.DoesNotContain("StaticResource", result.Xaml);
        Assert.DoesNotContain("x:Key", result.Xaml);
        AssertOnlyAllowlistedXaml(XDocument.Parse(result.Xaml));
        Assert.Contains("Text=\"Panel value\"", result.Xaml);
        Assert.Contains("Text=\"&amp;Root value\"", result.Xaml);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Message.Contains("Event handler", StringComparison.Ordinal));
        var loaded = XamlLoader.Load<ScrollableWindow>(result.Xaml);
        Assert.Equal("Scrollable", loaded.Title);
        Assert.True(loaded.HasVerticalScroller);
        Assert.True(loaded.HasHorizontalScroller);
        Assert.Equal(7, loaded.VerticalValue);
        Assert.Equal(9, loaded.HorizontalValue);
        var panel = Assert.Single(loaded.Children.OfType<Panel>());
        Assert.Equal("Panel value", Assert.IsType<Label>(panel.Children[0]).Text);
        Assert.Equal(AnchorEdges.Right | AnchorEdges.Bottom, AnchorLayout.GetAnchor(panel.Children[0]));
        Assert.Equal("Root value", Assert.IsType<Button>(panel.Children[1]).Text);
        Assert.Equal("Ready", loaded.StatusBar!.Text);
        Assert.Equal("Help", loaded.StatusBar.Keys[0].Text);
        Assert.Null(loaded.StatusBar.Keys[0].Command);
    }

    [Fact]
    public void ProjectsApplicationDesktopStatusBarAndInlinesApplicationResource()
    {
        var result = PreviewProjector.Project($$"""
            <Application xmlns="{{Ui}}" xmlns:x="{{Xaml}}" x:Class="Example.App">
              <Application.Resources>
                <x:String x:Key="menuTitle">&amp;File</x:String>
              </Application.Resources>
              <Application.Menus>
                <Menu Title="{StaticResource menuTitle}">
                  <MenuItem Text="E&amp;xit" Command="Exit" />
                </Menu>
              </Application.Menus>
              <Application.Desktop>
                <Desktop>
                  <Desktop.StatusBar>
                    <StatusBar Text="Nexer demo">
                      <StatusKey Key="F1" Text="Help" Command="Help" />
                      <StatusKey Key="Alt+X" Text="Exit" Command="Exit" />
                    </StatusBar>
                  </Desktop.StatusBar>
                </Desktop>
              </Application.Desktop>
            </Application>
            """);

        Assert.NotNull(result.Xaml);
        Assert.DoesNotContain("StaticResource", result.Xaml);
        Assert.DoesNotContain("x:Key", result.Xaml);
        Assert.DoesNotContain("Command=", result.Xaml);
        AssertOnlyAllowlistedXaml(XDocument.Parse(result.Xaml));
        var loaded = XamlLoader.Load<Application>(result.Xaml);
        Assert.Equal("File", loaded.Menus[0].Title);
        Assert.IsType<Desktop>(loaded.Desktop);
        Assert.Equal("Nexer demo", loaded.Desktop!.StatusBar!.Text);
        Assert.Equal(["Help", "Exit"], loaded.Desktop.StatusBar.Keys.Select(key => key.Text));
        Assert.Equal("F1", loaded.Desktop.StatusBar.Keys[0].Key.ToString());
        Assert.Equal("Alt+X", loaded.Desktop.StatusBar.Keys[1].Key.ToString());
        Assert.All(loaded.Desktop.StatusBar.Keys, key => Assert.Null(key.Command));
    }

    [Fact]
    public void OmitsUnsafeDuplicateAndMissingResourceReferencesWithWarnings()
    {
        var result = PreviewProjector.Project($$"""
            <Window xmlns="{{Ui}}" xmlns:x="{{Xaml}}" xmlns:evil="urn:untrusted">
              <Window.Resources Source="file:///private/resources.xaml">
                <x:String x:Key="good">Safe value</x:String>
                <x:String x:Key="dynamic">{Binding Member}</x:String>
                <x:String x:Key="nested"><x:Static Member="Command.Exit" /></x:String>
                <x:String x:Key="duplicate">First</x:String>
                <x:String x:Key="duplicate">Second</x:String>
                <evil:FileSource x:Key="external" />
              </Window.Resources>
              <Label Text="{StaticResource good}" />
              <Button Text="{StaticResource dynamic}" />
              <Field Text="{StaticResource missing}" />
              <CheckBox Text="{StaticResource duplicate}" />
              <Text Content="{StaticResource external}" />
            </Window>
            """);

        Assert.NotNull(result.Xaml);
        Assert.DoesNotContain("StaticResource", result.Xaml);
        Assert.DoesNotContain("First", result.Xaml);
        Assert.DoesNotContain("Second", result.Xaml);
        Assert.DoesNotContain("Command.Exit", result.Xaml);
        Assert.DoesNotContain("file:///private", result.Xaml);
        Assert.Contains("Text=\"Safe value\"", result.Xaml);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Message.Contains("Unsafe or unsupported resource", StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Message.Contains("Resource property attribute", StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Message.Contains("Unsafe or ambiguous StaticResource", StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Message.Contains("Missing StaticResource", StringComparison.Ordinal));
        AssertOnlyAllowlistedXaml(XDocument.Parse(result.Xaml));
        var loaded = XamlLoader.Load<Window>(result.Xaml);
        Assert.Equal("Safe value", Assert.IsType<Label>(loaded.Children[0]).Text);
        Assert.NotEqual("Dynamic", Assert.IsType<Button>(loaded.Children[1]).Text);
    }

    [Fact]
    public void ReplacesUnknownControlWithLabeledPlaceholderAndRejectsSpoofedNamespace()
    {
        var result = PreviewProjector.Project($$"""
            <Window xmlns="{{Ui}}" xmlns:evil="urn:attacker">
              <evil:Terminal X="7" Y="3" Width="21" Height="4" Command="start-process" />
            </Window>
            """);

        Assert.NotNull(result.Xaml);
        Assert.Contains("[Preview omitted: Terminal]", result.Xaml);
        Assert.DoesNotContain("evil:", result.Xaml);
        Assert.DoesNotContain("start-process", result.Xaml);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Severity == "warning");
        var placeholder = Assert.IsType<Label>(XamlLoader.Load<Window>(result.Xaml).Children[0]);
        Assert.Equal(7, placeholder.X);
        Assert.Equal(3, placeholder.Y);
        Assert.Equal(21, placeholder.Width);
        Assert.Equal(4, placeholder.Height);

        var spoofedRoot = PreviewProjector.Project("""<Window xmlns="urn:attacker"><Button /></Window>""");
        Assert.Null(spoofedRoot.Xaml);
        Assert.Contains(spoofedRoot.Diagnostics, diagnostic => diagnostic.Severity == "error");
    }

    [Theory]
    [InlineData("<ScrollableWindow xmlns='https://nexer.dev/ui'><Custom X='3' Y='2' /></ScrollableWindow>")]
    [InlineData("<Application xmlns='https://nexer.dev/ui'><Application.Desktop><Desktop><Custom X='3' Y='2' /></Desktop></Application.Desktop></Application>")]
    public void PlacesCustomControlPlaceholderInWindowAndDesktop(string source)
    {
        var result = PreviewProjector.Project(source);
        Assert.NotNull(result.Xaml);
        Assert.Contains("Text=\"[Preview omitted: Custom]\" X=\"3\" Y=\"2\"", result.Xaml);
        Assert.NotNull(XamlLoader.Load(result.Xaml));
    }

    [Fact]
    public void OmitsFileAndProcessControlsAndBoundsNumericLayoutValues()
    {
        var result = PreviewProjector.Project($$"""
            <Window xmlns="{{Ui}}" xmlns:x="{{Xaml}}">
              <Label Text="Safe" X="2147483647" Width="5000" />
              <DirectoryList Path="C:\private" />
              <FileOpenBox Path="C:\private\secret.txt" />
              <Terminal Command="start-process" />
            </Window>
            """);

        Assert.NotNull(result.Xaml);
        Assert.DoesNotContain("2147483647", result.Xaml);
        Assert.DoesNotContain("5000", result.Xaml);
        Assert.DoesNotContain("C:\\private", result.Xaml);
        Assert.DoesNotContain("start-process", result.Xaml);
        Assert.Contains("[Preview omitted: DirectoryList]", result.Xaml);
        Assert.Contains("[Preview omitted: FileOpenBox]", result.Xaml);
        Assert.Contains("[Preview omitted: Terminal]", result.Xaml);
        var window = XamlLoader.Load<Window>(result.Xaml);
        Assert.Equal("Safe", Assert.IsType<Label>(window.Children[0]).Text);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Message.Contains("out-of-range", StringComparison.Ordinal));
    }

    [Fact]
    public void RejectsDynamicDirectivesUnsafeAttributesAndExternalDtd()
    {
        var result = PreviewProjector.Project($$"""
            <Window xmlns="{{Ui}}" xmlns:x="{{Xaml}}" x:DataType="local:ViewModel">
              <Label Text="Hello" Tag="{Binding Tag}" />
              <Field ItemsSource="{Binding Items}" />
            </Window>
            """);

        Assert.NotNull(result.Xaml);
        Assert.DoesNotContain("x:DataType", result.Xaml);
        Assert.DoesNotContain("Tag=", result.Xaml);
        Assert.DoesNotContain("ItemsSource=", result.Xaml);

        var dtd = PreviewProjector.Project("""
            <!DOCTYPE Window [<!ENTITY ext SYSTEM "file:///sensitive-file">]>
            <Window xmlns="https://nexer.dev/ui"><Label Text="&ext;" /></Window>
            """);
        Assert.Null(dtd.Xaml);
        Assert.Contains(dtd.Diagnostics, diagnostic => diagnostic.Severity == "error");
    }

    [Fact]
    public void OmitsDataTemplatesButKeepsTheList()
    {
        var result = PreviewProjector.Project($$"""
            <Window xmlns="{{Ui}}" xmlns:x="{{Xaml}}" x:DataType="local:ViewModel">
              <Window.Resources><DataTemplate x:Key="Row"><Label Text="{Binding A}" /></DataTemplate></Window.Resources>
              <List Width="20" Height="5" ItemsSource="{Binding Items}">
                <List.ItemTemplate><DataTemplate><Label Text="{Binding Name}" /></DataTemplate></List.ItemTemplate>
              </List>
              <List Width="20" Height="5" ItemTemplate="{StaticResource Row}" />
            </Window>
            """);

        Assert.NotNull(result.Xaml);
        Assert.DoesNotContain("Template", result.Xaml);
        var window = XamlLoader.Load<Window>(result.Xaml);
        Assert.Equal(2, window.Children.OfType<List>().Count());
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Message.Contains("ItemTemplate", StringComparison.Ordinal));
    }

    [Fact]
    public void KeepsOnlyUniqueValidatedNames()
    {
        var result = PreviewProjector.Project($$"""
            <Window xmlns="{{Ui}}" xmlns:x="{{Xaml}}">
              <Label x:Name="field;Injected" Text="Invalid" />
              <Label x:Name="Caption" Text="Valid" />
              <Button x:Name="Caption" Text="Duplicate" />
            </Window>
            """);

        Assert.NotNull(result.Xaml);
        var document = XDocument.Parse(result.Xaml);
        var names = document.Descendants().Attributes(XName.Get("Name", Xaml)).Select(attribute => attribute.Value).ToArray();
        Assert.Equal(["Caption"], names);
        Assert.Equal(2, result.Diagnostics.Count(diagnostic => diagnostic.Message.Contains("x:Name", StringComparison.Ordinal)));
    }

    [Fact]
    public void IncompleteXmlReturnsSourceLocatedErrorAndProjectionLinesMapBack()
    {
        var incomplete = PreviewProjector.Project("""
            <Window xmlns="https://nexer.dev/ui">
              <Label Text="unfinished"
            """);
        Assert.Null(incomplete.Xaml);
        Assert.Contains(incomplete.Diagnostics, diagnostic => diagnostic.Severity == "error" && diagnostic.Line >= 2);

        var projected = PreviewProjector.Project("""
            <Window xmlns="https://nexer.dev/ui">
              <Label Text="First" />
              <Button Text="{Binding Name}" />
            </Window>
            """);
        Assert.NotNull(projected.Xaml);
        var labelOutputLine = Array.FindIndex(projected.Xaml.Split('\n'), line => line.Contains("<Label", StringComparison.Ordinal)) + 1;
        Assert.Equal((2, 4), projected.MapSourceLocation(labelOutputLine, 1));
        Assert.Contains(projected.Diagnostics, diagnostic => diagnostic.Message.Contains("markup", StringComparison.OrdinalIgnoreCase)
            && diagnostic.Line == 3);
    }

    [Fact]
    public void EnforcesXmlDepthAndSourceSizeLimitsBeforeProjection()
    {
        var nested = "<Window xmlns=\"https://nexer.dev/ui\">" +
            string.Concat(Enumerable.Repeat("<Panel>", 64)) +
            string.Concat(Enumerable.Repeat("</Panel>", 64)) +
            "</Window>";
        var tooDeep = PreviewProjector.Project(nested);
        Assert.Null(tooDeep.Xaml);
        Assert.Contains(tooDeep.Diagnostics, diagnostic => diagnostic.Severity == "error"
            && diagnostic.Message.Contains("depth limit", StringComparison.Ordinal));

        var oversized = $"<Window xmlns=\"https://nexer.dev/ui\"><Label Text=\"{new string('a', 1_048_577)}\" /></Window>";
        var tooLarge = PreviewProjector.Project(oversized);
        Assert.Null(tooLarge.Xaml);
        Assert.Contains(tooLarge.Diagnostics, diagnostic => diagnostic.Severity == "error"
            && diagnostic.Message.Contains("size limit", StringComparison.Ordinal));

        var attributes = string.Join(" ", Enumerable.Range(0, 257).Select(index => $"P{index}=\"x\""));
        var tooManyAttributes = PreviewProjector.Project(
            $"<Window xmlns=\"https://nexer.dev/ui\" {attributes} />");
        Assert.Null(tooManyAttributes.Xaml);
        Assert.Contains(tooManyAttributes.Diagnostics, diagnostic => diagnostic.Severity == "error"
            && diagnostic.Message.Contains("attribute count", StringComparison.Ordinal));
    }

    private static void AssertOnlyAllowlistedXaml(XDocument document)
    {
        var safeElements = new HashSet<string>(StringComparer.Ordinal)
        {
            "Window", "ScrollableWindow", "Application", "Desktop", "Application.Desktop", "Desktop.Layout",
            "Desktop.StatusBar", "ScrollableWindow.Layout", "ScrollableWindow.StatusBar",
            "Label", "Button", "CheckBox", "RadioGroup", "RadioButton", "Field",
            "PasswordField", "Spinner", "ProgressBar", "Text", "Panel", "SplitPane", "ComboBox", "List",
            "TreeView", "TreeItem", "Menu", "MenuItem", "SubMenu", "MenuSeparator", "StatusBar", "StatusKey",
            "AnchorLayout", "BoxLayout", "StretchLayout", "Window.Layout", "Window.StatusBar", "Application.Menus"
        };
        var safeAttributes = new HashSet<string>(StringComparer.Ordinal)
        {
            "Title", "Bounds", "X", "Y", "Width", "Height", "Centered", "Resizable", "Modal", "CloseBox",
            "ZoomBox", "HideOnClose", "AbsolutePosition", "MinimumWidth", "MinimumHeight", "MaximumWidth",
            "MaximumHeight", "Visible", "Enabled",
            "ConfirmExit", "HideMenuBar", "HideStatusBar", "SmartPlacement", "Text", "Checked", "Selected",
            "RequiresSelection", "Fixed", "InsertMode", "Value", "Minimum", "Maximum", "Content", "Justification",
            "LineSpacing", "BorderStyle", "TitlePosition", "Vertical", "Split", "SelectedIndex",
            "LimitToListValue", "MaxValuesHeight", "IsExpanded", "IsExpandable", "IsSelectable",
            "Checkable", "ShowShadow", "Orientation", "AnchorLayout.Anchor", "Key",
            "HasVerticalScroller", "HasHorizontalScroller", "VerticalValue", "HorizontalValue"
        };
        foreach (var element in document.Root!.DescendantsAndSelf())
        {
            Assert.True(element.Name.NamespaceName is "https://nexer.dev/ui" or "http://schemas.microsoft.com/winfx/2006/xaml");
            Assert.True(safeElements.Contains(element.Name.LocalName)
                || element.Name == XName.Get("String", "http://schemas.microsoft.com/winfx/2006/xaml"));
            foreach (var attribute in element.Attributes().Where(attribute => !attribute.IsNamespaceDeclaration))
            {
                Assert.True(attribute.Name.Namespace == XNamespace.None
                    || attribute.Name == XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml"));
                if (attribute.Name.Namespace == XNamespace.None)
                    Assert.Contains(attribute.Name.LocalName, safeAttributes);
                Assert.DoesNotContain("Click", attribute.Name.LocalName);
                Assert.DoesNotContain("Command", attribute.Name.LocalName);
                Assert.DoesNotContain("{", attribute.Value);
            }
        }
    }
}
