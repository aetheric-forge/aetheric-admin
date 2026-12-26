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

## World Forge grants

In the operational Admin app, open **Community → World Forge grants**
(`/grants/world-forge`). Only an authenticated administrator with the exact
`/forge-admins` group in the validated Keycloak ID token can use this page.
Configure full group paths on the Admin sign-in client. Sign in again after
mapper or group changes. The signed-in operator needs no local appointment.
GET renews an expired administrator stamp through OIDC. POST rejects stale
authority and requires a valid antiforgery token. Removing a group may take
until ID-token expiry to affect an existing session.

Use the participant list to select an active human or agent by World Forge
participant ID. Select a role and an explicit scope. Creator requires all
worlds. Reader and Contributor can target one world or include future worlds.
Record a reason. Expand Decision history to review the operator and time.
Revoke each applicable assignment separately. The desk does not change
Keycloak or switch Campus enforcement. Campus checks Creator and Contributor grants on
each write after the host cutover. Browsing and catalogue queries require Reader for all current and future worlds. A single-world Reader grant cannot open these views.

### Configuration

- Use the read-only Campus participation journal from `compose.governance.yaml`
  or configure `Workflow__Journal` with its absolute container path.
- Mount a separate protected JSON file read-only and set
  `WorldForgeGrants__ConnectionFile` to its absolute container path.
  The optional `compose.world-grants.yaml` overlay uses the host path in
  `WORLD_FORGE_GRANTS_FILE`. Keep the file outside Git and the build context.
  Use the MongoOptions fields Host, Port, DatabaseName, Username, Password,
  AuthenticationDatabase and DirectConnection for the provisioned World Forge
  database. Restart Admin when rotating this file.
- Give the dedicated account find on worlds and find, insert, update and
  createIndex on worldGrants. Use pre-created collections. No root credential
  fallback is used. Journal failure disables new grants but leaves revocation
  available. The Admin app does not provision credentials or group mappings.
- Keep the world-forge submodule aligned with PinnedInstitutions. Admin
  compiles the grant record and store from that revision. It does not load
  the World Forge UI. For integration tests set ADMIN_GRANTS_TEST_MONGO=1
  with disposable loopback MongoDB on port 37029.
