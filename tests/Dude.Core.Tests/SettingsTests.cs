using Dude.Core.Settings;

namespace Dude.Core.Tests;

public class SettingsTests
{
    [Fact]
    public void Missing_file_gives_defaults()
    {
        using var temp = new TempDir();
        var store = new SettingsStore(temp.Combine("settings.json"));
        store.Load().ShouldBeNull();
        store.Current.Appearance.Theme.ShouldBe(ThemeMode.System);
        store.Current.Security.PasswordStorage.ShouldBe(PasswordStorage.OsKeychain);
        store.Current.Keymap.ShouldBe("Default");
    }

    [Fact]
    public void Save_then_load_round_trips_and_raises_changed()
    {
        using var temp = new TempDir();
        var file = temp.Combine("sub", "settings.json");
        var store = new SettingsStore(file);
        AppSettings? changed = null;
        store.Changed += (_, s) => changed = s;
        store.Current.Appearance.Theme = ThemeMode.Dark;
        store.Current.Shortcuts["view.commandPalette"] = ["Ctrl+P"];
        store.Current.QuickLists.Add(new QuickList { Name = "Mine", CommandIds = ["app.exit"] });
        store.Save();
        changed.ShouldBeSameAs(store.Current);
        File.ReadAllText(file).ShouldContain("\"theme\": \"Dark\"");

        var reloaded = new SettingsStore(file);
        reloaded.Load().ShouldBeNull();
        reloaded.Current.Appearance.Theme.ShouldBe(ThemeMode.Dark);
        reloaded.Current.Shortcuts["view.commandPalette"].ShouldBe(["Ctrl+P"]);
        reloaded.Current.QuickLists.Single().Name.ShouldBe("Mine");
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("null")]
    public void Corrupt_file_is_backed_up_and_reset(string content)
    {
        using var temp = new TempDir();
        var file = temp.Combine("settings.json");
        File.WriteAllText(file, content);
        var store = new SettingsStore(file);
        store.Load().ShouldNotBeNull().ShouldContain("reset");
        File.Exists(file + ".corrupt").ShouldBeTrue();
        store.Current.Appearance.Theme.ShouldBe(ThemeMode.System);
    }

    [Fact]
    [Feature("UIUX-0046")]
    public void Export_and_import_move_settings_between_machines()
    {
        using var temp = new TempDir();
        var a = new SettingsStore(temp.Combine("a.json"));
        a.Current.Language = "pt-BR";
        a.Export(temp.Combine("export.json"));

        var b = new SettingsStore(temp.Combine("b.json"));
        var raised = false;
        b.Changed += (_, _) => raised = true;
        b.Import(temp.Combine("export.json"));
        b.Current.Language.ShouldBe("pt-BR");
        raised.ShouldBeTrue();
        File.Exists(temp.Combine("b.json")).ShouldBeTrue();
    }

    [Fact]
    public void Reset_restores_defaults()
    {
        using var temp = new TempDir();
        var store = new SettingsStore(temp.Combine("s.json"));
        store.Current.PreviewFeatures = true;
        store.Reset();
        store.Current.PreviewFeatures.ShouldBeFalse();
    }

    [Fact]
    [Feature("UIUX-0048", "PLAT-0006", "UIUX-0063")]
    public void Advanced_preview_and_confirmation_settings_persist()
    {
        using var temp = new TempDir();
        var store = new SettingsStore(temp.Combine("s.json"));
        store.Current.Advanced["grid.maxRows"] = "500";
        store.Current.PreviewFeatures = true;
        store.Current.SuppressedConfirmations.Add("app.exit");
        store.Save();
        var reloaded = new SettingsStore(temp.Combine("s.json"));
        reloaded.Load();
        reloaded.Current.Advanced["grid.maxRows"].ShouldBe("500");
        reloaded.Current.PreviewFeatures.ShouldBeTrue();
        reloaded.Current.SuppressedConfirmations.ShouldContain("app.exit");
    }

    [Fact]
    [Feature("EXTN-0057", "IOEX-0068")]
    public void Database_tool_folders_persist_and_name_their_programs()
    {
        using var temp = new TempDir();
        var store = new SettingsStore(temp.Combine("s.json"));
        store.Current.DatabaseTools.MySqlProgram("mysqldump").ShouldBe("mysqldump", "no folder: the PATH");
        store.Current.DatabaseTools.MySqlFolder = " /opt/mysql/bin ";
        store.Current.DatabaseTools.BackupFolder = "/backups";
        store.Save();
        var reloaded = new SettingsStore(temp.Combine("s.json"));
        reloaded.Load();
        reloaded.Current.DatabaseTools.MySqlProgram("mysqlsh").ShouldBe(Path.Combine("/opt/mysql/bin", "mysqlsh"));
        reloaded.Current.DatabaseTools.BackupFolder.ShouldBe("/backups");
    }

