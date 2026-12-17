using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace GtaRadio.Windows;

internal sealed class ControllerRadioControls : IDisposable
{
    private const ushort Left = 0x0004;
    private const ushort Y = 0x8000;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private readonly Action _radioOff;
    private readonly Action _park;
    private int _controller = -1;
    private ushort _buttons;
    private long? _lastLeft;
    private long? _lastY;

    internal ControllerRadioControls(Action radioOff, Action park)
    {
        _radioOff = radioOff;
        _park = park;
        _timer.Tick += Poll;
    }

    internal void SetEnabled(bool enabled)
    {
        if (enabled == _timer.IsEnabled) return;
        if (enabled) _timer.Start();
        else
        {
            _timer.Stop();
            ResetController();
        }
    }

    private void Poll(object? sender, EventArgs e)
    {
        try
        {
            if (_controller >= 0 && XInputGetState(_controller, out var current) == 0)
            {
                var pressed = (ushort)(current.Buttons & ~_buttons);
                _buttons = current.Buttons;
                var now = Stopwatch.GetTimestamp();
                if ((pressed & Left) != 0 && IsDoublePress(ref _lastLeft, now)) _radioOff();
                if ((pressed & Y) != 0 && IsDoublePress(ref _lastY, now)) _park();
                return;
            }

            ResetController();
            for (var index = 0; index < 4; index++)
            {
                if (XInputGetState(index, out var state) != 0) continue;
                _controller = index;
                _buttons = state.Buttons;
                break;
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            _timer.Stop();
        }
    }

    private static bool IsDoublePress(ref long? previous, long now)
    {
        var doublePress = previous is long last && now - last <= Stopwatch.Frequency * 350 / 1000;
        previous = doublePress ? null : now;
        return doublePress;
    }

    private void ResetController()
    {
        _controller = -1;
        _buttons = 0;
        _lastLeft = null;
        _lastY = null;
    }

    public void Dispose() => _timer.Stop();

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputState
    {
        internal uint Packet;
        internal ushort Buttons;
        internal byte LeftTrigger, RightTrigger;
        internal short LeftX, LeftY, RightX, RightY;
    }

    [DllImport("xinput1_4.dll")]
    private static extern uint XInputGetState(int index, out XInputState state);
}
