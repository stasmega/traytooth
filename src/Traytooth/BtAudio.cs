using System.Runtime.InteropServices;

namespace Traytooth;

/// <summary>
/// Connects / disconnects Bluetooth audio devices (headphones, speakers) the same way the
/// Windows Sound settings do: by sending KSPROPERTY_ONESHOT_RECONNECT / DISCONNECT to the
/// Bluetooth audio KS filter behind each audio endpoint of the device.
/// </summary>
internal static class BtAudio
{
    // KSPROPSETID_BtAudio from ksmedia.h
    private static readonly Guid KsPropSetBtAudio = new("7FA06C40-B8F6-4C7E-8556-E8C33A12E54D");
    private const uint KSPROPERTY_ONESHOT_RECONNECT = 0;
    private const uint KSPROPERTY_ONESHOT_DISCONNECT = 1;
    private const uint KSPROPERTY_TYPE_GET = 0x1;

    private const uint DEVICE_STATEMASK_ALL = 0xF;
    private const int CLSCTX_ALL = 0x17;

    private static readonly PROPERTYKEY PKEY_Device_ContainerId = new(new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), 2);
    private static readonly PROPERTYKEY PKEY_DeviceInterface_FriendlyName = new(new Guid("026e516e-b814-414b-83cd-856d6fef4822"), 2);

    /// <summary>Returns how many endpoints of the device accepted the request (0 = not an audio device).</summary>
    public static int Send(Guid? containerId, string name, bool connect)
    {
        int hits = 0;
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        try
        {
            if (enumerator.EnumAudioEndpoints(EDataFlow.All, DEVICE_STATEMASK_ALL, out var collection) != 0) return 0;
            collection.GetCount(out uint count);
            for (uint i = 0; i < count; i++)
            {
                if (collection.Item(i, out var device) != 0) continue;
                try
                {
                    if (!Matches(device, containerId, name)) continue;
                    if (SendToEndpoint(device, connect)) hits++;
                }
                catch { /* endpoint without a BT KS filter */ }
                finally { Marshal.ReleaseComObject(device); }
            }
            Marshal.ReleaseComObject(collection);
        }
        finally { Marshal.ReleaseComObject(enumerator); }
        return hits;
    }

    public static bool HasEndpoints(Guid? containerId, string name)
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        try
        {
            if (enumerator.EnumAudioEndpoints(EDataFlow.All, DEVICE_STATEMASK_ALL, out var collection) != 0) return false;
            collection.GetCount(out uint count);
            for (uint i = 0; i < count; i++)
            {
                if (collection.Item(i, out var device) != 0) continue;
                try { if (Matches(device, containerId, name)) return true; }
                catch { }
                finally { Marshal.ReleaseComObject(device); }
            }
        }
        finally { Marshal.ReleaseComObject(enumerator); }
        return false;
    }

    private static bool Matches(IMMDevice device, Guid? containerId, string name)
    {
        if (device.OpenPropertyStore(0 /* STGM_READ */, out var store) != 0) return false;
        try
        {
            if (containerId is Guid cid && cid != Guid.Empty)
            {
                var c = ReadGuid(store, PKEY_Device_ContainerId);
                if (c == cid) return true;
            }
            var iface = ReadString(store, PKEY_DeviceInterface_FriendlyName);
            return !string.IsNullOrEmpty(iface) && string.Equals(iface, name, StringComparison.OrdinalIgnoreCase);
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    private static bool SendToEndpoint(IMMDevice device, bool connect)
    {
        var iidTopology = typeof(IDeviceTopology).GUID;
        if (device.Activate(ref iidTopology, CLSCTX_ALL, IntPtr.Zero, out object topoObj) != 0) return false;
        var topology = (IDeviceTopology)topoObj;
        IConnector? connector = null, other = null;
        object? ksObj = null;
        try
        {
            if (topology.GetConnector(0, out connector) != 0) return false;
            if (connector.GetConnectedTo(out other) != 0) return false;
            var part = (IPart)other;
            var iidKs = typeof(IKsControl).GUID;
            if (part.Activate(CLSCTX_ALL, ref iidKs, out ksObj) != 0) return false;
            var ks = (IKsControl)ksObj;
            var prop = new KSPROPERTY
            {
                Set = KsPropSetBtAudio,
                Id = connect ? KSPROPERTY_ONESHOT_RECONNECT : KSPROPERTY_ONESHOT_DISCONNECT,
                Flags = KSPROPERTY_TYPE_GET,
            };
            int hr = ks.KsProperty(ref prop, (uint)Marshal.SizeOf<KSPROPERTY>(), IntPtr.Zero, 0, out _);
            return hr >= 0;
        }
        finally
        {
            if (ksObj != null) Marshal.ReleaseComObject(ksObj);
            if (other != null) Marshal.ReleaseComObject(other);
            if (connector != null) Marshal.ReleaseComObject(connector);
            Marshal.ReleaseComObject(topology);
        }
    }

    private static Guid? ReadGuid(IPropertyStore store, PROPERTYKEY key)
    {
        var k = key;
        if (store.GetValue(ref k, out var pv) != 0) return null;
        try
        {
            if (pv.vt == 72 /* VT_CLSID */ && pv.p != IntPtr.Zero) return Marshal.PtrToStructure<Guid>(pv.p);
            return null;
        }
        finally { PropVariantClear(ref pv); }
    }

    private static string? ReadString(IPropertyStore store, PROPERTYKEY key)
    {
        var k = key;
        if (store.GetValue(ref k, out var pv) != 0) return null;
        try
        {
            if (pv.vt == 31 /* VT_LPWSTR */ && pv.p != IntPtr.Zero) return Marshal.PtrToStringUni(pv.p);
            return null;
        }
        finally { PropVariantClear(ref pv); }
    }

    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PROPVARIANT pv);

    private enum EDataFlow { Render = 0, Capture = 1, All = 2 }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
        public PROPERTYKEY(Guid f, uint p) { fmtid = f; pid = p; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPVARIANT
    {
        public ushort vt;
        public ushort r1, r2, r3;
        public IntPtr p;
        public IntPtr p2;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KSPROPERTY
    {
        public Guid Set;
        public uint Id;
        public uint Flags;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(EDataFlow dataFlow, uint stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(EDataFlow dataFlow, int role, out IMMDevice endpoint);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out uint state);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
        [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);
        [PreserveSig] int Commit();
    }

    [ComImport, Guid("2A07407E-6497-4A18-9787-32F79BD0D98F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceTopology
    {
        [PreserveSig] int GetConnectorCount(out uint count);
        [PreserveSig] int GetConnector(uint index, out IConnector connector);
        [PreserveSig] int GetSubunitCount(out uint count);
        [PreserveSig] int GetSubunit(uint index, [MarshalAs(UnmanagedType.IUnknown)] out object subunit);
        [PreserveSig] int GetPartById(uint id, out IPart part);
        [PreserveSig] int GetDeviceId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetSignalPath(IPart from, IPart to, bool rejectMixedPaths, [MarshalAs(UnmanagedType.IUnknown)] out object parts);
    }

    [ComImport, Guid("9c2c4058-23f5-41de-877a-df3af236a09e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IConnector
    {
        [PreserveSig] int GetConnectorType(out int type);
        [PreserveSig] int GetDataFlow(out int flow);
        [PreserveSig] int ConnectTo(IConnector other);
        [PreserveSig] int Disconnect();
        [PreserveSig] int IsConnected(out bool connected);
        [PreserveSig] int GetConnectedTo(out IConnector other);
        [PreserveSig] int GetConnectorIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetDeviceIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("AE2DE0E4-5BCA-4F2D-AA46-5D13F8FDB3A9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPart
    {
        [PreserveSig] int GetName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        [PreserveSig] int GetLocalId(out uint id);
        [PreserveSig] int GetGlobalId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetPartType(out int type);
        [PreserveSig] int GetSubType(out Guid subtype);
        [PreserveSig] int GetControlInterfaceCount(out uint count);
        [PreserveSig] int GetControlInterface(uint index, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        [PreserveSig] int EnumPartsIncoming([MarshalAs(UnmanagedType.IUnknown)] out object parts);
        [PreserveSig] int EnumPartsOutgoing([MarshalAs(UnmanagedType.IUnknown)] out object parts);
        [PreserveSig] int GetTopologyObject(out IDeviceTopology topology);
        [PreserveSig] int Activate(int clsContext, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        [PreserveSig] int RegisterControlChangeCallback(ref Guid iid, IntPtr callback);
        [PreserveSig] int UnregisterControlChangeCallback(IntPtr callback);
    }

    [ComImport, Guid("28F54685-06FD-11D2-B27A-00A0C9223196"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IKsControl
    {
        [PreserveSig] int KsProperty(ref KSPROPERTY property, uint propertyLength, IntPtr data, uint dataLength, out uint bytesReturned);
        [PreserveSig] int KsMethod(IntPtr method, uint methodLength, IntPtr data, uint dataLength, out uint bytesReturned);
        [PreserveSig] int KsEvent(IntPtr evt, uint eventLength, IntPtr data, uint dataLength, out uint bytesReturned);
    }
}
