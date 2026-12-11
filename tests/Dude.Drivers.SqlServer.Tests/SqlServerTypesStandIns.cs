// Stand-ins for Microsoft.SqlServer.Types, which the driver tests do not load: SqlServerValues recognises the library's
// objects by namespace and type name and writes them back to their bytes through their Write method.
namespace Microsoft.SqlServer.Types;

/// <summary>Writes the bytes it holds, as the real type's IBinarySerialize.Write does.</summary>
public sealed class SqlGeography(byte[] bytes)
{
    public void Write(BinaryWriter writer) => writer.Write(bytes);
}

/// <summary>Writes the bytes it holds, as the real type's IBinarySerialize.Write does.</summary>
public sealed class SqlHierarchyId(byte[] bytes)
{
    public void Write(BinaryWriter writer) => writer.Write(bytes);
}

/// <summary>A type of the library without a Write method.</summary>
public sealed class SqlGeometry;

/// <summary>A type of the library that is none of the three.</summary>
public sealed class SqlOther;
