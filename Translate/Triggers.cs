using System.Diagnostics;

namespace Local_KI_Translate;

internal enum TriggerKind { CtrlCC, Hotkey, Click }

/// <summary>
/// Globale Auslöser für „markierten Text übersetzen“:
/// <list type="bullet">
/// <item>Strg+C+C – Tastatur-Hook: Strg halten, C zweimal innerhalb des Zeitfensters (das Programm kopiert selbst).</item>
/// <item>Tastenkürzel – RegisterHotKey.</item>
/// <item>Taste + Rechts-/Mittelklick – Maus-Hook: der Klick wird geschluckt, das Kontextmenü des Programms erscheint nicht.</item>
/// </list>
/// Die Hooks laufen im UI-Thread (brauchen dessen Nachrichtenschleife) und kehren sofort zurück; die eigentliche Arbeit
/// wird per <see cref="SynchronizationContext.Post"/> nachgereicht.
/// </summary>
internal sealed class Triggers : NativeWindow, IDisposable
{
    private const int HotkeyId = 0x5A17;

    /// <summary>Hat das letzte Einrichten das Tastenkürzel registrieren können?</summary>
    public static bool HotkeyOk { get; private set; } = true;

    /// <summary>Auslöser, Mausposition, Vordergrundfenster beim Auslösen.</summary>
    public event Action<TriggerKind, Point, IntPtr>? Fired;

    private readonly SynchronizationContext ui;
    private readonly Native.HookProc keyboardProc, mouseProc;   // als Felder halten, sonst räumt der GC sie weg
    private IntPtr keyboardHook, mouseHook;
    private bool hotkeyActive;
    private Settings settings = new();
    private HashSet<string> exclusions = new();

    // Strg+C+C
    private long lastC;
    private bool cReleased = true;

    // Taste + Klick: der zugehörige „Loslassen“-Klick wird auch geschluckt
    private int swallowUp;

    public Triggers()
    {
        ui = SynchronizationContext.Current ?? throw new InvalidOperationException("Triggers im UI-Thread anlegen.");
        keyboardProc = OnKeyboard;
        mouseProc = OnMouse;
        CreateHandle(new CreateParams { Caption = "Local_KI_Translate_Triggers" });
    }

    /// <summary>Hooks und Kürzel nach den Einstellungen (neu) einrichten.</summary>
    public void Configure(Settings s)
    {
        settings = s;
        exclusions = s.ExclusionList;
        IntPtr module = Native.GetModuleHandle(null);

        if (s.CtrlCCEnabled && keyboardHook == IntPtr.Zero) keyboardHook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, keyboardProc, module, 0);
        if (!s.CtrlCCEnabled && keyboardHook != IntPtr.Zero) { Native.UnhookWindowsHookEx(keyboardHook); keyboardHook = IntPtr.Zero; }

