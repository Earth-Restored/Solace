using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.Threading;

namespace Solace.IntegrationTests;

public static class AppHostExtensions
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(20);

    public static async Task<DistributedApplication> RunAsync(HashSet<string> projects, string[]? args = null, CancellationToken cancellationToken = default)
    {
        var appHost = await DistributedApplicationTestingBuilder.CreateAsync<Projects.Solace_AppHost>(
            [
                "UseVolumes=false",
                "Shared:StaticDataPath=../../../../../staticdata",
                "TestMode=true",
                "App:Testing:UseFakeTime=true",
                .. args ?? []
            ],
            cancellationToken);

        appHost.ConfigureStartup(projects);

        appHost.Services.ConfigureHttpClientDefaults(clientBuilder =>
        {
            clientBuilder.AddStandardResilienceHandler();
        });

        var app = await appHost.BuildAsync(cancellationToken)
            .WithTimeout(DefaultTimeout);
        await app.StartAsync(cancellationToken)
            .WithTimeout(DefaultTimeout);

        return app;
    }

    extension(IDistributedApplicationTestingBuilder appHost)
    {
        public void ConfigureStartup(params HashSet<string> projects)
        {
            var toRemove = new List<IResource>();
            foreach (var resource in appHost.Resources)
            {
                if (resource.Name.StartsWith("__", StringComparison.Ordinal)
                    || resource is ParameterResource
                    || resource is IComputeEnvironmentResource)
                {
                    continue;
                }

                if (!projects.Contains(resource.Name))
                {
                    if (resource is IResourceWithParent parentResource && projects.Contains(parentResource.Parent.Name))
                    {
                        if (resource.Name != "postgres-pgadmin" && resource.Name != "pgadmin")
                        {
                            continue;
                        }
                    }

                    toRemove.Add(resource);
                }
                else
                {
                    var waitAnnotations = resource.Annotations.OfType<WaitAnnotation>().ToList();
                    foreach (var wait in waitAnnotations)
                    {
                        if (!projects.Contains(wait.Resource.Name))
                        {
                            resource.Annotations.Remove(wait);
                        }
                    }
                }
            }

            foreach (var resource in toRemove)
            {
                appHost.Resources.Remove(resource);
            }
        }
    }
}
