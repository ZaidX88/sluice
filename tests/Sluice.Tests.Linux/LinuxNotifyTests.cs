using Sluice.Platform.Linux;

namespace Sluice.Tests;

/// <summary>Notifications (#178): Sluice's own icon when install.sh installed it, the theme's VPN icon otherwise; also
/// as the app icon when notify-send has <c>--app-icon</c> (libnotify 0.8.8 or later, #288).</summary>
public sealed class LinuxNotifyTests
{
    [Fact]
    public void An_installed_icon_is_used_without_tying_the_notification_to_the_desktop_entry()
    {
        Assert.Equal(
            ["--app-name=Sluice", "--urgency=normal", "--icon=sluice", "--app-icon=sluice", "Sluice is still running", "Rules keep applying."],
            LinuxPlatform.NotifyArguments("Sluice is still running", "Rules keep applying.", isError: false, iconInstalled: true,
                appIconOption: true));
    }

    [Fact]
    public void Without_the_icon_the_theme_icon_is_the_fallback()
    {
        Assert.Equal(
            ["--app-name=Sluice", "--urgency=normal", "--icon=network-vpn", "--app-icon=network-vpn", "Title", "Message"],
            LinuxPlatform.NotifyArguments("Title", "Message", isError: false, iconInstalled: false, appIconOption: true));
    }

    [Theory]
    [InlineData(true, "sluice")]
    [InlineData(false, "network-vpn")]
    public void Without_the_option_no_app_icon_is_passed(bool iconInstalled, string icon)
    {
        // notify-send before 0.8.8 stops at an unknown option without showing anything; its --icon sets the app icon anyway
        Assert.Equal(
            ["--app-name=Sluice", "--urgency=normal", $"--icon={icon}", "Title", "Message"],
            LinuxPlatform.NotifyArguments("Title", "Message", isError: false, iconInstalled, appIconOption: false));
    }

    // notify-send --help, its "Application Options" lines up to --category: 0.8.8 (Ubuntu 26.04) lists --app-icon,
    // 0.8.3 (Ubuntu 24.04) and 0.7.9 (Ubuntu 22.04) don't
    const string Help088 = """
        Application Options:
          -u, --urgency=LEVEL               Specifies the urgency level (low, normal, critical).
          -t, --expire-time=TIME            Specifies the timeout in milliseconds at which to expire the notification.
          -a, --app-name=APP_NAME           Specifies the app name for the notification
          -i, --icon=ICON                   Specifies an icon filename or stock icon to display.
          -n, --app-icon=ICON               Specifies an application icon filename or app icon name. The server may or may not display it.
          -c, --category=TYPE[,TYPE...]     Specifies the notification category.
        """;
    const string Help083 = """
        Application Options:
          -u, --urgency=LEVEL               Specifies the urgency level (low, normal, critical).
          -t, --expire-time=TIME            Specifies the timeout in milliseconds at which to expire the notification.
          -a, --app-name=APP_NAME           Specifies the app name for the icon
          -i, --icon=ICON                   Specifies an icon filename or stock icon to display.
          -c, --category=TYPE[,TYPE...]     Specifies the notification category.
        """;
    const string Help079 = """
        Application Options:
          -u, --urgency=LEVEL               Specifies the urgency level (low, normal, critical).
          -t, --expire-time=TIME            Specifies the timeout in milliseconds at which to expire the notification.
          -a, --app-name=APP_NAME           Specifies the app name for the icon
          -i, --icon=ICON[,ICON...]         Specifies an icon filename or stock icon to display.
          -c, --category=TYPE[,TYPE...]     Specifies the notification category.
        """;

    [Fact]
    public void The_app_icon_option_is_used_when_notify_send_lists_it()
    {
        Assert.True(LinuxPlatform.HasAppIcon(Help088));
        Assert.True(LinuxPlatform.HasAppIcon("  --app-icon=ICON   Specifies an application icon"));
    }

    [Theory]
    [InlineData(Help083)]
    [InlineData(Help079)]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("  -i, --icon=ICON   Specifies an icon; see also --app-icon in newer versions")]
    public void Without_the_listed_option_it_is_left_out(string? helpOutput)
    {
        Assert.False(LinuxPlatform.HasAppIcon(helpOutput));
    }

    [Theory]
    [InlineData(true, "--urgency=critical")]
    [InlineData(false, "--urgency=normal")]
    public void Errors_are_critical(bool isError, string urgency)
    {
        Assert.Equal(urgency, LinuxPlatform.NotifyArguments("t", "m", isError, iconInstalled: true, appIconOption: true)[1]);
    }

    [Fact]
    public void The_checked_path_and_name_match_what_install_sh_installs()
    {
        var repo = AppContext.BaseDirectory;
        while (repo is not null && !File.Exists(Path.Combine(repo, "Sluice.slnx"))) repo = Path.GetDirectoryName(repo);
        Assert.NotNull(repo);
        var install = File.ReadAllText(Path.Combine(repo, "packaging", "linux", "install.sh"));
        Assert.Contains(LinuxPlatform.InstalledIconPath, install);
        Assert.Contains("/usr/share/applications/sluice.desktop", install);
        Assert.Contains("Icon=sluice", File.ReadAllLines(Path.Combine(repo, "packaging", "linux", "sluice.desktop")));
    }
}
