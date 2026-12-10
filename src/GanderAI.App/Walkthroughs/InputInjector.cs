using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using GanderAI.App.Capture;

namespace GanderAI.App.Walkthroughs;

/// <summary>
/// Performs approved actions: moves the cursor and clicks, or presses keys. Each one first
/// checks that the screen is still what was approved, and refuses rather than acting on
/// something else.
/// </summary>
/// <remarks>
/// Windows does not report when input is blocked by UIPI (an elevated window, such as an
/// administrator prompt, refuses input from a normal process): SendInput still returns
/// success. The screenshot after each action is what shows whether it worked, and the
/// walkthrough's repeat limit stops it if it did not.
/// </remarks>
internal static class InputInjector
{
    private static readonly TimeSpan ModifierReleaseTimeout = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Waits until the user has let go of Ctrl, Alt, Shift and Win. Approving with the Explain
    /// shortcut leaves Ctrl and Alt held for a moment, and a click or key sent then would be
    /// Ctrl+Alt+click: a different action from the one approved.
    /// </summary>
    /// <returns>False when they were still held after a few seconds.</returns>
    internal static async Task<bool> WaitForModifiersReleasedAsync(CancellationToken cancellationToken)
    {
        Stopwatch waited = Stopwatch.StartNew();
        while (AnyModifierDown())
        {
            if (waited.Elapsed > ModifierReleaseTimeout)
            {
                return false;
            }

            await Task.Delay(20, cancellationToken);
        }

        return true;
    }

    /// <summary>
    /// The process whose window is at a point, ignoring click-through windows such as
    /// Gander AI's highlights. Recorded when a target is shown, so the click can check that the
    /// same thing is still there.
    /// </summary>
    internal static uint ProcessAt(PhysicalScreenPoint point)
    {
        nint hit = WindowFromPoint(new NativePoint { X = point.X, Y = point.Y });
        nint root = GetAncestor(hit, RootAncestor);
        return ProcessOf(root != 0 ? root : hit);
    }

    internal static uint ProcessOfWindow(nint window) => ProcessOf(window);

    /// <summary>
    /// Clicks a point on screen, if the same application is still there as when the target
    /// was shown.
    /// </summary>
    /// <param name="expectedProcess">
    /// The process that was under the point when the target was shown. Not simply the
    /// application in front: a target on the taskbar belongs to Windows Explorer.
    /// </param>
    /// <param name="right">The secondary button, which opens a context menu.</param>
    /// <returns>Null on success, otherwise why nothing was clicked.</returns>
    internal static string? Click(PhysicalScreenPoint point, uint expectedProcess, bool right = false)
    {
        if (CheckPointBelongsTo(point, expectedProcess) is { } problem)
        {
            return problem;
        }

        if (!SetCursorPos(point.X, point.Y))
        {
            return "Windows would not move the cursor there";
        }

        // Some controls only arm on hover; give them a moment to see the cursor arrive.
        Thread.Sleep(40);

        // Logical buttons: SendInput's left and right follow the user's swapped-buttons
        // setting, as a physical click would.
        Input[] inputs = right
            ? [Mouse(MouseRightDown), Mouse(MouseRightUp)]
            : [Mouse(MouseLeftDown), Mouse(MouseLeftUp)];

        return Send(inputs);
    }

    /// <summary>
    /// Turns the mouse wheel over a point, if the same application is still there as when the
    /// target was shown. The cursor is moved there first, because the wheel scrolls whatever
    /// is under the cursor.
    /// </summary>
    /// <param name="notches">Positive scrolls down, negative up.</param>
    internal static string? Scroll(PhysicalScreenPoint point, uint expectedProcess, int notches)
    {
        if (CheckPointBelongsTo(point, expectedProcess) is { } problem)
        {
            return problem;
        }

        if (!SetCursorPos(point.X, point.Y))
        {
            return "Windows would not move the cursor there";
        }

        Thread.Sleep(40);
        const int WheelDelta = 120;
        Input wheel = new()
        {
            Type = InputMouse,
            Data = new InputUnion
            {
                Mouse = new MouseInput { Flags = MouseWheel, MouseData = unchecked((uint)(-notches * WheelDelta)) }
            }
        };

        return Send([wheel]);
    }

