using Application.Orchestration.Jobs;
using Domain.DTO.Azure;
using Domain.DTO.Deployment;
using Domain.DTO.Projects;

namespace Application.Orchestration.Cloud;

/// <summary>
///     Carries verified connection inputs for one cloud admission; credentials must never enter diagnostics.
/// </summary>
/// <param name="Owner">The initiating AutoMate identity.</param>
/// <param name="Config">The confirmed mutable settings, retained for compatibility with queued operations.</param>
/// <param name="RepositoryOwner">The parsed GitHub repository owner.</param>
/// <param name="RepositoryName">The parsed GitHub repository name.</param>
/// <param name="ProjectName">The existing remote project name used by templates.</param>
/// <param name="GitHubToken">The verified GitHub connection credential.</param>
/// <param name="AzureCredentials">The verified Azure connection, refreshed again by execution when required.</param>
public sealed record CloudDeploymentAdmissionRequest(
    Guid Owner,
    DeploymentConfigDto Config,
    string RepositoryOwner,
    string RepositoryName,
    string ProjectName,
    string GitHubToken,
    AzureCloudCredentialsDto AzureCredentials);

/// <summary>Builds and enqueues a deployment using the operator's connected accounts.</summary>
/// <param name="queue">Admits the cloud job to the deployment worker.</param>
public sealed class CloudDeploymentAdmission(IDeploymentJobQueue queue)
{
    /// <summary>
    ///     Admits a connected cloud request using unchanged metadata, defaults and credential fields.
    /// </summary>
    /// <param name="request">Verified connections and confirmed deployment settings; never log the request.</param>
    /// <param name="token">The existing admission cancellation token.</param>
    public async Task StartAsync(CloudDeploymentAdmissionRequest request,
        CancellationToken token = default)
    {
        var metadata = new ProjectMetadataDto
            { TargetFramework = "net10.0", DotNetVersion = "10.0", IsWebProject = true };

        await queue.EnqueueAsync(new CloudDeploymentJob(new CloudDeploymentRequestDto
        {
            RequestingUserId = request.Owner,
            Config = request.Config,
            Metadata = metadata,
            CsProjectName = request.ProjectName,
            RepositoryRoot = ".",
            GitHubAccessToken = request.GitHubToken,
            GitHubContainerRegistryToken = request.GitHubToken,
            AzureCredentials = request.AzureCredentials,
            RepositoryOwner = request.RepositoryOwner,
            RepositoryName = request.RepositoryName
        }), token);
    }
}
