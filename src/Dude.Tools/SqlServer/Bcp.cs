using System.Globalization;
using Dude.Sdk.Backup;

namespace Dude.Tools.SqlServer;

/// <summary>What a bcp run does.</summary>
public enum BcpDirection
{
    /// <summary>A table or view to a data file (bcp … out).</summary>
    Out,

    /// <summary>A query's rows to a data file (bcp "query" queryout).</summary>
    QueryOut,

    /// <summary>A data file into a table (bcp … in).</summary>
    In,

    /// <summary>A format file describing a table (bcp … format nul).</summary>
    Format,
}

/// <summary>A bcp run: the table or query, the data file and bcp's options, each by its documented argument.</summary>
public sealed record BcpOptions
{
    /// <summary>database.schema.table, or the query of <see cref="BcpDirection.QueryOut"/>.</summary>
    public required string Source { get; init; }

    public BcpDirection Direction { get; init; } = BcpDirection.Out;

    /// <summary>The data file (for <see cref="BcpDirection.Format"/>, the format file written).</summary>
    public required string DataFile { get; init; }

    /// <summary>The data format: -n (native), -N (Unicode native), -c (character) or -w (Unicode character); none with a format file.</summary>
    public string Format { get; init; } = "-n";

    /// <summary>-f: a format file the run reads (in, out) or writes (format).</summary>
    public string? FormatFile { get; init; }

    /// <summary>-x: the format file written is XML.</summary>
    public bool XmlFormat { get; init; }

    /// <summary>-t and -r: field and row terminators of character data.</summary>
    public string? FieldTerminator { get; init; }

    public string? RowTerminator { get; init; }

    /// <summary>-b: rows per batch, each committed on its own (import).</summary>
    public int? BatchSize { get; init; }

    /// <summary>-m: errors allowed before the run stops.</summary>
    public int? MaxErrors { get; init; }

    /// <summary>-F and -L: the first and last rows copied.</summary>
    public int? FirstRow { get; init; }

    public int? LastRow { get; init; }

    /// <summary>-e: the file the rows that could not be copied go to.</summary>
    public string? ErrorFile { get; init; }

    /// <summary>-E: the file's identity values are kept (import).</summary>
    public bool KeepIdentity { get; init; }

    /// <summary>-k: empty columns stay NULL instead of taking their defaults (import).</summary>
    public bool KeepNulls { get; init; }

    /// <summary>-h: load hints (TABLOCK, CHECK_CONSTRAINTS, FIRE_TRIGGERS, ORDER(…), ROWS_PER_BATCH=…).</summary>
    public string? Hints { get; init; }

    /// <summary>-C: the code page of character data (ACP, OEM, RAW or a number).</summary>
    public string? CodePage { get; init; }

    /// <summary>-S: the server as bcp reaches it ("host,port").</summary>
    public required string Server { get; init; }

    /// <summary>-U: the SQL login; empty for Windows authentication (-T).</summary>
    public string User { get; init; } = string.Empty;

    /// <summary>-d: the database a query (or a two-part table name) runs in.</summary>
    public string? Database { get; init; }

    /// <summary>-u: the server's certificate is trusted without validation.</summary>
    public bool TrustServerCertificate { get; init; }
    /// <summary>bcp runs on Windows: a format run's empty data file is nul there, /dev/null elsewhere.</summary>
    public bool OnWindows { get; init; }
}

/// <summary>
/// The bcp utility's command lines. The password never goes on the command line: bcp asks for it when -P is left out,
/// and reads the answer from its standard input.
/// </summary>
public static class Bcp
{
    public const string Tool = "bcp";

    /// <summary>The data formats bcp writes and reads without a format file.</summary>
    public static IReadOnlyList<string> Formats { get; } = ["-n", "-N", "-c", "-w"];

    /// <summary>The command of a run; <paramref name="password"/> goes to bcp's standard input (SQL logins only).</summary>
    public static NativeCommand Command(BcpOptions options, string? password)
    {
        ArgumentNullException.ThrowIfNull(options);
        var arguments = new List<string>
        {
            options.Source,
            options.Direction switch
            {
                BcpDirection.QueryOut => "queryout",
                BcpDirection.In => "in",
                BcpDirection.Format => "format",
                _ => "out",
            },
        };
        var paths = new List<int>();
        void Path(string flag, string path)
        {
            if (flag.Length > 0)
            {
                arguments.Add(flag);
            }

            paths.Add(arguments.Count);
            arguments.Add(path);
        }

        void Add(string flag, object? value)
        {
            if (value is not null && $"{value}".Length > 0)
            {
                arguments.AddRange([flag, Convert.ToString(value, CultureInfo.InvariantCulture)!]);
            }
        }

        if (options.Direction == BcpDirection.Format)
        {
            arguments.Add(options.OnWindows ? "nul" : "/dev/null");
            Path("-f", options.DataFile);
            if (options.XmlFormat)
            {
                arguments.Add("-x");
            }
        }
        else
        {
            Path(string.Empty, options.DataFile);
            if (options.FormatFile is { Length: > 0 } formatFile)
            {
                Path("-f", formatFile);
            }
        }

        if (options.Direction == BcpDirection.Format || options.FormatFile is not { Length: > 0 })
        {
            arguments.Add(Formats.Contains(options.Format) ? options.Format : "-n");
        }

        Add("-t", options.FieldTerminator);
        Add("-r", options.RowTerminator);
        Add("-b", options.BatchSize);
        Add("-m", options.MaxErrors);
        Add("-F", options.FirstRow);
        Add("-L", options.LastRow);
        if (options.ErrorFile is { Length: > 0 } errorFile)
        {
            Path("-e", errorFile);
        }

        if (options.KeepIdentity)
        {
            arguments.Add("-E");
        }

        if (options.KeepNulls)
        {
            arguments.Add("-k");
        }

        Add("-h", options.Hints);
        Add("-C", options.CodePage);
        Add("-S", options.Server);
        Add("-d", options.Database);
        if (options.User.Length > 0)
        {
            arguments.AddRange(["-U", options.User]);
        }
        else
        {
            arguments.Add("-T");
        }

        if (options.TrustServerCertificate)
        {
            arguments.Add("-u");
        }

        return new NativeCommand(Tool, arguments) { PathArguments = paths, Input = options.User.Length > 0 ? password ?? string.Empty : null };
    }
}
