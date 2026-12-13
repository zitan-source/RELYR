using System.Runtime.InteropServices;

namespace RELYR;

public sealed partial class InputEngine
{
    readonly Queue<(KBDLLHOOKSTRUCT Key, bool Up, Task? HookReturn)> keyboardReplay = [];
    bool keyboardReplayRunning, spaceReplayOwnsUp, taskbarSpaceTap;
    long spacePressTick, lastTypingKeyTick;
    IntPtr keyboardReplayForeground;

    internal bool KeyboardReplayIdleForTest()
    {
        lock (stateLock)
            return !keyboardReplayRunning;
    }

    static bool IsTypingKey(int vk) => vk is >= 0x30 and <= 0x5a or >= 0xba and <= 0xe2;

    static bool IsTypingOrEditingKey(int vk)
        => IsTypingKey(vk) || vk is 0x08 or 0x09 or 0x0d or 0x2e or >= 0x21 and <= 0x28;

    bool IsFastTypingRollover()
        => lastTypingKeyTick != 0 && spacePressTick - lastTypingKeyTick <= 250
            && Environment.TickCount64 - spacePressTick <= 45;

    // The hook can re-enter while SendInput runs. Suppress and queue physical
    // transitions until replay catches up, preserving Space before the letter
    // and preserving the letter's original scan code and extended flag.
    void QueueKeyboardReplay(KBDLLHOOKSTRUCT key, bool up)
    {
        keyboardReplay.Enqueue((key, up, CaptureCurrentHookReturnBarrier()));
        if (keyboardReplayRunning)
            return;
        keyboardReplayForeground = VirtualDesktopService.GetForegroundRootWindow();
        keyboardReplayRunning = true;
        _ = Task.Run(DrainKeyboardReplay);
    }

    void DrainKeyboardReplay()
    {
        var replayedDown = new Dictionary<(ushort Vk, uint Extended), INPUT>();
        bool replayCanceled = false;
        while (true)
        {
            (KBDLLHOOKSTRUCT Key, bool Up, Task? HookReturn)[] batch;
            lock (stateLock)
            {
                if (keyboardReplay.Count == 0)
                {
                    keyboardReplayRunning = false;
                    return;
                }
                batch = keyboardReplay.ToArray();
                keyboardReplay.Clear();
            }

            foreach (var entry in batch)
                entry.HookReturn?.GetAwaiter().GetResult();

            try
            {
                if (replayCanceled)
                    continue;
                if (SendKeyboardReplay(batch, keyboardReplayForeground, replayedDown))
                    continue;
                replayCanceled = true;
                _ = Task.Run(() => Detected?.Invoke("キー入力を復元できませんでした"));
            }
            catch (Exception)
            {
                replayCanceled = true;
                _ = Task.Run(() => Detected?.Invoke("キー入力を復元できませんでした"));
            }
        }
    }

    static bool SendKeyboardReplay((KBDLLHOOKSTRUCT Key, bool Up, Task? HookReturn)[] batch, IntPtr foreground,
        Dictionary<(ushort Vk, uint Extended), INPUT> replayedDown)
    {
        lock (OutputLock)
        {
            if (KeyOutputForTest != null)
                return batch.All(entry => KeyOutputForTest((ushort)entry.Key.vkCode, entry.Up));

            var inputs = batch.Select(entry => new INPUT
            {
                type = 1,
                U = new InputUnion
                {
                    ki = new KEYBDINPUT
                    {
                        wVk = (ushort)entry.Key.vkCode,
                        wScan = (ushort)entry.Key.scanCode,
                        dwFlags = (entry.Up ? 2u : 0) | (entry.Key.flags & 1u),
                        dwExtraInfo = (UIntPtr)Marker
                    }
                }
            }).ToArray();
            // Already-accepted input must not become text in another window.
            uint sent = foreground != IntPtr.Zero && foreground == VirtualDesktopService.GetForegroundRootWindow()
                ? SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) : 0;
            foreach (var input in inputs.Take((int)sent))
            {
                var key = (input.U.ki.wVk, input.U.ki.dwFlags & 1u);
                if ((input.U.ki.dwFlags & 2) != 0)
                    replayedDown.Remove(key);
                else
                    replayedDown[key] = input;
            }
            if (sent == inputs.Length)
                return true;

            // A cancelled or partial batch must not leave a generated key down.
            foreach (var input in replayedDown.Values)
            {
                var release = input;
                release.U.ki.dwFlags |= 2;
                SendInput(1, [release], Marshal.SizeOf<INPUT>());
            }
            replayedDown.Clear();
            return false;
        }
    }
}
