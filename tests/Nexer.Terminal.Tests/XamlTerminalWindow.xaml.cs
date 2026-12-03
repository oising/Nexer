namespace Nexer.Terminal.Tests;

public partial class XamlTerminalWindow : Nexer.Ui.Window
{
    public XamlTerminalWindow() => InitializeComponent();
}

public class XamlTests
{
    [Fact]
    public void TerminalIsUsableFromXaml()
    {
        var window = new XamlTerminalWindow();
        Assert.Equal("does-not-exist-nexer", window.Term.Command);
        Assert.Equal(["-c", "echo hi"], Terminal.SplitArguments(window.Term.Arguments));
        Assert.Equal(50, window.Term.ScrollbackLines);
    }
}
