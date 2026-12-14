using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Solace.Db.Migrator.Core;

internal sealed class TargetWebDbContext(DbContextOptions<TargetWebDbContext> options)
    : IdentityDbContext<IdentityUser<long>, IdentityRole<long>, long>(options)
{
    public static TargetWebDbContext CreateFromConnection(string connectionString)
    {
        var optionsBuilder = new DbContextOptionsBuilder<TargetWebDbContext>();
        optionsBuilder.UseNpgsql(connectionString);
        return new TargetWebDbContext(optionsBuilder.Options);
    }
}
