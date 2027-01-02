using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Foyer.IntegrationTests;

/// <summary>A phone's passkey with no phone: it makes one and signs with it as WebAuthn says, so that Foyer's checks are the real ones. Each thing it could do wrong can be asked for.</summary>
internal sealed class MadeUpAuthenticator(string domain)
{
    private readonly ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public byte[] Id { get; } = RandomNumberGenerator.GetBytes(16);
    private string owner = "";

    /// <summary>It was there, looked at the finger, and can be on more than one device.</summary>
    private const byte Present = 0x01, Verified = 0x04, Backed = 0x18, HasKey = 0x40;

    private static string B(ReadOnlySpan<byte> bytes) => Base64Url.EncodeToString(bytes);

    private static byte[] Client(string type, string asked, string origin) =>
        JsonSerializer.SerializeToUtf8Bytes(new { type, challenge = (string)JsonNode.Parse(asked)!["challenge"]!, origin, crossOrigin = false });

    private byte[] About(byte flags, uint count)
    {
        var counted = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(counted, count);
        return [.. SHA256.HashData(Encoding.UTF8.GetBytes(domain)), flags, .. counted];
    }

    /// <summary>The answer to being asked to make one.</summary>
    public string Make(string asked, string origin, bool verified = true)
    {
        owner = (string)JsonNode.Parse(asked)!["user"]!["id"]!;
        var q = key.ExportParameters(false).Q;
        // COSE, as CBOR: {1: 2 (EC), 3: -7 (ES256), -1: 1 (P-256), -2: x, -3: y}.
        byte[] cose = [0xA5, 0x01, 0x02, 0x03, 0x26, 0x20, 0x01, 0x21, 0x58, 0x20, .. q.X!, 0x22, 0x58, 0x20, .. q.Y!];
        byte[] about = [.. About((byte)(Present | (verified ? Verified : 0) | Backed | HasKey), 0), .. new byte[16], 0, (byte)Id.Length, .. Id, .. cose];
        // {"fmt": "none", "attStmt": {}, "authData": about}.
        byte[] attestation = [0xA3, 0x63, .. "fmt"u8, 0x64, .. "none"u8, 0x67, .. "attStmt"u8, 0xA0, 0x68, .. "authData"u8, 0x58, (byte)about.Length, .. about];
        return JsonSerializer.Serialize(new
        {
            id = B(Id), rawId = B(Id), type = "public-key", clientExtensionResults = new { },
            response = new { clientDataJSON = B(Client("webauthn.create", asked, origin)), attestationObject = B(attestation), transports = new[] { "internal" } },
        });
    }

    /// <summary>The answer to being asked who it is.</summary>
    public string Answer(string asked, string origin, bool verified = true, bool badSignature = false, uint count = 0)
    {
        var (client, about) = (Client("webauthn.get", asked, origin), About((byte)(Present | (verified ? Verified : 0) | Backed), count));
        var signature = key.SignData([.. about, .. SHA256.HashData(client)], HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        if (badSignature) signature[^1] ^= 1;
        return JsonSerializer.Serialize(new
        {
            id = B(Id), rawId = B(Id), type = "public-key", clientExtensionResults = new { },
            response = new { clientDataJSON = B(client), authenticatorData = B(about), signature = B(signature), userHandle = owner },
        });
    }
}
