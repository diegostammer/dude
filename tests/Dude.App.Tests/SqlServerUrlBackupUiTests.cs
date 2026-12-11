using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using Dude.Core.CloudServices;
using Dude.Tools.SqlServer;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Backups to URL and restores from URL as a user runs them against Azurite (Azure Blob Storage) and MinIO (S3): the
/// storage account browsed in the dialog, a container made, SQL Server's credential for it made from the dialog (a SAS
/// signed with the account key, a typed SAS, a managed identity, an S3 access key), the backup written to the blob and
/// read back, and a restore planned from blobs ticked in the browser.
/// </summary>
[Collection(nameof(SqlServerUrlCollection))]
public sealed class SqlServerUrlBackupUiTests(SqlServerUrlServer server) : SqlServerToolUiTests(server)
{
    private const string Setup = "CREATE TABLE dbo.t (id int PRIMARY KEY, v nvarchar(20)); INSERT dbo.t VALUES (1, N'one'), (2, N'two');";

    internal static string NewContainerName() => "dude-" + Guid.NewGuid().ToString("N")[..10];

    /// <summary>Clicks Connect in the storage browser and waits for the containers.</summary>
    internal static async Task Connect(User u, StorageBrowserViewModel storage)
    {
        u.Click(u.Find<Button>(T("Storage.Connect")));
        await Until(() => !storage.IsBusy && (storage.IsConnected || storage.StatusIsError), "the storage account");
        storage.StatusIsError.ShouldBeFalse(storage.Status);
        storage.IsConnected.ShouldBeTrue();
    }

    /// <summary>Signs in to Azurite with the account key, as a user types it.</summary>
    internal static async Task ConnectWithKey(User u, StorageBrowserViewModel storage)
    {
        u.Fill(T("Storage.Account"), SqlServerUrlServer.Account);
        u.Fill(T("Storage.Auth.AccountKey"), SqlServerUrlServer.AccountKey);
        await Connect(u, storage);
    }

    /// <summary>Makes a container from the browser (New container, its name in the prompt) and waits until it is chosen.</summary>
    internal static async Task NewContainer(User u, StorageBrowserViewModel storage, string name)
    {
        u.Click(u.Find<Button>(T("Storage.NewContainer")));
        u.AnswerPrompt(name);
        await Until(() => !storage.IsBusy && storage.Container == name, "the new container");
        storage.Status.ShouldBe(Format("Storage.Created", name));
    }

    /// <summary>Where the server runs: Windows or Linux.</summary>
    private async Task<string> PlatformAsync() => (string)(await server.ScalarAsync("SELECT TOP (1) host_platform FROM sys.dm_os_host_info"))!;

    /// <summary>Skips a test of backups to URL where the server has none (SQL Server 2017 and 2019 on Linux).</summary>
    private async Task SkipUnlessUrlBackups()
    {
        var platform = await PlatformAsync();
        Assert.SkipUnless(BackupUrls.CanBackUpToUrl(server.Major, platform),
            $"SQL Server {server.Major} on {platform} does not back up to URL (The_url_choice_follows_what_the_server_can_do covers it).");
    }

    private async Task<(Harness H, User U, MsBackupViewModel Backup)> OpenBackup(string db, bool toUrl = true)
    {
        var (h, u, _) = Open(db);
        h.Services.CloudHandler = server.Handler();
        u.ChooseFromSubmenu(u.TreeRow("Ms"), T("Explorer.AdminMenu"), T("MsBackup.Open"));
        var backup = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MsBackupViewModel>();
        await Until(() => backup.Databases.Count > 0 && !backup.IsBusy, "the backup tab");
        if (backup.Database != db)
        {
            u.Pick(T("Console.Database"), db);
        }

        if (toUrl)
        {
            u.Pick("TO", "URL");
        }

        return (h, u, backup);
    }

    internal static async Task Credential(Harness h, User u, AdminDocument document, string expected)
    {
        u.Click(u.Find<Button>(T("Storage.CreateCredential")));
        h.ViewModel.Confirm.IsOpen.ShouldBeTrue();
        h.ViewModel.Confirm.Message.ShouldContain(expected);
        u.Click(u.Find<Button>("ConfirmYes"));
        await Until(() => !document.IsBusy && document.Status is not null, "the credential");
    }

