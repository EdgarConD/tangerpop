using System.ComponentModel;
using System.Runtime.InteropServices;
using ChineseView.Models;
using ChineseView.Platform;

namespace ChineseView.Services;

public sealed class MouseService
{
    public ScreenPoint GetCursorPosition()
    {
        if (!NativeMethods.GetPhysicalCursorPos(out var point))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        return new ScreenPoint(point.X, point.Y);
    }
}
