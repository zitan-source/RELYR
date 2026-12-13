using System.Runtime.InteropServices;

namespace RELYR;

public sealed partial class InputEngine
{
    const int HidSuccess = 0x00110000;
    readonly Dictionary<IntPtr, CompanionButtons> companionButtons = [];

    sealed class CompanionButtons(string model, ushort page, ushort collection, byte[] descriptor, int maximum)
    {
        public readonly Dictionary<byte, HashSet<ushort>> Pressed = [];
        public readonly ushort[] Usages = new ushort[maximum];
        public readonly byte[] Descriptor = descriptor;
        public readonly string Model = model;
        public readonly string Prefix = $"HidButton/{model.Replace(':', '-')}/{page:X4}-{collection:X4}/";
    }

    [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW")]
    static extern uint ReadDeviceInfo(IntPtr handle, uint command, [Out] byte[]? data, ref uint size);
    [DllImport("hid.dll")]
    static extern uint HidP_MaxUsageListLength(int reportType, ushort usagePage, byte[] preparsedData);
    [DllImport("hid.dll")]
    static extern int HidP_GetUsages(int reportType, ushort usagePage, ushort linkCollection,
        [Out] ushort[] usages, ref uint count, byte[] preparsedData, byte[] report, uint length);

    void DiscoverCompanionButtons(IntPtr window)
    {
        var devices = MouseModels.Enumerate();
        var mice = devices.Where(d => d.Type == 0).Select(d => MouseModels.Identify(d.Handle)).OfType<string>().ToHashSet();
        var present = devices.Select(d => d.Handle).ToHashSet();
        foreach (var handle in companionButtons.Keys.Where(h => !present.Contains(h)).ToArray())
            companionButtons.Remove(handle);
        foreach (var device in devices.Where(d => d.Type == 2 && !companionButtons.ContainsKey(d.Handle)))
        {
            string? model = MouseModels.Identify(device.Handle);
            if (model == null || !mice.Contains(model)) continue;
            uint size = 32;
            byte[] info = new byte[size];
            BitConverter.TryWriteBytes(info.AsSpan(), size);
            if (ReadDeviceInfo(device.Handle, 0x2000000b, info, ref size) != info.Length) continue;
            ushort page = BitConverter.ToUInt16(info, 20), collection = BitConverter.ToUInt16(info, 22);
            // Companion collections can describe buttons on the HID Button usage page.
            // Never subscribe to the keyboard, mouse or generic system-control collection.
            if (page < 0xff00 && page != 0x0c) continue;
            size = 0;
            if (ReadDeviceInfo(device.Handle, 0x20000005, null, ref size) != 0 || size is 0 or > 65536) continue;
            var descriptor = new byte[size];
            if (ReadDeviceInfo(device.Handle, 0x20000005, descriptor, ref size) != descriptor.Length) continue;
            uint maximum = HidP_MaxUsageListLength(0, 9, descriptor);
            if (maximum is 0 or > 256) continue;
            RAWINPUTDEVICE[] registrations = [new() { usUsagePage = page, usUsage = collection,
                dwFlags = RidevInputSink | 0x2000, hwndTarget = window }];
            if (RegisterRawInputDevices(registrations, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>()))
                companionButtons[device.Handle] = new(model, page, collection, descriptor, (int)maximum);
        }
    }

    void ProcessCompanionReport(IntPtr device, IntPtr payload, uint bytes)
    {
        if (!companionButtons.TryGetValue(device, out var source) || bytes < 8) return;
        int length = Marshal.ReadInt32(payload), reports = Marshal.ReadInt32(payload, 4);
        if (length <= 0 || reports <= 0 || (long)length * reports > bytes - 8) return;
        var report = new byte[length];
        for (int i = 0; i < reports; i++)
        {
            Marshal.Copy(IntPtr.Add(payload, 8 + i * length), report, 0, length);
            uint count = (uint)source.Usages.Length;
            if (HidP_GetUsages(0, 9, 0, source.Usages, ref count, source.Descriptor, report, (uint)length) != HidSuccess)
                continue;
            var now = source.Usages.Take((int)count).ToHashSet();
            source.Pressed.TryGetValue(report[0], out var previous);
            source.Pressed[report[0]] = now;
            foreach (ushort usage in now)
            {
                if (previous?.Contains(usage) == true) continue;
                lock (stateLock)
                {
                    ActiveMouseModel = source.Model;
                    MouseExecutionModel = source.Model;
                    if ((ShouldInterceptMouseInput ?? ShouldInterceptInput)?.Invoke() == false) continue;
                    string key = source.Prefix + usage;
                    string input = deferredLayer != null && !layerRepeatActive ? deferredLayer + "+" + key : key;
                    Detected?.Invoke(input + " Down");
                    if (!Enabled || HasMapping?.Invoke(input) != true) continue;
                    if (deferredLayer != null && !layerRepeatActive)
                    {
                        layerUsed = true;
                        CancelLayerRepeat();
                    }
                    InputReceived?.Invoke(input);
                }
            }
        }
    }
}
