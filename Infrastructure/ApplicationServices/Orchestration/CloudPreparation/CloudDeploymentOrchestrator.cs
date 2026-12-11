using Application.Abstractions.Azure;
using Application.Abstractions.Diagnostics.Events;
using Application.Abstractions.Diagnostics.Redaction;
using Application.Abstractions.GitHub;
using Application.Abstractions.Templating;
using Application.Diagnostics;
using Application.Orchestration.Cloud;
using Application.Orchestration.Status;
using Domain.DTO.Azure;
using Domain.DTO.Deployment;
using Domain.Entities.Deployments;
using Domain.Enums.Deployments;
using Infrastructure.ApplicationServices.Orchestration.Lifecycle;
using Infrastructure.Azure.Identity;
using Infrastructure.Data;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Infrastructure.ApplicationServices.Orchestration.CloudPreparation;

/// <summary>
///     Orchestrates cloud deployment preparation by generating IaC and workflow files and
///     committing them to GitHub.
/// </summary>
/// <param name="dbContext">
///     Application metadata context used to persist deployment state.
/// </param>
/// <param name="templateService">Provides the templating service boundary used by this operation.</param>
/// <param name="gitHubService">Provides the git hub service boundary used by this operation.</param>
/// <param name="azureDeploymentOrchestrator">
///     Provides the azure deployment orchestrator boundary used by this operation.
/// </param>
/// <param name="azureContainerAppRuntimeStreamer">
///     Provides the azure container app runtime streamer boundary used by this operation.
/// </param>
/// <param name="diagnostics">Accepts normalized observations for redaction and durable delivery.</param>
/// <param name="redactor">Applies shared credential and unsafe-text masking.</param>
/// <param name="workflowMonitoringOptions">
///     Provides the configured limits and endpoint settings for this service.
/// </param>
/// <param name="logger">
///     Receives reviewed operational events without diagnostic payloads or credentials.
/// </param>
/// <param name="loggerFactory">
///     Receives reviewed operational events without diagnostic payloads or credentials.
/// </param>
/// <param name="statusNotifier">Publishes deployment transitions to in-process subscribers.</param>
/// <param name="azureCredentials">
///     Resolves current scoped Azure authorization without logging credentials.
/// </param>
public sealed class CloudDeploymentOrchestrator(
    AutoMateDbContext dbContext,
    ITemplatingService templateService,
    IGitHubService gitHubService,
    IAzureDeploymentOrchestrator azureDeploymentOrchestrator,
    IAzureContainerAppRuntimeStreamer azureContainerAppRuntimeStreamer,
    IDeploymentDiagnosticPublisher diagnostics,
    IDiagnosticRedactor redactor,
    IOptions<GitHubWorkflowMonitoringOptions> workflowMonitoringOptions,
    ILogger<CloudDeploymentOrchestrator> logger,
    ILoggerFactory loggerFactory,
    IDeploymentStatusNotifier statusNotifier,
    AzureArmCredentialsProvider azureCredentials)
    : ICloudDeploymentOrchestrator
{
    /// <summary>Resolves or creates the C# project associated with cloud deployments.</summary>
    private readonly CloudCsProjectResolver _csProjectResolver = new(dbContext);

    /// <summary>Persists cloud deployment status transitions and notifies UI subscribers.</summary>
    private readonly DeploymentStatusUpdater _statusUpdater =
        new(dbContext, statusNotifier, logger, nameof(CloudDeploymentOrchestrator));

    /// <summary>Polls GitHub Actions and streams cloud deployment logs.</summary>
    private readonly GitHubWorkflowMonitor _workflowMonitor = new(dbContext, gitHubService, diagnostics, redactor,
        workflowMonitoringOptions.Value, loggerFactory.CreateLogger<GitHubWorkflowMonitor>());

    /// <summary>
    ///     Generates cloud deployment files and commits them to the configured GitHub repository
    ///     branch.
    /// </summary>
    /// <param name="request">The cloud deployment request.</param>
    /// <param name="cancellationToken">Propagates notification that operations should be canceled.</param>
    /// <returns>A task returning the created deployment record.</returns>
    public async Task<Deployment> DeployCloudProjectAsync(CloudDeploymentRequestDto request,
        CancellationToken cancellationToken = default)
    {
        CloudDeploymentRequestValidator.Validate(request);

        var config = request.Config;
        config.IsCloudDeployment = true;
        CloudDeploymentDefaults.Apply(config);

        using var projectScope = OperationalLog.BeginCorrelation(logger, projectId: config.ProjectId);
        logger.LogInformation("Starting cloud deployment preparation.");

        var csProject = await _csProjectResolver.GetOrCreateAsync(request, cancellationToken);
        config.CsProjectId = csProject.Id;

        var deployment = new Deployment { CsProjectId = csProject.Id, Status = DeploymentStatus.Starting };
        await DeploymentSnapshotCapture.CaptureAsync(dbContext, deployment, config,
            $"https://github.com/{request.RepositoryOwner}/{request.RepositoryName}", request.BranchName,
            cancellationToken);

        dbContext.Deployments.Add(deployment);
        await dbContext.SaveChangesAsync(cancellationToken);

        using var deploymentScope = OperationalLog.BeginCorrelation(logger, deployment.Id);
        statusNotifier.NotifyStatusChanged(config.ProjectId, deployment.Status);
        try
        {
            await _workflowMonitor.StreamBuildLogAsync(deployment.Id, config.ProjectId,
                $"Starting cloud deployment preparation for {request.RepositoryOwner}/{request.RepositoryName}@{request.BranchName}.");

            // Azure authorization can expire while the job waits in the deployment queue.
            request = request with
            {
                AzureCredentials = await azureCredentials.GetAsync(request.RequestingUserId, cancellationToken)
            };

            var oidcSetup = await azureDeploymentOrchestrator.EnsureFederatedIdentityAsync(request.AzureCredentials,
                config, request.RepositoryOwner, request.RepositoryName, request.BranchName, cancellationToken);

            await _workflowMonitor.StreamBuildLogAsync(deployment.Id, config.ProjectId,
                $"Azure OIDC trust configured for GitHub Actions. Identity: {oidcSetup.IdentityResourceId}. Federated credential: {oidcSetup.FederatedCredentialName}. Subject: {oidcSetup.Subject}. Audience: {oidcSetup.Audience}.");

            if (string.IsNullOrWhiteSpace(oidcSetup.ClientId) ||
                string.IsNullOrWhiteSpace(oidcSetup.TenantId) ||
                string.IsNullOrWhiteSpace(oidcSetup.SubscriptionId))
                throw new InvalidOperationException("Azure OIDC setup did not return complete credentials.");

            var repositorySecrets = CloudRepositorySecretBuilder.Build(request, oidcSetup);

            await gitHubService.UpsertRepositorySecretsAsync(request.GitHubAccessToken, request.RepositoryOwner,
                request.RepositoryName, repositorySecrets, cancellationToken);

            await _workflowMonitor.StreamBuildLogAsync(deployment.Id, config.ProjectId,
                "GitHub Actions repository secrets upserted.");

            var files = await templateService.GenerateAllTemplatesAsync(config, request.Metadata, request.CsProjectName,
                request.RepositoryRoot, cancellationToken);

            if (files.Count == 0)
                throw new InvalidOperationException("No cloud deployment templates were generated.");

            await _workflowMonitor.StreamBuildLogAsync(deployment.Id, config.ProjectId,
                $"Generated {files.Count} cloud deployment file(s): {string.Join(", ", files.Select(f => f.Path))}.");

            var commitSha = await gitHubService.CommitCloudDeploymentFilesAsync(request.GitHubAccessToken,
                request.RepositoryOwner, request.RepositoryName, files, request.BranchName,
                cancellationToken: cancellationToken);
            deployment.ImageTag = commitSha;
            DeploymentSnapshotCapture.Resolve(deployment, request.Metadata.DotNetVersion, commitSha);

            await _workflowMonitor.StreamBuildLogAsync(deployment.Id, config.ProjectId,
                $"Committed cloud deployment files to {request.RepositoryOwner}/{request.RepositoryName}@{request.BranchName}. Commit: {commitSha}");

            await _workflowMonitor.StreamBuildLogAsync(deployment.Id, config.ProjectId,
                "GitHub Actions workflow will start from the deployment branch push trigger.");

            await dbContext.SaveChangesAsync(cancellationToken);

            var workflowRun = await _workflowMonitor.PollWorkflowRunAsync(request, deployment, commitSha,
                cancellationToken);

            if (workflowRun != null)
            {
                deployment.CloudGitHubActionRunId = workflowRun.Id;
                await dbContext.SaveChangesAsync(cancellationToken);
            }

            switch (workflowRun)
            {
                case { Status: "completed" } when
                    !string.Equals(workflowRun.Conclusion, "success", StringComparison.OrdinalIgnoreCase):
                    await _statusUpdater.UpdateAsync(config.ProjectId, deployment, DeploymentStatus.Failed,
                        cancellationToken);
                    await _workflowMonitor.StreamBuildLogAsync(deployment.Id, config.ProjectId,
                        $"GitHub Actions workflow failed. Details: {workflowRun.HtmlUrl}");
                    break;
                case { Status: "completed" } when
                    string.Equals(workflowRun.Conclusion, "success", StringComparison.OrdinalIgnoreCase):
                    deployment.Outcome = DeploymentOutcome.Succeeded;
                    deployment.FinishedAt = DateTimeOffset.UtcNow;

                    await _statusUpdater.UpdateAsync(config.ProjectId, deployment, DeploymentStatus.Running,
                        cancellationToken);
                    await _workflowMonitor.StreamBuildLogAsync(deployment.Id, config.ProjectId,
                        $"GitHub Actions workflow completed successfully. Details: {workflowRun.HtmlUrl}");

                    deployment.CloudContainerAppName = config.CloudContainerAppName;
                    deployment.CloudContainerRevision = $"{config.CloudContainerAppName}--am-{workflowRun.Id}";
                    deployment.CloudResourceId =
                        $"/subscriptions/{Uri.EscapeDataString(request.AzureCredentials.SubscriptionId)}/resourceGroups/{Uri.EscapeDataString(config.CloudResourceGroupName)}/providers/Microsoft.App/containerApps/{Uri.EscapeDataString(config.CloudContainerAppName)}";

                    await dbContext.SaveChangesAsync(cancellationToken);
                    azureContainerAppRuntimeStreamer.StartStreaming(new AzureContainerAppRuntimeStreamRequest
                    {
                        ProjectId = config.ProjectId,
                        DeploymentId = deployment.Id,
                        UserId = request.RequestingUserId,
                        ExpectedRevision = $"{config.CloudContainerAppName}--am-{workflowRun.Id}",
                        Config = config,
                        AzureCredentials = request.AzureCredentials
                    });
                    break;
                default:
                    await _workflowMonitor.StreamBuildLogAsync(deployment.Id, config.ProjectId,
                        "GitHub Actions workflow is still queued or running. Refresh the project details page for the latest persisted status.");
                    break;
            }

            logger.LogInformation("Cloud deployment files committed.");

            return deployment;
        }
        catch (Exception ex)
        {
            try
            {
                await _workflowMonitor.StreamBuildLogAsync(deployment.Id, config.ProjectId,
                    "Cloud deployment preparation failed. Verify provider access and deployment configuration.");
            }
            catch (Exception diagnosticError)
            {
                logger.LogWarning(diagnosticError,
                    "Could not publish cloud failure for deployment {DeploymentId}: {FailureType}.",
                    deployment.Id, diagnosticError.GetType().Name);
            }

            logger.LogError(ex, "Cloud deployment preparation failed: {FailureType}.", ex.GetType().Name);

            deployment.Status = DeploymentStatus.Failed;
            await dbContext.SaveChangesAsync(CancellationToken.None);
            statusNotifier.NotifyStatusChanged(config.ProjectId, deployment.Status);

            throw;
        }
    }
}
