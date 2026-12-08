using System.Collections.Concurrent;
using System.Net.Http;
using System.Text.Json.Nodes;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Storage.Streams;

namespace Traytooth;

/// <summary>
/// Listens for Google Fast Pair advertisements (16-bit service data, UUID 0xFE2C).
/// A device in pairing mode advertises its 3-byte Model ID there.
/// </summary>
internal sealed class FastPairScanner
{
    private readonly BluetoothLEAdvertisementWatcher _watcher = new() { ScanningMode = BluetoothLEScanningMode.Active };
    private readonly ConcurrentDictionary<ulong, string> _models = new();
    private readonly ConcurrentDictionary<ulong, string> _names = new();
    private readonly ConcurrentDictionary<ulong, bool> _resolving = new();

    /// <summary>(BLE address, model id as 6 hex chars, device name or null)</summary>
    public event Action<ulong, string, string?>? ModelSeen;

    public FastPairScanner()
    {
        _watcher.Received += OnReceived;
    }

    public void Start()
    {
        try
        {
            if (_watcher.Status is BluetoothLEAdvertisementWatcherStatus.Started) return;
            _watcher.Start();
        }
        catch { /* radio off or no LE support */ }
    }

    public void Stop()
    {
        try { if (_watcher.Status == BluetoothLEAdvertisementWatcherStatus.Started) _watcher.Stop(); } catch { }
    }

    private void OnReceived(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
    {
        try { OnReceivedCore(args); } catch (Exception ex) { Log.Error("FastPair", ex); }
    }

    private void OnReceivedCore(BluetoothLEAdvertisementReceivedEventArgs args)
    {
        ulong addr = args.BluetoothAddress;
        bool hadModel = _models.TryGetValue(addr, out var oldModel);
        bool hadName = _names.ContainsKey(addr);
        string? localName = args.Advertisement.LocalName;
        if (!string.IsNullOrWhiteSpace(localName)) _names[addr] = localName;

        foreach (var section in args.Advertisement.DataSections)
        {
            if (section.DataType != 0x16 || section.Data.Length < 5) continue;
            var bytes = new byte[section.Data.Length];
            using (var reader = DataReader.FromBuffer(section.Data)) reader.ReadBytes(bytes);
            if (bytes[0] != 0x2C || bytes[1] != 0xFE) continue;
            // Discoverable mode: exactly 3 bytes of model id. Non-discoverable payloads
            // (account key filter) start with a flags byte and are longer.
            if (bytes.Length != 5) continue;
            string model = $"{bytes[2]:X2}{bytes[3]:X2}{bytes[4]:X2}";
            _models[addr] = model;
        }

        if (_models.TryGetValue(addr, out var modelId))
        {
            _names.TryGetValue(addr, out var name);
            if (name == null && _resolving.TryAdd(addr, true)) _ = ResolveNameAsync(addr, modelId);
            // Adverts arrive many times per second: report only news.
            bool changed = !hadModel || oldModel != modelId || (!hadName && name != null);
            if (changed) ModelSeen?.Invoke(addr, modelId, name);
        }
    }

    private async Task ResolveNameAsync(ulong addr, string modelId)
    {
        try
        {
            using var dev = await BluetoothLEDevice.FromBluetoothAddressAsync(addr);
            if (dev != null && !string.IsNullOrWhiteSpace(dev.Name))
            {
                _names[addr] = dev.Name;
                ModelSeen?.Invoke(addr, modelId, dev.Name);
            }
        }
        catch { }
    }
}

/// <summary>
/// Turns a Fast Pair model id into a picture. Sources, in order:
///  1. cached PNG in %LOCALAPPDATA%\Traytooth\images\{model}.png
///  2. user mapping %LOCALAPPDATA%\Traytooth\fastpair-models.json  ({"ABCDEF": {"image": "C:\\x.png or https://..."}})
///  3. Google Nearby Devices API, only if the user put their own "fastPairApiKey" into settings.json.
/// </summary>
internal sealed class FastPairCatalog
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly ConcurrentDictionary<string, Task<string?>> _pending = new();

    public static string DataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Traytooth");

    private static string ImagesDir => Path.Combine(DataDir, "images");
    private static string ModelsFile => Path.Combine(DataDir, "fastpair-models.json");

    public Task<string?> GetImagePathAsync(string modelId) =>
        _pending.GetOrAdd(modelId.ToUpperInvariant(), id => Task.Run(() => LoadAsync(id)));

    private static async Task<string?> LoadAsync(string modelId)
    {
        try
        {
            Directory.CreateDirectory(ImagesDir);
            string cached = Path.Combine(ImagesDir, modelId + ".png");
            if (File.Exists(cached)) return cached;

            // 2. user mapping
            if (File.Exists(ModelsFile))
            {
                var root = JsonNode.Parse(await File.ReadAllTextAsync(ModelsFile));
                string? src = root?[modelId]?["image"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(src))
                {
                    if (File.Exists(src)) return src;
                    if (Uri.TryCreate(src, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps)
                    {
                        await File.WriteAllBytesAsync(cached, await Http.GetByteArrayAsync(u));
                        return cached;
                    }
                }
            }

            // 3. Google Nearby Devices API (user-provided key only)
            string? key = Settings.Current.FastPairApiKey;
            if (string.IsNullOrWhiteSpace(key)) return null;
            uint decimalId = Convert.ToUInt32(modelId, 16);
            string url = $"https://nearbydevices-pa.googleapis.com/v1/device/{decimalId}?key={Uri.EscapeDataString(key)}&mode=MODE_RELEASE";
            var json = JsonNode.Parse(await Http.GetStringAsync(url));
            if (json == null) return null;

            string? b64 = json["image"]?.GetValue<string>();
            if (!string.IsNullOrEmpty(b64))
            {
                await File.WriteAllBytesAsync(cached, Convert.FromBase64String(b64));
                return cached;
            }
            string? imageUrl = json["device"]?["imageUrl"]?.GetValue<string>();
            if (!string.IsNullOrEmpty(imageUrl))
            {
                await File.WriteAllBytesAsync(cached, await Http.GetByteArrayAsync(imageUrl));
                return cached;
            }
        }
        catch { /* offline, bad key, unknown model: fall back to glyph */ }
        return null;
    }
}
