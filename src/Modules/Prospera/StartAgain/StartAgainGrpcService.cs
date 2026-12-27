using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;

namespace Prospera.Server.StartAgain;

/// <summary>Clearing all of Prospera and putting it back.</summary>
[Authorize(Policy = ProsperaPolicies.Member)]
public sealed class StartAgainGrpcService : StartAgainService.StartAgainServiceBase
{
    public override Task<GetStartAgainResponse> GetStartAgain(GetStartAgainRequest request, ServerCallContext context) => base.GetStartAgain(request, context);

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override Task<StartAgainResponse> StartAgain(StartAgainRequest request, ServerCallContext context) => base.StartAgain(request, context);

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override Task<PutBackResponse> PutBack(PutBackRequest request, ServerCallContext context) => base.PutBack(request, context);
}
