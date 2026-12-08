using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;

namespace Traytooth;

/// <summary>Tracks Bluetooth devices and the radio, and performs connect / disconnect / pair.</summary>
public sealed partial class BluetoothService
{
    private const string ClassicProtocol = "{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}";
    private const string LeProtocol = "{bb7bb05e-5972-42b5-94fc-76eaa7084d49}";

    private const string PAddress = "System.Devices.Aep.DeviceAddress";
    private const string PConnected = "System.Devices.Aep.IsConnected";
    private const string PPaired = "System.Devices.Aep.IsPaired";
    private const string PContainer = "System.Devices.Aep.ContainerId";
    private const string PCod = "System.Devices.Aep.Bluetooth.Cod";
    private const string PAppearance = "System.Devices.Aep.Bluetooth.Le.Appearance";
    private const string PConnectable = "System.Devices.Aep.Bluetooth.Le.IsConnectable";
    private const string PProtocol = "System.Devices.Aep.ProtocolId";

    private static readonly string[] Props = { PAddress, PConnected, PPaired, PContainer, PCod, PAppearance, PConnectable, PProtocol };

    private readonly DispatcherQueue _dq;
    private readonly Dictionary<string, (DeviceInformation Info, DeviceViewModel Vm)> _devices = new();
    private readonly Dictionary<string, IDisposable> _leHolds = new();
    private readonly Dictionary<ulong, string> _fastPairByAddress = new();
    private readonly FastPairScanner _fastPair = new();
    private readonly FastPairCatalog _catalog = new();
    private DeviceWatcher? _pairedWatcher, _nearbyWatcher;
    private Radio? _radio;

    public ObservableCollection<DeviceViewModel> Paired { get; } = new();
    public ObservableCollection<DeviceViewModel> Nearby { get; } = new();

    public bool HasRadio => _radio != null;
    public bool IsRadioOn => _radio?.State == RadioState.On;
    public bool IsScanning { get; private set; }

    public event Action? RadioChanged;
    public event Action? ListsChanged;

    public BluetoothService(DispatcherQueue dq)
    {
        _dq = dq;
        DeviceViewModel.Toggler = vm => Log.Guard("RequestToggle", () => _ = ToggleAsync(vm));
        _fastPair.ModelSeen += (addr, model, name) => Post("FastPairSeen", () => OnFastPairSeen(addr, model, name));
    }

    public async Task StartAsync()
    {
        try
        {
            await Radio.RequestAccessAsync();
            var radios = await Radio.GetRadiosAsync();
            _radio = radios.FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
            if (_radio != null) _radio.StateChanged += (_, _) => Post("Radio", () => RadioChanged?.Invoke());
        }
        catch { _radio = null; }
        RadioChanged?.Invoke();

        string aqs = $"(System.Devices.Aep.ProtocolId:=\"{ClassicProtocol}\" OR System.Devices.Aep.ProtocolId:=\"{LeProtocol}\")" +
                     " AND System.Devices.Aep.IsPaired:=System.StructuredQueryType.Boolean#True";
        _pairedWatcher = CreateWatcher(aqs, paired: true);
        _pairedWatcher.Start();
    }

    public async Task SetRadioAsync(bool on)
    {
        if (_radio == null) return;
        try { await _radio.SetStateAsync(on ? RadioState.On : RadioState.Off); } catch { }
        RadioChanged?.Invoke();
    }

    /// <summary>Discovery of unpaired devices runs only while the flyout is open.</summary>
    public void StartScan()
    {
        if (IsScanning || !IsRadioOn) return;
        IsScanning = true;
        string aqs = $"(System.Devices.Aep.ProtocolId:=\"{ClassicProtocol}\" OR System.Devices.Aep.ProtocolId:=\"{LeProtocol}\")" +
                     " AND System.Devices.Aep.IsPaired:=System.StructuredQueryType.Boolean#False";
        _nearbyWatcher = CreateWatcher(aqs, paired: false);
        _nearbyWatcher.EnumerationCompleted += (_, _) => Post("EnumDone", () => { IsScanning = false; ScheduleRebuild(); });
        _nearbyWatcher.Start();
        _fastPair.Start();
        ListsChanged?.Invoke();
    }

    public void StopScan()
    {
        _fastPair.Stop();
        if (_nearbyWatcher != null)
        {
            try
            {
                if (_nearbyWatcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted)
                    _nearbyWatcher.Stop();
            }
            catch { }
            _nearbyWatcher = null;
        }
        IsScanning = false;
        foreach (var id in _devices.Where(kv => !kv.Value.Vm.IsPaired && !kv.Value.Vm.IsBusy).Select(kv => kv.Key).ToList())
            _devices.Remove(id);
        Rebuild();
    }

