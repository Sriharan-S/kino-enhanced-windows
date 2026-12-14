using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Kino;

/// <summary>
/// HKEY_CURRENT_USER for Open with (<see cref="Kino.Core.Shell.OpenWithRegistration"/>): no administrator rights needed.
/// Only the portable copy's About writes here, when asked; the tests use a dictionary instead.
/// </summary>
internal sealed partial class WindowsUserRegistry : Kino.Core.Shell.IUserRegistry
{
    public string? GetString(string key, string? name)
    {
        using var k = Registry.CurrentUser.OpenSubKey(key);
        return k?.GetValue(name) as string;
    }

    public void SetString(string key, string? name, string value)
    {
        using var k = Registry.CurrentUser.CreateSubKey(key);
        k.SetValue(name ?? "", value, RegistryValueKind.String);
    }

    public void SetNone(string key, string name)
    {
        using var k = Registry.CurrentUser.CreateSubKey(key);
        k.SetValue(name, Array.Empty<byte>(), RegistryValueKind.None);
    }

    public void DeleteValue(string key, string name)
    {
        using var k = Registry.CurrentUser.OpenSubKey(key, writable: true);
        k?.DeleteValue(name, throwOnMissingValue: false);
    }

    public void DeleteTree(string key) => Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false);

    public void DeleteIfEmpty(string key)
    {
        using (var k = Registry.CurrentUser.OpenSubKey(key))
        {
            if (k is null || k.ValueCount > 0 || k.SubKeyCount > 0) return;
        }
        Registry.CurrentUser.DeleteSubKey(key, throwOnMissingSubKey: false);
    }

    /// <summary>Tells Explorer the file associations changed (Open with and Default apps read them again).</summary>
    public static void NotifyShell() => SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, IntPtr.Zero, IntPtr.Zero);

    private const int SHCNE_ASSOCCHANGED = 0x08000000;
    private const uint SHCNF_IDLIST = 0;

    [LibraryImport("shell32.dll")]
    private static partial void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
