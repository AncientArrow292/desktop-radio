using System.Runtime.InteropServices;
using System.Windows.Interop;
using GtaRadio.Core;
using Forms = System.Windows.Forms;

namespace GtaRadio.Windows;

internal sealed class GlobalInputController : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const int SelectorHotkey = 1;
    private const int PowerHotkey = 2;
    private const int PreviousStationHotkey = 3;
    private const int NextStationHotkey = 4;
    private const int CancelSelectorHotkey = 5;
    private const int LeftArrowHotkey = 6;
    private const int RightArrowHotkey = 7;
    private const uint Alt = 0x0001;
    private const uint Ctrl = 0x0002;
    private const uint Shift = 0x0004;
    private const uint NoRepeat = 0x4000;
    private const uint RadioModifiers = Alt | Ctrl | Shift;
    private const int PresetHotkeyBase = 100;

    private readonly HwndSource _messages;
    private readonly RadioOverlayWindow _overlay;
    private readonly Dictionary<int, string> _presetStations = new();

    public GlobalInputController(RadioOverlayWindow overlay)
    {
        _overlay = overlay;
        _messages = new HwndSource(new HwndSourceParameters("GtaRadio.Hotkeys") { WindowStyle = 0 });
        _messages.AddHook(OnWindowMessage);
        const uint modifiers = RadioModifiers | NoRepeat;
        SelectorAvailable = RegisterHotKey(_messages.Handle, SelectorHotkey, modifiers, (uint)Forms.Keys.R);
        PowerAvailable = RegisterHotKey(_messages.Handle, PowerHotkey, modifiers, (uint)Forms.Keys.O);
        RegisterHotKey(_messages.Handle, PreviousStationHotkey, RadioModifiers, (uint)Forms.Keys.Left);
        RegisterHotKey(_messages.Handle, NextStationHotkey, RadioModifiers, (uint)Forms.Keys.Right);
        _overlay.SessionChanged += OnSelectorSessionChanged;
    }

    public bool SelectorAvailable { get; }
    public bool PowerAvailable { get; }

    public IReadOnlyList<int> SetPresets(IEnumerable<RadioLibrary.RadioPreset> presets)
    {
        foreach (var id in _presetStations.Keys) UnregisterHotKey(_messages.Handle, id);
        _presetStations.Clear();
        var unavailable = new List<int>();
        foreach (var preset in presets)
        {
            if (!RadioLibrary.ShortcutKeys.Contains(preset.Key) || preset.Slot < 1 || preset.Slot > RadioLibrary.PresetCount)
                continue;
            var id = PresetHotkeyBase + preset.Slot;
            if (Enum.TryParse<Forms.Keys>(preset.Key, out var key) &&
                RegisterHotKey(_messages.Handle, id, RadioModifiers | NoRepeat, (uint)key))
                _presetStations[id] = preset.StationId;
            else
                unavailable.Add(preset.Slot);
        }
        return unavailable;
    }

    public void Dispose()
    {
        if (_messages.IsDisposed)
        {
            return;
        }

        if (SelectorAvailable)
        {
            UnregisterHotKey(_messages.Handle, SelectorHotkey);
        }
        if (PowerAvailable)
        {
            UnregisterHotKey(_messages.Handle, PowerHotkey);
        }
        UnregisterHotKey(_messages.Handle, PreviousStationHotkey);
        UnregisterHotKey(_messages.Handle, NextStationHotkey);
        _overlay.SessionChanged -= OnSelectorSessionChanged;
        UnregisterSelectorControls();
        foreach (var id in _presetStations.Keys) UnregisterHotKey(_messages.Handle, id);
        _messages.RemoveHook(OnWindowMessage);
        _messages.Dispose();
    }

    private void OnSelectorSessionChanged(object? sender, EventArgs e)
    {
        if (_overlay.IsSessionActive)
        {
            RegisterHotKey(_messages.Handle, LeftArrowHotkey, 0, (uint)Forms.Keys.Left);
            RegisterHotKey(_messages.Handle, RightArrowHotkey, 0, (uint)Forms.Keys.Right);
            RegisterHotKey(_messages.Handle, CancelSelectorHotkey, RadioModifiers | NoRepeat, (uint)Forms.Keys.Escape);
        }
        else
        {
            UnregisterSelectorControls();
        }
    }

    private void UnregisterSelectorControls()
    {
        UnregisterHotKey(_messages.Handle, CancelSelectorHotkey);
        UnregisterHotKey(_messages.Handle, LeftArrowHotkey);
        UnregisterHotKey(_messages.Handle, RightArrowHotkey);
    }

    private IntPtr OnWindowMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WmHotkey)
        {
            if (_presetStations.TryGetValue(wParam.ToInt32(), out var station))
            {
                handled = true;
                _overlay.TunePreset(station);
                return IntPtr.Zero;
            }
            switch (wParam.ToInt32())
            {
                case SelectorHotkey:
                    handled = true;
                    _overlay.ToggleSelectorFromShortcut(GetForegroundWindow());
                    break;
                case PowerHotkey:
                    handled = true;
                    _overlay.ToggleRadioFromShortcut();
                    break;
                case PreviousStationHotkey:
                    handled = true;
                    _overlay.MoveSelectionFromShortcut(-1);
                    break;
                case NextStationHotkey:
                    handled = true;
                    _overlay.MoveSelectionFromShortcut(1);
                    break;
                case LeftArrowHotkey:
                    handled = true;
                    _overlay.MoveSelection(-1);
                    break;
                case RightArrowHotkey:
                    handled = true;
                    _overlay.MoveSelection(1);
                    break;
                case CancelSelectorHotkey:
                    handled = true;
                    _overlay.CancelSession();
                    break;
            }
        }

        return IntPtr.Zero;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr window, int id);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
}