    private static async Task Run(User u, MsBackupViewModel backup)
    {
        var before = backup.Completed;
        u.Click(u.Find<Button>(T("MsBackup.Run")));
        u.Click(u.Find<Button>("ConfirmYes"));
        await Until(() => backup.Completed > before && !backup.IsBusy, "the backup", 180);
        backup.StatusIsError.ShouldBeFalse(backup.Status + "\n" + backup.Script);
    }

    private static async Task Restore(User u, MsRestoreViewModel restore)
    {
        var before = restore.Completed;
        u.Click(u.Find<Button>(T("MsRestore.Run")));
        u.Click(u.Find<Button>("ConfirmYes"));
        await Until(() => restore.Completed > before && !restore.IsBusy, "the restore", 180);
        restore.StatusIsError.ShouldBeFalse(restore.Status + "\n" + restore.Script);
    }

    [AvaloniaFact]
    [Feature("BKUP-0004", "BKUP-0003")]
    public async Task A_backup_goes_to_an_azure_container_with_a_credential_made_in_the_dialog_and_is_restored_from_the_blob()
    {
        await SkipUnlessUrlBackups();
        var db = await server.NewDatabaseAsync("url", Setup);
        var copy = db + "_copy";
        var container = NewContainerName();
        try
        {
            var (h, u, backup) = await OpenBackup(db);
            using var _ = h;
            var storage = backup.Storage;
            storage.Kinds.Count.ShouldBe(server.Major >= 16 ? 2 : 1); // S3 from SQL Server 2022 on
            u.TryFind<TextBox>(T("Storage.Endpoint")).ShouldBeNull();
            await ConnectWithKey(u, storage);
            await NewContainer(u, storage, container);
            u.Fill(T("MsBackup.UrlFile"), "full.bak");
            var url = $"https://{SqlServerUrlServer.AzureHost}/{container}/full.bak";
            backup.Url.ShouldBe(url);

            // SQL Server signs in to the container with a SAS the dialog signs with the account key, valid 30 days.
            u.Find<TextBox>(T("Storage.SasDays")).IsEffectivelyVisible.ShouldBeTrue();
            u.Fill(T("Storage.SasDays"), "30");
            await Credential(h, u, backup, $"CREATE CREDENTIAL [https://{SqlServerUrlServer.AzureHost}/{container}] WITH IDENTITY = 'SHARED ACCESS SIGNATURE', SECRET = 'sv=");
            backup.StatusIsError.ShouldBeFalse(backup.Status);
            (await server.ScalarAsync($"SELECT credential_identity FROM sys.credentials WHERE name = 'https://{SqlServerUrlServer.AzureHost}/{container}'")).ShouldBe("SHARED ACCESS SIGNATURE");

            // INIT on a URL overwrites the blob: FORMAT. The credential is found by the container's URL (no CREDENTIAL option).
            u.Pick(T("MsBackup.Media"), "INIT");
            u.Check("CHECKSUM");
            backup.Script.ShouldStartWith($"BACKUP DATABASE [{db}] TO URL = N'{url}' WITH FORMAT, CHECKSUM, STATS = 10;");
            h.Screenshot("mssql-backup-to-url");
            if (server.Major >= 17)
            {
                // SQL Server 2025 first reads the blob's block list; Azurite answers a missing blob in a way 2025 takes for
                // invalid data (OS error 13), so the blob is there already, as FORMAT overwrites it.
                await using var placeholder = new MemoryStream([0]);
                await server.Azure().UploadAsync(container, "full.bak", placeholder);
            }

            await Run(u, backup);
            (await server.Azure().ItemsAsync(container)).Select(i => i.Name).ShouldBe(["full.bak"]);

            // Restore: the blob ticked in the browser, signed in with a container SAS typed by the user.
            u.ChooseFromSubmenu(u.TreeRow("Ms"), T("Explorer.AdminMenu"), T("MsRestore.Open"));
            var restore = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MsRestoreViewModel>();
            await Until(() => !restore.IsBusy, "the restore tab");
            u.Pick(T("MsRestore.From"), "URL");
            u.TryFind<TextBox>(T("DataSource.Files")).ShouldNotBeNull(); // the URLs of the ticked blobs, still editable
            var browser = restore.Storage;
            browser.Kinds.Count.ShouldBe(2);
            u.Pick(T("Storage.Auth"), T("Storage.Auth.SharedAccessSignature"));
            u.TryFind<TextBox>(T("Storage.Auth.AccountKey")).ShouldBeNull();
            u.Fill(T("Storage.Account"), SqlServerUrlServer.Account);
            var now = DateTimeOffset.UtcNow;
            u.Fill(T("Storage.Sas"), "?" + ObjectStorage.ContainerSas(SqlServerUrlServer.Account, SqlServerUrlServer.AccountKey, container, now.AddMinutes(-5), now.AddHours(2)));
            u.Fill(T("Storage.ContainerName"), container);
            await Connect(u, browser); // a container SAS cannot list containers: the typed one is browsed
            browser.Containers.ShouldBe([container]);
            await Until(() => browser.Items.Count == 1, "the blobs");
            u.TryFind<TextBox>(T("Storage.SasDays")).ShouldBeNull(); // the typed SAS is the credential's secret
            await Credential(h, u, restore, "SECRET = 'sv=");
            restore.StatusIsError.ShouldBeFalse(restore.Status);
            u.Check("full.bak");
            restore.BackupFiles.ShouldBe(url);
            u.Click(u.Find<Button>(T("MsRestore.ReadFiles")));
            await Until(() => !restore.IsBusy && (restore.Sets.Count > 0 || restore.StatusIsError), "the backup sets");
            restore.StatusIsError.ShouldBeFalse(restore.Status);
            u.Fill(T("MsRestore.Target"), copy);
            restore.Script.ShouldContain($"RESTORE DATABASE [{copy}] FROM URL = N'{url}'");
            await Restore(u, restore);
            (await server.ScalarAsync("SELECT COUNT(*) FROM dbo.t", copy)).ShouldBe(2);
        }
        finally
        {
            await server.DropDatabaseAsync(copy);
            await server.DropDatabaseAsync(db);
            await server.ExecuteAsync($"IF EXISTS (SELECT 1 FROM sys.credentials WHERE name = 'https://{SqlServerUrlServer.AzureHost}/{container}') DROP CREDENTIAL [https://{SqlServerUrlServer.AzureHost}/{container}]");
        }
    }

