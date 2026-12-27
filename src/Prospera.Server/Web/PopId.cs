using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Prospera.Server.Web;

/// <summary>A popover's id, from the name on its button. The same each time a part is rendered, as a part that is swapped in needs.</summary>
internal static class PopId
{
    /// <param name="label">What the button is called. Two on one page must not be called the same.</param>
    /// <param name="inPanel">In a panel, which may be over a page with the same label.</param>
    public static string Of(string label, bool inPanel) =>
        $"{(inPanel ? "over" : "pop")}-{BinaryPrimitives.ReadUInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes(label))):x16}";
}
