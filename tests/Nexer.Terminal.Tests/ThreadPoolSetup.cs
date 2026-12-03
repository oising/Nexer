using System.Runtime.CompilerServices;

namespace Nexer.Terminal.Tests;

internal static class ThreadPoolSetup
{
    // Pipe and PTY reads block pool threads on Windows, and many tests keep several in flight. On a loaded CI runner
    // the pool's slow thread injection can then delay session continuations past test timeouts.
    [ModuleInitializer]
    internal static void Initialize()
    {
        ThreadPool.GetMinThreads(out int workers, out int io);
        ThreadPool.SetMinThreads(Math.Max(workers, 64), Math.Max(io, 64));
    }
}
