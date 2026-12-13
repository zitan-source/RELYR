namespace RELYR;

public sealed partial class InputEngine
{
    readonly Dictionary<(string Input, bool Down), (string? Model, int MessageTime, long ObservedAt)> recentIdentifiedMouseInputs = [];
    readonly HashSet<IntPtr>[] rawMouseButtonDevices = [[], [], [], [], [], []];
    readonly IntPtr[] rawMouseButtonOwner = new IntPtr[6];
    string? singleMouseModel;
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern int GetMessageTime();
    internal string? MouseExecutionModel { get; private set; }

    void ResetRawMouseDevices()
    {
        recentIdentifiedMouseInputs.Clear();
        foreach (var devices in rawMouseButtonDevices)
            devices.Clear();
        Array.Clear(rawMouseButtonOwner);
        singleMouseModel = MouseModels.Connected().Take(2).ToArray() is [var only] ? only : null;
        MouseExecutionModel = null;
    }

    void ObserveRawMouseModel(IntPtr device, string? model, ushort flags, short delta)
    {
        if (device == IntPtr.Zero || model == null)
            return;
        long now = Environment.TickCount64;
        int messageTime = GetMessageTime();
        Add(0x0001, "MouseLeft", true);
        Add(0x0002, "MouseLeft", false);
        Add(0x0004, "MouseRight", true);
        Add(0x0008, "MouseRight", false);
        Add(0x0010, "MouseMiddle", true);
        Add(0x0020, "MouseMiddle", false);
        Add(0x0040, "MouseBack", true);
        Add(0x0080, "MouseBack", false);
        Add(0x0100, "MouseForward", true);
        Add(0x0200, "MouseForward", false);
        Add(0x0400, delta > 0 ? "WheelUp" : "WheelDown", true);
        Add(0x0800, delta > 0 ? "TiltRight" : "TiltLeft", true);

        void Add(ushort flag, string input, bool down)
        {
            if ((flags & flag) == 0)
                return;
            var key = (input, down);
            if (recentIdentifiedMouseInputs.TryGetValue(key, out var previous)
                && previous.MessageTime == messageTime && previous.Model != model)
                recentIdentifiedMouseInputs[key] = (null, messageTime, now);
            else
                recentIdentifiedMouseInputs[key] = (model, messageTime, now);
        }
    }

    string? GetCorrelatedMouseModel(string input, bool down, int messageTime)
    {
        if (recentIdentifiedMouseInputs.Remove((input, down), out var transition)
            && transition.MessageTime == messageTime && Environment.TickCount64 - transition.ObservedAt <= 20)
            return transition.Model;
        // The low-level hook does not carry a device handle. Fall back to the
        // active application rather than guessing from another mouse's movement.
        return singleMouseModel;
    }

    bool TryLeaveOverlappingMouseReleaseForRawInput(int message, int data)
    {
        string? input = message switch
        {
            0x205 => "MouseRight",
            0x208 => "MouseMiddle",
            0x20C => (data >> 16) == 1 ? "MouseBack" : "MouseForward",
            _ => null
        };
        if (input == null || rawMouseButtonDevices[MouseButtonNumber(input)].Count < 2)
            return false;
        return deferredLayer == input || presses.Any(x => x.Value.Handled && PhysicalInputToken(x.Key) == input);
    }

    void ReconcileRemovedMouse(IntPtr device)
    {
        string[] buttons = ["MouseLeft", "MouseRight", "MouseMiddle", "MouseBack", "MouseForward"];
        foreach (string input in buttons)
        {
            if (rawMouseButtonDevices[MouseButtonNumber(input)].Contains(device))
                ReconcileRawMouseButtonUp(input, device);
        }
        recentIdentifiedMouseInputs.Clear();
    }
}
