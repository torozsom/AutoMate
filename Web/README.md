# Web

ASP.NET Core/interactive-server Blazor presentation, HTTP endpoints, authorized SignalR streams and the application
composition root. The project references Application, Domain and Infrastructure.

## Contents

| File                                                         | Types or asset | Responsibility                                                                                |
|--------------------------------------------------------------|----------------|-----------------------------------------------------------------------------------------------|
| [appsettings.Development.json](appsettings.Development.json) | Configuration  | Development overrides including loopback service endpoints, without machine-specific secrets. |
| [appsettings.json](appsettings.json)                         | Configuration  | Tracked base host defaults; credentials belong in protected configuration.                    |
| [Program.cs](Program.cs)                                     | Startup        | Application entry point and ordered startup calls.                                            |
| [Web.csproj](Web.csproj)                                     | Configuration  | ASP.NET Core/Blazor project, solution references, packages and local UserSecretsId.           |

| Module                                   | Responsibility                                                      |
|------------------------------------------|---------------------------------------------------------------------|
| [Components](Components/)       | Document shell, routed pages, shared controls and layout.           |
| [Configs](Configs/)             | Composition root, authentication, host pipeline and options.        |
| [Extensions](Extensions/)       | Deterministic endpoint discovery/registration.                      |
| [Hubs](Hubs/)                   | Authorized project streams and typed browser callbacks.             |
| [Observability](Observability/) | SDK export safety, resource/metric policy and HTTP audit.           |
| [Properties](Properties/)       | Local IDE launch profiles.                                          |
| [Routes](Routes/)               | HTTP endpoint contract and concrete mappings.                       |
| [Services](Services/)           | Web transport, independent operation scopes and presentation state. |
| [wwwroot](wwwroot/)             | Styles, first-party browser modules, fonts and bundled libraries.   |

## Usage and integration

Start with Components for routes/presenters, Services for transport/scoped operations, Hubs for live subscriptions and
Routes for HTTP APIs. Configs owns concrete dependency registration, authentication, profiles, startup and export
wiring; components/hubs/routes use Application contracts rather than concrete Infrastructure services.

## Contracts and lifecycle

Program builds/configures the host, initializes metadata infrastructure and runs it. Host capability/ownership checks
remain server responsibilities, not UI visibility rules. Runtime collection/approved storage are automatic; AI egress
requires separate current approval/consent and spending configuration. Deployment status and recorded completion outcome
are different.

Keep source namespaces, route shapes, callbacks and configuration keys compatible. Generated bin/obj output is excluded
from this documentation tree. Vendored/font assets retain their original contents and licensing.

## Local development

Complete [first-time setup](../README.md#first-time-setup) with `./deploy/setup.ps1` or `bash deploy/setup.sh`.
From the repository root run `./deploy/manage.ps1 start -Ide` or `bash deploy/manage.sh start --ide`, then select Web's
https IDE profile. The profile listens at https://localhost:7288 with supporting services in Docker. Machine-specific
endpoints/credentials belong in Web user secrets or environment configuration; Web.csproj declares the local
UserSecretsId.

## Source documentation

Use multiline XML summaries/parameter/result contracts for handwritten C# and Razor code members; component descriptions
use non-rendered Razor comments. First-party browser functions/callbacks use JSDoc describing parameters, completion and
listener/observer disposal. Preserve generated/vendor files and licenses.

## Related documentation

- [Use-case contracts](../Application/README.md)
- [Implementations](../Infrastructure/README.md)
- [Solution map](../navigation.md)
- [Web tests](../Test/Web/)
- [Local IDE workflow](../README.md#start-the-local-stack)

Web consumes the shared Infrastructure.Observability.OpenTelemetry registration. Request audits and authorization
remain Web concerns; SDK processors/options/views are shared with Telemetry. Live metric callbacks retain compatibility
with existing tabs while Docker delivery is coalesced to its configured per-container interval.

The development telemetry gateway uses http://127.0.0.1:9450 to match the IPv4-only published Docker listener. This
avoids the reproducible Windows localhost connection fallback delay; production/operator URLs remain configurable.
