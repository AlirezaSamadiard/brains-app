using System.Runtime.InteropServices;
using System.Windows.Threading;
using BB.Infra;
using BB.Windows.Native;

namespace BB.Windows.Services;

public enum VoiceMode { Talk, Dictate, Write }

/// <summary>
/// System-wide hold-to-talk shortcuts (Mac: BBHotkeyRouter):
///   hold Ctrl + Win     → Talk
///   hold Right Ctrl     → Dictate
///   hold Alt + Win      → Write
///   Esc                 → Stop
/// A listen-only low-level keyboard hook tracks which keys are down itself
/// (GetKeyState lags behind inside the hook). Pressing any other key while a
/// combo is held cancels it — the user was typing a shortcut, not talking.
/// The hook only records and posts; all work happens on the UI thread.
/// </summary>
public sealed class HotkeyRouter : IDisposable
{
    private const int VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_LCONTROL = 0xA2, VK_RCONTROL = 0xA3, VK_LMENU = 0xA4, VK_RMENU = 0xA5;
    private const int VK_LSHIFT = 0xA0, VK_RSHIFT = 0xA1, VK_ESCAPE = 0x1B, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_SHIFT = 0x10;
    /// <summary>An unassigned key: tapping it before Win is released stops the Start menu opening.</summary>
    private const ushort VK_DUMMY = 0xE8;

    private readonly Dispatcher dispatcher;
    private readonly Win32.LowLevelHookProc hookProcedure;
    private IntPtr hookHandle;
    private readonly HashSet<int> pressedKeys = new();
    private VoiceMode? activeMode;
    /// <summary>Set once the user pressed a Win combo, so its release needs the Start-menu guard.</summary>
    private bool needsWinReleaseGuard;

    public event Action<VoiceMode>? Pressed;
    public event Action<VoiceMode>? Released;
    /// <summary>The held combo turned out to be another shortcut (true = don't show "Cancelled").</summary>
    public event Action<bool>? Cancelled;
    public event Action? EscapePressed;
    /// <summary>Ctrl + Win + S — select / clear the focus area (Mac: ⌥⇧S).</summary>
    public event Action? FocusAreaPressed;

    public bool IsDictateShortcutEnabled { get; set; } = true;

    public HotkeyRouter(Dispatcher dispatcher)
    {
        this.dispatcher = dispatcher;
        hookProcedure = HookCallback;
    }

    public void Install()
    {
        if (hookHandle != IntPtr.Zero) { return; }
        hookHandle = Win32.SetWindowsHookEx(Win32.WH_KEYBOARD_LL, hookProcedure, Win32.GetModuleHandle(null), 0);
        if (hookHandle == IntPtr.Zero) { Log.Error($"Keyboard hook failed ({Marshal.GetLastWin32Error()})"); }
    }

    /// <summary>Forget any held combo (e.g. after the mic pill ends a session).</summary>
    public void ResetActiveMode() => activeMode = null;

