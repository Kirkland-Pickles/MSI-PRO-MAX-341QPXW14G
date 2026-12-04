using System.ComponentModel;
using System.Runtime.InteropServices;

namespace MonitorControl;

internal static partial class DesktopSettings
{
    public static void RunGKeyWindowsAction(string action)
    {
        switch (action)
        {
            case "Toggle Windows HDR": ToggleHdr(); return;
            case "Mute Windows microphone": ToggleMicrophone(); return;
            case "Lock Windows":
                if (!LockWorkStation()) throw new Win32Exception();
                return;
            case "Open Windows display settings": Open("ms-settings:display"); return;
            case "Open Windows sound settings": Open("ms-settings:sound"); return;
        }

        byte key = action switch
        {
            "Mute Windows audio" => 0xAD,
            "Lower Windows volume" => 0xAE,
            "Raise Windows volume" => 0xAF,
            "Next track" => 0xB0,
            "Previous track" => 0xB1,
            "Play / pause media" => 0xB3,
            _ => throw new InvalidOperationException("The assigned Windows action is unavailable.")
        };
        keybd_event(key, 0, 0, UIntPtr.Zero);
        keybd_event(key, 0, 2, UIntPtr.Zero);
    }

    private static void ToggleMicrophone()
    {
        var clsid = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
        var enumerator = (AudioEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(clsid, throwOnError: true)!)!;
        try
        {
            enumerator.GetDefaultAudioEndpoint(1, 2, out var device);
            try
            {
                var iid = typeof(AudioEndpointVolume).GUID;
                device.Activate(ref iid, 23, IntPtr.Zero, out var endpoint);
                try
                {
                    endpoint.GetMute(out var muted);
                    endpoint.SetMute(!muted, IntPtr.Zero);
                }
                finally { Marshal.ReleaseComObject(endpoint); }
            }
            finally { Marshal.ReleaseComObject(device); }
        }
        finally { Marshal.ReleaseComObject(enumerator); }
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface AudioEnumerator
    {
        void EnumAudioEndpoints();
        void GetDefaultAudioEndpoint(int direction, int role, out AudioDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface AudioDevice
    {
        void Activate(ref Guid iid, uint context, IntPtr parameters, out AudioEndpointVolume endpoint);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface AudioEndpointVolume
    {
        void RegisterControlChangeNotify();
        void UnregisterControlChangeNotify();
        void GetChannelCount();
        void SetMasterVolumeLevel();
        void SetMasterVolumeLevelScalar();
        void GetMasterVolumeLevel();
        void GetMasterVolumeLevelScalar();
        void SetChannelVolumeLevel();
        void SetChannelVolumeLevelScalar();
        void GetChannelVolumeLevel();
        void GetChannelVolumeLevelScalar();
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, IntPtr context);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    private static void ToggleHdr()
    {
        var target = FindMsiDisplayTarget();
        var color = new ColorInfo { Header = new(15, (uint)Marshal.SizeOf<ColorInfo>(), target.Adapter, target.Id) };
        var state = new ColorState { Header = new(16, (uint)Marshal.SizeOf<ColorState>(), target.Adapter, target.Id) };
        int result = GetColorInfo(ref color);
        bool supportsHdr = (color.Flags & 16) != 0;
        bool hdrEnabled = (color.Flags & 32) != 0;
        if (result is 50 or 87)
        {
            color.Header = new(9, (uint)Marshal.SizeOf<ColorInfo>() - sizeof(uint), target.Adapter, target.Id);
            state.Header.Type = 10;
            result = GetColorInfo(ref color);
            supportsHdr = (color.Flags & 1) != 0 && (color.Flags & 12) == 0;
            hdrEnabled = (color.Flags & 2) != 0;
        }
        if (result != 0) throw new Win32Exception(result);
        if (!supportsHdr)
            throw new InvalidOperationException("Windows does not offer HDR for the monitor’s current connection.");
        state.Enabled = hdrEnabled ? 0u : 1u;
        result = DisplayConfigSetDeviceInfo(ref state);
        if (result != 0) throw new Win32Exception(result);
    }

    private static PathTarget FindMsiDisplayTarget()
    {
        const uint activePaths = 2;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            int result = GetDisplayConfigBufferSizes(activePaths, out uint pathCount, out uint modeCount);
            if (result != 0) throw new Win32Exception(result);
            var paths = new DisplayPath[pathCount];
            var modes = new DisplayMode[modeCount];
            result = QueryDisplayConfig(activePaths, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
            if (result == 122) continue;
            if (result != 0) throw new Win32Exception(result);
            var matching = new List<PathTarget>();
            foreach (var path in paths.Take((int)pathCount))
            {
                var target = path.Target;
                var name = new TargetName { Header = new(2, (uint)Marshal.SizeOf<TargetName>(), target.Adapter, target.Id) };
                if (GetTargetName(ref name) == 0 && (name.DevicePath?.Contains("#CND30FB#", StringComparison.OrdinalIgnoreCase) == true ||
                    name.FriendlyName is "PM341QPXW14G" or "PRO MAX 341QPXW14G"))
                    matching.Add(target);
            }
            if (matching.Count == 1) return matching[0];
            throw new InvalidOperationException("Windows HDR requires one active MSI PRO MAX 341QPXW14G display.");
        }
        throw new InvalidOperationException("Windows was changing the display configuration. Try again.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private record struct DisplayHeader(uint Type, uint Size, AdapterId Adapter, uint Id);

    [StructLayout(LayoutKind.Sequential)]
    private record struct AdapterId(uint Low, int High);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TargetName
    {
        public DisplayHeader Header;
        public uint Flags, OutputTechnology;
        public ushort Manufacturer, Product;
        public uint Connector;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string FriendlyName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DevicePath;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ColorInfo
    {
        public DisplayHeader Header;
        public uint Flags, Encoding, Depth, ActiveMode;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ColorState
    {
        public DisplayHeader Header;
        public uint Enabled;
    }

    [StructLayout(LayoutKind.Explicit, Size = 48)]
    private struct PathTarget
    {
        [FieldOffset(0)] public AdapterId Adapter;
        [FieldOffset(8)] public uint Id;
    }

    [StructLayout(LayoutKind.Explicit, Size = 72)]
    private struct DisplayPath
    {
        [FieldOffset(20)] public PathTarget Target;
    }

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct DisplayMode { }

    [DllImport("user32", SetLastError = true)] private static extern bool LockWorkStation();
    [DllImport("user32")] private static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32")] private static extern int QueryDisplayConfig(uint flags, ref uint pathCount, [Out] DisplayPath[] paths,
        ref uint modeCount, [Out] DisplayMode[] modes, IntPtr topology);
    [DllImport("user32", EntryPoint = "DisplayConfigGetDeviceInfo")] private static extern int GetTargetName(ref TargetName target);
    [DllImport("user32", EntryPoint = "DisplayConfigGetDeviceInfo")] private static extern int GetColorInfo(ref ColorInfo color);
    [DllImport("user32")] private static extern int DisplayConfigSetDeviceInfo(ref ColorState color);
}
