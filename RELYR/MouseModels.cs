using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace RELYR;

internal static class MouseModels
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Device { public IntPtr Handle; public uint Type; }

    [DllImport("user32.dll")]
    static extern uint GetRawInputDeviceList([Out] Device[]? devices, ref uint count, uint stride);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern uint GetRawInputDeviceInfo(IntPtr device, uint command, StringBuilder? name, ref uint length);

    internal static string? Identify(IntPtr device)
    {
        uint length = 0;
        const uint deviceName = 0x20000007;
        if (device == IntPtr.Zero || GetRawInputDeviceInfo(device, deviceName, null, ref length) != 0 || length is 0 or > 32768)
            return null;
        var path = new StringBuilder((int)length);
        if (GetRawInputDeviceInfo(device, deviceName, path, ref length) == uint.MaxValue)
            return null;
        string value = path.ToString().ToUpperInvariant();
        return ModelKey(value);
    }

    internal static string ModelKey(string value)
    {
        var match = Regex.Match(value, @"VID(?:_|&(?:01|02)?)([0-9A-F]{4})[&_]PID[_&]([0-9A-F]{4})");
        return match.Success ? match.Groups[1].Value + ":" + match.Groups[2].Value
            : "HID-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..12];
    }

    internal static Device[] Enumerate()
    {
        uint count = 0, stride = (uint)Marshal.SizeOf<Device>();
        if (GetRawInputDeviceList(null, ref count, stride) != 0 || count == 0)
            return [];
        var devices = new Device[count];
        uint copied = GetRawInputDeviceList(devices, ref count, stride);
        if (copied == uint.MaxValue) return [];
        return devices.Take((int)copied).ToArray();
    }
    internal static IEnumerable<string> Connected()
    {
        return Enumerate().Where(d => d.Type == 0).Select(d => Identify(d.Handle))
            .OfType<string>().Distinct().Order().ToArray();
    }

    internal static bool MouseLayer(string? key) => key is "MouseRight" or "MouseBack" or "MouseForward";

    internal static bool MouseInput(string? input)
    {
        if (input == null) return false;
        return InputAssignmentPolicy.BaseInput(input).StartsWith("HidButton/", StringComparison.Ordinal) || MouseLayer(InputAssignmentPolicy.Layer(input)) ||
            InputAssignmentPolicy.BaseInput(input) is "MouseRight" or "MouseMiddle" or "MouseBack" or "MouseForward"
                or "MouseLeft" or "WheelUp" or "WheelDown" or "TiltLeft" or "TiltRight";
    }
}
