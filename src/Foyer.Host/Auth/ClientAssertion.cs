using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Foyer.Host.Auth;

/// <summary>
/// A certificate credential for the code exchange (RFC 7523 <c>private_key_jwt</c>), Entra ID's preferred alternative to a
/// client secret: Foyer signs a short-lived assertion with the certificate's private key and sends it in place of a secret.
/// Rotating the certificate is a file swap and a restart, never a code change (IDN-042).
/// </summary>
internal static class ClientAssertion
{
    public const string Type = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer";

    /// <summary>ERROR_INVALID_PASSWORD, on Linux too.</summary>
    private const int WrongPassword = unchecked((int)0x80070056);

    /// <summary>The certificate (with its private key) at <paramref name="path"/>, a PKCS#12 / .pfx file.</summary>
    public static X509Certificate2 Load(string path, string? password) =>
        X509CertificateLoader.LoadPkcs12FromFile(path, string.IsNullOrEmpty(password) ? null : password);

    /// <summary>
    /// The one the settings name, or null when they name none. One that can't be used is refused by its setting and its file, with nothing of what's in it: read
    /// only when somebody signs in, it was an error on every page of a Foyer that said it was well.
    /// </summary>
    public static X509Certificate2? Of(FoyerAuthOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.ClientCertificatePath)) return null;
        X509Certificate2 certificate;
        try
        {
            certificate = Load(options.ClientCertificatePath, options.ClientCertificatePassword);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        {
            // What the disk said comes wrapped, as a failure to read a certificate.
            var why = (e.InnerException ?? e) switch
            {
                _ when Directory.Exists(options.ClientCertificatePath) => "that's a folder, which Docker makes when the file it was told of isn't there",
                FileNotFoundException or DirectoryNotFoundException => "there's no such file",
                UnauthorizedAccessException => "Foyer isn't allowed to read it",
                CryptographicException { HResult: WrongPassword } => "Auth:ClientCertificatePassword isn't its password",
                CryptographicException or EndOfStreamException => "it isn't a .pfx",
                _ => "it can't be read",
            };
            throw new InvalidOperationException($"Foyer can't sign in with the certificate that Auth:ClientCertificatePath names, {options.ClientCertificatePath}: {why}.");
        }

        if (certificate.HasPrivateKey) return certificate;
        certificate.Dispose();
        throw new InvalidOperationException($"Foyer can't sign in with the certificate that Auth:ClientCertificatePath names, {options.ClientCertificatePath}: it has no private key in it.");
    }

    /// <summary>A signed assertion that <paramref name="clientId"/> is calling <paramref name="tokenEndpoint"/>, good for five minutes.</summary>
    public static string Create(X509Certificate2 certificate, string clientId, string tokenEndpoint, DateTimeOffset now)
    {
        if (!certificate.HasPrivateKey)
        {
            throw new InvalidOperationException("Auth:ClientCertificatePath must hold the certificate's private key (a .pfx).");
        }

        var key = new X509SecurityKey(certificate);
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = clientId,
            Audience = tokenEndpoint,
            Claims = new Dictionary<string, object>
            {
                ["sub"] = clientId,
                ["jti"] = Guid.NewGuid().ToString("N"),
            },
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = now.AddMinutes(5).UtcDateTime,
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.RsaSsaPssSha256),
            // PS256 with the SHA-256 thumbprint is what Entra ID asks for (it accepts only PS256 or RS256 here); it finds the
            // uploaded certificate by that thumbprint.
            AdditionalHeaderClaims = new Dictionary<string, object>
            {
                ["x5t#S256"] = Base64UrlEncoder.Encode(certificate.GetCertHash(System.Security.Cryptography.HashAlgorithmName.SHA256)),
            },
        });
    }
}
