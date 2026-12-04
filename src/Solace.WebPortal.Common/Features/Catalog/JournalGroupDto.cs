namespace Solace.WebPortal.Common.Features.Catalog;

public sealed record JournalGroupDto(
    Guid? Id,
    string Name,
    string? ParentCollection,
    int Order,
    int ItemCount
);
