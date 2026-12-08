using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;
using WinRT.Interop;

namespace Traytooth;

/// <summary>The Control Center–style popup shown above the tray icon.</summary>
public sealed partial class FlyoutWindow : Window
{
    private const double WidthDip = 340;
    private const double MarginDip = 12;

    private readonly BluetoothService _bt;
    private readonly IntPtr _hwnd;
    private bool _visible;
    private bool _syncingToggle;
    private bool _shuttingDown;
    private long _hiddenAt;
    private RectInt32 _lastRect;

    public FlyoutWindow(BluetoothService bt)
    {
        _bt = bt;
        InitializeComponent();
        _hwnd = WindowNative.GetWindowHandle(this);

        PairedList.ItemsSource = bt.Paired;
        NearbyList.ItemsSource = bt.Nearby;

        SystemBackdrop = new DesktopAcrylicBackdrop();

        var aw = AppWindow;
        aw.IsShownInSwitchers = false;
        aw.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico"));
        if (aw.Presenter is OverlappedPresenter p)
        {
            p.IsResizable = false;
            p.IsMaximizable = false;
            p.IsMinimizable = false;
            p.IsAlwaysOnTop = true;
            p.SetBorderAndTitleBar(true, false);
        }
        aw.Closing += (_, e) =>
        {
            if (_shuttingDown) return;
            e.Cancel = true;
            HideFlyout();
        };

        Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated && _visible) HideFlyout();
        };

        bt.RadioChanged += () => Log.Guard("RadioChanged", () => { SyncRadio(); if (_visible) UpdateSize(); });
        bt.ListsChanged += () => Log.Guard("ListsChanged", () => { SyncLists(); if (_visible) UpdateSize(); });
        SyncRadio();
        SyncLists();
    }

    public void Toggle()
    {
        if (_visible) { HideFlyout(); return; }
        // The click that deactivated (and hid) us is the same click that lands here.
        if (Environment.TickCount64 - _hiddenAt < 300) return;
        ShowFlyout();
    }

    private void ShowFlyout()
    {
        _visible = true;
        SyncRadio();
        SyncLists();
        UpdateSize();
        Activate();
        Native.SetForegroundWindow(_hwnd);
        _bt.StartScan();
        // Re-measure once the rows have actually been laid out.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => Log.Guard("UpdateSize", UpdateSize));
    }

    private void HideFlyout()
    {
        _visible = false;
        _hiddenAt = Environment.TickCount64;
        AppWindow.Hide();
        _bt.StopScan();
    }

    public void Shutdown()
    {
        _shuttingDown = true;
        Close();
    }

    private void SyncRadio()
    {
        _syncingToggle = true;
        RadioToggle.IsEnabled = _bt.HasRadio;
        RadioToggle.IsOn = _bt.IsRadioOn;
        _syncingToggle = false;
        RadioStatus.Text = !_bt.HasRadio ? "Адаптер не найден" : _bt.IsRadioOn ? "Включён" : "Выключен";
        Lists.Opacity = _bt.IsRadioOn ? 1.0 : 0.4;
        Lists.IsHitTestVisible = _bt.IsRadioOn;
    }

    private void SyncLists()
    {
        PairedEmpty.Visibility = _bt.Paired.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        bool scanning = _bt.IsScanning;
        ScanRing.IsActive = scanning;
        ScanRing.Visibility = scanning ? Visibility.Visible : Visibility.Collapsed;
        NearbyEmpty.Text = scanning ? "Поиск… Переведите устройство в режим сопряжения" : "Ничего не найдено";
        NearbyEmpty.Visibility = _bt.Nearby.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void RadioToggle_Toggled(object sender, RoutedEventArgs e)
    {
        try { await ToggleRadioAsync(); }
        catch (Exception ex) { Log.Error("RadioToggle", ex); }
    }

    private async Task ToggleRadioAsync()
    {
        if (_syncingToggle) return;
        bool on = RadioToggle.IsOn;
        RadioToggle.IsEnabled = false;
        await _bt.SetRadioAsync(on);
        RadioToggle.IsEnabled = _bt.HasRadio;
        if (on && _visible) _bt.StartScan();
        if (!on) _bt.StopScan();
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        App.OpenBluetoothSettings();
    }

    private void Root_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape) HideFlyout();
    }

    /// <summary>Sizes the window to its content and docks it above the tray (bottom-right).</summary>
    private void UpdateSize()
    {
        Native.GetCursorPos(out var cursor);
        var display = DisplayArea.GetFromPoint(new PointInt32(cursor.X, cursor.Y), DisplayAreaFallback.Primary);
        var wa = display.WorkArea;
        double scale = Native.GetDpiForWindow(_hwnd) / 96.0;
        if (scale <= 0) scale = 1;

        double maxH = wa.Height / scale - 2 * MarginDip;
        Root.Measure(new Windows.Foundation.Size(WidthDip, double.PositiveInfinity));
        double h = Math.Clamp(Root.DesiredSize.Height + 2, 180, Math.Min(maxH, 640));

        int w = (int)Math.Round(WidthDip * scale);
        int hp = (int)Math.Round(h * scale);
        int m = (int)Math.Round(MarginDip * scale);

        // Taskbar on top? Then open downward.
        bool top = cursor.Y < wa.Y + wa.Height / 2;
        int x = wa.X + wa.Width - w - m;
        int y = top ? wa.Y + m : wa.Y + wa.Height - hp - m;
        var rect = new RectInt32(x, y, w, hp);
        if (rect.X == _lastRect.X && rect.Y == _lastRect.Y && rect.Width == _lastRect.Width && rect.Height == _lastRect.Height) return;
        _lastRect = rect;
        AppWindow.MoveAndResize(rect);
    }
}