    private DeviceWatcher CreateWatcher(string aqs, bool paired)
    {
        var w = DeviceInformation.CreateWatcher(aqs, Props, DeviceInformationKind.AssociationEndpoint);
        w.Added += (_, info) => Post("Added", () => OnAdded(info));
        w.Updated += (_, upd) => Post("Updated", () => OnUpdated(upd));
        w.Removed += (_, upd) => Post("Removed", () => OnRemoved(upd, paired));
        return w;
    }

    private void OnAdded(DeviceInformation info)
    {
        if (_devices.TryGetValue(info.Id, out var existing))
        {
            // Reported again (e.g. it just got paired): keep the view model, take the fresh info.
            _devices[info.Id] = (info, existing.Vm);
            Apply(info, existing.Vm);
        }
        else
        {
            var vm = new DeviceViewModel(info.Id);
            _devices[info.Id] = (info, vm);
            Apply(info, vm);
        }
        ScheduleRebuild();
    }

    private void OnUpdated(DeviceInformationUpdate upd)
    {
        if (!_devices.TryGetValue(upd.Id, out var entry)) return;
        entry.Info.Update(upd);
        Apply(entry.Info, entry.Vm);
        ScheduleRebuild();
    }

    private void OnRemoved(DeviceInformationUpdate upd, bool fromPairedWatcher)
    {
        // A device that just got paired disappears from the "nearby" watcher: keep it.
        if (_devices.TryGetValue(upd.Id, out var entry) && !entry.Vm.IsBusy && entry.Vm.IsPaired == fromPairedWatcher)
        {
            _devices.Remove(upd.Id);
            ScheduleRebuild();
        }
    }

    private void Apply(DeviceInformation info, DeviceViewModel vm)
    {
        var p = info.Properties;
        vm.Name = string.IsNullOrWhiteSpace(info.Name) ? "Без имени" : info.Name;
        vm.IsLowEnergy = Get<Guid?>(p, PProtocol) is Guid proto && proto == Guid.Parse(LeProtocol);
        vm.IsPaired = Get<bool?>(p, PPaired) ?? info.Pairing.IsPaired;
        vm.IsConnected = Get<bool?>(p, PConnected) ?? false;
        vm.ContainerId = Get<Guid?>(p, PContainer);
        if (Get<string>(p, PAddress) is string a) vm.Address = ParseAddress(a);

        var kind = DeviceKind.Generic;
        if (!vm.IsLowEnergy && Get<uint?>(p, PCod) is uint cod) kind = DeviceViewModel.KindFromClassOfDevice(cod);
        if (vm.IsLowEnergy && Get<ushort?>(p, PAppearance) is ushort app) kind = DeviceViewModel.KindFromAppearance(app);
        if (kind == DeviceKind.Generic) kind = DeviceViewModel.KindFromName(vm.Name);
        vm.Kind = kind;

        if (vm.FastPairModelId == null)
        {
            if (_fastPairByAddress.TryGetValue(vm.Address, out var m) || Settings.Current.NameToModel.TryGetValue(vm.Name, out m))
                AttachModel(vm, m);
        }
    }

    private static T? Get<T>(IReadOnlyDictionary<string, object> props, string key)
    {
        if (props.TryGetValue(key, out var v) && v is T t) return t;
        return default;
    }