    [Fact]
    public void Future_schema_versions_are_normalised() =>
        SettingsStore.Deserialize("{\"schemaVersion\": 99}").SchemaVersion.ShouldBe(AppSettings.CurrentSchemaVersion);

    [Fact]
    public void Constructor_rejects_blank_path() => Should.Throw<ArgumentException>(() => new SettingsStore(" "));

    [Fact]
    public void Defaults_cover_every_section()
    {
        var s = new AppSettings();
        s.Startup.ShowWelcomeOnStartup.ShouldBeTrue();
        s.Startup.RestoreLayout.ShouldBeTrue();
        s.Startup.AllowMultipleInstances.ShouldBeFalse();
        s.Startup.ReopenLastWorkspace.ShouldBeTrue();
        s.Notifications.AutoCloseSeconds.ShouldBe(6);
        s.Notifications.ShowToasts.ShouldBeTrue();
        s.Notifications.MutedGroups.ShouldBeEmpty();
        s.Proxy.Mode.ShouldBe(ProxyMode.System);
        s.Proxy.Port.ShouldBe(8080);
        s.Proxy.Host.ShouldBeNull();
        s.Proxy.User.ShouldBeNull();
        s.Proxy.Bypass.ShouldContain("localhost");
        s.Security.TrustedWorkspaces.ShouldBeEmpty();
        s.Security.TrustedCertificateFiles.ShouldBeEmpty();
        s.Presentation.PresenterScale.ShouldBe(1.5);
        s.Presentation.ShowActionOverlay.ShouldBeFalse();
        s.Appearance.AccentColor.ShouldBe("#E8743B");
        s.Appearance.CustomThemeFile.ShouldBeNull();
        s.Appearance.UiFontFamily.ShouldBe("Inter");
        s.Appearance.UiFontSize.ShouldBe(13);
        s.Appearance.EditorFontFamily.ShouldContain("monospace");
        s.Appearance.EditorFontSize.ShouldBe(13);
        s.Appearance.Zoom.ShouldBe(1.0);
        s.Appearance.BackgroundImageFile.ShouldBeNull();
        s.Appearance.BackgroundImageOpacity.ShouldBe(0.15);
        s.Appearance.ClassicLayout.ShouldBeFalse();
        s.RecentWorkspaces.ShouldBeEmpty();
        s.LogLevel.ShouldBe(Microsoft.Extensions.Logging.LogLevel.Information);
    }

    [Fact]
    [Feature("GRID-0116")]
    public void Data_format_profiles_are_saved_under_a_name_and_used_again()
    {
        var settings = new DataEditorSettings { DecimalSeparator = ",", GroupSeparator = ".", DateFormat = "dd.MM.yyyy", NumberFormat = "N2" };
        var german = settings.SaveProfile("German");
        (german.Name, german.DecimalSeparator, german.GroupSeparator, german.DateFormat, german.NumberFormat).ShouldBe(("German", ",", ".", "dd.MM.yyyy", "N2"));
        settings.DecimalSeparator = "'";
        settings.SaveProfile("German").DecimalSeparator.ShouldBe("'", "saving under the same name replaces the profile");
        settings.Profiles.ShouldHaveSingleItem();

        settings.Use(new FormatProfile { Name = "US", DecimalSeparator = ".", GroupSeparator = ",", DateFormat = "MM/dd/yyyy", NumberFormat = "N0" });
        (settings.DecimalSeparator, settings.GroupSeparator, settings.DateFormat, settings.NumberFormat).ShouldBe((".", ",", "MM/dd/yyyy", "N0"));
        Should.Throw<ArgumentNullException>(() => settings.Use(null!));
    }

    [Fact]
    [Feature("EXPL-0133")]
    public void Tags_of_objects_keep_where_the_object_is()
    {
        var id = Guid.NewGuid();
        var tags = new ObjectTags(id, "shop", ["sales", "orders"], "Table", ["hot"]);
        (tags.DataSourceId, tags.Database, tags.Kind).ShouldBe((id, "shop", "Table"));
        tags.Path.ShouldBe(["sales", "orders"]);
        tags.Tags.ShouldBe(["hot"]);
        new ExplorerSettings { ObjectTags = [tags] }.ObjectTags.ShouldHaveSingleItem().ShouldBe(tags);
    }
}
