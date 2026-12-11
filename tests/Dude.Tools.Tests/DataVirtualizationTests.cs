using Dude.Tools.SqlServer;

namespace Dude.Tools.Tests;

/// <summary>Data virtualization (PolyBase) as DUDE writes it: credentials, sources of every kind, file formats, tables and OPENROWSET.</summary>
public sealed class DataVirtualizationTests
{
    [Fact]
    public void Sources_formats_and_tables_are_written_for_each_kind()
    {
        DataVirtualization.KindsFor(15).Select(k => k.Name).ShouldBe(["SQL Server", "Oracle", "Teradata", "MongoDB", "ODBC"]);
        DataVirtualization.KindsFor(16).Count.ShouldBe(7);
        DataVirtualization.Kind("S3").ToString().ShouldBe("S3");
        DataVirtualization.FormatTypes.ShouldBe(["DELIMITEDTEXT", "PARQUET"]);
        DataVirtualization.StateQuery.ShouldContain("IsPolyBaseInstalled");
        DataVirtualization.Enable(true).ShouldBe("EXEC sp_configure N'polybase enabled', 1;\nRECONFIGURE;");
        DataVirtualization.Enable(false).ShouldStartWith("EXEC sp_configure N'polybase enabled', 0;");
        DataVirtualization.MasterKey("p'w").ShouldEndWith("CREATE MASTER KEY ENCRYPTION BY PASSWORD = N'p''w';");
        DataVirtualization.Credential("c", "S3 Access Key", "a:b").ShouldBe("CREATE DATABASE SCOPED CREDENTIAL [c] WITH IDENTITY = N'S3 Access Key', SECRET = N'a:b';");

        var s3 = DataVirtualization.Kind("S3");
        DataVirtualization.DataSource("lake", s3, " minio:9000 ", "c", "ignored", pushdown: false).ShouldBe(
            "CREATE EXTERNAL DATA SOURCE [lake] WITH (LOCATION = N's3://minio:9000', CREDENTIAL = [c]);");
        DataVirtualization.DataSource("lake", s3, "s3://minio:9000/", string.Empty).ShouldBe("CREATE EXTERNAL DATA SOURCE [lake] WITH (LOCATION = N's3://minio:9000/');");
        DataVirtualization.DataSource("db", DataVirtualization.Kind("MongoDB"), "mongo:27017", "c", " ", pushdown: true).ShouldBe(
            "CREATE EXTERNAL DATA SOURCE [db] WITH (LOCATION = N'mongodb://mongo:27017', CREDENTIAL = [c]);");
        DataVirtualization.DataSource("db", DataVirtualization.Kind("SQL Server"), "sql:1433", "c", "Encrypt=No", pushdown: false).ShouldBe(
            "CREATE EXTERNAL DATA SOURCE [db] WITH (LOCATION = N'sqlserver://sql:1433', CREDENTIAL = [c], CONNECTION_OPTIONS = N'Encrypt=No', PUSHDOWN = OFF);");

        DataVirtualization.FileFormat("p", "PARQUET").ShouldBe("CREATE EXTERNAL FILE FORMAT [p] WITH (FORMAT_TYPE = PARQUET);");
        DataVirtualization.FileFormat("t", "DELIMITEDTEXT", "\t", "'", 3, "UTF16").ShouldBe(
            "CREATE EXTERNAL FILE FORMAT [t] WITH (FORMAT_TYPE = DELIMITEDTEXT, FORMAT_OPTIONS (FIELD_TERMINATOR = '\t', STRING_DELIMITER = '''', FIRST_ROW = 3, ENCODING = 'UTF16'));");
        DataVirtualization.FileFormat("d", "DELIMITEDTEXT").ShouldBe("CREATE EXTERNAL FILE FORMAT [d] WITH (FORMAT_TYPE = DELIMITEDTEXT, FORMAT_OPTIONS (FIELD_TERMINATOR = ',', ENCODING = 'UTF8'));");

        DataVirtualization.Table("[dbo].[t]", " a int ", "db.dbo.t", "src").ShouldBe("CREATE EXTERNAL TABLE [dbo].[t] (a int)\nWITH (LOCATION = N'db.dbo.t', DATA_SOURCE = [src]);");
        DataVirtualization.Table("[dbo].[t]", "a int", "/b/f.csv", "src", "csv").ShouldEndWith("DATA_SOURCE = [src], FILE_FORMAT = [csv]);");
        DataVirtualization.Preview("[dbo].[t]").ShouldBe("SELECT TOP (100) * FROM [dbo].[t];");
        DataVirtualization.OpenRowset("s", "/b/f.csv", "CSV", 1, "").ShouldBe("SELECT TOP (100) * FROM OPENROWSET(BULK N'/b/f.csv', DATA_SOURCE = N's', FORMAT = 'CSV') AS r;");
        DataVirtualization.OpenRowset("s", "/b/f.csv", "CSV", 2, "a int").ShouldContain("FORMAT = 'CSV', FIRSTROW = 2) WITH (a int) AS r;");
        DataVirtualization.OpenRowset("s", "/b/f.parquet", "PARQUET", 5, " a int ").ShouldBe("SELECT TOP (100) * FROM OPENROWSET(BULK N'/b/f.parquet', DATA_SOURCE = N's', FORMAT = 'PARQUET') WITH (a int) AS r;");

        DataVirtualization.DropTable("[dbo].[t]").ShouldBe("DROP EXTERNAL TABLE [dbo].[t];");
        DataVirtualization.DropDataSource("s").ShouldBe("DROP EXTERNAL DATA SOURCE [s];");
        DataVirtualization.DropFileFormat("f").ShouldBe("DROP EXTERNAL FILE FORMAT [f];");
        DataVirtualization.DropCredential("c").ShouldBe("DROP DATABASE SCOPED CREDENTIAL [c];");
    }
}
