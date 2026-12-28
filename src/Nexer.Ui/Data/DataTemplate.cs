using Nexer.Ui.Markup;

namespace Nexer.Ui.Data;

/// <summary>
/// Describes the widgets that show one item of an item control (e.g. <see cref="Controls.List.ItemTemplate"/>). In XAML
/// the content is a single widget whose <c>{Binding}</c>s are resolved against the item:
/// <c>&lt;DataTemplate x:DataType="local:Person"&gt;&lt;Label Text="{Binding Name}" /&gt;&lt;/DataTemplate&gt;</c>.
/// <c>x:DataType</c> may be omitted when the control's <c>ItemsSource</c> is bound to an <c>IEnumerable&lt;T&gt;</c>.
/// </summary>
/// <remarks>
/// A control builds the content once per visible row and reuses it for other items by changing its
/// <see cref="Widget.DataContext"/>, so everything that differs between items must come from bindings. Rows only display
/// data: the control handles all keyboard and mouse input.
/// </remarks>
public sealed class DataTemplate
{
    private readonly Func<Widget>? factory;
    private readonly NameScope? declaringScope = TemplateBuild.CurrentScope;
    private object? content;

    /// <summary>Creates an empty template; set <see cref="Content"/> (done by compiled XAML).</summary>
    public DataTemplate()
    {
    }

    /// <summary>Creates a template in code. <paramref name="factory"/> must return a new widget on every call.</summary>
    public DataTemplate(Func<Widget> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        this.factory = factory;
    }

    /// <summary>
    /// The content (one widget in XAML), stored as the <c>Func&lt;IServiceProvider?, object&gt;</c> factory that creates it.
    /// </summary>
    [Content]
    [DeferredContent]
    public object? Content
    {
        get => content;
        set
        {
            if (value is not (null or Func<IServiceProvider?, object>))
            {
                throw new ArgumentException("The content must be a Func<IServiceProvider?, object> factory; in code, pass a Func<Widget> to the constructor.", nameof(value));
            }

            content = value;
        }
    }

    /// <summary>Creates a new instance of the content, with its own <see cref="NameScope"/> for the names in it.</summary>
    public Widget Build()
    {
        var deferred = content as Func<IServiceProvider?, object>;
        if (deferred is null && factory is null) throw new InvalidOperationException("The data template has no content.");
        var scope = new NameScope();
        object built;
        var document = deferred is null ? null : DeferredContent.GetRoot(deferred);
        scope.Declaring = declaringScope ?? (document is null ? null : NameScope.GetOrCreateNameScope(document));
        using (TemplateBuild.Begin(scope, document))
        {
            built = deferred is null ? factory!() : deferred(null);
        }

        if (built is not Widget widget || widget is Window)
        {
            throw new InvalidOperationException($"The content of a data template must be a widget that is not a window, not '{built?.GetType().ToString() ?? "null"}'.");
        }

        if (scope.Names.Any())
        {
            if (NameScope.GetNameScope(widget) is { } own) own.Outer = scope;
            else NameScope.SetNameScope(widget, scope);
        }

        return widget;
    }
}
