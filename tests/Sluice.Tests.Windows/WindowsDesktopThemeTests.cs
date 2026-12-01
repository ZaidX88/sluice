using Microsoft.Win32;
using Sluice.Platform.Windows;

namespace Sluice.Tests;

/// <summary>The signed-in user's app theme (#267): <c>AppsUseLightTheme</c> read from their hive.</summary>
public class WindowsDesktopThemeTests
{
    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void A_value_gives_its_answer(int value, bool dark)
    {
        if (!OperatingSystem.IsWindows()) return;
        WithTempKey(key =>
        {
            key.root.SetValue(DesktopTheme.ValueName, value, RegistryValueKind.DWord);
            Assert.Equal(dark, DesktopTheme.ReadFrom(Registry.CurrentUser, key.path));
        });
    }

    [Fact]
    public void A_missing_value_or_key_gives_null()
    {
        if (!OperatingSystem.IsWindows()) return;
        WithTempKey(key =>
        {
            Assert.Null(DesktopTheme.ReadFrom(Registry.CurrentUser, key.path));                     // key, no value
            Assert.Null(DesktopTheme.ReadFrom(Registry.CurrentUser, key.path + @"\missing"));       // no key
            key.root.SetValue(DesktopTheme.ValueName, "0", RegistryValueKind.String);
            Assert.Null(DesktopTheme.ReadFrom(Registry.CurrentUser, key.path));                     // not a DWORD
        });
    }

    [Theory]
    [InlineData(2)]
    [InlineData(-1)]
    [InlineData(null)]
    public void Other_values_give_null(int? value) => Assert.Null(DesktopTheme.ToDark(value));

    [Fact]
    public void The_session_user_is_an_account()
    {
        if (!OperatingSystem.IsWindows()) return;
        // A test run without a signed-in user (a service, session 0) gives null; otherwise it's that user's account SID.
        if (DesktopTheme.SessionUserSid() is { } sid) Assert.True(sid.IsAccountSid());
    }

    [Fact]
    public void Reading_never_throws() => _ = DesktopTheme.Read();

    private static void WithTempKey(Action<(RegistryKey root, string path)> test)
    {
        var path = @"Software\Sluice.Tests\theme-" + Guid.NewGuid().ToString("N");
        using var root = Registry.CurrentUser.CreateSubKey(path);
        try { test((root, path)); }
        finally { Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false); }
    }
}
