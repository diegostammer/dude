using Dude.Core.Platform;

namespace Dude.Core.Tests;

public class PlatformTests
{
    [Fact]
    [Feature("PLAT-0016", "PLAT-0045")]
    public void Linux_uses_xdg_defaults_under_home()
    {
        var paths = AppPaths.Resolve(new FakePlatform());
        paths.Config.ShouldBePath("/home/user/.config/dude");
        paths.Data.ShouldBePath("/home/user/.local/share/dude");
        paths.Cache.ShouldBePath("/home/user/.cache/dude");
        paths.Logs.ShouldBePath("/home/user/.local/state/dude/logs");
        paths.Plugins.ShouldBePath("/home/user/.local/share/dude/plugins");
        paths.SettingsFile.ShouldBePath("/home/user/.config/dude/settings.json");
        paths.VaultFile.ShouldBePath("/home/user/.config/dude/secrets.vault");
        paths.Portable.ShouldBeFalse();
    }

    [Fact]
    public void Linux_honours_xdg_variables()
    {
        var platform = new FakePlatform();
        platform.Environment["XDG_CONFIG_HOME"] = "/x/config";
        platform.Environment["XDG_DATA_HOME"] = "/x/data";
        platform.Environment["XDG_CACHE_HOME"] = "/x/cache";
        platform.Environment["XDG_STATE_HOME"] = "/x/state";
        var paths = AppPaths.Resolve(platform);
        paths.Config.ShouldBePath("/x/config/dude");
        paths.Data.ShouldBePath("/x/data/dude");
        paths.Cache.ShouldBePath("/x/cache/dude");
        paths.Logs.ShouldBePath("/x/state/dude/logs");
    }

    [Fact]
    public void Linux_ignores_empty_xdg_variables()
    {
        var platform = new FakePlatform();
        platform.Environment["XDG_CONFIG_HOME"] = string.Empty;
        AppPaths.Resolve(platform).Config.ShouldBePath("/home/user/.config/dude");
    }

    [Fact]
    public void Windows_uses_appdata_folders()
    {
        var platform = new FakePlatform { Os = OsFamily.Windows, HomeDirectory = "/users/u" };
        platform.Environment["APPDATA"] = "/roaming";
        platform.Environment["LOCALAPPDATA"] = "/local";
        var paths = AppPaths.Resolve(platform);
        paths.Config.ShouldBe(Path.Combine("/roaming", "DUDE"));
        paths.Cache.ShouldBe(Path.Combine("/local", "DUDE", "Cache"));
        paths.Logs.ShouldBe(Path.Combine("/local", "DUDE", "Logs"));
    }

    [Fact]
    public void Windows_falls_back_to_profile_folders()
    {
        var platform = new FakePlatform { Os = OsFamily.Windows, HomeDirectory = "/users/u" };
        var paths = AppPaths.Resolve(platform);
        paths.Config.ShouldBe(Path.Combine("/users/u", "AppData", "Roaming", "DUDE"));
        paths.Cache.ShouldBe(Path.Combine("/users/u", "AppData", "Local", "DUDE", "Cache"));
    }

    [Fact]
    public void MacOS_uses_library_folders()
    {
        var paths = AppPaths.Resolve(new FakePlatform { Os = OsFamily.MacOS, HomeDirectory = "/Users/u" });
        paths.Config.ShouldBePath("/Users/u/Library/Application Support/DUDE");
        paths.Cache.ShouldBePath("/Users/u/Library/Caches/DUDE");
        paths.Logs.ShouldBePath("/Users/u/Library/Logs/DUDE");
    }

    [Fact]
    [Feature("UIUX-0137")]
    public void Explicit_directory_wins_over_everything()
    {
        var platform = new FakePlatform();
        platform.Environment[AppPaths.HomeVariable] = "/env/home";
        platform.Files.Add("/opt/dude/dude.portable");
        var paths = AppPaths.Resolve(platform, "/explicit", portableFlag: true);
        paths.Config.ShouldBePath("/explicit/config");
        paths.Portable.ShouldBeFalse();
    }

    [Fact]
    [Feature("UIUX-0137")]
    public void Dude_home_variable_relocates_storage()
    {
        var platform = new FakePlatform();
        platform.Environment[AppPaths.HomeVariable] = "/env/home";
        AppPaths.Resolve(platform).Logs.ShouldBePath("/env/home/logs");
    }

    [Fact]
    [Feature("PLAT-0041")]
    public void Portable_flag_keeps_data_next_to_executable()
    {
        var paths = AppPaths.Resolve(new FakePlatform(), portableFlag: true);
        paths.Config.ShouldBePath("/opt/dude/dude-data/config");
        paths.Portable.ShouldBeTrue();
    }

    [Fact]
    [Feature("PLAT-0041")]
    public void Portable_marker_file_enables_portable_mode()
    {
        var platform = new FakePlatform();
        platform.Files.Add(Path.Combine("/opt/dude", AppPaths.PortableMarkerFile));
        AppPaths.Resolve(platform).Portable.ShouldBeTrue();
    }

    [Fact]
    public void EnsureCreated_creates_all_directories()
    {
        using var temp = new TempDir();
        var paths = AppPaths.Resolve(new FakePlatform(), temp.Path);
        paths.EnsureCreated();
        Directory.Exists(paths.Config).ShouldBeTrue();
        Directory.Exists(paths.Plugins).ShouldBeTrue();
        Directory.Exists(paths.Logs).ShouldBeTrue();
    }

    [Fact]
    public void Resolve_rejects_null_platform() =>
        Should.Throw<ArgumentNullException>(() => AppPaths.Resolve(null!));

    [Fact]
    public void Host_platform_reports_the_current_machine()
    {
        var host = new HostPlatform();
        host.AppDirectory.ShouldBe(AppContext.BaseDirectory);
        host.HomeDirectory.ShouldNotBeNullOrEmpty();
        host.GetEnvironmentVariable("PATH").ShouldNotBeNull();
        host.FileExists(typeof(HostPlatform).Assembly.Location).ShouldBeTrue();
        host.Os.ShouldBe(OperatingSystem.IsWindows() ? OsFamily.Windows : OperatingSystem.IsMacOS() ? OsFamily.MacOS : OsFamily.Linux);
    }
}