    private static ulong ParseAddress(string s)
    {
        string hex = s.Replace(":", "").Replace("-", "");
        return ulong.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var v) ? v : 0;
    }

    [GeneratedRegex(@"^(Bluetooth\s+)?([0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}$")]
    private static partial Regex AddressLikeName();

    private bool _rebuildPending;

    private void Post(string where, Action action) => _dq.TryEnqueue(() => Log.Guard(where, action));

    /// <summary>Watchers fire lots of updates (signal strength etc.): coalesce them into one rebuild per 200 ms.</summary>
    private void ScheduleRebuild()
    {
        if (_rebuildPending) return;
        _rebuildPending = true;
        var t = _dq.CreateTimer();
        t.Interval = TimeSpan.FromMilliseconds(200);
        t.IsRepeating = false;
        t.Tick += (timer, _) =>
        {
            timer.Stop();
            _rebuildPending = false;
            Log.Guard("Rebuild", Rebuild);
        };
        t.Start();
    }

    /// <summary>Recomputes the two visible lists from the device table.</summary>
    private void Rebuild()
    {
        var all = _devices.Values.Select(v => (v.Info, v.Vm)).ToList();

        // Dual-mode devices show up twice (Classic + LE) with the same container: keep one.
        var paired = all.Where(x => x.Vm.IsPaired)
            .GroupBy(x => x.Vm.ContainerId ?? Guid.NewGuid())
            .Select(g => g.OrderBy(x => x.Vm.IsLowEnergy).ThenByDescending(x => x.Vm.IsConnected).First().Vm)
            .OrderByDescending(v => v.IsConnected).ThenBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var pairedContainers = paired.Where(v => v.ContainerId != null).Select(v => v.ContainerId!.Value).ToHashSet();
        var pairedNames = paired.Select(v => v.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var nearby = all.Where(x => !x.Vm.IsPaired)
            .Where(x => !string.IsNullOrWhiteSpace(x.Info.Name) && !AddressLikeName().IsMatch(x.Info.Name))
            .Where(x => !x.Vm.IsLowEnergy || (Get<bool?>(x.Info.Properties, PConnectable) ?? false) || x.Vm.FastPairModelId != null)
            .Where(x => x.Vm.ContainerId is not Guid c || !pairedContainers.Contains(c))
            .Where(x => !pairedNames.Contains(x.Vm.Name))
            .GroupBy(x => x.Vm.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderBy(x => x.Vm.IsLowEnergy).First().Vm)
            .OrderByDescending(v => v.FastPairModelId != null).ThenBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        Sync(Paired, paired);
        Sync(Nearby, nearby);
        ListsChanged?.Invoke();
    }

    private static void Sync(ObservableCollection<DeviceViewModel> target, List<DeviceViewModel> desired)
    {
        for (int i = target.Count - 1; i >= 0; i--)
            if (!desired.Contains(target[i])) target.RemoveAt(i);
        for (int i = 0; i < desired.Count; i++)
        {
            int cur = target.IndexOf(desired[i]);
            if (cur == i) continue;
            if (cur >= 0) target.Move(cur, i);
            else target.Insert(i, desired[i]);
        }
    }

    // ---------------- Fast Pair ----------------

    private void OnFastPairSeen(ulong address, string modelId, string? name)
    {
        _fastPairByAddress[address] = modelId;
        foreach (var (_, vm) in _devices.Values)
        {
            if (vm.FastPairModelId != null) continue;
            if (vm.Address == address || (name != null && string.Equals(vm.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                AttachModel(vm, modelId);
                if (!Settings.Current.NameToModel.ContainsKey(vm.Name))
                {
                    Settings.Current.NameToModel[vm.Name] = modelId;
                    Settings.Current.Save();
                }
            }
        }
        ScheduleRebuild();
    }

    private void AttachModel(DeviceViewModel vm, string modelId)
    {
        vm.FastPairModelId = modelId;
        _ = LoadImageAsync(vm, modelId);
    }

    private async Task LoadImageAsync(DeviceViewModel vm, string modelId)
    {
        string? path = await _catalog.GetImagePathAsync(modelId);
        if (path == null) return;
        _dq.TryEnqueue(() =>
        {
            try { vm.Image = new BitmapImage(new Uri(path)); } catch { }
        });
    }

    // ---------------- Actions ----------------

    private async Task ToggleAsync(DeviceViewModel vm)
    {
        if (vm.PendingConfirm is TaskCompletionSource<bool> confirm)
        {
            confirm.TrySetResult(true);
            return;
        }
        if (vm.IsBusy) return;
        vm.Message = null;
        vm.IsBusy = true;
        try
        {
            if (!vm.IsPaired) await PairAsync(vm);
            else if (vm.IsConnected) await DisconnectAsync(vm);
            else await ConnectAsync(vm);
        }
        catch (Exception ex)
        {
            Log.Error("Toggle " + vm.Name, ex);
            ShowMessage(vm, "Ошибка: " + ex.Message);
        }
        finally
        {
            vm.IsBusy = false;
            vm.BusyText = null;
            Rebuild();
        }
    }

    private async Task ConnectAsync(DeviceViewModel vm)
    {
        vm.BusyText = "Подключение…";
        string name = vm.Name;
        Guid? container = vm.ContainerId;

        int hits = await Task.Run(() => BtAudio.Send(container, name, connect: true));
        if (hits > 0)
        {
            await WaitForAsync(() => vm.IsConnected, TimeSpan.FromSeconds(12));
            if (!vm.IsConnected) ShowMessage(vm, "Не удалось подключить. Устройство включено и рядом?");
            return;
        }

        if (vm.IsLowEnergy)
        {
            var dev = await BluetoothLEDevice.FromIdAsync(vm.Id);
            if (dev != null)
            {
                await dev.GetGattServicesAsync(BluetoothCacheMode.Uncached);
                _leHolds[vm.Id] = dev; // keeping the object alive keeps the link up
            }
        }
        else
        {
            using var dev = await BluetoothDevice.FromIdAsync(vm.Id);
            if (dev != null) await dev.GetRfcommServicesAsync(BluetoothCacheMode.Uncached);
        }

        await WaitForAsync(() => vm.IsConnected, TimeSpan.FromSeconds(8));
        if (!vm.IsConnected) ShowMessage(vm, "Windows не дала подключить. Включите устройство, обычно оно подключается само.");
    }

    private async Task DisconnectAsync(DeviceViewModel vm)
    {
        vm.BusyText = "Отключение…";
        string name = vm.Name;
        Guid? container = vm.ContainerId;

        int hits = await Task.Run(() => BtAudio.Send(container, name, connect: false));
        if (hits > 0)
        {
            await WaitForAsync(() => !vm.IsConnected, TimeSpan.FromSeconds(8));
            return;
        }

        if (_leHolds.Remove(vm.Id, out var hold))
        {
            hold.Dispose();
            await WaitForAsync(() => !vm.IsConnected, TimeSpan.FromSeconds(5));
            if (!vm.IsConnected) return;
        }

        ShowMessage(vm, "Windows не позволяет отключать такие устройства программно");
    }

    private async Task PairAsync(DeviceViewModel vm)
    {
        vm.BusyText = "Сопряжение…";
        var info = await DeviceInformation.CreateFromIdAsync(vm.Id);
        var custom = info.Pairing.Custom;

        void OnRequested(DeviceInformationCustomPairing sender, DevicePairingRequestedEventArgs args)
        {
            switch (args.PairingKind)
            {
                case DevicePairingKinds.ConfirmOnly:
                    args.Accept();
                    break;
                case DevicePairingKinds.DisplayPin:
                    _dq.TryEnqueue(() => vm.BusyText = $"Введите на устройстве код {args.Pin}");
                    args.Accept();
                    break;
                case DevicePairingKinds.ConfirmPinMatch:
                    {
                        var deferral = args.GetDeferral();
                        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        _dq.TryEnqueue(() =>
                        {
                            vm.PendingConfirm = tcs;
                            vm.BusyText = $"Код {args.Pin}. Совпадает? Нажмите ещё раз";
                        });
                        _ = Task.Run(async () =>
                        {
                            var done = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(30)));
                            if (done == tcs.Task && tcs.Task.Result) args.Accept();
                            _dq.TryEnqueue(() => vm.PendingConfirm = null);
                            deferral.Complete();
                        });
                        break;
                    }
            }
        }

        custom.PairingRequested += OnRequested;
        try
        {
            var result = await custom.PairAsync(
                DevicePairingKinds.ConfirmOnly | DevicePairingKinds.DisplayPin | DevicePairingKinds.ConfirmPinMatch,
                DevicePairingProtectionLevel.Default);

            switch (result.Status)
            {
                case DevicePairingResultStatus.Paired:
                case DevicePairingResultStatus.AlreadyPaired:
                    vm.IsPaired = true;
                    // Audio devices usually auto-connect after pairing; give them a moment.
                    vm.BusyText = "Подключение…";
                    await WaitForAsync(() => vm.IsConnected, TimeSpan.FromSeconds(8));
                    break;
                case DevicePairingResultStatus.PairingCanceled:
                    ShowMessage(vm, "Сопряжение отменено");
                    break;
                case DevicePairingResultStatus.AuthenticationNotAllowed:
                case DevicePairingResultStatus.RequiredHandlerNotRegistered:
                    ShowMessage(vm, "Нужен PIN, открываю параметры Windows");
                    App.OpenBluetoothSettings();
                    break;
                default:
                    ShowMessage(vm, "Не удалось: " + DescribePairing(result.Status));
                    break;
            }
        }
        finally
        {
            custom.PairingRequested -= OnRequested;
            vm.PendingConfirm = null;
        }
    }

    private static string DescribePairing(DevicePairingResultStatus s) => s switch
    {
        DevicePairingResultStatus.NotReadyToPair => "устройство не в режиме сопряжения",
        DevicePairingResultStatus.ConnectionRejected => "устройство отклонило подключение",
        DevicePairingResultStatus.TooManyConnections => "слишком много подключений",
        DevicePairingResultStatus.Failed => "ошибка Windows",
        _ => s.ToString(),
    };

    private void ShowMessage(DeviceViewModel vm, string text)
    {
        vm.Message = text;
        var timer = _dq.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(5);
        timer.IsRepeating = false;
        timer.Tick += (t, _) => { if (vm.Message == text) vm.Message = null; t.Stop(); };
        timer.Start();
    }

    private static async Task WaitForAsync(Func<bool> condition, TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (!condition() && DateTime.UtcNow < until)
            await Task.Delay(250);
    }

    public string Summary()
    {
        if (_radio == null) return "Bluetooth: адаптер не найден";
        if (!IsRadioOn) return "Bluetooth выключен";
        var connected = Paired.Where(d => d.IsConnected).Select(d => d.Name).ToList();
        return connected.Count == 0 ? "Bluetooth: нет подключений" : "Bluetooth: " + string.Join(", ", connected);
    }
}
