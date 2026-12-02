using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Solace.Common.Asp.Json;

namespace Solace.AuthServer.Features.PlayfabApi.Inventory;

[Handler]
[MapGet("inventory/GetReceiptIssuerCertificateAsPem")]
[MapGroup<PlayfabApiGroup>]
public sealed partial class GetReceiptIssuerCertificateAsPem(
    PlayfabReceiptService receiptService
)
{
    public sealed record Query;

    [ForcePascalCase]
    public sealed record Response(
        string PemCert
    );

    private ValueTask<Ok<OkResponse<Response>>> HandleAsync(
        Query _,
        CancellationToken cancellationToken
    )
        => ValueTask.FromResult(TypedResults.Ok(new OkResponse<Response>(
            200,
            "OK",
            new Response(receiptService.CertificatePem)
        )));
}
