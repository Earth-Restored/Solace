using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Global;
using Solace.WebPortal.Common;
using Solace.WebPortal.Common.Features.Buildplates;

namespace Solace.WebPortal.Features.Buildplates.Templates;

[Handler]
[MapPut("{id}")]
[MapGroup<TemplatesGroup>]
[Authorize(Policy = Permissions.ManageBuildplates)]
public static partial class UpdateTemplate
{
    private static async ValueTask<Results<NotFound, BadRequest<string>, NoContent>> HandleAsync(
        UpdateTemplateCommand command,
        EarthDbContext earthDb,
        CancellationToken cancellationToken)
    {
        var template = await earthDb.TemplateBuildplates.FirstOrDefaultAsync(x => x.Id == command.Id, cancellationToken);

        if (template is null)
        {
            return TypedResults.NotFound();
        }

        var name = command.Name.Trim();

        if (string.IsNullOrWhiteSpace(name))
        {
            return TypedResults.BadRequest("Name cannot be empty.");
        }

        if (!Enum.IsDefined(command.Type) || command.Type == BuildplateTemplateTypeDto.Adventure)
        {
            return TypedResults.BadRequest($"Invalid template type '{command.Type}'.");
        }

        template.Name = name;
        template.BlocksPerMeter = int.Clamp(command.BlocksPerMeter, 1, 100);
        template.Type = (TemplateBuildplateTypeEF)command.Type;

        await earthDb.SaveChangesAsync(cancellationToken);
        return TypedResults.NoContent();
    }
}
