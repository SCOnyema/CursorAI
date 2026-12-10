using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using GanderAI.App.Capture;

namespace GanderAI.App.Automation;

/// <summary>
/// Reads window contents through Windows UI Automation.
/// </summary>
/// <remarks>
/// Measured 2026-10-12 on the development machine:
///   FromHandle plus a full descendant walk of Notepad: 45 elements, 33 named, about 150 ms.
///   The same against an Electron window: three window-chrome buttons and nothing else.
///   Locating a window by enumerating the desktop's children: 1795 ms, which is why the
///   foreground window handle Gander AI already captures is used instead.
///   First UI Automation call in a process costs about 130 ms of COM warm-up; later calls 5-7 ms.
///
/// Measured 2026-12-04: once awake, VS Code exposed 3,786 elements, Edge 274 and Chrome 465,
/// but Gander AI had seen 8 for Edge during a task. Chromium-based applications build their
/// accessibility tree only once something asks, and drop it again when nothing has for a
/// while, so the first read after a pause sees little more than the window frame. Hence
/// <see cref="Prime"/>, called as soon as a screenshot is taken, and one retry for a
/// Chromium window that still looks asleep.
///
/// Properties are fetched in one cached request rather than one cross-process call per
/// element, and the cap is high enough for every on-screen control: the old cap kept the first
/// 400 in tree order, which in VS Code need not include the one a target is on. It is not much
/// faster, since walking the tree dominates (VS Code: 3,899 elements, 404 on screen, 1.9 s),
/// which is why the read runs off the UI thread and is started early by <see cref="Prime"/>.
///
/// Every read is defensive: elements disappear between being enumerated and being inspected,
/// which surfaces as COM exceptions that must not reach the user.
/// </remarks>
internal sealed class UiAutomationElementSource : IUiElementSource
{
    /// <summary>
    /// Upper bound on elements kept. Large enough for an editor such as VS Code, whose
    /// controls run to thousands; cheap now that properties arrive in one cached request.
    /// </summary>
    internal const int MaximumElements = 5000;

    /// <summary>Fewer elements than this from a Chromium window means its tree is still asleep.</summary>
    internal const int ColdChromiumThreshold = 20;

    private static readonly TimeSpan ChromiumWakeDelay = TimeSpan.FromMilliseconds(500);

    public IReadOnlyList<UiElement> GetElements(nint windowHandle)
    {
        IReadOnlyList<UiElement> elements = Read(windowHandle);

        if (elements.Count < ColdChromiumThreshold && IsChromium(windowHandle))
        {
            // The read above woke it; give it a moment to build the tree, then look again.
            Thread.Sleep(ChromiumWakeDelay);
            IReadOnlyList<UiElement> retried = Read(windowHandle);
            Console.WriteLine(
                $"UI Automation: Chromium window was asleep ({elements.Count} elements); "
                + $"{retried.Count} after waking it.");
            return retried;
        }

        return elements;
    }

    /// <summary>
    /// Asks a window for its tree without waiting for the answer, so a Chromium application
    /// has built it by the time guidance needs it. Runs in the background; never throws.
    /// </summary>
    public void Prime(nint windowHandle)
    {
        if (windowHandle == 0 || !IsChromium(windowHandle))
        {
            return;
        }

        _ = Task.Run(() => Read(windowHandle));
    }

    private static bool IsChromium(nint windowHandle) =>
        NativeMethods.GetWindowClassName(windowHandle) == "Chrome_WidgetWin_1";

    private static IReadOnlyList<UiElement> Read(nint windowHandle)
    {
        if (windowHandle == 0)
        {
            return [];
        }

        try
        {
            AutomationElement? window = AutomationElement.FromHandle(windowHandle);
            if (window is null)
            {
                return [];
            }

            CacheRequest cache = new()
            {
                AutomationElementMode = AutomationElementMode.None,
                TreeScope = TreeScope.Element
            };
            cache.Add(AutomationElement.NameProperty);
            cache.Add(AutomationElement.ControlTypeProperty);
            cache.Add(AutomationElement.BoundingRectangleProperty);
            cache.Add(AutomationElement.IsOffscreenProperty);
            cache.Add(AutomationElement.IsEnabledProperty);

            AutomationElementCollection found;
            using (cache.Activate())
            {
                found = window.FindAll(TreeScope.Descendants, System.Windows.Automation.Condition.TrueCondition);
            }

            List<UiElement> elements = [];
            foreach (AutomationElement element in found)
            {
                if (elements.Count >= MaximumElements)
                {
                    break;
                }

                if (TryRead(element) is { } read)
                {
                    elements.Add(read);
                }
            }

            return elements;
        }
        catch (Exception exception) when (exception is ElementNotAvailableException
            or InvalidOperationException
            or System.Runtime.InteropServices.COMException
            or TimeoutException)
        {
            // A window that closed mid-walk, or a provider that refuses to answer. Guidance
            // falls back to the model's own coordinates.
            Debug.WriteLine($"UI Automation read failed: {exception.GetType().Name}: {exception.Message}");
            return [];
        }
    }

    private static UiElement? TryRead(AutomationElement element)
    {
        try
        {
            AutomationElement.AutomationElementInformation info = element.Cached;
            if (info.IsOffscreen)
            {
                return null;
            }

            Rect rect = info.BoundingRectangle;
            if (rect.IsEmpty || rect.Width < 1 || rect.Height < 1
                || double.IsInfinity(rect.Width) || double.IsInfinity(rect.Height))
            {
                return null;
            }

            return new UiElement(
                info.Name ?? string.Empty,
                info.ControlType?.ProgrammaticName?.Replace("ControlType.", string.Empty) ?? string.Empty,
                new PhysicalScreenBounds(
                    (int)Math.Round(rect.X),
                    (int)Math.Round(rect.Y),
                    (int)Math.Round(rect.Width),
                    (int)Math.Round(rect.Height)),
                info.IsEnabled);
        }
        catch (Exception exception) when (exception is ElementNotAvailableException
            or InvalidOperationException
            or System.Runtime.InteropServices.COMException)
        {
            // Normal: the element went away, or a provider did not supply a cached property.
            return null;
        }
    }
}