    /// <summary>
    /// Whether Windows will refuse Gander AI's input to this process: it runs as administrator
    /// and Gander AI does not. Windows blocks that input silently, so this is checked before an
    /// action is offered rather than discovered by the screen not changing.
    /// </summary>
    internal static bool IsBlockedByElevation(uint processId)
    {
        if (processId == 0 || Environment.IsPrivilegedProcess)
        {
            return false;
        }

        nint process = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (process == 0)
        {
            // Not even limited information: a protected system process, which also refuses input.
            return Marshal.GetLastPInvokeError() == AccessDenied;
        }

        try
        {
            if (!OpenProcessToken(process, TokenQuery, out nint token))
            {
                // From a standard process, an administrator's token cannot be opened at all.
                return Marshal.GetLastPInvokeError() == AccessDenied;
            }

            try
            {
                return GetTokenInformation(token, TokenElevationClass, out int elevated, sizeof(int), out _)
                    && elevated != 0;
            }
            finally
            {
                CloseHandle(token);
            }
        }
        finally
        {
            CloseHandle(process);
        }
    }

    /// <summary>
    /// Clicks a text field and types one line into it, exactly as approved. Refuses if the
    /// field, or whatever has the keyboard focus after the click, is a password box: Windows
    /// marks those for accessibility, which catches them whatever their label says.
    /// </summary>
    /// <returns>Null on success, otherwise why nothing was typed.</returns>
    internal static string? TypeInto(PhysicalScreenPoint point, uint expectedProcess, string text)
    {
        if (IsPasswordField(() => AutomationElement.FromPoint(new System.Windows.Point(point.X, point.Y))))
        {
            return "that is a password field, and Gander AI never types into those";
        }

        if (Click(point, expectedProcess) is { } problem)
        {
            return problem;
        }

        // Let the field take the focus before checking it and typing.
        Thread.Sleep(150);

        if (IsPasswordField(() => AutomationElement.FocusedElement))
        {
            return "the click put the cursor in a password field, and Gander AI never types into those";
        }

        if (ProcessOf(GetForegroundWindow()) is var front && !SameApplication(front, expectedProcess))
        {
            return "a different application took the focus, so the text would go to the wrong place";
        }

        List<Input> inputs = new(text.Length * 2);
        foreach (char c in text)
        {
            // Unicode input types the character itself, whatever the keyboard layout.
            inputs.Add(Unicode(c, up: false));
            inputs.Add(Unicode(c, up: true));
        }

        return Send([.. inputs]);
    }

    /// <summary>
    /// True when UI Automation reports a password field. An element that cannot be read counts
    /// as not a password field: the label check has already run, and the user still approves.
    /// </summary>
    private static bool IsPasswordField(Func<AutomationElement?> find)
    {
        try
        {
            return find() is { } element && element.Current.IsPassword;
        }
        catch (Exception exception) when (exception is ElementNotAvailableException
            or InvalidOperationException
            or System.Runtime.InteropServices.COMException)
        {
            return false;
        }
    }

    /// <summary>
    /// Presses keys in the application the step was about. If Gander AI's own panel took the
    /// focus (the user clicked Approve), the application is brought back to the front first.
    /// </summary>
    /// <returns>Null on success, otherwise why nothing was pressed.</returns>
    internal static string? Press(KeyChord keys, nint expectedWindow)
    {
        uint expectedProcess = ProcessOf(expectedWindow);
        if (expectedProcess == 0)
        {
            return "the application this step was about has closed";
        }

        nint foreground = GetForegroundWindow();
        if (ProcessOf(foreground) == (uint)Environment.ProcessId)
        {
            SetForegroundWindow(expectedWindow);
            Thread.Sleep(80);
            foreground = GetForegroundWindow();
        }

        if (!SameApplication(ProcessOf(foreground), expectedProcess))
        {
            return "a different application is now in front, so the keys would go to the wrong place "
                + $"({Describe(foreground)} instead of {Describe(expectedWindow)})";
        }

        List<Input> inputs = [];
        foreach (ushort modifier in keys.Modifiers)
        {
            inputs.Add(Key(modifier, up: false, extended: false));
        }

        inputs.Add(Key(keys.Key, up: false, keys.IsExtended));
        inputs.Add(Key(keys.Key, up: true, keys.IsExtended));
        for (int i = keys.Modifiers.Count - 1; i >= 0; i--)
        {
            inputs.Add(Key(keys.Modifiers[i], up: true, extended: false));
        }

        return Send([.. inputs]);
    }

