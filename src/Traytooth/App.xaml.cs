using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Traytooth;

public partial class App : Application
{
    private TrayIcon? _tray;
    private FlyoutWindow? _flyout;
    private BluetoothService? _bt;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) => { Log.Error("XAML", e.Exception); e.Handled = true; }; // a tray app should not die on a stray COM error
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try { Launch(); }
        catch (Exception ex) { Log.Error("OnLaunched", ex); throw; }
    }

    private void Launch()
    {
        var dq = DispatcherQueue.GetForCurrentThread();
        _bt = new BluetoothService(dq);
        _flyout = new FlyoutWindow(_bt);
        _tray = new TrayIcon { IsAutostartEnabled = () => Autostart.IsEnabled };
        _tray.LeftClick += (_, _) => Log.Guard("Toggle", () => _flyout.Toggle());
        _tray.MenuCommand += cmd => Log.Guard("Menu", () => OnMenuCommand(cmd));

        void RefreshTray() => _tray?.SetState(_bt!.IsRadioOn || !_bt.HasRadio, _bt.Summary());
        _bt.RadioChanged += RefreshTray;
        _bt.ListsChanged += RefreshTray;
        _ = _bt.StartAsync();
    }

    private void OnMenuCommand(int cmd)
    {
        switch (cmd)
        {
            case TrayIcon.CmdSettings:
                OpenBluetoothSettings();
                break;
            case TrayIcon.CmdAutostart:
                try { Autostart.Set(!Autostart.IsEnabled); } catch { }
                break;
            case TrayIcon.CmdExit:
                _bt?.StopScan();
                _tray?.Dispose();
                _flyout?.Shutdown();
                Exit();
                break;
        }
    }

    public static void OpenBluetoothSettings()
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true }); } catch { }
    }
}
