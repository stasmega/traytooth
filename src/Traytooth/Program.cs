using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Traytooth;

public static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        using var mutex = new Mutex(true, @"Local\Traytooth.SingleInstance", out bool isFirst);
        if (!isFirst)
        {
            // Already running: just exit quietly.
            return 0;
        }

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(_p =>
        {
            var ctx = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(ctx);
            _ = new App();
        });
        GC.KeepAlive(mutex);
        return 0;
    }
}
