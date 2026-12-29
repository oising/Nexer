namespace Nexer.Ui.Markup;

/// <summary>
/// The data template being built on this thread, if any. While one is, names of its document are registered in the
/// template instance's own scope and new labels show their text literally.
/// </summary>
internal sealed class TemplateBuild : IDisposable
{
    [ThreadStatic]
    private static TemplateBuild? s_current;

    private readonly TemplateBuild? previous;
    private readonly NameScope? scope;
    private readonly object? root;

    private TemplateBuild(NameScope? scope, object? root)
    {
        this.scope = scope;
        this.root = root;
        previous = s_current;
        s_current = this;
    }

    /// <summary>Whether a template (and not a component with its own XAML inside one) is being built.</summary>
    public static bool IsActive => s_current?.scope is not null;

    /// <summary>The scope of the template instance being built, or null.</summary>
    public static NameScope? CurrentScope => s_current?.scope;

    /// <summary>Starts building a template declared in the document of <paramref name="root"/>; dispose to end.</summary>
    public static TemplateBuild Begin(NameScope scope, object? root) => new(scope, root);

    /// <summary>Starts loading a component's own XAML, which is not part of the template that creates it.</summary>
    public static TemplateBuild? Suspend() => IsActive ? new TemplateBuild(null, null) : null;

    /// <summary>The scope for a name declared in the document of <paramref name="root"/>, or null for the root's own scope.</summary>
    public static NameScope? ScopeFor(object? root) =>
        s_current is { scope: { } scope } current && ReferenceEquals(current.root, root) ? scope : null;

    /// <inheritdoc/>
    public void Dispose() => s_current = previous;
}
