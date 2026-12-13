using System.Diagnostics;

namespace RELYR;

public interface IInputOutput
{
    void NeutralizeSourceKey(string input)
    {
    }
    void SendShortcut(string value);
    void SendActiveWindowShortcut(string value) => SendShortcut(value);
    void SendShortcut(string value, bool focusInput, IntPtr? capturedWindow)
    {
        if (focusInput)
            SendActiveWindowShortcut(value);
        else
            SendShortcut(value);
    }
    void SendText(string value);
    void SendText(string value, IntPtr? capturedWindow) => SendText(value);
    void SendMouse(string value);
    void Launch(string value);
    void RunMacro(string name);
    void SwitchProfile(string name);
    void ShowOverlay(string value)
    {
    }
}

public sealed class SystemInputOutput(Func<string, MacroDefinition?> findMacro, Action<string>? switchProfile = null, Func<bool>? useUsLayout = null, Func<AppConfig?>? getConfig = null, Func<IntPtr?>? getPreferredActiveWindow = null, Func<string, WindowActionTarget, bool>? ipcShortcut = null, Func<string, bool>? ipcText = null, Func<string, bool>? ipcMouse = null, Func<string, bool>? uiOverlayRequest = null, bool isDeckExecution = false, bool isElevatedInputHelper = false) : IInputOutput
{
    internal const string NewExplorerWindowAction = "RELYR:Launch:NewExplorerWindow";
    public void NeutralizeSourceKey(string input) => InputEngine.NeutralizePhysicalSourceKey(input);
    public void SendShortcut(string value)
        => SendShortcut(value, getConfig?.Invoke()?.WindowActionTarget ?? WindowActionTarget.ActiveWindow);

    public void SendActiveWindowShortcut(string value)
        => SendShortcut(value, WindowActionTarget.ActiveWindow);

    public void SendShortcut(string value, bool focusInput, IntPtr? capturedWindow)
        => SendShortcut(value, focusInput ? WindowActionTarget.ActiveWindow
            : getConfig?.Invoke()?.WindowActionTarget ?? WindowActionTarget.ActiveWindow, capturedWindow, focusInput);

    void SendShortcut(string value, WindowActionTarget target, IntPtr? capturedWindow = null, bool focusInput = false)
    {
        using var helperInput = isElevatedInputHelper ? DeckIpcDiagnostics.BeginHelperInput(value, target) : null;
        try
        {
            // RELYR-owned UI actions must execute in the medium UI process.
            // Do not send a Deck click to the elevated input helper merely
            // because the foreground application happens to be elevated.
            if (ActionCatalog.IsApplicationAction(value))
            {
                if (isElevatedInputHelper && uiOverlayRequest != null)
                {
                    if (!uiOverlayRequest(value))
                        throw new InvalidOperationException("RELYR UIへ操作を送信できません。");
                }
                else
                    InputEngine.SendShortcut(value, useUsLayout?.Invoke() == true, target, getPreferredActiveWindow?.Invoke(), capturedWindow, focusInput);
                helperInput?.Complete();
                return;
            }
            if (ipcShortcut != null)
            {
                bool sent = ipcShortcut(value, target);
                DeckIpcDiagnostics.LogUiShortcutDispatch(isDeckExecution ? "Deck" : "MappedInput", value, target, sent);
                if (sent)
                {
                    helperInput?.Complete();
                    return;
                }
                throw new InvalidOperationException("管理者入力ヘルパーに接続できません。");
            }
            InputEngine.SendShortcut(value, useUsLayout?.Invoke() == true, target, getPreferredActiveWindow?.Invoke(), capturedWindow, focusInput);
            helperInput?.Complete();
        }
        catch (Exception error)
        {
            helperInput?.Fail(error);
            throw;
        }
    }
    public void SendText(string value) => SendText(value, null);

