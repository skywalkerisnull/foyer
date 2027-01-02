using Foyer.Host.Infrastructure;
using Microsoft.AspNetCore.DataProtection;

namespace Foyer.Host.Parts;

/// <summary>Goes with what the front asks a part's container about people.</summary>
internal sealed class FrontProof(IDataProtectionProvider keys, IUsedProofs used, TimeProvider clock) : ProofOnce(keys, "foyer.front-asks.v1", used, clock)
{
    public const string Header = "X-Foyer-Front";
}
