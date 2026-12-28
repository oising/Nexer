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
    // Every session shown while the window owned its sessions, including ones since replaced or cleared, so none is
    // left running when the window closes. (Closing also detaches the terminal, clearing Session, before OnClosed.)
    private readonly List<TerminalSession> ownedSessions = [];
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
            if (e.PropertyName == nameof(Terminal.Session) && ownsSession) TrackOwned(Terminal.Session);
        };
        if (session is not null)
        {
            Terminal.Session = session;
            ownsSession = true;
            TrackOwned(session);
        }
    }

    public Terminal Terminal { get; } = new() { X = 0, Y = 0 };

    /// <summary>Key that leaves the terminal and opens the menu bar while the child is running.</summary>
    public KeyEvent EscapeKey
    {
        get => Terminal.EscapeKey;
        set => Terminal.EscapeKey = value;
    }

    /// <summary>
    /// Dispose sessions when the window closes (true for sessions passed to the constructor). While set, every session
    /// shown is owned, including ones later replaced or cleared; clearing it releases ownership without disposing.
    /// </summary>
    public bool OwnsSession
    {
        get => ownsSession;
        set
        {
            ownsSession = value;
            if (value) TrackOwned(Terminal.Session);
            else ownedSessions.Clear();
        }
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

    protected override void OnKeypress(KeyEvent key)
    {
        // The escape key opens the menu even when the terminal is not the focused child.
        if (Terminal.IsEscapeKey(key))
        {
            Application?.ExecuteCommand(Command.Menu);
            return;
        }

        base.OnKeypress(key);
    }

    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();
        // In one step: a size in between could push out text that fits the final one.
        Terminal.SetDimensions(Terminal.X, Terminal.Y, Math.Max(1, Width - 2), Math.Max(1, Height - 2));
    }

    protected override void OnActivated()
    {
        base.OnActivated();
        Terminal.NotifyFocus(Application?.HostFocused ?? true);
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

    private void TrackOwned(TerminalSession? session)
    {
        if (session is not null && !ownedSessions.Contains(session)) ownedSessions.Add(session);
    }

    private void ReleaseSession()
    {
        Terminal.Session = null;
        var owned = ownedSessions.ToArray();
        ownedSessions.Clear();
        foreach (var session in owned) session.Dispose();
    }

    private void UpdateTitle()
    {
        string text = baseTitle;
        if (!string.IsNullOrEmpty(Terminal.Title)) text = string.IsNullOrEmpty(text) ? Terminal.Title : $"{text} - {Terminal.Title}";
        if (!Terminal.IsRunning && Terminal.ExitCode is { } code) text += $" [exited {code}]";
        Title = text;
    }
}
