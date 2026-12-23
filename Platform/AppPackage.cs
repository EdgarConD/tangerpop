using System.IO;
using System.Runtime.InteropServices;

namespace ChineseView.Platform;

/// <summary>The package of the Microsoft Store. The copy of the installer has none.</summary>
public static class AppPackage
{
    private const int Success = 0;

    /// <summary>The name of the package, or null in the copy of the installer.</summary>
    public static string? FamilyName { get; } = ReadFamilyName();

    /// <summary>
    /// A folder for the files that another program has to open. Windows hides from the others what a package
    /// writes in the usual one.
    /// </summary>
    public static string SharedTempPath => FamilyName is null
        ? Path.GetTempPath()
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", FamilyName, "TempState");

    private static string? ReadFamilyName()
    {
        // Enough for any name: the limit of Windows is 64.
        var length = 256u;
        var name = new char[length];
        return GetCurrentPackageFamilyName(ref length, name) == Success ? new string(name, 0, (int)length - 1) : null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFamilyName(ref uint length, [Out] char[] name);
}
