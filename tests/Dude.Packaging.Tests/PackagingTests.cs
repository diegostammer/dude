using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text.RegularExpressions;

namespace Dude.Packaging.Tests;

/// <summary>Checks the packaging definitions for every operating system and architecture.</summary>
public class PackagingDefinitionTests
{
    internal static readonly string Root = FindRoot();

    internal static readonly string[] Runtimes = ["win-x64", "win-x86", "win-arm64", "osx-x64", "osx-arm64", "linux-x64", "linux-arm64"];

    internal static string Read(string relative) => File.ReadAllText(Path.Combine(Root, relative));

    [Fact]
    [Feature("UIUX-0094", "PLAT-0007", "PLAT-0056", "PLAT-0057")]
    public void Ci_builds_tests_and_launches_every_runtime_on_its_own_os_and_cpu()
    {
        var ci = Read(".github/workflows/ci.yml");
        foreach (var rid in Runtimes)
        {
            ci.ShouldContain($"rid: {rid}", customMessage: rid);
        }

        // Native runners: x64 and ARM64 for Windows, macOS (Apple Silicon and Intel) and Linux.
        foreach (var runner in new[] { "windows-latest", "windows-11-arm", "macos-15", "macos-15-intel", "ubuntu-24.04", "ubuntu-24.04-arm" })
        {
            ci.ShouldContain(runner);
        }

        ci.ShouldContain("--screenshot");
        ci.ShouldContain("packaging/build.sh");
    }

    [Fact]
    [Feature("PLAT-0028", "PLAT-0037", "PLAT-0007")]
    public void Linux_packages_declare_their_runtime_libraries_for_each_format()
    {
        var nfpm = Read("packaging/linux/nfpm.yaml.in");
        foreach (var dep in new[] { "libice6", "libsm6", "libx11-6", "libfontconfig1", "libICE", "libSM", "libice", "libsm", "icu", "libicu" })
        {
            nfpm.ShouldContain(dep);
        }

        nfpm.ShouldContain("deb:");
        nfpm.ShouldContain("rpm:");
        nfpm.ShouldContain("archlinux:");
        nfpm.ShouldContain("/usr/share/applications/@APPID@.desktop");
        nfpm.ShouldContain("/usr/share/metainfo/@APPID@.metainfo.xml");
        var build = Read("packaging/build.sh");
        foreach (var packager in new[] { "deb", "rpm", "archlinux" })
        {
            build.ShouldContain(packager);
        }
    }

    [Fact]
    [Feature("PLAT-0047")]
    public void AppImage_and_Flatpak_use_one_app_id_and_the_desktop_entry()
    {
        const string AppId = "io.github.diegostammer.Dude";
        Read("packaging/build.sh").ShouldContain("appimagetool");
        File.Exists(Path.Combine(Root, "packaging/linux/AppRun")).ShouldBeTrue();
        var flatpak = Read($"packaging/flatpak/{AppId}.yml");
        flatpak.ShouldContain($"app-id: {AppId}");
        flatpak.ShouldContain("--talk-name=org.freedesktop.secrets");
        Read($"packaging/linux/{AppId}.metainfo.xml").ShouldContain($"<id>{AppId}</id>");
        var desktop = Read($"packaging/linux/{AppId}.desktop");
        desktop.ShouldContain($"Icon={AppId}");
        desktop.ShouldContain("Categories=Development;Database;");
        Read(".github/workflows/ci.yml").ShouldContain("flatpak-builder");
    }

    [Fact]
    [Feature("PLAT-0007", "PLAT-0037")]
    public void Arch_users_get_an_aur_package_for_both_architectures()
    {
        var pkgbuild = Read("packaging/aur/PKGBUILD");
        pkgbuild.ShouldContain("arch=('x86_64' 'aarch64')");
        pkgbuild.ShouldContain("license=('GPL-3.0-or-later')");
        pkgbuild.ShouldContain("libice");
        Read(".github/workflows/ci.yml").ShouldContain("makepkg");
    }

