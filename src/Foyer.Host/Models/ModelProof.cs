using Foyer.Host.Infrastructure;
using Microsoft.AspNetCore.DataProtection;

namespace Foyer.Host.Models;

/// <summary>Goes with a question a part's container puts to the front.</summary>
internal sealed class ModelProof(IDataProtectionProvider keys, IUsedProofs used, TimeProvider clock) : ProofOnce(keys, "foyer.model-question.v1", used, clock)
{
    public const string Header = "X-Foyer-Model-Question";
}