    private IntPtr HookCallback(int code, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            var result = HandleHook(code, wParam, lParam);
            if (result != IntPtr.Zero) { return result; }
        }
        catch (Exception exception)
        {
            // A failure inside a keyboard hook must never take BB (or typing) down.
            Log.Error("Shortcut handling failed", exception);
        }
        return Win32.CallNextHookEx(hookHandle, code, wParam, lParam);
    }

    /// <summary>Returns non-zero to swallow the key (only the Win-release guard does).</summary>
    private IntPtr HandleHook(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var keyInfo = Marshal.PtrToStructure<Win32.KBDLLHOOKSTRUCT>(lParam);
            var isInjectedByBB = keyInfo.dwExtraInfo == Win32.BBInjectedInputTag;
            if (!isInjectedByBB)
            {
                var message = (int)wParam;
                var isDown = message == Win32.WM_KEYDOWN || message == Win32.WM_SYSKEYDOWN;
                var isUp = message == Win32.WM_KEYUP || message == Win32.WM_SYSKEYUP;
                var virtualKey = NormalizeVirtualKey((int)keyInfo.vkCode, keyInfo.flags);
                if (isDown || isUp)
                {
                    // Win released after a BB combo: tap the dummy key first so
                    // Windows doesn't open the Start menu (PowerToys' trick).
                    if (isUp && (virtualKey == VK_LWIN || virtualKey == VK_RWIN) && needsWinReleaseGuard)
                    {
                        // Hold back the real release, tap the dummy key, then
                        // replay the release — so Start sees "Win + other key".
                        needsWinReleaseGuard = pressedKeys.Contains(virtualKey == VK_LWIN ? VK_RWIN : VK_LWIN);
                        ProcessKey(virtualKey, isDown: false);
                        Win32.SendKeys((VK_DUMMY, false), (VK_DUMMY, true), ((ushort)virtualKey, true));
                        return new IntPtr(1);
                    }
                    ProcessKey(virtualKey, isDown);
                }
            }
        }
        return IntPtr.Zero;
    }

    private static int NormalizeVirtualKey(int virtualKey, uint flags)
    {
        const uint LLKHF_EXTENDED = 0x01;
        return virtualKey switch
        {
            VK_CONTROL => (flags & LLKHF_EXTENDED) != 0 ? VK_RCONTROL : VK_LCONTROL,
            VK_MENU => (flags & LLKHF_EXTENDED) != 0 ? VK_RMENU : VK_LMENU,
            VK_SHIFT => VK_LSHIFT,
            _ => virtualKey,
        };
    }

    private static bool IsModifier(int virtualKey) => virtualKey is VK_LWIN or VK_RWIN or VK_LCONTROL or VK_RCONTROL or VK_LMENU or VK_RMENU or VK_LSHIFT or VK_RSHIFT;

    private bool IsDown(params int[] virtualKeys) => virtualKeys.Any(pressedKeys.Contains);

    /// <summary>Runs inside the hook — keep it tiny; it only updates state and posts events.</summary>
    private void ProcessKey(int virtualKey, bool isDown)
    {
        if (isDown)
        {
            var wasAlreadyDown = !pressedKeys.Add(virtualKey);
            if (wasAlreadyDown) { return; } // auto-repeat

            if (virtualKey == VK_ESCAPE)
            {
                Post(() => EscapePressed?.Invoke());
                if (activeMode is not null) { CancelActive(); }
                return;
            }

            if (!IsModifier(virtualKey))
            {
                const int VK_S = 0x53;
                if (virtualKey == VK_S && IsDown(VK_LWIN, VK_RWIN) && IsDown(VK_LCONTROL, VK_RCONTROL) && !IsDown(VK_LMENU))
                {
                    if (activeMode is not null) { CancelActive(silently: true); }
                    Post(() => FocusAreaPressed?.Invoke());
                    return;
                }
                // Typing a real shortcut (Ctrl+Win+D, Alt+Win+…): not talking.
                if (activeMode is not null) { CancelActive(); }
                return;
            }

            if (activeMode is not null) { return; }
            var winDown = IsDown(VK_LWIN, VK_RWIN);
            var ctrlDown = IsDown(VK_LCONTROL, VK_RCONTROL);
            var altDown = IsDown(VK_LMENU);
            var shiftDown = IsDown(VK_LSHIFT, VK_RSHIFT);
            if (winDown && ctrlDown && !altDown && !shiftDown)
            {
                Start(VoiceMode.Talk);
            }
            else if (winDown && altDown && !ctrlDown && !shiftDown)
            {
                Start(VoiceMode.Write);
            }
            else if (virtualKey == VK_RCONTROL && pressedKeys.Count == 1 && IsDictateShortcutEnabled)
            {
                Start(VoiceMode.Dictate);
            }
        }
        else
        {
            pressedKeys.Remove(virtualKey);
            if (activeMode is not { } mode) { return; }
            var isStillHeld = mode switch
            {
                VoiceMode.Talk => IsDown(VK_LWIN, VK_RWIN) && IsDown(VK_LCONTROL, VK_RCONTROL),
                VoiceMode.Write => IsDown(VK_LWIN, VK_RWIN) && IsDown(VK_LMENU),
                _ => IsDown(VK_RCONTROL),
            };
            if (!isStillHeld)
            {
                activeMode = null;
                Post(() => Released?.Invoke(mode));
            }
        }
    }

    private void Start(VoiceMode mode)
    {
        activeMode = mode;
        if (mode != VoiceMode.Dictate) { needsWinReleaseGuard = true; }
        Post(() => Pressed?.Invoke(mode));
    }

    private void CancelActive(bool silently = false)
    {
        activeMode = null;
        Post(() => Cancelled?.Invoke(silently));
    }

    private void Post(Action action) => dispatcher.BeginInvoke(DispatcherPriority.Input, action);

    public void Dispose()
    {
        if (hookHandle != IntPtr.Zero)
        {
            Win32.UnhookWindowsHookEx(hookHandle);
            hookHandle = IntPtr.Zero;
        }
    }
}