    public void SendText(string value, IntPtr? capturedWindow)
    {
        if (capturedWindow is { } foreground
            && (foreground == IntPtr.Zero || foreground != VirtualDesktopService.GetForegroundRootWindow()))
            throw new InvalidOperationException("入力先のウィンドウが切り替わったため、Actionを中止しました。");
        if (ipcText != null)
        {
            if (ipcText(value))
                return;
            throw new InvalidOperationException("管理者入力ヘルパーに接続できません。");
        }
        InputEngine.SendText(value, useUsLayout?.Invoke() == true);
    }
    public void SendMouse(string value)
    {
        if (ipcMouse != null)
        {
            if (ipcMouse(value))
                return;
            throw new InvalidOperationException("管理者入力ヘルパーに接続できません。");
        }
        InputEngine.SendMouse(value);
    }
    public void Launch(string value)
    {
        using var process = Process.Start(CreateLaunchStartInfo(value));
    }
    internal static ProcessStartInfo CreateLaunchStartInfo(string value)
        => value.Equals(NewExplorerWindowAction, StringComparison.OrdinalIgnoreCase)
            ? new ProcessStartInfo("explorer.exe", "/n,") { UseShellExecute = true }
            : new ProcessStartInfo(value) { UseShellExecute = true };
    public void ShowOverlay(string value)
    {
        if (uiOverlayRequest != null)
        {
            if (uiOverlayRequest(value))
                return;
            throw new InvalidOperationException("Medium UI overlay request failed.");
        }
        if (!OverlayService.TryShow(value))
            throw new InvalidOperationException("Overlay display failed.");
    }
    public void RunMacro(string name)
    {
        var macro = findMacro(name) ?? throw new InvalidOperationException("マクロが見つかりません: " + name);
        MacroPlayer.Play(macro, getConfig?.Invoke(), switchProfile, getPreferredActiveWindow?.Invoke());
    }
    public void SwitchProfile(string name) => (switchProfile ?? throw new InvalidOperationException("プロファイル切替を利用できません。"))(name);
}

public sealed class MappingExecutor(IInputOutput output)
{
    internal static bool TryGetRecordedAction(Mapping map, string eventName, out ActionKind kind, out string value)
    {
        bool longPress = eventName.EndsWith(":Long", StringComparison.OrdinalIgnoreCase);
        bool dragStart = eventName.EndsWith(":DragStart", StringComparison.OrdinalIgnoreCase);
        bool dragEnd = eventName.EndsWith(":DragEnd", StringComparison.OrdinalIgnoreCase);
        bool pressStart = eventName.EndsWith(":PressStart", StringComparison.OrdinalIgnoreCase);
        bool pressEnd = eventName.EndsWith(":PressEnd", StringComparison.OrdinalIgnoreCase);
        if (!longPress && map.Kind == ActionKind.Mouse && IsModifierDrag(map.Value))
        {
            kind = ActionKind.Mouse;
            value = map.Value + (pressStart || dragStart ? ":Start" : pressEnd || dragEnd ? ":End" : "");
            return true;
        }
        if (pressStart || pressEnd)
        {
            kind = ActionKind.None;
            value = "";
            return false;
        }
        kind = longPress && map.LongPressKind != ActionKind.None ? map.LongPressKind : map.Kind;
        value = longPress ? map.LongPressValue : dragStart ? map.DragValue : dragEnd ? map.DragEndValue : map.Value;
        if (kind is ActionKind.None or ActionKind.Disabled)
        {
            if (kind == ActionKind.None && !longPress && !dragStart && !dragEnd && map.Layer == "通常" && !string.IsNullOrWhiteSpace(map.LongPressValue))
            {
                kind = ActionKind.Shortcut;
                value = map.Input;
                return true;
            }
            return false;
        }
        if ((longPress || dragStart || dragEnd) && string.IsNullOrWhiteSpace(value))
            return false;
        if (!longPress && !dragStart && !dragEnd && string.IsNullOrWhiteSpace(value))
        {
            if (map.Layer != "通常")
                return false;
            kind = ActionKind.Shortcut;
            value = map.Input;
        }
        return true;
    }

    internal static bool IsFocusedEdit(ActionKind kind, string value, string source)
    {
        if (kind is not (ActionKind.Key or ActionKind.Shortcut))
            return false;
        // Pointer-driven keyboard actions can deliberately operate on the
        // window under the pointer. Keyboard editing follows its input focus.
        if (MouseModels.MouseInput(source))
            return false;
        string key = value.Trim().ToUpperInvariant();
        if (key is "ENTER" or "RETURN" or "NUMPADENTER" or "LEFT" or "RIGHT" or "UP" or "DOWN"
            or "HOME" or "END" or "PAGEUP" or "PAGEDOWN" or "BACK" or "BACKSPACE" or "DELETE" or "TAB"
            or "SPACE" or "INSERT" or "ESC" or "ESCAPE")
            return true;
        if (kind == ActionKind.Key && key.Length == 1)
            return true;
        return InputEngine.IsEditingShortcut(value);
    }

