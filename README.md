# Aetheric Admin

Backend integration host for the Aetheric Forge. The current Blazor app hosts Workbench and Operations → Maintenance, scheduled/manual jobs, and shared membership checks.

Initialize pinned dependencies with `git submodule update --init --recursive`, then build with `dotnet build --configuration Release`.

Normal admin mode also includes [University setup](docs/university-setup.md) at `/university`: an initial University → Campus → Administration designer with Decisions, and a downloadable envelope draft. Runtime now defines the bootstrap contract; submission still needs a draft adapter and credential/result integration. See the [contract mapping](docs/bootstrap-contract-mapping.md) and [runtime integration review](docs/runtime-bootstrap-review.md).

See [Redis persistence](docs/redis-persistence.md) for run-history and Data Protection configuration, migration, deployment limits, and test commands. Job definitions, encrypted credentials, and membership applications also require the MongoDB settings in `appsettings.json`. Outside Development, authentication uses the configured Keycloak client.

Admin also hosts the shared platform bootstrap workflow in explicit bootstrap mode. See [bootstrap setup and migration](docs/bootstrap.md) for initialization, configuration, container commands, and the transition back to normal admin mode.

## Container CA trust

Images use the base image's system trust store. Keep private roots outside the
build context. For internal TLS, mount the deployment's public root certificate
read-only under `/usr/local/share/ca-certificates/` with a `.crt` extension
and run `update-ca-certificates` before starting the process. Never mount the
CA private key.

For standalone Admin or bootstrap Compose with private TLS, add
`-f compose.private-ca.yaml` after the base file and set `STEP_CA_ROOT_CERT`
to the absolute path of the public root. Existing Admin and Operations
overlays that mount the current root and refresh trust already cover this.
For a standalone worker use the same mount and startup sequence with
`Aetheric.Provisioning.Worker.dll`.
