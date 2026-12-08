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

        Log.Info($"start {Environment.OSVersion} {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("AppDomain", e.ExceptionObject as Exception ?? new Exception("?"));
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Error("Task", e.Exception); e.SetObserved(); };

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
