using System.Text;
using Microsoft.AspNetCore.DataProtection;

namespace Mise.Server.Cooking.Help;

/// <summary>Keeps what's asked, answered and photographed while cooking encrypted in the database, with Foyer's own keys: a copy of the database alone says none of it.</summary>
public sealed class CookHelpSecrets(IDataProtectionProvider keys)
{
    private readonly IDataProtector words = keys.CreateProtector("mise.cook-help.words.v1"), photos = keys.CreateProtector("mise.cook-help.photos.v1");

    public byte[] Hide(string text) => words.Protect(Encoding.UTF8.GetBytes(text));
    public string Show(byte[] hidden) => Encoding.UTF8.GetString(words.Unprotect(hidden));
    public byte[] HidePhoto(byte[] photo) => photos.Protect(photo);
    public byte[] ShowPhoto(byte[] hidden) => photos.Unprotect(hidden);
}
