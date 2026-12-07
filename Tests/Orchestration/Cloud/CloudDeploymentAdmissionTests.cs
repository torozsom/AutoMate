using System.Reflection;
using Application.Orchestration.Cloud;
using Application.Orchestration.Jobs;
using Domain.DTO.Azure;
using Domain.DTO.Deployment;
using Xunit;

namespace Tests.Orchestration.Cloud;

/// <summary>
///     Verifies cloud admission requests at application ports rather than component implementation details.
/// </summary>
public sealed class CloudDeploymentAdmissionTests
{
    /// <summary>
    ///     The deployment queue receives the connected credentials and confirmed deployment settings.
    /// </summary>
    [Fact]
    public async Task Admission_enqueues_the_confirmed_deployment()
    {
        var config = new DeploymentConfigDto { ProjectId = Guid.NewGuid(), ProjectName = "fixture" };
        var azure = new AzureCloudCredentialsDto { AccessToken = "synthetic-azure" };
        var request = new CloudDeploymentAdmissionRequest(Guid.NewGuid(), config, "owner", "repo", "app",
            "synthetic-github", azure);
        var calls = 0;
        var queue = Port<IDeploymentJobQueue>((method, args) =>
        {
            Assert.Equal(nameof(IDeploymentJobQueue.EnqueueAsync), method!.Name);
            var job = Assert.IsType<CloudDeploymentJob>(args![0]);
            Assert.Same(config, job.Request.Config);
            Assert.Same(azure, job.Request.AzureCredentials);
            Assert.Equal(request.Owner, job.Request.RequestingUserId);
            Assert.Equal("synthetic-github", job.Request.GitHubAccessToken);
            Assert.Equal("synthetic-github", job.Request.GitHubContainerRegistryToken);
            Assert.Equal("owner", job.Request.RepositoryOwner);
            Assert.Equal("repo", job.Request.RepositoryName);
            Assert.Equal("app", job.Request.CsProjectName);
            Assert.Equal(".", job.Request.RepositoryRoot);
            Assert.Equal("net10.0", job.Request.Metadata.TargetFramework);
            Assert.Equal("10.0", job.Request.Metadata.DotNetVersion);
            Assert.True(job.Request.Metadata.IsWebProject);

            calls++;

            return ValueTask.CompletedTask;
        });

        await new CloudDeploymentAdmission(queue).StartAsync(request);

        Assert.Equal(1, calls);
    }

    /// <summary>
    ///     Creates a recording application port with only the operations used by this scenario.
    /// </summary>
    /// <typeparam name="T">The substituted application contract.</typeparam>
    /// <param name="call">Validates and records calls at the contract boundary.</param>
    /// <returns>The recording port.</returns>
    private static T Port<T>(Func<MethodInfo?, object?[]?, object?> call) where T : class
    {
        var port = DispatchProxy.Create<T, PortProxy>();

        ((PortProxy)(object)port).Call = call;

        return port;
    }

    /// <summary>
    ///     Forwards application contract calls to the scenario's recording delegate.
    /// </summary>
    public class PortProxy : DispatchProxy
    {
        /// <summary>Gets or sets the delegate that validates each contract invocation.</summary>
        public Func<MethodInfo?, object?[]?, object?> Call { get; set; } = null!;

        /// <summary>
        ///     Invokes the scenario delegate without contacting application dependencies.
        /// </summary>
        /// <param name="method">The invoked contract method.</param>
        /// <param name="args">The supplied contract arguments.</param>
        /// <returns>The scenario's configured response.</returns>
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            return Call(method, args);
        }
    }
}