    [Fact]
    [Feature("PLAT-0037", "PLAT-0028", "PLAT-0051", "PLAT-0007")]
    public void Package_manager_manifests_cover_windows_and_macos_architectures()
    {
        var winget = Read("packaging/windows/winget/io.github.diegostammer.Dude.yaml");
        foreach (var arch in new[] { "x64", "x86", "arm64" })
        {
            winget.ShouldContain($"Architecture: {arch}");
        }

        Read("packaging/windows/scoop/dude.json").ShouldContain("\"arm64\"");
        Read("packaging/windows/chocolatey/tools/chocolateyinstall.ps1").ShouldContain("Url64bit");
        var cask = Read("packaging/homebrew/dude.rb");
        cask.ShouldContain("arch arm: \"arm64\", intel: \"x64\"");
        cask.ShouldContain("app \"DUDE.app\"");
        // Native installers per OS stand in for an installer with optional workloads.
        var ci = Read(".github/workflows/ci.yml");
        ci.ShouldContain("vpk pack");
        ci.ShouldContain("-setup.exe"); // each Windows installer is named per runtime, next to the other packages
        ci.ShouldContain("hdiutil");
    }

    [Fact]
    [Feature("PLAT-0037")]
    public void Release_manifests_are_filled_with_version_and_checksums()
    {
        var temp = Directory.CreateTempSubdirectory("dude-manifests");
        try
        {
            var packages = Directory.CreateDirectory(Path.Combine(temp.FullName, "packages"));
            foreach (var name in new[] { "win-x64.zip", "win-x86.zip", "win-arm64.zip", "win-x64-portable.zip", "win-x86-portable.zip",
                "win-arm64-portable.zip", "osx-arm64.dmg", "osx-x64.dmg", "linux-x64.tar.gz", "linux-arm64.tar.gz" })
            {
                File.WriteAllText(Path.Combine(packages.FullName, $"dude-9.9.9-{name}"), name);
            }

            var out_ = Path.Combine(temp.FullName, "manifests");
            Run("python3", ["-I", Path.Combine(Root, "scripts/release-manifests.py"), "9.9.9", packages.FullName, out_]).ShouldBe(0);
            var all = string.Join("\n", Directory.GetFiles(out_, "*", SearchOption.AllDirectories).Select(File.ReadAllText));
            all.ShouldNotContain("@VERSION@");
            all.ShouldNotContain("MISSING-");
            all.ShouldContain("9.9.9");
            File.ReadAllText(Path.Combine(out_, "aur/PKGBUILD")).ShouldContain("pkgver=9.9.9");
            Regex.Matches(all, "[0-9a-f]{64}").Count.ShouldBeGreaterThan(10);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    [Feature("PLAT-0004")]
    public void Source_is_open_buildable_and_released_as_a_tarball()
    {
        Read("LICENSE").ShouldContain("GNU GENERAL PUBLIC LICENSE");
        Read("README.md").ShouldContain("github.com/diegostammer/dude");
        var building = Read("docs/building.md");
        building.ShouldContain("dotnet build Dude.slnx");
        building.ShouldContain("-src.tar.gz");
        Read(".github/workflows/release.yml").ShouldContain("git archive");
    }

    [Fact]
    [Feature("PLAT-0053")]
    public void Release_channels_install_side_by_side()
    {
        var build = Read("packaging/build.sh");
        build.ShouldContain("--channel");
        build.ShouldContain("PACKAGE=\"dude-$CHANNEL\"");
        build.ShouldContain("-p:DudeChannel=");
        Read("packaging/linux/nfpm.yaml.in").ShouldContain("/opt/@PACKAGE@/");
        Read("src/Dude.Desktop/Dude.Desktop.csproj").ShouldContain("DudeChannel");
    }

    internal static int Run(string file, IEnumerable<string> args, string? cwd = null)
    {
        var start = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = cwd ?? Root };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start)!;
        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode;
    }

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Dude.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}

/// <summary>
/// Inspects the packages that packaging/build.sh produced (artifacts/packages). Skipped when they have
/// not been built; scripts/ci-local.sh and CI build them first.
/// </summary>
public class BuiltPackageTests
{
    private static readonly string Packages = Path.Combine(PackagingDefinitionTests.Root, "artifacts", "packages");

    private static readonly bool Arm = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64;

    private static readonly string Deb = Arm ? "arm64" : "amd64";

    private static readonly string Gnu = Arm ? "aarch64" : "x86_64";

    private static string? Find(string pattern) =>
        Directory.Exists(Packages) ? Directory.GetFiles(Packages, pattern).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault() : null;