    [AvaloniaFact]
    [Feature("BKUP-0004", "BKUP-0003")]
    public async Task The_url_choice_follows_what_the_server_can_do()
    {
        var platform = await PlatformAsync();
        var backsUp = BackupUrls.CanBackUpToUrl(server.Major, platform);
        var restores = BackupUrls.CanRestoreFromUrl(server.Major, platform);
        var db = await server.NewDatabaseAsync("urls", Setup);
        try
        {
            var (h, u, backup) = await OpenBackup(db, toUrl: false);
            using var _ = h;
            bool Shown(string text) => h.Window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == text && t.IsEffectivelyVisible);
            u.Find<ComboBox>("TO").Items.Cast<string>().ShouldBe(backsUp ? ["DISK", "DEVICE", "URL"] : ["DISK", "DEVICE"]);
            backup.UrlNote.ShouldBe(backsUp ? null : T("Ms.UrlBackupUnavailable"));
            Shown(T("Ms.UrlBackupUnavailable")).ShouldBe(!backsUp);
            if (!backsUp)
            {
                // Sent anyway (by a backup tab that does not know the server yet): the server's refusal says why.
                h.Screenshot("mssql-backup-no-url");
                var forced = new MsBackupViewModel(h.Services, backup.Source, null)
                {
                    Database = db,
                    Destination = "URL",
                    Url = $"https://{SqlServerUrlServer.AzureHost}/{NewContainerName()}/x.bak",
                };
                await forced.RefreshAsync();
                forced.Destination.ShouldBe("DISK"); // URL given up once the tab knows the server
                forced.Destinations.ShouldNotContain("URL");
                forced.Destination = "URL";
                await forced.BackUp();
                forced.StatusIsError.ShouldBeTrue();
                forced.Status.ShouldStartWith(T("Ms.UrlRefused") + " ");
                forced.Status.ShouldContain("Operating system error 50(");
            }

            await server.ExecuteAsync($"BACKUP DATABASE [{db}] TO DISK = N'/var/opt/mssql/data/{db}.bak' WITH FORMAT");
            u.ChooseFromSubmenu(u.TreeRow("Ms"), T("Explorer.AdminMenu"), T("MsRestore.Open"));
            var restore = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MsRestoreViewModel>();
            await Until(() => !restore.IsBusy, "the restore tab");
            u.Find<ComboBox>(T("MsRestore.From")).Items.Cast<string>().ShouldBe(restores ? ["HISTORY", "FILES", "URL"] : ["HISTORY", "FILES"]);
            restore.UrlNote.ShouldBe(restores ? null : T("Ms.UrlRestoreUnavailable"));
            Shown(T("Ms.UrlRestoreUnavailable")).ShouldBe(!restores);
            var forcedRestore = new MsRestoreViewModel(h.Services, backup.Source) { SourceKind = "URL" };
            await forcedRestore.RefreshAsync();
            forcedRestore.SourceKind.ShouldBe(restores ? "URL" : "HISTORY");

            // A refusal that is not about the URL is shown as the server words it: the database is there and in use.
            if (restore.SourceDatabase != db)
            {
                u.Pick(T("MsRestore.SourceDatabase"), db);
            }

            await Until(() => !restore.IsBusy && restore.Sets.Count > 0 && restore.SourceDatabase == db, "the backup sets");
            u.Fill(T("MsRestore.Target"), db);
            var before = restore.Completed;
            u.Click(u.Find<Button>(T("MsRestore.Run")));
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => restore.Completed > before && !restore.IsBusy, "the restore", 180);
            restore.StatusIsError.ShouldBeTrue(restore.Script);
            restore.Status.ShouldNotStartWith(T("Ms.UrlRefused"));
        }
        finally
        {
            await server.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("BKUP-0004")]
    public async Task A_managed_identity_credential_is_made_for_a_container_from_the_dialog()
    {
        await SkipUnlessUrlBackups();
        var db = await server.NewDatabaseAsync("mi", Setup);
        var container = NewContainerName();
        try
        {
            var (h, u, backup) = await OpenBackup(db);
            using var _ = h;
            await ConnectWithKey(u, backup.Storage);
            await NewContainer(u, backup.Storage, container);
            u.Pick(T("Storage.Credential"), T("Storage.Cred.ManagedIdentity"));
            u.TryFind<TextBox>(T("Storage.SasDays")).ShouldBeNull();
            await Credential(h, u, backup, $"CREATE CREDENTIAL [https://{SqlServerUrlServer.AzureHost}/{container}] WITH IDENTITY = 'Managed Identity';");
            backup.StatusIsError.ShouldBeFalse(backup.Status);
            (await server.ScalarAsync($"SELECT credential_identity FROM sys.credentials WHERE name = 'https://{SqlServerUrlServer.AzureHost}/{container}'")).ShouldBe("Managed Identity");
        }
        finally
        {
            await server.DropDatabaseAsync(db);
            await server.ExecuteAsync($"IF EXISTS (SELECT 1 FROM sys.credentials WHERE name = 'https://{SqlServerUrlServer.AzureHost}/{container}') DROP CREDENTIAL [https://{SqlServerUrlServer.AzureHost}/{container}]");
        }
    }

    [AvaloniaFact]
    [Feature("BKUP-0004", "BKUP-0003")]
    public async Task A_backup_goes_to_an_s3_bucket_with_an_access_key_credential_and_is_restored_from_it()
    {
        await SkipUnlessUrlBackups();
        var db = await server.NewDatabaseAsync("s3", Setup);
        var copy = db + "_copy";
        var bucket = NewContainerName();
        var credential = $"s3://{SqlServerUrlServer.S3Host}:9000/{bucket}";
        try
        {
            var (h, u, backup) = await OpenBackup(db);
            using var _ = h;
            if (server.Major < 16)
            {
                u.Click(u.Find<ComboBox>(T("Storage.Kind")));
                u.TryFind<ComboBoxItem>(T("Storage.Kind.S3")).ShouldBeNull(); // SQL Server backs up to S3 from 2022 on
                return;
            }

            var storage = backup.Storage;
            u.Pick(T("Storage.Kind"), T("Storage.Kind.S3"));
            u.TryFind<TextBox>(T("Storage.Account")).ShouldBeNull();
            u.Fill(T("Storage.Endpoint"), SqlServerUrlServer.S3Endpoint);
            u.Fill(T("Aws.AccessKeyId"), SqlServerUrlServer.S3User);
            u.Fill(T("Aws.SecretKey"), SqlServerUrlServer.S3Secret);
            await Connect(u, storage);
            await NewContainer(u, storage, bucket);
            u.Fill(T("MsBackup.UrlFile"), "s3.bak");
            var url = $"{credential}/s3.bak";
            backup.Url.ShouldBe(url);
            await Credential(h, u, backup, $"CREATE CREDENTIAL [{credential}] WITH IDENTITY = 'S3 Access Key', SECRET = '{SqlServerUrlServer.S3User}:{SqlServerUrlServer.S3Secret}';");
            backup.StatusIsError.ShouldBeFalse(backup.Status);

            // Another region goes in BACKUP_OPTIONS; the default one is left out.
            u.Fill(T("Aws.Region"), "eu-west-1");
            backup.Script.ShouldContain("""BACKUP_OPTIONS = N'{"s3": {"region": "eu-west-1"}}'""");
            u.Fill(T("Aws.Region"), "us-east-1");
            backup.Script.ShouldStartWith($"BACKUP DATABASE [{db}] TO URL = N'{url}' WITH CHECKSUM, STATS = 10;");
            await Run(u, backup);
            (await server.S3().ItemsAsync(bucket)).Select(i => i.Name).ShouldBe(["s3.bak"]);

            u.ChooseFromSubmenu(u.TreeRow("Ms"), T("Explorer.AdminMenu"), T("MsRestore.Open"));
            var restore = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MsRestoreViewModel>();
            await Until(() => !restore.IsBusy, "the restore tab");
            u.Pick(T("MsRestore.From"), "URL");
            u.Pick(T("Storage.Kind"), T("Storage.Kind.S3"));
            u.Fill(T("Storage.Endpoint"), SqlServerUrlServer.S3Endpoint);
            u.Fill(T("Aws.AccessKeyId"), SqlServerUrlServer.S3User);
            u.Fill(T("Aws.SecretKey"), SqlServerUrlServer.S3Secret);
            await Connect(u, restore.Storage);
            u.Click(u.Find<Button>(T("Storage.NewContainer"))); // asked for a name, then cancelled
            u.Click(u.Find<Button>(T("Common.Cancel")));
            if (restore.Storage.Container != bucket)
            {
                u.Pick(T("Backup.Container"), bucket);
            }

            await Until(() => restore.Storage.Items.Count == 1, "the objects");
            u.Check("s3.bak");
            u.Click(u.Find<Button>(T("MsRestore.ReadFiles")));
            await Until(() => !restore.IsBusy && (restore.Sets.Count > 0 || restore.StatusIsError), "the backup sets");
            restore.StatusIsError.ShouldBeFalse(restore.Status);
            u.Fill(T("MsRestore.Target"), copy);
            restore.Script.ShouldContain($"FROM URL = N'{url}'");
            await Restore(u, restore);
            (await server.ScalarAsync("SELECT COUNT(*) FROM dbo.t", copy)).ShouldBe(2);
        }
        finally
        {
            await server.DropDatabaseAsync(copy);
            await server.DropDatabaseAsync(db);
            await server.ExecuteAsync($"IF EXISTS (SELECT 1 FROM sys.credentials WHERE name = '{credential}') DROP CREDENTIAL [{credential}]");
        }
    }
}