    void ReplayShortPress(string input, IntPtr? capturedWindow)
        => output.SendShortcut(input, IsFocusedEdit(ActionKind.Key, input, input), capturedWindow);

    public bool Execute(Mapping map, string eventName, out string executedValue)
        => Execute(map, eventName, null, out executedValue);

    internal bool Execute(Mapping map, string eventName, IntPtr? capturedWindow, out string executedValue)
    {
        bool longPress = eventName.EndsWith(":Long", StringComparison.OrdinalIgnoreCase);
        bool dragStart = eventName.EndsWith(":DragStart", StringComparison.OrdinalIgnoreCase);
        bool dragEnd = eventName.EndsWith(":DragEnd", StringComparison.OrdinalIgnoreCase);
        bool pressStart = eventName.EndsWith(":PressStart", StringComparison.OrdinalIgnoreCase);
        bool pressEnd = eventName.EndsWith(":PressEnd", StringComparison.OrdinalIgnoreCase);
        if (!longPress && map.Kind == ActionKind.Mouse && IsModifierDrag(map.Value))
        {
            executedValue = map.Value + (pressStart || dragStart ? ":Start" : pressEnd || dragEnd ? ":End" : "");
            try
            {
                output.SendMouse(executedValue);
                return true;
            }
            catch (Exception ex) { InputEngine.ReleaseAll(); executedValue = "エラー: " + ex.Message; return true; }
        }
        if (pressStart || pressEnd)
        {
            executedValue = "";
            return false;
        }
        executedValue = longPress ? map.LongPressValue : dragStart ? map.DragValue : dragEnd ? map.DragEndValue : map.Value;
        ActionKind kind = longPress && map.LongPressKind != ActionKind.None ? map.LongPressKind : map.Kind;
        if (kind == ActionKind.None)
        {
            if (!longPress && !dragStart && !dragEnd && map.Layer == "通常" && !string.IsNullOrWhiteSpace(map.LongPressValue))
            {
                executedValue = map.Input;
                ReplayShortPress(map.Input, capturedWindow);
                return true;
            }
            return false;
        }
        if (kind == ActionKind.Disabled)
            return true;
        if ((longPress || dragStart || dragEnd) && string.IsNullOrWhiteSpace(executedValue))
            return true;
        if (!longPress && !dragStart && !dragEnd && string.IsNullOrWhiteSpace(executedValue))
        {
            if (map.Layer == "通常")
            {
                string original = map.Input;
                ReplayShortPress(original, capturedWindow);
                executedValue = original;
                return true;
            }
            return true;
        }
        try
        {
            if (longPress)
                output.NeutralizeSourceKey(map.Input);
            if (OverlayService.IsOverlayAction(executedValue))
            {
                output.ShowOverlay(executedValue);
                return true;
            }
            switch (kind)
            {
                case ActionKind.Key:
                case ActionKind.Shortcut:
                    output.SendShortcut(executedValue, IsFocusedEdit(kind, executedValue, map.Input), capturedWindow);
                    break;
                case ActionKind.Text:
                    output.SendText(executedValue, capturedWindow);
                    break;
                case ActionKind.Mouse:
                    output.SendMouse(executedValue);
                    break;
                case ActionKind.Launch:
                    output.Launch(executedValue);
                    break;
                case ActionKind.Macro:
                    output.RunMacro(executedValue);
                    break;
                case ActionKind.Profile:
                    output.SwitchProfile(executedValue);
                    break;
                default:
                    return false;
            }
            return true;
        }
        catch (Exception ex) { InputEngine.ReleaseAll(); executedValue = "エラー: " + ex.Message; return true; }
    }
    internal static bool IsModifierDrag(string? value) => value is not null && (value.Equals("ShiftDrag", StringComparison.OrdinalIgnoreCase) || value.Equals("CtrlDrag", StringComparison.OrdinalIgnoreCase) || value.Equals("AltDrag", StringComparison.OrdinalIgnoreCase));
}
