using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace Foyer.Host.Infrastructure;

/// <summary>Words the database keeps closed, with the keys the containers share: an assistant's question, what a notice says. Their being unreadable is never an error: the database may have been restored without its keys.</summary>
internal sealed class KeptWords(IDataProtectionProvider keys, string of)
{
    private readonly IDataProtector protector = keys.CreateProtector(of);

    public string Close(string words) => protector.Protect(words);

    /// <summary>Null when there are none, or they can't be read.</summary>
    public string? Open(string? closed)
    {
        try
        {
            return closed is null ? null : protector.Unprotect(closed);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
