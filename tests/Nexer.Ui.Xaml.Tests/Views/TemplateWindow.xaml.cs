using Nexer.Ui.Controls;

namespace Nexer.Ui.Xaml.Tests.Views;

/// <summary>Code-behind for <c>TemplateWindow.xaml</c> (data templates).</summary>
public partial class TemplateWindow : Window
{
    /// <summary>Creates the window from the compiled XAML.</summary>
    public TemplateWindow()
        : this(true)
    {
    }

    /// <summary>Creates the window; the runtime loader populates it when <paramref name="initialize"/> is false.</summary>
    public TemplateWindow(bool initialize)
    {
        if (initialize) InitializeComponent();
    }

    /// <summary>How often a button of a template was dispatched.</summary>
    public int Clicks { get; private set; }

    private void OnGo(object? sender, EventArgs e) => Clicks++;
}
