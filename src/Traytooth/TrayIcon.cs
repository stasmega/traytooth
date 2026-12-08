using System.Runtime.InteropServices;
using Microsoft.Win32;
using static Traytooth.Native;

namespace Traytooth;

/// <summary>
/// Plain Win32 notification-area icon. Owns a hidden top-level window that receives
/// tray callbacks, Explorer restarts (TaskbarCreated) and theme changes.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private const uint WM_TRAY = WM_APP + 1;
    private const uint IconId = 1;

    public const int CmdSettings = 1;
    public const int CmdAutostart = 2;
    public const int CmdExit = 3;

    private readonly WndProc _wndProc; // must stay referenced
    private readonly uint _taskbarCreated;
    private IntPtr _hwnd;
    private IntPtr _hIcon;
    private bool _radioOn = true;
    private string _tooltip = "Bluetooth";
    private bool _added;

    public event Action<int, int>? LeftClick;
    public event Action<int>? MenuCommand;
    public Func<bool>? IsAutostartEnabled;

    public TrayIcon()
    {
        _wndProc = WindowProc;
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        EnableDarkMenus();

        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = GetModuleHandle(null),
            lpszClassName = "Traytooth.TrayWindow",
        };
        RegisterClassEx(ref wc);
        // WS_POPUP, never shown. A real top-level window (not HWND_MESSAGE) so it
        // receives TaskbarCreated and WM_SETTINGCHANGE broadcasts.
        _hwnd = CreateWindowEx(0, wc.lpszClassName, "Traytooth", 0x80000000, 0, 0, 0, 0,
            IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);

        Add();
    }

    public void SetState(bool radioOn, string tooltip)
    {
        _radioOn = radioOn;
        _tooltip = tooltip.Length > 127 ? tooltip[..127] : tooltip;
        Update();
    }

    private NOTIFYICONDATA MakeData()
    {
        ReloadIcon();
        return new NOTIFYICONDATA
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _hwnd,
            uID = IconId,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP,
            uCallbackMessage = WM_TRAY,
            hIcon = _hIcon,
            szTip = _tooltip,
            szInfo = string.Empty,
            szInfoTitle = string.Empty,
        };
    }

    private void Add()
    {
        var data = MakeData();
        _added = Shell_NotifyIcon(NIM_ADD, ref data);
        data.uVersion = NOTIFYICON_VERSION_4;
        Shell_NotifyIcon(NIM_SETVERSION, ref data);
    }

    private void Update()
    {
        if (!_added) { Add(); return; }
        var data = MakeData();
        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    private void ReloadIcon()
    {
        bool lightTaskbar = IsLightTaskbar();
        string name = (lightTaskbar ? "tray-light" : "tray-dark") + (_radioOn ? "" : "-off") + ".ico";
        string path = Path.Combine(AppContext.BaseDirectory, "Assets", name);
        uint dpi = GetDpiForSystem();
        int size = GetSystemMetricsForDpi(SM_CXSMICON, dpi);
        IntPtr icon = LoadImage(IntPtr.Zero, path, IMAGE_ICON, size, size, LR_LOADFROMFILE);
        if (icon == IntPtr.Zero) return;
        if (_hIcon != IntPtr.Zero) DestroyIcon(_hIcon);
        _hIcon = icon;
    }

    private static bool IsLightTaskbar()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("SystemUsesLightTheme") is int v && v == 1;
        }
        catch { return false; }
    }

    private IntPtr WindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try { return WindowProcCore(hWnd, msg, wParam, lParam); }
        catch (Exception ex) { Log.Error("WndProc", ex); return IntPtr.Zero; }
    }

    private IntPtr WindowProcCore(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_TRAY)
        {
            int ev = LoWord(lParam);
            switch (ev)
            {
                case NIN_SELECT:
                case NIN_KEYSELECT:
                    LeftClick?.Invoke(LoWord(wParam), HiWord(wParam));
                    break;
                case WM_CONTEXTMENU:
                    ShowMenu(LoWord(wParam), HiWord(wParam));
                    break;
            }
            return IntPtr.Zero;
        }
        if (msg == _taskbarCreated && _taskbarCreated != 0)
        {
            _added = false;
            Add();
            return IntPtr.Zero;
        }
        if (msg == WM_SETTINGCHANGE)
        {
            string? area = lParam != IntPtr.Zero ? Marshal.PtrToStringUni(lParam) : null;
            if (area == "ImmersiveColorSet") Update();
        }
        if (msg == WM_DPICHANGED) Update();
        return DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private void ShowMenu(int x, int y)
    {
        IntPtr menu = CreatePopupMenu();
        AppendMenu(menu, MF_STRING, (UIntPtr)CmdSettings, "Параметры Bluetooth…");
        bool auto = IsAutostartEnabled?.Invoke() ?? false;
        AppendMenu(menu, MF_STRING | (auto ? MF_CHECKED : 0), (UIntPtr)CmdAutostart, "Запускать вместе с Windows");
        AppendMenu(menu, MF_SEPARATOR, UIntPtr.Zero, null);
        AppendMenu(menu, MF_STRING, (UIntPtr)CmdExit, "Выход");

        SetForegroundWindow(_hwnd);
        int cmd = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_BOTTOMALIGN | TPM_RIGHTALIGN, x, y, _hwnd, IntPtr.Zero);
        PostMessage(_hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);
        DestroyMenu(menu);
        if (cmd != 0) MenuCommand?.Invoke(cmd);
    }

    public void Dispose()
    {
        if (_added)
        {
            var data = new NOTIFYICONDATA { cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(), hWnd = _hwnd, uID = IconId, szTip = "", szInfo = "", szInfoTitle = "" };
            Shell_NotifyIcon(NIM_DELETE, ref data);
            _added = false;
        }
        if (_hIcon != IntPtr.Zero) { DestroyIcon(_hIcon); _hIcon = IntPtr.Zero; }
        if (_hwnd != IntPtr.Zero) { DestroyWindow(_hwnd); _hwnd = IntPtr.Zero; }
    }
}
