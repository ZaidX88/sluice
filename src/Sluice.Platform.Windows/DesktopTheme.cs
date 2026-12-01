using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;

namespace Sluice.Platform.Windows;

/// <summary>
/// The app theme the signed-in user chose in Windows' settings (#267, #253's Coordination): <c>AppsUseLightTheme</c>
/// under <c>Software\Microsoft\Windows\CurrentVersion\Themes\Personalize</c>. Avalonia reads the theme with WinRT
/// <c>UISettings</c>, which answers for the account the process runs as; after "Restart as administrator" with another
/// administrator's password that is the other account's theme. So Sluice reads the value from the hive of the user
/// signed in to its own session: <c>HKCU</c> when that is Sluice's own account, otherwise <c>HKU\&lt;their SID&gt;</c>
/// (loaded while they are signed in; an elevated administrator may read it).
/// </summary>
internal static class DesktopTheme
{
    internal const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    internal const string ValueName = "AppsUseLightTheme";

    /// <summary>True dark, false light, null not known. Never throws.</summary>
    public static bool? Read()
    {
        try
        {
            var me = WindowsIdentity.GetCurrent().User;
            var user = SessionUserSid();
            if (user is null || user == me) return ReadFrom(Registry.CurrentUser, PersonalizeKey);
            return ReadFrom(Registry.Users, user.Value + @"\" + PersonalizeKey);
        }
        catch (Exception) { return null; }   // never throws: the app then leaves the theme to Avalonia
    }

    /// <summary>The choice stored under <paramref name="hive"/>\<paramref name="path"/>; null when the key or value is
    /// missing, unreadable or not a DWORD. Never throws.</summary>
    internal static bool? ReadFrom(RegistryKey hive, string path)
    {
        try
        {
            using var key = hive.OpenSubKey(path);
            return ToDark(key?.GetValue(ValueName));
        }
        catch (Exception) { return null; }
    }

    /// <summary><c>AppsUseLightTheme</c>: 0 dark, 1 light; anything else (missing, another type or number) null.</summary>
    internal static bool? ToDark(object? value) => value switch { 0 => true, 1 => false, _ => null };

    /// <summary>The user signed in to the Windows session Sluice runs in (Remote Desktop included), whichever account
    /// Sluice itself runs as; null when it can't be told (a service's session 0, no user). Never throws.</summary>
    internal static SecurityIdentifier? SessionUserSid()
    {
        try
        {
            var session = System.Diagnostics.Process.GetCurrentProcess().SessionId;
            var name = SessionString(session, WtsUserName);
            if (string.IsNullOrEmpty(name)) return null;
            var domain = SessionString(session, WtsDomainName);
            var account = new NTAccount(string.IsNullOrEmpty(domain) ? name : domain + @"\" + name);
            return (SecurityIdentifier)account.Translate(typeof(SecurityIdentifier));
        }
        catch (Exception) { return null; }
    }

    private const int WtsUserName = 5, WtsDomainName = 7;   // WTS_INFO_CLASS

    private static string? SessionString(int session, int infoClass)
    {
        if (!WTSQuerySessionInformationW(IntPtr.Zero, session, infoClass, out var buffer, out _)) return null;
        try { return Marshal.PtrToStringUni(buffer); }
        finally { WTSFreeMemory(buffer); }
    }

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WTSQuerySessionInformationW(IntPtr server, int sessionId, int infoClass, out IntPtr buffer, out int bytes);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);
}
