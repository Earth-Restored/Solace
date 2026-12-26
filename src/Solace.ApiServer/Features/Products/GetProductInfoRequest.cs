using Solace.ApiServer.Utils;
using System.Text.Json.Serialization;

namespace Solace.ApiServer.Features.Products;

internal sealed record GetProductInfoRequest(
    GetProductInfoRequest.NfcChipR NfcChip
)
{
    public sealed record NfcChipR(
        [property: JsonConverter(typeof(NestedByteArrayConverter))]
        byte[][] Data
    );
}
