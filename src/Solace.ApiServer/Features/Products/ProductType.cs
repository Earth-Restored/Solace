using System.Text.Json.Serialization;

namespace Solace.ApiServer.Features.Products;

[JsonConverter(typeof(JsonStringEnumConverter<ProductType>))]
public enum ProductType
{
    MiniFig,
    NfcMiniFig,
}
