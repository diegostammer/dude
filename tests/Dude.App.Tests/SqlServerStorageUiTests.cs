using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using Dude.Testing.Azure;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// "Connect to Azure Storage" on its own and BACPAC files kept in a storage account, as a user works with them against
/// Azurite: the account found through a linked Microsoft account (Azure Resource Manager stub) and its key read with
/// listKeys, a container made, files uploaded, downloaded and deleted, a refused key reported, and a database exported
/// to a BACPAC blob and imported from it.
/// </summary>
[Collection(nameof(SqlServerUrlCollection))]
public sealed partial class SqlServerStorageUiTests(SqlServerUrlServer server) : SqlServerToolUiTests(server)
{
    [GeneratedRegex("/providers/Microsoft.Storage/storageAccounts$")]
    private static partial Regex StorageAccounts();

    [AvaloniaFact]
    [Feature("CONN-0312")]
    public async Task A_storage_account_found_through_a_microsoft_account_is_browsed_with_files_uploaded_downloaded_and_deleted()
    {
        using var stub = new AzureStub();
        var (h, u, dialogs) = Open();
        using var _ = h;
        h.Services.UseStub(stub);
        h.Services.CloudHandler = server.Handler(stub.Router);
        var id = "/subscriptions/sub-prod/resourceGroups/rg-data/providers/Microsoft.Storage/storageAccounts/" + SqlServerUrlServer.Account;
        stub.Overrides.Add(("GET", "arm.stub.test", StorageAccounts(), _ => StubAnswer.Json(200, new JsonObject
        {
            ["value"] = new JsonArray(new JsonObject
            {
                ["id"] = id,
                ["name"] = SqlServerUrlServer.Account,
                ["properties"] = new JsonObject { ["primaryEndpoints"] = new JsonObject { ["blob"] = $"https://{SqlServerUrlServer.AzureHost}/" } },
            }),
        })));
        stub.Overrides.Add(("POST", "arm.stub.test", new Regex("/listKeys$"), _ => StubAnswer.Json(200, new JsonObject
        {
            ["keys"] = new JsonArray(new JsonObject { ["keyName"] = "key1", ["value"] = SqlServerUrlServer.AccountKey }),
        })));
        await h.Services.LinkAsync();

        u.RunCommand("Cmd.AzureStorage");
        var tab = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<AzureStorageViewModel>();
        var storage = tab.Storage;
        u.TryFind<ComboBox>(T("Azure.Account")).ShouldBeNull(); // the account key first
        u.Pick(T("Storage.Auth"), T("Storage.Auth.MicrosoftAccount"));
        u.TryFind<TextBox>(T("Storage.Auth.AccountKey")).ShouldBeNull();
        await Until(() => storage.Scope.Tenant is not null, "the directories");
        u.Click(u.Find<Button>(T("Deploy.LoadSubscriptions")));
        await Until(() => !storage.IsBusy && storage.StorageAccount is not null, "the storage accounts");
        storage.Account.ShouldBe(SqlServerUrlServer.Account);
        storage.Suffix.ShouldBe("core.windows.net");
        await SqlServerUrlBackupUiTests.Connect(u, storage);
        storage.AccountKey.ShouldBe(SqlServerUrlServer.AccountKey); // read with listKeys

        var container = SqlServerUrlBackupUiTests.NewContainerName();
        await SqlServerUrlBackupUiTests.NewContainer(u, storage, container);
        u.Find<Button>(T("Storage.Download")).IsEnabled.ShouldBeFalse(); // nothing chosen yet

        // Upload: two files picked; cancelling the picker changes nothing.
        var notes = Path.Combine(h.Root, "notes.txt");
        var data = Path.Combine(h.Root, "data.csv");
        await File.WriteAllTextAsync(notes, "storage notes", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(data, "id,v\n1,one\n", TestContext.Current.CancellationToken);
        dialogs.Files.Enqueue([]);
        u.Click(u.Find<Button>(T("Storage.Upload")));
        storage.Items.ShouldBeEmpty();
        dialogs.Files.Enqueue([notes, data]);
        u.Click(u.Find<Button>(T("Storage.Upload")));
        await Until(() => !storage.IsBusy && storage.Items.Count == 2, "the uploaded blobs");
        storage.Items.Select(i => i.Name).ShouldBe(["data.csv", "notes.txt"]);
        storage.Items[1].Size.ShouldBe(13.ToString("N0", System.Globalization.CultureInfo.CurrentCulture));
        storage.Items[1].Modified.ShouldNotBeEmpty();
        h.Screenshot("azure-storage");

        // Download the blob chosen in the list (cancelling the save changes nothing).
        u.Click(u.Find<ListBox>(T("Storage.Blobs")).GetVisualDescendants().OfType<ListBoxItem>().Last());
        storage.SelectedItem!.Name.ShouldBe("notes.txt");
        dialogs.SaveAs.Enqueue(null);
        u.Click(u.Find<Button>(T("Storage.Download")));
        var copy = Path.Combine(h.Root, "notes-copy.txt");
        dialogs.SaveAs.Enqueue(copy);
        u.Click(u.Find<Button>(T("Storage.Download")));
        await Until(() => !storage.IsBusy && File.Exists(copy), "the download");
        (await File.ReadAllTextAsync(copy, TestContext.Current.CancellationToken)).ShouldBe("storage notes");
        storage.Status.ShouldBe(Format("Storage.Downloaded", "notes.txt", copy));

        // Delete it, saying no first.
        u.Click(u.Find<Button>(T("Storage.Delete")));
        u.Click(u.Find<Button>("ConfirmNo"));
        storage.Items.Count.ShouldBe(2);
        u.Click(u.Find<ListBox>(T("Storage.Blobs")).GetVisualDescendants().OfType<ListBoxItem>().Last());
        u.Click(u.Find<Button>(T("Storage.Delete")));
        u.Click(u.Find<Button>("ConfirmYes"));
        await Until(() => !storage.IsBusy && storage.Items.Count == 1, "the deletion");
        (await server.Azure().ItemsAsync(container, TestContext.Current.CancellationToken)).Select(i => i.Name).ShouldBe(["data.csv"]);

        // A blob made elsewhere shows on Refresh; a refused key is reported in the status line.
        await using (var stream = new MemoryStream("x"u8.ToArray()))
        {
            await server.Azure().UploadAsync(container, "elsewhere.bin", stream, TestContext.Current.CancellationToken);
        }

        u.Click(u.Find<Button>(T("Storage.RefreshBlobs")));
        await Until(() => !storage.IsBusy && storage.Items.Count == 2, "the refresh");
        u.Pick(T("Storage.Auth"), T("Storage.Auth.AccountKey"));
        u.Fill(T("Storage.Auth.AccountKey"), Convert.ToBase64String(new byte[64]));
        u.Click(u.Find<Button>(T("Storage.Connect")));
        await Until(() => !storage.IsBusy && storage.StatusIsError, "the refusal");
        storage.Status!.ShouldContain("AuthorizationFailure", Case.Insensitive);
    }

    [AvaloniaFact]
    [Feature("IOEX-0086")]
    public async Task A_database_is_exported_to_a_bacpac_blob_and_imported_from_it()
    {
        var db = await server.NewDatabaseAsync("bp", "CREATE TABLE dbo.t (id int PRIMARY KEY, v nvarchar(20)); INSERT dbo.t VALUES (1, N'one'), (2, N'two');");
        var imported = db + "_i";
        try
        {
            var (h, u, _) = Open();
            using var _h = h;
            h.Services.CloudHandler = server.Handler();
            u.RunCommand("Dac.Title");
            var dac = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<SqlDacViewModel>();
            u.Pick(T("Console.DataSource"), "Ms");
            u.TypeInto(T("DataSource.Database"), db);
            u.Click(u.Find<TabItem>(T("Dac.BacpacTab")));
            u.Find<Button>(T("Dac.ExportToStorage")).IsEnabled.ShouldBeFalse(); // no container yet
            await SqlServerUrlBackupUiTests.ConnectWithKey(u, dac.Storage);
            var container = SqlServerUrlBackupUiTests.NewContainerName();
            await SqlServerUrlBackupUiTests.NewContainer(u, dac.Storage, container);

            // Exported under the database's name when no blob name is typed.
            u.Click(u.Find<Button>(T("Dac.ExportToStorage")));
            await Until(() => !dac.IsBusy && dac.Status != T("SqlTools.Working"), "the export", 300);
            dac.StatusIsError.ShouldBeFalse(dac.Status);
            var url = $"https://{SqlServerUrlServer.AzureHost}/{container}/{db}.bacpac";
            dac.Status.ShouldBe(Format("Dac.Exported", url));
            dac.Storage.Items.Select(i => i.Name).ShouldBe([db + ".bacpac"]);
            Directory.EnumerateFiles(Path.Combine(h.Services.Paths.Cache, "bacpac-storage")).ShouldBeEmpty(); // the local copy is gone

            // Imported into a new database from the blob chosen in the list.
            u.TypeInto(T("DataSource.Database"), imported);
            u.Click(u.Find<ListBox>(T("Storage.Blobs")).GetVisualDescendants().OfType<ListBoxItem>().Single());
            dac.BacpacBlob.ShouldBe(db + ".bacpac");
            u.Click(u.Find<Button>(T("Dac.ImportFromStorage")));
            await Until(() => !dac.IsBusy && dac.Status != T("SqlTools.Working"), "the import", 300);
            dac.StatusIsError.ShouldBeFalse(dac.Status);
            dac.Status.ShouldBe(Format("Dac.Imported", imported));
            (await server.ScalarAsync("SELECT COUNT(*) FROM dbo.t", imported)).ShouldBe(2);

            // A blob that is not there: the service's refusal, and nothing left in the cache.
            u.TypeInto(T("Dac.BacpacBlob"), "missing.bacpac");
            u.TypeInto(T("DataSource.Database"), imported + "x");
            u.Click(u.Find<Button>(T("Dac.ImportFromStorage")));
            await Until(() => !dac.IsBusy && dac.StatusIsError, "the refusal", 120);
            dac.Status!.ShouldContain("BlobNotFound");
            Directory.EnumerateFiles(Path.Combine(h.Services.Paths.Cache, "bacpac-storage")).ShouldBeEmpty();
        }
        finally
        {
            await server.DropDatabaseAsync(imported);
            await server.DropDatabaseAsync(db);
        }
    }
}
