using System.ComponentModel;
using System.Diagnostics;
using GanderAI.App.Input;
using System.Runtime.InteropServices;
using System.Text;

namespace GanderAI.App;

internal static class NativeMethods
{
    internal const int HotkeyMessage = 0x0312;

    private const uint AttachParentProcess = 0xFFFFFFFF;
    private const int ExtendedWindowStyleIndex = -20;
    private const long TransparentExtendedStyle = 0x00000020L;
    private const long NoActivateExtendedStyle = 0x08000000L;
    private const uint NoRepeatHotkeyModifier = 0x4000;
    private const uint MonitorDefaultToNearest = 2;
    private const uint MonitorInfoPrimaryFlag = 1;
    private const uint SourceCopyRasterOperation = 0x00CC0020;
    private const uint CaptureLayeredWindowsRasterOperation = 0x40000000;
    private const uint ExcludeFromCaptureAffinity = 0x00000011;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetCursorPos(out NativePoint point);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(uint processId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(nint windowHandle, int id, uint modifiers, uint virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool UnregisterHotKey(nint windowHandle, int id);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    /// <summary>
    /// True while the given virtual key is physically held. RegisterHotKey reports presses but
    /// never releases, so push-to-talk has to poll for the release itself.
    /// </summary>
    internal static bool IsKeyDown(uint virtualKey)
    {
        return (GetAsyncKeyState((int)virtualKey) & 0x8000) != 0;
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    private const int SmSwapButton = 23;
    private const uint VkLeftButton = 0x01;
    private const uint VkRightButton = 0x02;

    /// <summary>
    /// True while the primary mouse button is held. GetAsyncKeyState reports physical buttons,
    /// so for someone who has swapped them the primary button is the physical right one.
    /// </summary>
    internal static bool IsPrimaryMouseButtonDown()
    {
        return IsKeyDown(GetSystemMetrics(SmSwapButton) != 0 ? VkRightButton : VkLeftButton);
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", ExactSpelling = true, SetLastError = true)]
    private static extern nint GetWindowLongPtr(nint windowHandle, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", ExactSpelling = true, SetLastError = true)]
    private static extern nint SetWindowLongPtr(nint windowHandle, int index, nint newValue);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(nint windowHandle, uint affinity);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(NativePoint point, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo monitorInfo);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetWindowTextLength(nint windowHandle);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetWindowText(nint windowHandle, StringBuilder text, int maximumCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint windowHandle, out uint processId);

    [DllImport("user32.dll", EntryPoint = "GetDC", SetLastError = true)]
    private static extern nint GetDeviceContext(nint windowHandle);

    [DllImport("user32.dll", EntryPoint = "ReleaseDC", SetLastError = true)]
    private static extern int ReleaseDeviceContext(nint windowHandle, nint deviceContext);

    [DllImport("gdi32.dll", EntryPoint = "CreateCompatibleDC", SetLastError = true)]
    internal static extern nint CreateCompatibleDeviceContext(nint deviceContext);

    [DllImport("gdi32.dll", SetLastError = true)]
    internal static extern nint CreateCompatibleBitmap(nint deviceContext, int width, int height);

    [DllImport("gdi32.dll", EntryPoint = "SelectObject", SetLastError = true)]
    internal static extern nint SelectGraphicsObject(nint deviceContext, nint graphicsObject);

    [DllImport("gdi32.dll", EntryPoint = "DeleteObject", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DeleteGraphicsObject(nint graphicsObject);

    [DllImport("gdi32.dll", EntryPoint = "DeleteDC", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DeleteDeviceContext(nint deviceContext);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(
        nint destinationDeviceContext,
        int destinationX,
        int destinationY,
        int width,
        int height,
        nint sourceDeviceContext,
        int sourceX,
        int sourceY,
        uint rasterOperation);

    /// <summary>
    /// Registers one configured shortcut. MOD_NOREPEAT is added here so held keys fire once.
    /// </summary>
    internal static bool RegisterHotkey(nint windowHandle, int id, HotkeyDefinition hotkey)
    {
        ArgumentNullException.ThrowIfNull(hotkey);
        return RegisterApplicationHotkey(
            windowHandle,
            id,
            hotkey.Modifiers | NoRepeatHotkeyModifier,
            hotkey.VirtualKey,
            hotkey.DisplayName);
    }

    internal static bool TryAttachToParentConsole() => AttachConsole(AttachParentProcess);

    internal static nint GetForegroundWindowHandle() => GetForegroundWindow();

    /// <summary>
    /// The window the user is working in: the foreground window, unless that belongs to
    /// Gander AI, in which case the application window directly beneath Gander AI's windows.
    /// See <see cref="Capture.ApplicationWindowPicker"/>.
    /// </summary>
    internal static nint GetApplicationWindowHandle()
    {
        nint foreground = GetForegroundWindow();
        uint ownProcess = (uint)Environment.ProcessId;
        if (foreground == 0 || GetWindowProcessId(foreground) != ownProcess)
        {
            return foreground;
        }

        nint chosen = Capture.ApplicationWindowPicker.Choose(WindowsBelow(foreground), ownProcess);
        return chosen != 0 ? chosen : foreground;
    }

    /// <summary>The window's class name, or an empty string.</summary>
    internal static string GetWindowClassName(nint window)
    {
        if (window == 0)
        {
            return string.Empty;
        }

        StringBuilder className = new(256);
        return GetClassName(window, className, className.Capacity) > 0 ? className.ToString() : string.Empty;
    }

    /// <summary>Top-level windows below the given one, nearest first. Capped, as Z-order can change while walking it.</summary>
    private static IEnumerable<Capture.WindowCandidate> WindowsBelow(nint start)
    {
        const uint NextWindow = 2;
        const int CloakedAttribute = 14;
        const long ToolWindowStyle = 0x00000080L;

        nint window = start;
        for (int i = 0; i < 512; i++)
        {
            window = GetWindow(window, NextWindow);
            if (window == 0)
            {
                yield break;
            }

            long extendedStyle = GetWindowLongPtr(window, ExtendedWindowStyleIndex);
            bool cloaked = DwmGetWindowAttribute(window, CloakedAttribute, out int cloakedValue, sizeof(int)) == 0
                && cloakedValue != 0;
            GetWindowRect(window, out NativeRect bounds);
            StringBuilder className = new(256);
            _ = GetClassName(window, className, className.Capacity);

            yield return new Capture.WindowCandidate(
                window,
                GetWindowProcessId(window),
                className.ToString(),
                IsWindowVisible(window),
                IsIconic(window),
                cloaked,
                (extendedStyle & ToolWindowStyle) != 0,
                (extendedStyle & NoActivateExtendedStyle) != 0,
                bounds.Right - bounds.Left,
                bounds.Bottom - bounds.Top);
        }
    }

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint window, uint command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out NativeRect rectangle);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint window, StringBuilder className, int maximumCount);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);

    internal static uint GetWindowProcessId(nint windowHandle)
    {
        _ = GetWindowThreadProcessId(windowHandle, out uint processId);
        return processId;
    }

    internal static string? TryGetWindowTitle(nint windowHandle)
    {
        int length = GetWindowTextLength(windowHandle);
        if (length <= 0)
        {
            return null;
        }

        StringBuilder text = new(length + 1);
        return GetWindowText(windowHandle, text, text.Capacity) > 0
            ? text.ToString()
            : null;
    }

    internal static nint GetDesktopDeviceContext() => GetDeviceContext(0);

    internal static int ReleaseDesktopDeviceContext(nint deviceContext) => ReleaseDeviceContext(0, deviceContext);

    internal static bool CopyScreenPixels(
        nint destinationDeviceContext,
        nint sourceDeviceContext,
        int sourceX,
        int sourceY,
        int width,
        int height)
    {
        return BitBlt(
            destinationDeviceContext,
            0,
            0,
            width,
            height,
            sourceDeviceContext,
            sourceX,
            sourceY,
            SourceCopyRasterOperation | CaptureLayeredWindowsRasterOperation);
    }

    internal static void EnableClickThrough(nint windowHandle)
    {
        Marshal.SetLastPInvokeError(0);
        nint currentStyles = GetWindowLongPtr(windowHandle, ExtendedWindowStyleIndex);
        int error = Marshal.GetLastPInvokeError();
        if (currentStyles == 0 && error != 0)
        {
            throw new Win32Exception(error, "Could not read the buddy window's extended styles.");
        }

        nint clickThroughStyles = currentStyles | (nint)(TransparentExtendedStyle | NoActivateExtendedStyle);

        Marshal.SetLastPInvokeError(0);
        nint previousStyles = SetWindowLongPtr(windowHandle, ExtendedWindowStyleIndex, clickThroughStyles);
        error = Marshal.GetLastPInvokeError();
        if (previousStyles == 0 && error != 0)
        {
            throw new Win32Exception(error, "Could not enable click-through behavior for the buddy window.");
        }
    }

    /// <summary>
    /// Removes the buddy window from screen captures. Without this the window - which is
    /// WS_EX_LAYERED because of AllowsTransparency - is pulled in by CAPTUREBLT and lands in
    /// Gander AI's own screenshots, 64x64 at cursor+(16,16), covering the very region the
    /// cursor is pointing at. Verified 2026-10-08: all four captures carrying metadata held
    /// ~1600 buddy pixels inside that box, so the vision model was being shown the buddy
    /// instead of what it occluded.
    /// Requires Windows 10 2004 (build 19041) or later; older builds keep the old behaviour.
    /// </summary>
    internal static bool TryExcludeFromCapture(nint windowHandle)
    {
        if (SetWindowDisplayAffinity(windowHandle, ExcludeFromCaptureAffinity))
        {
            return true;
        }

        Debug.WriteLine(
            "Could not exclude the buddy window from screen capture. Win32 error: "
            + $"{Marshal.GetLastPInvokeError()}.");
        return false;
    }

    internal static bool TryGetCursorWorkArea(NativePoint cursorPosition, out NativeRect workArea)
    {
        bool succeeded = TryGetCursorMonitorContext(cursorPosition, out NativeMonitorContext monitor);
        workArea = monitor.WorkArea;
        return succeeded;
    }

    internal static bool TryGetCursorMonitorContext(
        NativePoint cursorPosition,
        out NativeMonitorContext monitorContext)
    {
        nint monitor = MonitorFromPoint(cursorPosition, MonitorDefaultToNearest);
        MonitorInfo monitorInfo = new()
        {
            Size = Marshal.SizeOf<MonitorInfo>()
        };

        bool succeeded = monitor != 0 && GetMonitorInfo(monitor, ref monitorInfo);
        monitorContext = new NativeMonitorContext(
            monitorInfo.MonitorArea,
            monitorInfo.WorkArea,
            (monitorInfo.Flags & MonitorInfoPrimaryFlag) != 0);
        return succeeded;
    }

    /// <summary>
    /// Attempts to register one global hotkey, returning false when another application already
    /// owns the combination rather than throwing. Losing a single shortcut must never stop
    /// Gander AI from starting. Verified 2026-10-08: on the development machine
    /// Ctrl + Alt + Space is owned by another process, and throwing here killed the app at
    /// startup over the one hotkey with no functional behaviour behind it.
    /// </summary>
    private static bool RegisterApplicationHotkey(
        nint windowHandle,
        int id,
        uint modifiers,
        uint virtualKey,
        string displayName)
    {
        if (RegisterHotKey(windowHandle, id, modifiers, virtualKey))
        {
            return true;
        }

        Debug.WriteLine(
            $"Could not register {displayName}. Win32 error: {Marshal.GetLastPInvokeError()}. "
            + "Another application may already own this shortcut.");
        return false;
    }

    internal readonly record struct NativeMonitorContext(
        NativeRect Bounds,
        NativeRect WorkArea,
        bool IsPrimary);

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativePoint
    {
        internal int X;
        internal int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeRect
    {
        internal int Left;
        internal int Top;
        internal int Right;
        internal int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        internal int Size;
        internal NativeRect MonitorArea;
        internal NativeRect WorkArea;
        internal uint Flags;
    }
}
