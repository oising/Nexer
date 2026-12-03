using Nexer.Input;
using Nexer.Ui;

namespace Nexer.Terminal;

/// <summary>
/// A resizable window hosting a single <see cref="Terminal"/>. While the child runs, every key (including Tab,
/// Alt+letter, F-keys and Ctrl+W) goes to the child; press <see cref="EscapeKey"/> (default Shift+F10) to open the
/// application menu instead. The title follows the application's OSC title.
/// </summary>
public class TerminalWindow : Window
{
    private string baseTitle;
    private bool ownsSession;
    // The session last shown, kept so an owned one can be disposed on close: closing detaches the terminal (which
    // clears its Session) before OnClosed runs.
    private TerminalSession? shownSession;
    private Application? exitingApplication;

    public TerminalWindow() : this(null, "Terminal")
    {
    }

    /// <param name="session">Session to display; the window disposes it when closed.</param>
    /// <param name="title">Base window title; the application's title is appended.</param>
    public TerminalWindow(TerminalSession? session, string title = "Terminal")
    {
        baseTitle = title;
        Title = title;
        Width = 82;
        Height = 26;
        Centered = true;
        Terminal.Width = Width - 2;
        Terminal.Height = Height - 2;
        Children.Add(Terminal);
        Terminal.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Terminal.Title) or nameof(Terminal.IsRunning) or nameof(Terminal.ExitCode)) UpdateTitle();
            // Explicit assignments only: detaching from the tree clears the session without raising this.
            if (e.PropertyName == nameof(Terminal.Session)) shownSession = Terminal.Session;
        };
        if (session is not null)
        {
            Terminal.Session = session;
            ownsSession = true;
        }
    }

    public Terminal Terminal { get; } = new() { X = 0, Y = 0 };

    /// <summary>Key that leaves the terminal and opens the menu bar while the child is running.</summary>
    public KeyEvent EscapeKey { get; set; } = new(Key.F10, default, KeyModifiers.Shift);

    /// <summary>Dispose the session when the window closes (true for sessions passed to the constructor).</summary>
    public bool OwnsSession
    {
        get => ownsSession;
        set => ownsSession = value;
    }

    public bool CloseOnExit
    {
        get => Terminal.CloseOnExit;
        set => Terminal.CloseOnExit = value;
    }

    /// <summary>The title shown before the application-provided title.</summary>
    public string BaseTitle
    {
        get => baseTitle;
        set
        {
            baseTitle = value ?? string.Empty;
            UpdateTitle();
        }
    }

    private bool Capturing => Terminal.IsRunning && Terminal.IsActive && !IsInMovement;

    private bool IsEscape(KeyEvent key) =>
        key.Key == EscapeKey.Key && key.Modifiers == EscapeKey.Modifiers &&
        (key.Key != Key.Character || key.Char == EscapeKey.Char);

    protected override bool IsShortcutKey(KeyEvent key) => Capturing && !IsEscape(key);

    protected override void OnKeypress(KeyEvent key)
    {
        if (IsEscape(key))
        {
            Application?.ExecuteCommand(Command.Menu);
            return;
        }

        if (Capturing)
        {
            Terminal.ProcessKey(key);
            return;
        }

        base.OnKeypress(key);
    }

    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();
        Terminal.Width = Math.Max(1, Width - 2);
        Terminal.Height = Math.Max(1, Height - 2);
    }

    protected override void OnActivated()
    {
        base.OnActivated();
        Terminal.NotifyFocus(true);
    }

    protected override void OnDeactivated()
    {
        base.OnDeactivated();
        Terminal.NotifyFocus(false);
    }

    protected override void OnClosed()
    {
        ReleaseSession();
        base.OnClosed();
    }

    protected override void OnAttachedToTree()
    {
        base.OnAttachedToTree();
        exitingApplication = Application;
        if (exitingApplication is not null) exitingApplication.Exiting += OnApplicationExiting;
    }

    protected override void OnDetachedFromTree()
    {
        if (exitingApplication is not null) exitingApplication.Exiting -= OnApplicationExiting;
        exitingApplication = null;
        base.OnDetachedFromTree();
    }

    // Shutdown does not close windows, so an owned session would otherwise keep its child running.
    private void OnApplicationExiting(object? sender, EventArgs e) => ReleaseSession();

    private void ReleaseSession()
    {
        var session = shownSession;
        shownSession = null;
        Terminal.Session = null;
        if (ownsSession) session?.Dispose();
    }

    private void UpdateTitle()
    {
        string text = baseTitle;
        if (!string.IsNullOrEmpty(Terminal.Title)) text = string.IsNullOrEmpty(text) ? Terminal.Title : $"{text} - {Terminal.Title}";
        if (!Terminal.IsRunning && Terminal.ExitCode is { } code) text += $" [exited {code}]";
        Title = text;
    }
}
