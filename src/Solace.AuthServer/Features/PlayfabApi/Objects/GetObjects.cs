using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Solace.Common.Asp.Auth;

namespace Solace.AuthServer.Features.PlayfabApi.Objects;

[Handler]
[MapPost("Object/GetObjects")]
[MapGroup<PlayfabApiGroup>]
public sealed partial class GetObjects(
    CryptoSecrets cryptoSecrets,
    IHttpContextAccessor httpContextAccessor,
    ILogger<GetObjects> logger
)
{
    [JsonNamingPolicy(JsonKnownNamingPolicy.PascalCase)]
    public sealed record Query(
        RequestEntity Entity,
        object? EscapeObject
    );

    private async ValueTask<Results<ContentHttpResult, ForbidHttpResult, BadRequest>> HandleAsync(
        Query query,
        CancellationToken cancellationToken
    )
    {
        var httpContext = httpContextAccessor.HttpContext;
        Debug.Assert(httpContext is not null);

        var tokenUnion = PlayfabApiUtils.PlayfabAuth(cryptoSecrets, httpContext.Request, logger);

        if (tokenUnion is not EntityToken token)
        {
            var results = (Results<ForbidHttpResult, BadRequest>)tokenUnion.Value!;
            return results.Result is ForbidHttpResult forbid ? forbid : (BadRequest)results.Result;
        }

        if (token.Id != query.Entity.Id || token.Type != query.Entity.Type)
        {
            return TypedResults.Forbid();
        }

#pragma warning disable MA0002 // IEqualityComparer<string> or IComparer<string> is missing
        return query.Entity.Type switch
        {
            "master_player_account" => TypedResults.Content(JsonSerializer.Serialize(new OkResponse<Dictionary<string, object>>(
                    200,
                    "OK",
                    new Dictionary<string, object>()
                    {
                        ["ProfileVersion"] = 172,
                        ["Objects"] = new Dictionary<string, object>
                        {
                            ["personaProfile"] = new Dictionary<string, object>
                            {
                                ["ObjectName"] = "personaProfile",
                                ["DataObject"] = new Dictionary<string, object>
                                {
                                    ["personaCollection"] = new Dictionary<string, object>
                                    {
                                        ["universalApp"] = new object[]
                                        {
                                            new Dictionary<string, object>
                                            {
                                                ["id"] = "00000000-0000-0000-0000-000000000000_",
                                                ["isPlatformLocked"] = false,
                                                ["isTitleLocked"] = false,
                                                ["lastUsedPersonaSlot"] = "persona_profile_persona2",
                                                ["packId"] = "00000000-0000-0000-0000-000000000000",
                                                ["typeId"] = "skin"
                                            },
                                        },
                                    },
                                    ["version"] = "0.0.1",
                                }
                            },
                            ["personaProfile2"] = new Dictionary<string, object>
                            {
                                ["ObjectName"] = "personaProfile2",
                                ["DataObject"] = new Dictionary<string, object>
                                {
                                    ["slotname"] = "",
                                    ["personaCollection"] = new Dictionary<string, object?>
                                    {
                                        ["universalApp"] = new object[]
                                        {
                                            new Dictionary<string, object>
                                            {
                                                ["arm"] = "wide",
                                                ["skcol"] = "#ffb37b62",
                                                ["skin"] = false,
                                            },
                                            new Dictionary<string, object> { ["id"] = "c18e65aa-7b21-4637-9b63-8ad63622ef01.Custome4e3c9cbcb5b4b179a1034a6d5ef3d29" ,},
                                            new Dictionary<string, object> { ["id"] = "8f96d1f8-e9bb-40d2-acc8-eb79746c5d7c/d" ,},
                                            new Dictionary<string, object> { ["id"] = "1042557f-d1f9-44e3-ba78-f404e8fb7363/d" ,},
                                            new Dictionary<string, object> { ["id"] = "f1e4c577-19ba-4d77-9222-47f145857f78/d" ,},
                                            new Dictionary<string, object> { ["id"] = "49f93789-a512-4c47-95cb-0606cdc1c2be/d", },
                                            new Dictionary<string, object> { ["id"] = "68bfe60d-f30a-422f-b32c-72374ebdd057/d", },
                                            new Dictionary<string, object> { ["id"] = "b6702f0e-a4b5-497a-8820-6c8e3946bb55/d", },
                                            new Dictionary<string, object>
                                            {
                                                ["col"] = (string[])["#ff523d89", "#0", "#0", "#0"],
                                                ["id"] = "a0f263b3-e093-4c85-aadb-3759417898ff/d",
                                            },
                                            new Dictionary<string, object>
                                            {
                                                ["col"] = (string[])["#ff2f1f0f", "#0", "#0", "#0"],
                                                ["id"] = "2bb1473b-9a5c-4eae-9fd5-82302a6aa3da/d",
                                            },
                                            new Dictionary<string, object>
                                            {
                                                ["col"] = (string[])["#0", "#0", "#ff774235", "#0"],
                                                ["id"] = "2e4341c3-c014-4114-94b5-73968230aaaf/d",
                                            },
                                        },
                                        ["tplApps"] = null,
                                        ["tlApps"] = null,
                                        ["plApps"] = null,
                                    },
                                    ["version"] = "0.0.1",
                                }
                            },
                            ["personaProfile3"] = new Dictionary<string, object>
                            {
                                ["ObjectName"] = "personaProfile3",
                                ["DataObject"] = new Dictionary<string, object>
                                {
                                    ["personaCollection"] = new Dictionary<string, object>
                                    {
                                        ["universalApp"] = new object[]
                                        {
                                            new Dictionary<string, object>
                                            {
                                                ["arm"] = "wide",
                                                ["skcol"] = "#ffb37b62",
                                                ["skin"] = false,
                                            },
                                            new Dictionary<string, object> { ["id"] = "", },
                                            new Dictionary<string, object> { ["id"] = "8f96d1f8-e9bb-40d2-acc8-eb79746c5d7c/d", },
                                            new Dictionary<string, object> { ["id"] = "1042557f-d1f9-44e3-ba78-f404e8fb7363/d", },
                                            new Dictionary<string, object> { ["id"] = "f1e4c577-19ba-4d77-9222-47f145857f78/d", },
                                            new Dictionary<string, object> { ["id"] = "49f93789-a512-4c47-95cb-0606cdc1c2be/d", },
                                            new Dictionary<string, object> { ["id"] = "68bfe60d-f30a-422f-b32c-72374ebdd057/d" ,},
                                            new Dictionary<string, object> { ["id"] = "b6702f0e-a4b5-497a-8820-6c8e3946bb55/d", },
                                            new Dictionary<string, object>
                                            {
                                                ["col"] = new object[] { "#0", "#0", "#ff774235", "#0" },
                                                ["id"] = "52dd0726-cd68-4d7d-8561-515a4866de39/d",
                                            },
                                            new Dictionary<string, object>
                                            {
                                                ["col"] = new object[] { "#ff523d89", "#0", "#0", "#0" },
                                                ["id"] = "a0f263b3-e093-4c85-aadb-3759417898ff/d",
                                            },
                                            new Dictionary<string, object>
                                            {
                                                ["col"] = new object[] { "#ff2f1f0f", "#0", "#0", "#0" },
                                                ["id"] = "2bb1473b-9a5c-4eae-9fd5-82302a6aa3da/d",
                                            }
                                        }
                                    },
                                    ["version"] = "0.0.1",
                                }
                            },
                            ["personaProfile4"] = new Dictionary<string, object>
                            {
                                ["ObjectName"] = "personaProfile4",
                                ["DataObject"] = new Dictionary<string, object>
                                {
                                    ["personaCollection"] = new Dictionary<string, object>
                                    {
                                        ["universalApp"] = new object[]
                                        {
                                            new Dictionary<string, object>
                                            {
                                                ["arm"] = "slim",
                                                ["skcol"] = "#fff2dbbd",
                                                ["skin"] = true,
                                            },
                                            new Dictionary<string, object> { ["id"] = "8f96d1f8-e9bb-40d2-acc8-eb79746c5d7c/d", },
                                            new Dictionary<string, object> { ["id"] = "1042557f-d1f9-44e3-ba78-f404e8fb7363/d", },
                                            new Dictionary<string, object> { ["id"] = "0948e089-6f9c-40c1-886b-cd37add03f69/d", },
                                            new Dictionary<string, object> { ["id"] = "96db6e5b-dc69-4ebc-bd36-cb1b08ffb0f4/d", },
                                            new Dictionary<string, object> { ["id"] = "5f64b737-b88a-40ea-be1f-559840237146/d" ,},
                                            new Dictionary<string, object>
                                            {
                                                ["col"] = new object[] { "#0", "#0", "#ffefbbb1", "#0" },
                                                ["id"] = "83c940ce-d7b8-4603-8d73-c1234e322cce/d",
                                            },
                                            new Dictionary<string, object>
                                            {
                                                ["col"] = new object[] { "#ff236224", "#0", "#0", "#0" },
                                                ["id"] = "a0f263b3-e093-4c85-aadb-3759417898ff/d",
                                            },
                                            new Dictionary<string, object>
                                            {
                                                ["col"] = new object[] { "#ffe89d4c", "#0", "#0", "#0" },
                                                ["id"] = "70be0801-a93f-4ce0-8e3f-7fdeac1e03b9/d",
                                            },
                                            new Dictionary<string, object> { ["id"] = "80eda582-cda7-4fce-9d6f-89a60f2448f1/d", }
                                        }
                                    },
                                    ["version"] = "0.0.1",
                                }
                            }
                        },
                        ["Entity"] = new Dictionary<string, object>
                        {
                            ["Id"] = query.Entity.Id,
                            ["Type"] = query.Entity.Type,
                            ["TypeString"] = query.Entity.Type,
                        },
                    }
                )), "application/json"), // TODO
            _ => TypedResults.BadRequest(),
        };
#pragma warning restore MA0002 // IEqualityComparer<string> or IComparer<string> is missing
    }
}