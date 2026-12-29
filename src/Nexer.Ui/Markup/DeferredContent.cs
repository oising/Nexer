using System.ComponentModel;

namespace Nexer.Ui.Markup;

/// <summary>
/// Support for <see cref="DeferredContentAttribute"/> properties: compiled XAML passes every factory through
/// <see cref="Capture"/>, so content built long after the document was loaded still sees the document's root object
/// (event handlers) and the enclosing resources (<c>{StaticResource}</c>).
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class DeferredContent
{
    /// <summary>
    /// Called by compiled XAML; not intended for direct use. Returns a factory that runs <paramref name="builder"/> with
    /// the services of <paramref name="context"/> as they are now. Services passed to the factory take precedence.
    /// </summary>
    public static Func<IServiceProvider?, object> Capture(Func<IServiceProvider?, object> builder, IServiceProvider? context)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return new CapturedContent(builder, context).Build;
    }

    /// <summary>The document root <paramref name="factory"/> was declared in, or null when it was not captured.</summary>
    internal static object? GetRoot(Func<IServiceProvider?, object> factory) => (factory.Target as CapturedContent)?.RootObject;

    private sealed class CapturedContent : IServiceProvider, IRootObjectProvider, IParentStackProvider
    {
        private readonly Func<IServiceProvider?, object> builder;
        private readonly IServiceProvider? context;
        private readonly object[] parents;

        public CapturedContent(Func<IServiceProvider?, object> builder, IServiceProvider? context)
        {
            this.builder = builder;
            this.context = context;
            RootObject = (context?.GetService(typeof(IRootObjectProvider)) as IRootObjectProvider)?.RootObject;

            // The parent stack is unwound as the document finishes loading, so it has to be copied.
            parents = [.. (context?.GetService(typeof(IParentStackProvider)) as IParentStackProvider)?.Parents ?? []];
        }

        public object? RootObject { get; }

        public IEnumerable<object> Parents => parents;

        public object Build(IServiceProvider? services) => builder(services is null ? this : new Overlay(services, this));

        public object? GetService(Type serviceType) =>
            serviceType == typeof(IRootObjectProvider) || serviceType == typeof(IParentStackProvider)
                ? this
                : context?.GetService(serviceType);
    }

    private sealed class Overlay(IServiceProvider services, IServiceProvider fallback) : IServiceProvider
    {
        public object? GetService(Type serviceType) => services.GetService(serviceType) ?? fallback.GetService(serviceType);
    }
}
