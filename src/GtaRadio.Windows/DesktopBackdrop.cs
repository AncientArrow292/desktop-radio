using System.Runtime.InteropServices;

namespace GtaRadio.Windows;

internal static class DesktopBackdrop
{
    private const int AccentPolicyAttribute = 19;
    private const int BlurBehind = 3;
    private const int UseGradientColor = 2;
    private const uint BlurTint = 0x20181410; // ABGR, with a light tint over the live backdrop.

    public static void SetBlur(IntPtr window, bool enabled)
    {
        var policy = enabled
            ? new AccentPolicy { State = BlurBehind, Flags = UseGradientColor, GradientColor = BlurTint }
            : new AccentPolicy();
        var size = Marshal.SizeOf<AccentPolicy>();
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(policy, buffer, false);
            var attribute = new CompositionAttribute
            {
                Attribute = AccentPolicyAttribute,
                Data = buffer,
                Size = (UIntPtr)(uint)size
            };
            SetWindowCompositionAttribute(window, ref attribute);
        }
        catch (EntryPointNotFoundException)
        {
            // The selector still works on its own when the system does not provide this effect.
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy
    {
        public int State;
        public int Flags;
        public uint GradientColor;
        public int Animation;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CompositionAttribute
    {
        public int Attribute;
        public IntPtr Data;
        public UIntPtr Size;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowCompositionAttribute(IntPtr window, ref CompositionAttribute attribute);
}
