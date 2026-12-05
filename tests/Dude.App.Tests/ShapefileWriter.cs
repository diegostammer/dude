using System.Buffers.Binary;
using System.Text;

namespace Dude.App.Tests;

/// <summary>A dBase attribute of a test shapefile.</summary>
public sealed record TestField(string Name, char Type, int Length, int Decimals = 0);

/// <summary>A feature of a test shapefile: its attribute texts, whether it is deleted, and its parts (null: a null shape).</summary>
public sealed record TestFeature(IReadOnlyList<string> Values, IReadOnlyList<IReadOnlyList<(double X, double Y)>>? Parts, bool Deleted = false);

/// <summary>Writes small ESRI shapefiles (.shp, .dbf and optionally .prj and .cpg) for the tests, as a GIS tool would.</summary>
public static class ShapefileWriter
{
    public const string Wgs84 = """GEOGCS["GCS_WGS_1984",DATUM["D_WGS_1984",SPHEROID["WGS_1984",6378137.0,298.257223563]],PRIMEM["Greenwich",0.0],UNIT["Degree",0.0174532925199433]]""";

    /// <summary>Writes path (.shp) and the files beside it; shapeType is 1 (point), 3 (line), 5 (polygon) or 8 (multipoint), +10 for Z.</summary>
    public static void Write(string path, int shapeType, IReadOnlyList<TestField> fields, IReadOnlyList<TestFeature> features, string? projection = null, string? codePage = null, Encoding? encoding = null)
    {
        var records = new List<byte[]>();
        foreach (var feature in features)
        {
            records.Add(Record(shapeType, feature.Parts));
        }

        using (var shp = new MemoryStream())
        {
            var header = new byte[100];
            BinaryPrimitives.WriteInt32BigEndian(header, 9994);
            BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(24), (100 + records.Sum(r => r.Length + 8)) / 2);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(28), 1000);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(32), shapeType);
            shp.Write(header);
            for (var i = 0; i < records.Count; i++)
            {
                var recordHeader = new byte[8];
                BinaryPrimitives.WriteInt32BigEndian(recordHeader, i + 1);
                BinaryPrimitives.WriteInt32BigEndian(recordHeader.AsSpan(4), records[i].Length / 2);
                shp.Write(recordHeader);
                shp.Write(records[i]);
            }

            File.WriteAllBytes(path, shp.ToArray());
        }

        File.WriteAllBytes(Path.ChangeExtension(path, ".dbf"), Dbf(fields, features, encoding ?? Encoding.Latin1));
        if (projection is not null)
        {
            File.WriteAllText(Path.ChangeExtension(path, ".prj"), projection);
        }

        if (codePage is not null)
        {
            File.WriteAllText(Path.ChangeExtension(path, ".cpg"), codePage);
        }
    }

    private static byte[] Record(int shapeType, IReadOnlyList<IReadOnlyList<(double X, double Y)>>? parts)
    {
        using var data = new MemoryStream();
        void Int(int value)
        {
            Span<byte> b = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(b, value);
            data.Write(b);
        }

        void Double(double value)
        {
            Span<byte> b = stackalloc byte[8];
            BinaryPrimitives.WriteDoubleLittleEndian(b, value);
            data.Write(b);
        }

        if (parts is null)
        {
            Int(0);
            return data.ToArray();
        }

        Int(shapeType);
        var points = parts.SelectMany(p => p).ToList();
        switch (shapeType % 10)
        {
            case 1:
                Double(points[0].X);
                Double(points[0].Y);
                if (shapeType > 10)
                {
                    Double(0); // Z
                    Double(0); // M
                }

                break;
            case 8:
                for (var i = 0; i < 4; i++)
                {
                    Double(0);
                }

                Int(points.Count);
                foreach (var (x, y) in points)
                {
                    Double(x);
                    Double(y);
                }

                break;
            default:
                for (var i = 0; i < 4; i++)
                {
                    Double(0);
                }

                Int(parts.Count);
                Int(points.Count);
                var start = 0;
                foreach (var part in parts)
                {
                    Int(start);
                    start += part.Count;
                }

                foreach (var (x, y) in points)
                {
                    Double(x);
                    Double(y);
                }

                break;
        }

        return data.ToArray();
    }

    private static byte[] Dbf(IReadOnlyList<TestField> fields, IReadOnlyList<TestFeature> features, Encoding encoding)
    {
        var headerLength = 32 + (32 * fields.Count) + 1;
        var recordLength = 1 + fields.Sum(f => f.Length);
        var data = new byte[headerLength + (recordLength * features.Count) + 1];
        data[0] = 0x03;
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), features.Count);
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(8), (short)headerLength);
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(10), (short)recordLength);
        for (var i = 0; i < fields.Count; i++)
        {
            var at = 32 + (32 * i);
            Encoding.ASCII.GetBytes(fields[i].Name).CopyTo(data, at);
            data[at + 11] = (byte)fields[i].Type;
            data[at + 16] = (byte)fields[i].Length;
            data[at + 17] = (byte)fields[i].Decimals;
        }

        data[headerLength - 1] = 0x0D;
        for (var r = 0; r < features.Count; r++)
        {
            var at = headerLength + (r * recordLength);
            data[at] = (byte)(features[r].Deleted ? '*' : ' ');
            var offset = at + 1;
            for (var f = 0; f < fields.Count; f++)
            {
                var bytes = encoding.GetBytes(features[r].Values[f]);
                var field = Enumerable.Repeat((byte)' ', fields[f].Length).ToArray();
                (fields[f].Type is 'N' or 'F' ? bytes.AsSpan() : bytes).CopyTo(field.AsSpan(fields[f].Type is 'N' or 'F' ? fields[f].Length - bytes.Length : 0));
                field.CopyTo(data, offset);
                offset += fields[f].Length;
            }
        }

        data[^1] = 0x1A;
        return data;
    }
}