        if (s.ClickEnabled && mouseHook == IntPtr.Zero) mouseHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, mouseProc, module, 0);
        if (!s.ClickEnabled && mouseHook != IntPtr.Zero) { Native.UnhookWindowsHookEx(mouseHook); mouseHook = IntPtr.Zero; }

        if (hotkeyActive) { Native.UnregisterHotKey(Handle, HotkeyId); hotkeyActive = false; }
        HotkeyOk = true;
        if (s.HotkeyEnabled && (s.Hotkey & Keys.KeyCode) != Keys.None)
        {
            uint mods = Native.MOD_NOREPEAT;
            if (s.Hotkey.HasFlag(Keys.Control)) mods |= Native.MOD_CONTROL;
            if (s.Hotkey.HasFlag(Keys.Alt)) mods |= Native.MOD_ALT;
            if (s.Hotkey.HasFlag(Keys.Shift)) mods |= Native.MOD_SHIFT;
            hotkeyActive = Native.RegisterHotKey(Handle, HotkeyId, mods, (uint)(s.Hotkey & Keys.KeyCode));
            HotkeyOk = hotkeyActive;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_HOTKEY && (int)m.WParam == HotkeyId)
        {
            IntPtr window = Native.GetForegroundWindow();
            if (Allowed(window)) Fired?.Invoke(TriggerKind.Hotkey, Cursor.Position, window);
            return;
        }
        base.WndProc(ref m);
    }

    /// <summary>Nicht im eigenen Programm und nicht in Programmen aus der Ausnahmeliste.</summary>
    private bool Allowed(IntPtr window)
    {
        if (window == IntPtr.Zero) return false;
        if (Native.ProcessId(window) == Environment.ProcessId) return false;
        return exclusions.Count == 0 || !exclusions.Contains(Native.ProcessName(window));
    }

    private IntPtr OnKeyboard(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var k = System.Runtime.InteropServices.Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
            int msg = (int)wParam;
            bool injected = (k.flags & Native.LLKHF_INJECTED) != 0;
            if (!injected)
            {
                if (k.vkCode == Native.VK_C && msg is Native.WM_KEYDOWN or Native.WM_SYSKEYDOWN)
                {
                    bool ctrlOnly = Native.IsDown(Native.VK_CONTROL) && !Native.IsDown(Native.VK_MENU)
                                    && !Native.IsDown(Native.VK_SHIFT) && !Native.IsDown(Native.VK_LWIN) && !Native.IsDown(Native.VK_RWIN);
                    if (ctrlOnly && cReleased)
                    {
                        long now = Stopwatch.GetTimestamp();
                        if (lastC != 0 && Stopwatch.GetElapsedTime(lastC, now).TotalMilliseconds <= settings.CtrlCCWindowMs)
                        {
                            lastC = 0;
                            Point mouse = Cursor.Position;
                            ui.Post(_ =>
                            {
                                IntPtr window = Native.GetForegroundWindow();
                                if (Allowed(window)) Fired?.Invoke(TriggerKind.CtrlCC, mouse, window);
                            }, null);
                        }
                        else lastC = now;
                    }
                    else if (!ctrlOnly) lastC = 0;
                    cReleased = false;
                }
                else if (k.vkCode == Native.VK_C && msg is Native.WM_KEYUP or Native.WM_SYSKEYUP)
                {
                    cReleased = true;
                }
                else if (msg is Native.WM_KEYDOWN or Native.WM_SYSKEYDOWN && k.vkCode is not (0xA2 or 0xA3 or Native.VK_CONTROL))
                {
                    lastC = 0;   // andere Taste dazwischen (außer Strg selbst) → kein Strg+C+C
                }
                else if (msg is Native.WM_KEYUP or Native.WM_SYSKEYUP && k.vkCode is 0xA2 or 0xA3 or Native.VK_CONTROL)
                {
                    lastC = 0;   // Strg losgelassen
                }
            }
        }
        return Native.CallNextHookEx(keyboardHook, code, wParam, lParam);
    }

    private IntPtr OnMouse(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            int msg = (int)wParam;
            var m = System.Runtime.InteropServices.Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
            bool injected = (m.flags & Native.LLMHF_INJECTED) != 0;
            if (swallowUp != 0 && msg == swallowUp)
            {
                swallowUp = 0;
                return 1;
            }
            int down = settings.ClickButton == ClickButton.Middle ? Native.WM_MBUTTONDOWN : Native.WM_RBUTTONDOWN;
            if (!injected && msg == down && ModifierDown())
            {
                IntPtr window = Native.GetForegroundWindow();
                if (Allowed(window))
                {
                    swallowUp = settings.ClickButton == ClickButton.Middle ? Native.WM_MBUTTONUP : Native.WM_RBUTTONUP;
                    Point point = m.pt;
                    ui.Post(_ => Fired?.Invoke(TriggerKind.Click, point, window), null);
                    return 1;   // Klick schlucken: kein Kontextmenü des Programms
                }
            }
        }
        return Native.CallNextHookEx(mouseHook, code, wParam, lParam);
    }

    private bool ModifierDown()
    {
        bool alt = Native.IsDown(Native.VK_MENU), ctrl = Native.IsDown(Native.VK_CONTROL), shift = Native.IsDown(Native.VK_SHIFT);
        return settings.ClickModifier switch
        {
            ModifierKey.Alt => alt && !ctrl && !shift,
            ModifierKey.Ctrl => ctrl && !alt && !shift,
            _ => shift && !alt && !ctrl,
        };
    }

    public void Dispose()
    {
        if (keyboardHook != IntPtr.Zero) Native.UnhookWindowsHookEx(keyboardHook);
        if (mouseHook != IntPtr.Zero) Native.UnhookWindowsHookEx(mouseHook);
        if (hotkeyActive) Native.UnregisterHotKey(Handle, HotkeyId);
        keyboardHook = mouseHook = IntPtr.Zero;
        DestroyHandle();
    }
}