    private static string Require(string pattern) =>
        Find(pattern) ?? throw new InvalidOperationException($"no {pattern} in artifacts/packages");

    private static void SkipUnlessBuilt(string pattern) =>
        Assert.SkipWhen(Find(pattern) is null, $"{pattern} not built (run packaging/build.sh)");

    [Fact]
    [Feature("PLAT-0028", "PLAT-0037", "UIUX-0094")]
    public void Debian_package_installs_under_opt_with_a_launcher_and_dependencies()
    {
        SkipUnlessBuilt($"dude_*_{Deb}.deb");
        var deb = Require($"dude_*_{Deb}.deb");
        var temp = Directory.CreateTempSubdirectory("dude-deb");
        try
        {
            PackagingDefinitionTests.Run("dpkg-deb", ["-x", deb, temp.FullName]).ShouldBe(0);
            File.Exists(Path.Combine(temp.FullName, "opt/dude/dude")).ShouldBeTrue();
            File.Exists(Path.Combine(temp.FullName, "usr/share/applications/io.github.diegostammer.Dude.desktop")).ShouldBeTrue();
            File.Exists(Path.Combine(temp.FullName, "usr/share/icons/hicolor/256x256/apps/io.github.diegostammer.Dude.png")).ShouldBeTrue();
            var info = Path.Combine(temp.FullName, "control");
            PackagingDefinitionTests.Run("sh", ["-c", $"dpkg-deb -f '{deb}' Depends > '{info}'"]).ShouldBe(0);
            File.ReadAllText(info).ShouldContain("libice6");
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    [Feature("PLAT-0028", "PLAT-0037", "PLAT-0047")]
    public void Rpm_arch_and_appimage_packages_are_real_packages()
    {
        SkipUnlessBuilt($"*-{Gnu}.AppImage");
        File.ReadAllBytes(Require($"*.{Gnu}.rpm"))[..4].ShouldBe(new byte[] { 0xED, 0xAB, 0xEE, 0xDB });
        File.ReadAllBytes(Require($"*-{Gnu}.pkg.tar.zst"))[..4].ShouldBe(new byte[] { 0x28, 0xB5, 0x2F, 0xFD });
        var appImage = Require($"*-{Gnu}.AppImage");
        var bytes = File.ReadAllBytes(appImage);
        bytes[..4].ShouldBe(new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F' });
        bytes[8].ShouldBe((byte)'A'); // AppImage type-2 magic "AI\x02" at offset 8
        bytes[9].ShouldBe((byte)'I');
        bytes[10].ShouldBe((byte)2);
    }

    [Fact]
    [Feature("PLAT-0056", "PLAT-0007")]
    public void Linux_arm64_build_contains_an_aarch64_executable()
    {
        SkipUnlessBuilt("dude-*-linux-arm64.tar.gz");
        using var gzip = new GZipStream(File.OpenRead(Require("dude-*-linux-arm64.tar.gz")), CompressionMode.Decompress);
        using var tar = new TarReader(gzip);
        while (tar.GetNextEntry() is { } entry)
        {
            if (entry.Name.EndsWith("/dude", StringComparison.Ordinal) && entry.DataStream is { } data)
            {
                var header = new byte[20];
                data.ReadExactly(header);
                header[..4].ShouldBe(new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F' });
                BitConverter.ToUInt16(header, 18).ShouldBe((ushort)183); // EM_AARCH64
                return;
            }
        }

        throw new InvalidOperationException("dude executable not found in the arm64 tarball");
    }

    [Fact]
    [Feature("PLAT-0057", "UIUX-0094", "PLAT-0007")]
    public void Windows_zips_hold_a_pe_executable_and_the_portable_one_a_marker()
    {
        SkipUnlessBuilt("dude-*-win-x64-portable.zip");
        using (var zip = ZipFile.OpenRead(Require("dude-*-win-x64-portable.zip")))
        {
            zip.GetEntry("dude.portable").ShouldNotBeNull();
            using var exe = zip.GetEntry("dude.exe")!.Open();
            var mz = new byte[2];
            exe.ReadExactly(mz);
            mz.ShouldBe(new byte[] { (byte)'M', (byte)'Z' });
        }

        using var installable = ZipFile.OpenRead(Require("dude-*-win-x64.zip"));
        installable.GetEntry("dude.portable").ShouldBeNull();
    }
}
