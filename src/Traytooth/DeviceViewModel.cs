using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Traytooth;

public enum DeviceKind { Generic, Headphones, Headset, Speaker, Keyboard, Mouse, Gamepad, Phone, Computer, Watch, Pen, Printer }

public sealed class DeviceViewModel : INotifyPropertyChanged
{
    internal static Action<DeviceViewModel>? Toggler;

    private bool _isConnected, _isBusy, _isPaired;
    private string _name = "";
    private string? _busyText, _message;
    private DeviceKind _kind;
    private BitmapImage? _image;

    public DeviceViewModel(string id) { Id = id; }

    public string Id { get; }
    public ulong Address { get; set; }
    public bool IsLowEnergy { get; set; }
    public Guid? ContainerId { get; set; }
    public string? FastPairModelId { get; set; }

    /// <summary>Set while pairing waits for the user to confirm a PIN with a second click.</summary>
    internal TaskCompletionSource<bool>? PendingConfirm { get; set; }

    public string Name { get => _name; set => Set(ref _name, value); }
    public bool IsPaired { get => _isPaired; set => Set(ref _isPaired, value); }
    public bool IsConnected { get => _isConnected; set => Set(ref _isConnected, value); }
    public bool IsBusy { get => _isBusy; set => Set(ref _isBusy, value); }
    public DeviceKind Kind { get => _kind; set => Set(ref _kind, value); }
    public BitmapImage? Image { get => _image; set => Set(ref _image, value); }

    /// <summary>Text shown instead of the status while an operation runs.</summary>
    public string? BusyText { get => _busyText; set => Set(ref _busyText, value); }

    /// <summary>Temporary message (error / hint) that replaces the status for a few seconds.</summary>
    public string? Message { get => _message; set => Set(ref _message, value); }

    public bool HasImage => _image != null;
    public bool ShowGlyph => _image == null;

    public string StatusText =>
        _message ?? (_isBusy ? _busyText ?? "…" :
        !_isPaired ? "Нажмите, чтобы подключить" :
        _isConnected ? "Подключено" : "Не подключено");

    public string Glyph => _kind switch
    {
        DeviceKind.Headphones => "",
        DeviceKind.Headset => "",
        DeviceKind.Speaker => "",
        DeviceKind.Keyboard => "",
        DeviceKind.Mouse => "",
        DeviceKind.Gamepad => "",
        DeviceKind.Phone => "",
        DeviceKind.Computer => "",
        DeviceKind.Watch => "",
        DeviceKind.Pen => "",
        DeviceKind.Printer => "",
        _ => "",
    };

    public Brush IconBackground => (Brush)Application.Current.Resources[
        _isConnected && _image == null ? "AccentFillColorDefaultBrush" : "SubtleFillColorSecondaryBrush"];

    public Brush IconForeground => (Brush)Application.Current.Resources[
        _isConnected ? "TextOnAccentFillColorPrimaryBrush" : "TextFillColorPrimaryBrush"];

    public Brush StatusForeground => (Brush)Application.Current.Resources[
        _isConnected && _message == null && !_isBusy ? "AccentTextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush"];

    public string ActionHint => !_isPaired ? "Сопрячь и подключить" : _isConnected ? "Отключить" : "Подключить";

    /// <summary>Bound to the row's Click via x:Bind.</summary>
    public void RequestToggle() => Toggler?.Invoke(this);

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        // Empty name refreshes every x:Bind on this item (derived props included).
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    public static DeviceKind KindFromClassOfDevice(uint cod)
    {
        uint major = (cod >> 8) & 0x1F;
        uint minor = (cod >> 2) & 0x3F;
        switch (major)
        {
            case 1: return DeviceKind.Computer;
            case 2: return DeviceKind.Phone;
            case 4:
                return minor switch
                {
                    1 or 2 or 4 => DeviceKind.Headset,
                    5 or 7 or 8 or 10 => DeviceKind.Speaker,
                    _ => DeviceKind.Headphones,
                };
            case 5:
                {
                    uint kbPtr = (minor >> 4) & 0x3;
                    uint sub = minor & 0xF;
                    if (kbPtr == 2) return DeviceKind.Mouse;
                    if (kbPtr is 1 or 3) return DeviceKind.Keyboard;
                    if (sub is 1 or 2) return DeviceKind.Gamepad;
                    if (sub is 5) return DeviceKind.Pen;
                    return DeviceKind.Generic;
                }
            case 6: return DeviceKind.Printer;
            case 7: return DeviceKind.Watch;
            default: return DeviceKind.Generic;
        }
    }

    public static DeviceKind KindFromAppearance(ushort appearance)
    {
        int category = appearance >> 6;
        int sub = appearance & 0x3F;
        return category switch
        {
            1 => DeviceKind.Phone,
            2 => DeviceKind.Computer,
            3 => DeviceKind.Watch,
            15 => sub switch
            {
                1 => DeviceKind.Keyboard,
                2 => DeviceKind.Mouse,
                3 or 4 => DeviceKind.Gamepad,
                5 or 7 => DeviceKind.Pen,
                _ => DeviceKind.Generic,
            },
            0x21 => DeviceKind.Speaker,          // Audio sink
            0x25 => sub == 2 ? DeviceKind.Headset : DeviceKind.Headphones, // Wearable audio
            _ => DeviceKind.Generic,
        };
    }

    public static DeviceKind KindFromName(string name)
    {
        string n = name.ToLowerInvariant();
        string[] phones = { "buds", "airpods", "headphone", "earbud", "wh-", "wf-", "jabra", "qc", "beats", "freebuds", "pods", "наушник" };
        if (phones.Any(n.Contains)) return DeviceKind.Headphones;
        if (n.Contains("speaker") || n.Contains("jbl") || n.Contains("колонк") || n.Contains("soundbar")) return DeviceKind.Speaker;
        if (n.Contains("keyboard") || n.Contains("клавиат")) return DeviceKind.Keyboard;
        if (n.Contains("mouse") || n.Contains("мыш") || n.Contains("mx ")) return DeviceKind.Mouse;
        if (n.Contains("controller") || n.Contains("gamepad") || n.Contains("dualsense") || n.Contains("xbox")) return DeviceKind.Gamepad;
        if (n.Contains("watch")) return DeviceKind.Watch;
        if (n.Contains("phone") || n.Contains("galaxy") || n.Contains("pixel")) return DeviceKind.Phone;
        return DeviceKind.Generic;
    }
}
