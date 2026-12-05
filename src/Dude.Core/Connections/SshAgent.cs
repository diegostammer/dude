using System.Buffers.Binary;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Security;

namespace Dude.Core.Connections;

/// <summary>A key held by an SSH agent: its public blob, algorithm and comment.</summary>
public sealed record AgentIdentity(byte[] PublicKeyBlob, string Algorithm, string Comment);

/// <summary>
/// Talks to an SSH agent (OpenSSH ssh-agent through SSH_AUTH_SOCK, or the OpenSSH agent pipe on Windows) to list
/// keys and sign authentication requests, so private keys never leave the agent.
/// </summary>
public sealed class SshAgent(Func<Stream> connect)
{
    private const byte Failure = 5;
    private const byte RequestIdentities = 11;
    private const byte IdentitiesAnswer = 12;
    private const byte SignRequest = 13;
    private const byte SignResponse = 14;

    /// <summary>RSA keys sign with rsa-sha2-256 (servers increasingly refuse SHA-1 "ssh-rsa" signatures).</summary>
    internal const uint RsaSha256Flag = 2;

    /// <summary>The agent from SSH_AUTH_SOCK, the OpenSSH pipe on Windows, or null when none is configured.</summary>
    public static SshAgent? FromEnvironment(Func<string, string?> environment, bool windows)
    {
        ArgumentNullException.ThrowIfNull(environment);
        if (environment("SSH_AUTH_SOCK") is { Length: > 0 } socket)
        {
            return new SshAgent(() =>
            {
                var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                client.Connect(new UnixDomainSocketEndPoint(socket));
                return new NetworkStream(client, ownsSocket: true);
            });
        }

        return windows ? new SshAgent(ConnectWindowsAgent) : null;
    }

    [System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage(Justification = "Windows-only: the OpenSSH agent pipe exists only there.")]
    private static Stream ConnectWindowsAgent()
    {
        var pipe = new NamedPipeClientStream(".", "openssh-ssh-agent", PipeDirection.InOut);
        pipe.Connect(2000);
        return pipe;
    }

    public IReadOnlyList<AgentIdentity> ListIdentities()
    {
        var reply = Call([RequestIdentities]);
        Expect(reply, IdentitiesAnswer);
        var reader = new Reader(reply, 1);
        var count = reader.UInt32();
        var identities = new List<AgentIdentity>();
        for (var i = 0; i < count; i++)
        {
            var blob = reader.Bytes();
            var comment = Encoding.UTF8.GetString(reader.Bytes());
            identities.Add(new AgentIdentity(blob, Encoding.ASCII.GetString(new Reader(blob, 0).Bytes()), comment));
        }

        return identities;
    }

    /// <summary>Signs <paramref name="data"/> with the identity; returns the SSH signature blob (format name + signature).</summary>
    public byte[] Sign(AgentIdentity identity, byte[] data, uint flags = 0)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(data);
        var request = new MemoryStream();
        request.WriteByte(SignRequest);
        WriteBytes(request, identity.PublicKeyBlob);
        WriteBytes(request, data);
        WriteUInt32(request, flags);
        var reply = Call(request.ToArray());
        Expect(reply, SignResponse);
        return new Reader(reply, 1).Bytes();
    }

    /// <summary>SSH.NET key sources for every agent key, for public-key authentication.</summary>
    public IPrivateKeySource[] KeySources() => [.. ListIdentities().Select(i => new AgentKeySource(this, i))];

    private byte[] Call(byte[] message)
    {
        using var stream = connect();
        var frame = new byte[4 + message.Length];
        BinaryPrimitives.WriteUInt32BigEndian(frame, (uint)message.Length);
        message.CopyTo(frame, 4);
        stream.Write(frame);
        stream.Flush();
        var header = new byte[4];
        stream.ReadExactly(header);
        var reply = new byte[BinaryPrimitives.ReadUInt32BigEndian(header)];
        stream.ReadExactly(reply);
        return reply;
    }

    private static void Expect(byte[] reply, byte type)
    {
        if (reply.Length == 0 || reply[0] != type)
        {
            throw new ConnectionException(reply.Length > 0 && reply[0] == Failure ? "The SSH agent refused the request." : "Unexpected reply from the SSH agent.");
        }
    }

    internal static void WriteBytes(Stream stream, byte[] bytes)
    {
        WriteUInt32(stream, (uint)bytes.Length);
        stream.Write(bytes);
    }

    internal static void WriteUInt32(Stream stream, uint value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(buffer, value);
        stream.Write(buffer);
    }

    internal sealed class Reader(byte[] data, int position)
    {
        private int _position = position;

        public uint UInt32()
        {
            var value = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(_position, 4));
            _position += 4;
            return value;
        }

        public byte[] Bytes()
        {
            var length = (int)UInt32();
            var value = data[_position..(_position + length)];
            _position += length;
            return value;
        }
    }

    /// <summary>An agent key as SSH.NET sees it: public data from the agent, signatures made by the agent.</summary>
    private sealed class AgentKeySource(SshAgent agent, AgentIdentity identity) : IPrivateKeySource
    {
        public IReadOnlyCollection<HostAlgorithm> HostKeyAlgorithms { get; } =
            identity.Algorithm == "ssh-rsa"
                ? [new AgentAlgorithm(agent, identity, "rsa-sha2-256", RsaSha256Flag)]
                : [new AgentAlgorithm(agent, identity, identity.Algorithm, 0)];
    }

    private sealed class AgentAlgorithm(SshAgent agent, AgentIdentity identity, string name, uint flags) : HostAlgorithm(name)
    {
        public override byte[] Data => identity.PublicKeyBlob;

        public override byte[] Sign(byte[] data) => agent.Sign(identity, data, flags);

        public override bool VerifySignature(byte[] data, byte[] signature) => throw new NotSupportedException("Agent keys only sign.");
    }
}
