using Dude.Tools.SqlServer;

namespace Dude.Tools.Tests;

/// <summary>Backup URLs: S3 or Azure, and the credentials SQL Server finds by the container's URL.</summary>
public sealed class BackupUrlsTests
{
    [Fact]
    [Feature("BKUP-0004", "BKUP-0003")]
    public void Urls_are_told_apart_from_files()
    {
        BackupUrls.IsS3(" S3://minio:9000/b/x.bak").ShouldBeTrue();
        BackupUrls.IsS3("https://a.blob.core.windows.net/c/x.bak").ShouldBeFalse();
        BackupUrls.IsUrl("s3://minio:9000/b/x.bak").ShouldBeTrue();
        BackupUrls.IsUrl(" https://a.blob.core.windows.net/c/x.bak").ShouldBeTrue();
        BackupUrls.IsUrl("/var/opt/mssql/data/x.bak").ShouldBeFalse();
    }

    [Fact]
    [Feature("BKUP-0004")]
    public void The_credential_of_a_container_is_dropped_and_made_again()
    {
        const string Container = "https://a.blob.core.windows.net/c'1";
        const string Drop = "IF EXISTS (SELECT 1 FROM sys.credentials WHERE name = N'https://a.blob.core.windows.net/c''1') DROP CREDENTIAL [https://a.blob.core.windows.net/c'1];";
        BackupUrls.Credential(UrlCredentialKind.SharedAccessSignature, Container, " ?sv=1&sig=a'b ").ShouldBe(
            [Drop, "CREATE CREDENTIAL [https://a.blob.core.windows.net/c'1] WITH IDENTITY = 'SHARED ACCESS SIGNATURE', SECRET = 'sv=1&sig=a''b';"]);
        BackupUrls.Credential(UrlCredentialKind.ManagedIdentity, Container, "-")[1].ShouldBe("CREATE CREDENTIAL [https://a.blob.core.windows.net/c'1] WITH IDENTITY = 'Managed Identity';");
        BackupUrls.Credential(UrlCredentialKind.S3AccessKey, "s3://minio:9000/b", "ak:s'k")[1].ShouldBe("CREATE CREDENTIAL [s3://minio:9000/b] WITH IDENTITY = 'S3 Access Key', SECRET = 'ak:s''k';");
    }
}
