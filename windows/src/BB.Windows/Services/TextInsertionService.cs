using System.Diagnostics;
using System.Windows;
using BB.Infra;
using BB.Windows.Native;
using BB.Writing;

namespace BB.Windows.Services;

public enum InsertionOutcome { Pasted, CopiedBecauseAppChanged, CopiedBecauseElevated, NothingToInsert }

/// <summary>
/// Puts dictated / written text at the user's cursor in whatever app they're
/// in (Mac: TextInsertionService): briefly places it on the clipboard, sends
/// Ctrl+V, then restores their clipboard. If they switched apps meanwhile,
/// the text is only copied — never pasted into the wrong place.
/// </summary>
public static class TextInsertionService
{
    private const ushort VK_CONTROL = 0x11;
    private const ushort VK_V = 0x56;

    public static ForegroundAppContext? CurrentForegroundApp()
    {
        var windowHandle = Win32.GetForegroundWindow();
        if (windowHandle == IntPtr.Zero) { return null; }
        Win32.GetWindowThreadProcessId(windowHandle, out var processId);
        if (processId == Environment.ProcessId) { return null; }
        try
        {
            using var process = Process.GetProcessById((int)processId);
            var applicationName = process.MainModule?.FileVersionInfo.FileDescription;
            if (string.IsNullOrWhiteSpace(applicationName)) { applicationName = process.ProcessName; }
            return new ForegroundAppContext(applicationName!, process.ProcessName.ToLowerInvariant(), Win32.WindowTitle(windowHandle), windowHandle);
        }
        catch
        {
            // Elevated or protected processes can't be inspected.
            return new ForegroundAppContext("this app", "unknown", Win32.WindowTitle(windowHandle), windowHandle);
        }
    }

    public static async Task<(InsertionOutcome Outcome, string ApplicationName)> InsertAsync(string text, ForegroundAppContext? appContext)
    {
        if (string.IsNullOrWhiteSpace(text)) { return (InsertionOutcome.NothingToInsert, ""); }
        var applicationName = appContext?.ApplicationName ?? "this app";

        var savedClipboardText = TryGetClipboardText();
        if (!TrySetClipboardText(text)) { return (InsertionOutcome.CopiedBecauseAppChanged, applicationName); }

        var currentWindow = Win32.GetForegroundWindow();
        if (appContext is null || currentWindow != appContext.WindowHandle || !Win32.IsWindow(appContext.WindowHandle))
        {
            return (InsertionOutcome.CopiedBecauseAppChanged, applicationName);
        }
        Win32.GetWindowThreadProcessId(currentWindow, out var processId);
        if (!IsSelfElevated() && Win32.IsProcessElevated(processId))
        {
            // Windows doesn't let normal apps type into "Run as administrator" windows.
            return (InsertionOutcome.CopiedBecauseElevated, applicationName);
        }

        Win32.SendKeys((VK_CONTROL, false), (VK_V, false), (VK_V, true), (VK_CONTROL, true));
        await Task.Delay(180);
        if (savedClipboardText is not null) { TrySetClipboardText(savedClipboardText); }
        return (InsertionOutcome.Pasted, applicationName);
    }

    private static bool IsSelfElevated()
    {
        try { return Win32.IsProcessElevated((uint)Environment.ProcessId); }
        catch { return false; }
    }

    private static string? TryGetClipboardText()
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try { return Clipboard.ContainsText() ? Clipboard.GetText() : null; }
            catch { Thread.Sleep(15); }
        }
        return null;
    }

    /// <summary>Another app may be holding the clipboard — retry briefly.</summary>
    private static bool TrySetClipboardText(string text)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(text, true);
                return true;
            }
            catch
            {
                Thread.Sleep(15);
            }
        }
        Log.Error("Couldn't use the clipboard");
        return false;
    }

    /// <summary>The Mac's island messages after typing.</summary>
    public static string StatusText(InsertionOutcome outcome, string applicationName) => outcome switch
    {
        InsertionOutcome.Pasted => $"Typed into {applicationName}",
        InsertionOutcome.CopiedBecauseAppChanged => $"You left {applicationName} — copied to clipboard",
        InsertionOutcome.CopiedBecauseElevated => "Copied — paste it with Ctrl+V",
        _ => "Nothing to type",
    };
}
