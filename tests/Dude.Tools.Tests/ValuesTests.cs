using System.Numerics;
using System.Text;
using Dude.Tools.Values;

namespace Dude.Tools.Tests;

public class CellValuesTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0];

    [Fact]
    [Feature("GRID-0065", "GRID-0241", "GRID-0062", "GRID-0018")]
    public void Kinds_come_from_the_type_the_server_type_and_the_content()
    {
        CellValues.Detect(null).ShouldBe(ValueKind.Null);
        CellValues.Detect(DBNull.Value).ShouldBe(ValueKind.Null);
        CellValues.Detect(Png).ShouldBe(ValueKind.Image);
        CellValues.Detect(new byte[] { 1, 2 }).ShouldBe(ValueKind.Binary);
        CellValues.Detect(true).ShouldBe(ValueKind.Boolean);
        CellValues.Detect("not json", "json").ShouldBe(ValueKind.Json);
        CellValues.Detect("x", "JSONB").ShouldBe(ValueKind.Json);
        CellValues.Detect("x", "xml").ShouldBe(ValueKind.Xml);
        CellValues.Detect("{\"a\": 1}").ShouldBe(ValueKind.Json);
        CellValues.Detect("{\"a\": 1}", "nvarchar", jsonInText: false).ShouldBe(ValueKind.Text);
        CellValues.Detect("{\"a\": 1}", "json", jsonInText: false).ShouldBe(ValueKind.Json);
        CellValues.Detect("<a/>", "nvarchar", jsonInText: false).ShouldBe(ValueKind.Xml);
        CellValues.Detect(" [1, 2] ").ShouldBe(ValueKind.Json);
        CellValues.Detect("{not json}").ShouldBe(ValueKind.Text);
        CellValues.Detect("[not json").ShouldBe(ValueKind.Text);
        CellValues.Detect("{").ShouldBe(ValueKind.Text);
        CellValues.Detect("<a><b/></a>").ShouldBe(ValueKind.Xml);
        CellValues.Detect("<a>").ShouldBe(ValueKind.Text);
        CellValues.Detect("<not xml").ShouldBe(ValueKind.Text);
        CellValues.Detect("https://example.com/x").ShouldBe(ValueKind.Url);
        CellValues.Detect("plain").ShouldBe(ValueKind.Text);
        foreach (object temporal in new object[] { DateTime.Now, DateTimeOffset.Now, DateOnly.MinValue, TimeOnly.MinValue, TimeSpan.Zero })
        {
            CellValues.Detect(temporal).ShouldBe(ValueKind.Temporal);
        }

        foreach (object number in new object[] { (byte)1, (sbyte)1, (short)1, (ushort)1, 1, 1u, 1L, 1ul, 1f, 1d, 1m, BigInteger.One })
        {
            CellValues.Detect(number).ShouldBe(ValueKind.Number);
        }

        CellValues.Detect(new[] { 1, 2 }).ShouldBe(ValueKind.Array);
        CellValues.Detect(Guid.Empty).ShouldBe(ValueKind.Text);
    }

    [Fact]
    [Feature("GRID-0073")]
    public void URLs_are_absolute_web_or_mail_links_without_spaces()
    {
        CellValues.IsUrl(null).ShouldBeFalse();
        CellValues.IsUrl(string.Empty).ShouldBeFalse();
        CellValues.IsUrl("http://a b").ShouldBeFalse();
        CellValues.IsUrl("relative/path").ShouldBeFalse();
        CellValues.IsUrl("file:///etc/passwd").ShouldBeFalse();
        CellValues.IsUrl("ftp://host/file").ShouldBeTrue();
        CellValues.IsUrl("mailto:ada@example.com").ShouldBeTrue();
    }

    [Fact]
    [Feature("GRID-0149", "DATA-0034", "DATA-0065")]
    public void JSON_and_XML_are_checked_and_formatted()
    {
        CellValues.CheckJson("{\"a\":[1,2],\"b\":\"é\"}").Formatted.ShouldBe("{\n  \"a\": [\n    1,\n    2\n  ],\n  \"b\": \"é\"\n}".ReplaceLineEndings());
        CellValues.CheckJson("{ \"a\" : 1 }", indent: false).Formatted.ShouldBe("{\"a\":1}");
        CellValues.CheckJson("null").ShouldBe(new DocumentCheck(true, "null", null, null, null));
        var broken = CellValues.CheckJson("{\n  \"a\": }");
        broken.IsValid.ShouldBeFalse();
        broken.Line.ShouldBe(2);
        broken.Column.ShouldNotBeNull();
        broken.Error.ShouldNotBeNullOrEmpty();
        Should.Throw<ArgumentNullException>(() => CellValues.CheckJson(null!));

        CellValues.CheckXml("<a><b>x</b></a>").Formatted.ShouldBe("<a>\n  <b>x</b>\n</a>".ReplaceLineEndings());
        var bad = CellValues.CheckXml("<a>\n<b></a>");
        bad.IsValid.ShouldBeFalse();
        bad.Line.ShouldBe(2);
        Should.Throw<ArgumentNullException>(() => CellValues.CheckXml(null!));
    }

    [Fact]
    [Feature("GRID-0061", "GRID-0173")]
    public void Images_are_recognised_by_their_signature()
    {
        CellValues.DetectImage(Png).ShouldBe(ImageFormat.Png);
        CellValues.DetectImage([0xFF, 0xD8, 0xFF, 0xE0]).ShouldBe(ImageFormat.Jpeg);
        CellValues.DetectImage("GIF89a"u8).ShouldBe(ImageFormat.Gif);
        CellValues.DetectImage("GIF87a"u8).ShouldBe(ImageFormat.Gif);
        CellValues.DetectImage("BM____________"u8).ShouldBe(ImageFormat.Bmp);
        CellValues.DetectImage("RIFF____WEBPVP8 "u8).ShouldBe(ImageFormat.Webp);
        CellValues.DetectImage([0, 0, 1, 0, 1, 0]).ShouldBe(ImageFormat.Ico);
        CellValues.DetectImage([0x49, 0x49, 0x2A, 0]).ShouldBe(ImageFormat.Tiff);
        CellValues.DetectImage([0x4D, 0x4D, 0, 0x2A]).ShouldBe(ImageFormat.Tiff);
        CellValues.DetectImage("BM"u8).ShouldBeNull();
        CellValues.DetectImage("RIFF____WAVEfmt "u8).ShouldBeNull();
        CellValues.DetectImage("RIFF"u8).ShouldBeNull();
        CellValues.DetectImage("plain text, long enough"u8).ShouldBeNull();
        CellValues.DetectImage([]).ShouldBeNull();
    }

    [Fact]
    [Feature("GRID-0171", "DATA-0066", "GRID-0131")]
    public void Binary_shows_as_a_hex_dump_or_text_and_hex_can_be_typed()
    {
        var bytes = Encoding.ASCII.GetBytes("Hello, world!\n\u0001xyz");
        CellValues.HexDump(bytes, width: 8).ShouldBe(
            "00000000  48 65 6C 6C 6F 2C 20 77  |Hello, w|\n" +
            "00000008  6F 72 6C 64 21 0A 01 78  |orld!..x|\n" +
            "00000010  79 7A                    |yz|\n");
        CellValues.HexDump(new byte[5000], maxBytes: 16).ShouldEndWith("… 4,984 more bytes\n");
        Should.Throw<ArgumentOutOfRangeException>(() => CellValues.HexDump(bytes, width: 0));
        Should.Throw<ArgumentOutOfRangeException>(() => CellValues.HexDump(bytes, maxBytes: -1));
        Should.Throw<ArgumentNullException>(() => CellValues.HexDump(null!));

        CellValues.ParseHex("0x48 65").ShouldBe([0x48, 0x65]);
        CellValues.ParseHex("\\x4865").ShouldBe([0x48, 0x65]);
        CellValues.ParseHex("48-65:6c\n6C").ShouldBe([0x48, 0x65, 0x6C, 0x6C]);
        CellValues.ParseHex("486").ShouldBeNull();
        CellValues.ParseHex("zz").ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => CellValues.ParseHex(null!));

        foreach (var encoding in Enum.GetValues<BinaryEncoding>())
        {
            CellValues.Decode(CellValues.Encode("Ab", encoding), encoding).ShouldBe("Ab");
        }

        CellValues.Encode("é", BinaryEncoding.Latin1).ShouldBe([0xE9]);
        CellValues.Encode("é", BinaryEncoding.Utf16BigEndian).ShouldBe([0x00, 0xE9]);
        Should.Throw<ArgumentNullException>(() => CellValues.Decode(null!, BinaryEncoding.Utf8));
        Should.Throw<ArgumentNullException>(() => CellValues.Encode(null!, BinaryEncoding.Utf8));
    }

    [Fact]
    [Feature("GRID-0172")]
    public void Numbers_read_as_UNIX_time_in_seconds_or_milliseconds()
    {
        CellValues.FromUnixTime(0).ShouldBe(DateTimeOffset.UnixEpoch);
        CellValues.FromUnixTime(1_700_000_000).ShouldBe(DateTimeOffset.FromUnixTimeSeconds(1_700_000_000));
        CellValues.FromUnixTime(1_700_000_000_000).ShouldBe(DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_000));
        CellValues.FromUnixTime(long.MaxValue).ShouldBeNull();
        CellValues.FromUnixTime(long.MinValue).ShouldBeNull();
    }

    [Fact]
    [Feature("GRID-0062", "GRID-0063")]
    public void Values_show_in_full_and_arrays_round_trip_as_text()
    {
        CellValues.Size(10).ShouldBe("10 B");
        CellValues.Size(1536).ShouldBe("1.5 KB");
        CellValues.Size(5L << 50).ShouldBe("5120 TB");

        CellValues.FullText(null).ShouldBe(string.Empty);
        CellValues.FullText(DBNull.Value).ShouldBe(string.Empty);
        CellValues.FullText("x").ShouldBe("x");
        CellValues.FullText(new byte[] { 0xAB }).ShouldBe("0xAB");
        CellValues.FullText(false).ShouldBe("false");
        CellValues.FullText(true).ShouldBe("true");
        CellValues.FullText(new DateTime(2026, 1, 2)).ShouldBe("2026-01-02");
        CellValues.FullText(new DateTime(2026, 1, 2, 3, 4, 5)).ShouldBe("2026-01-02 03:04:05");
        CellValues.FullText(new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc)).ShouldBe("2026-01-02 00:00:00");
        CellValues.FullText(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(1))).ShouldBe("2026-01-02 03:04:05+01:00");
        CellValues.FullText(new DateOnly(2026, 1, 2)).ShouldBe("2026-01-02");
        CellValues.FullText(new TimeOnly(3, 4, 5)).ShouldBe("03:04:05");
        CellValues.FullText(1.5m).ShouldBe("1.5");
        CellValues.FullText(new object?[] { "a b", null, "", "NULL", "x\"y", "c", 1 }).ShouldBe("{\"a b\",NULL,\"\",\"NULL\",\"x\\\"y\",c,1}");
        CellValues.FullText(new Uri("https://x.org/")).ShouldBe("https://x.org/");
        CellValues.FullText(new Plain("p")).ShouldBe("p");
        CellValues.FullText(new Plain(null)).ShouldBe(string.Empty);

        CellValues.Items(new[] { 1, 2 }).ShouldBe([1, 2]);
        CellValues.Items("text").ShouldBeNull();
        CellValues.Items(new byte[] { 1 }).ShouldBeNull();
        CellValues.Items(null).ShouldBeNull();
        CellValues.ArrayText(["a", null, "b,c"]).ShouldBe("{a,NULL,\"b,c\"}");
        CellValues.ArrayText(["{", "}", "\\"]).ShouldBe("{\"{\",\"}\",\"\\\\\"}");
        Should.Throw<ArgumentNullException>(() => CellValues.ArrayText(null!));

        CellValues.ParseArray("{a, \"b, c\" ,NULL,\"NULL\",x\\\"y}").ShouldBe(["a", "b, c", null, "NULL", "x\"y"]);
        CellValues.ParseArray(" {} ").ShouldBeEmpty();
        CellValues.ParseArray("{\\}").ShouldBe(["\\"]);
        CellValues.ParseArray("not an array").ShouldBeNull();
        CellValues.ParseArray("{").ShouldBeNull();
        CellValues.ParseArray("{a").ShouldBeNull();
        CellValues.ParseArray(CellValues.ArrayText(["x y", null, "z"])).ShouldBe(["x y", null, "z"]);
        Should.Throw<ArgumentNullException>(() => CellValues.ParseArray(null!));
    }

    private sealed class Plain(string? text)
    {
        public override string? ToString() => text;
    }
}
