using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.DependencyInjection;

namespace Solace.WebPortal.Data;

public sealed class WebPortalDesignTimeDbContextFactory : IDesignTimeDbContextFactory<ApplicationDbContext>
{
    public ApplicationDbContext CreateDbContext(string[] args)
    {
        var services = new ServiceCollection();
        services.Configure<IdentityOptions>(options =>
        {
            options.Stores.SchemaVersion = IdentitySchemaVersions.Version3;
        });

        var optionsBuilder = new DbContextOptionsBuilder<ApplicationDbContext>();
        optionsBuilder.UseApplicationServiceProvider(services.BuildServiceProvider());
        ApplicationDbContext.ConfigureBuilder(optionsBuilder, "Host=localhost;Database=dummy;");

        return new ApplicationDbContext(optionsBuilder.Options);
    }
}
