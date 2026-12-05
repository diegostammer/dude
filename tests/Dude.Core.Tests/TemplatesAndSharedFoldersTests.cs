using System.Text.Json;
using Dude.Core.Connections;

namespace Dude.Core.Tests;

/// <summary>Data source templates in a chosen folder, and team folders of data sources.</summary>
public class TemplatesAndSharedFoldersTests
{
    [Fact]
    [Feature("CONN-0053")]
    public void Templates_keep_settings_without_credentials_and_start_new_data_sources()
    {
        using var dir = new TempDir();
        var folder = dir.Combine("sync");
        var templates = new DataSourceTemplates(folder);
        templates.All.ShouldBeEmpty();
        var changed = 0;
        templates.Changed += (_, _) => changed++;
        var source = new DataSource
        {
            Name = "crm",
            Folder = "Work",
            Host = "crm.internal",
            User = "ada",
            PasswordCommand = "pass crm",
            Starred = true,
            CredentialProfileId = Guid.NewGuid(),
            NetworkProfileId = Guid.NewGuid(),
            Cloud = new CloudSignIn { AwsAccessKeyId = "AKIA", AwsRegion = "eu-west-1" },
            Ssh = new SshSettings { Hops = [new SshHop { Host = "b", User = "me", HostKeyFingerprint = "SHA256:x" }] },
        };
        var saved = templates.Save(source, " CRM ");
        saved.ShouldSatisfyAllConditions(
            t => t.Name.ShouldBe("CRM"),
            t => t.Id.ShouldNotBe(source.Id),
            t => t.Folder.ShouldBeEmpty(),
            t => t.User.ShouldBeNull(),
            t => t.PasswordCommand.ShouldBeNull(),
            t => t.CredentialProfileId.ShouldBeNull(),
            t => t.NetworkProfileId.ShouldBeNull(),
            t => t.Starred.ShouldBeFalse(),
            t => t.Cloud.ShouldBe(new CloudSignIn { AwsRegion = "eu-west-1" }),
            t => t.Ssh.Hops.Single().ShouldBe(new SshHop { Host = "b" }),
            t => t.Host.ShouldBe("crm.internal"));

        // Saving under the same name replaces it; another machine reads the file.
        var again = templates.Save(source with { Host = "crm2" }, "crm");
        again.Id.ShouldBe(saved.Id);
        var elsewhere = new DataSourceTemplates(folder);
        elsewhere.All.Single().Host.ShouldBe("crm2");
        elsewhere.Save(source, "other");
        templates.Reload();
        elsewhere.Reload();
        elsewhere.All.Count.ShouldBe(2);
        templates.File.ShouldBe(Path.Combine(folder, DataSourceTemplates.FileName));

        var created = DataSourceTemplates.Create(again, "crm (2)");
        created.Name.ShouldBe("crm (2)");
        created.Id.ShouldNotBe(again.Id);
        templates.Remove(again.Id).ShouldBeTrue();
        templates.Remove(again.Id).ShouldBeFalse();
        templates.All.Single().Name.ShouldBe("other");
        changed.ShouldBe(3);

        File.WriteAllText(templates.File, "null");
        templates.Reload();
        templates.All.ShouldBeEmpty();
        Should.Throw<ArgumentException>(() => new DataSourceTemplates(string.Empty));
        Should.Throw<ArgumentNullException>(() => templates.Save(null!, "x"));
        Should.Throw<ArgumentException>(() => templates.Save(source, " "));
        Should.Throw<ArgumentNullException>(() => DataSourceTemplates.Create(null!, "x"));
    }

    [Fact]
    [Feature("CONN-0191")]
    public void Shared_folders_list_their_data_sources_under_their_own_folder_and_keep_changes_there()
    {
        using var dir = new TempDir();
        var team = dir.Combine("team");
        Directory.CreateDirectory(team);
        var id = Guid.NewGuid();
        File.WriteAllText(Path.Combine(team, DataSourceStore.SharedFileName), $$"""{"dataSources":[{"id":"{{id}}","name":"Orders","folder":"EU"},{"id":"{{id}}","name":"Duplicate"}]}""");
        var store = new DataSourceStore(dir.Combine("own.json"));
        var mine = store.Save(new DataSource { Name = "Mine" });
        var changes = 0;
        store.Changed += (_, _) => changes++;

        store.Link([team + Path.DirectorySeparatorChar, " ", dir.Combine("empty")]);
        changes.ShouldBe(1);
        var label = DataSourceStore.SharedLabel(team);
        label.ShouldBe("team (shared)");
        store.LinkedFolders.ShouldBe([team, dir.Combine("empty")]);
        store.Folders.ShouldContain(label);
        store.Folders.ShouldContain("empty (shared)");
        var orders = store.Find(id).ShouldNotBeNull();
        orders.Folder.ShouldBe(label + "/EU");
        orders.SharedFolder.ShouldBe(team);
        store.SharedFolderOf(label).ShouldBe(team);
        store.SharedFolderOf("Elsewhere").ShouldBeNull();

        // Changes are written to the team's file; the user's own file keeps only theirs; moving in shares.
        store.Save(orders with { Comment = "team" });
        store.Save(mine with { Folder = label });
        store.Find(mine.Id)!.SharedFolder.ShouldBe(team);
        var shared = JsonDocument.Parse(File.ReadAllText(Path.Combine(team, DataSourceStore.SharedFileName))).RootElement.GetProperty("dataSources");
        shared.GetArrayLength().ShouldBe(2);
        shared.EnumerateArray().ToDictionary(d => d.GetProperty("name").GetString()!, d => d.GetProperty("folder").GetString())
            .ShouldBe(new Dictionary<string, string?> { ["Mine"] = string.Empty, ["Orders"] = "EU" });
        File.ReadAllText(store.File).ShouldNotContain("Orders");
        File.Exists(Path.Combine(dir.Combine("empty"), DataSourceStore.SharedFileName)).ShouldBeTrue();

        // Linking again keeps the folder; dropping it drops its data sources.
        store.Link([team]);
        store.All.Count.ShouldBe(2);
        store.Link([]);
        store.All.ShouldBeEmpty();
        store.LinkedFolders.ShouldBeEmpty();
        File.WriteAllText(Path.Combine(team, DataSourceStore.SharedFileName), "null");
        store.Link([team]);
        store.All.ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => store.Link(null!));
        new DataSourceStore(dir.Combine("quiet.json")).Link([team]);
    }
}