    /// <summary>
    /// Refuses a click that would land on something other than the application the step was
    /// about: Gander AI's own windows, or another window that has moved over the target since.
    /// Compared by application rather than by window, because menus and dialogs are separate
    /// windows; and by program rather than process ID, because browsers and Electron apps such
    /// as Edge, Chrome and VS Code run several processes that each own windows. Comparing process
    /// IDs refused a click on Edge's own close button as "covered" by another Edge process.
    /// </summary>
    private static string? CheckPointBelongsTo(PhysicalScreenPoint point, uint expectedProcess)
    {
        if (expectedProcess == 0 || ProgramOf(expectedProcess) is null)
        {
            return "the application this step was about has closed";
        }

        nint hit = WindowFromPoint(new NativePoint { X = point.X, Y = point.Y });
        uint underPoint = ProcessAt(point);
        if (underPoint == (uint)Environment.ProcessId)
        {
            return "Gander AI's own window is over the target";
        }

        return SameApplication(underPoint, expectedProcess)
            ? null
            : $"something else is now covering that spot on the screen ({Describe(hit)} instead of {ProgramOf(expectedProcess)})";
    }

    /// <summary>The same process, or another process of the same program.</summary>
    private static bool SameApplication(uint processId, uint expectedProcessId)
    {
        if (processId == 0 || expectedProcessId == 0)
        {
            return false;
        }

        return processId == expectedProcessId
            || (ProgramOf(processId) is { } program
                && string.Equals(program, ProgramOf(expectedProcessId), StringComparison.OrdinalIgnoreCase));
    }

    private static string? ProgramOf(uint processId)
    {
        try
        {
            using Process process = Process.GetProcessById((int)processId);
            return process.ProcessName;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Program and window class, for diagnostics. Never the window title, which is screen content.</summary>
    private static string Describe(nint window)
    {
        if (window == 0)
        {
            return "no window";
        }

        StringBuilder className = new(256);
        _ = GetClassName(window, className, className.Capacity);
        return $"{ProgramOf(ProcessOf(window)) ?? "unknown program"} {className}";
    }

    private static bool AnyModifierDown() =>
        NativeMethods.IsKeyDown(KeyChord.Control)
        || NativeMethods.IsKeyDown(KeyChord.Alt)
        || NativeMethods.IsKeyDown(KeyChord.Shift)
        || NativeMethods.IsKeyDown(KeyChord.Windows)
        || NativeMethods.IsKeyDown(0x5C);

    private static uint ProcessOf(nint window)
    {
        if (window == 0)
        {
            return 0;
        }

        GetWindowThreadProcessId(window, out uint processId);
        return processId;
    }

    private static string? Send(Input[] inputs)
    {
        uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
        return sent == inputs.Length
            ? null
            : $"Windows accepted only {sent} of {inputs.Length} input events (error {Marshal.GetLastPInvokeError()})";
    }

    private static Input Mouse(uint flags) => new()
    {
        Type = InputMouse,
        Data = new InputUnion { Mouse = new MouseInput { Flags = flags } }
    };

    private static Input Key(ushort virtualKey, bool up, bool extended) => new()
    {
        Type = InputKeyboard,
        Data = new InputUnion
        {
            Keyboard = new KeyboardInput
            {
                VirtualKey = virtualKey,
                Flags = (up ? KeyUp : 0) | (extended ? ExtendedKey : 0)
            }
        }
    };

    private static Input Unicode(char c, bool up) => new()
    {
        Type = InputKeyboard,
        Data = new InputUnion
        {
            Keyboard = new KeyboardInput
            {
                ScanCode = c,
                Flags = UnicodeKey | (up ? KeyUp : 0)
            }
        }
    };

    private const uint UnicodeKey = 0x0004;
    private const uint MouseWheel = 0x0800;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;
    private const int TokenElevationClass = 20;
    private const int AccessDenied = 5;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint access, bool inheritHandle, uint processId);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(nint process, uint access, out nint token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(nint token, int informationClass, out int information, int length, out int returnLength);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);
    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;
    private const uint MouseLeftDown = 0x0002;
    private const uint MouseLeftUp = 0x0004;
    private const uint MouseRightDown = 0x0008;
    private const uint MouseRightUp = 0x0010;
    private const uint KeyUp = 0x0002;
    private const uint ExtendedKey = 0x0001;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)]
        public MouseInput Mouse;

        [FieldOffset(0)]
        public KeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X;
        public int Y;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(NativePoint point);

    private const uint RootAncestor = 2;

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint window, StringBuilder className, int maximumCount);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
}
