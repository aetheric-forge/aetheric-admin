# World Forge rollout

The systemd controller can deploy a successful main commit within five minutes. It uses captured Compose snapshots and targets Admin and Web only. Merging application code will neither modify those snapshots nor upgrade Operations. Keep activation opt-in until all three services are ready.

1. Use merged [Runtime 46](https://github.com/aetheric-forge/aetheric-runtime/pull/46) and [Campus 61](https://github.com/aetheric-forge/aetheric-web/pull/61). Both hosts pin Runtime ae1c660. Let normal CI and delivery validate and deploy the images. Roll out the worker from the matching CI-approved Admin revision using Dockerfile.worker through the deployment owner's release process. Keep its existing data, key and broker configuration.
2. These Compose overrides target one host with one instance per service. They assume the current World Forge production bindings and the worker data directory /data. Choose a unique ACTIVATION_PREFIX per environment. Pre-create the three private external Docker volumes named with this prefix and suffixes -desired, -observed and -world-forge. Match Unix identities across worker and Campus for the private consumer file. Do not grant broad read permissions. Never mount the whole worker state or root volumes into Campus.
3. Merge each override with the corresponding service's existing Compose configuration in a controlled rollout. Use operations.yaml first. The target directory is the deployment identity calculated by Runtime for the World Forge repository, world-forge and production. It isolates only this module's artifact. A fresh volume masks any existing delivery in this slot. Reprovision to populate it. Leave bootstrap Compose unchanged.
4. Apply web.yaml with the normal Registry identity configuration, persistent protection keys, network access to scoped MongoDB and the reviewed module bundle. Managed mode starts disabled without intent and takes precedence over legacy WorldForge settings. Schedule a maintenance window if migrating a previously enabled module. Keep the normal full Campus configuration for its signed-in directory. Apply admin.yaml last. Update and verify the controller's private snapshots through the deployment owner before the next automated release. Never commit resolved Compose output.
5. Open Institutions → World Forge, provision and refresh until Operations succeeds. Enable and confirm the restart. Verify the desired state, observed Running and matching confirmation. Check the signed-in directory and workspace. Disable and confirm Stopped. Verify a previously created world remains after re-enabling. To roll back, disable first, restore the previous snapshots and approved images with the same volumes and keys. Removing managed mode restores legacy settings.

## State and recovery

Admin writes one atomic request record under the existing bootstrap state volume's deployments directory before publishing through Post Office. It saves IDs, revisions, timestamps and results only. Earlier in-memory requests cannot be reconstructed here. The Operations catalog remains authoritative. Failed delivery can leave resources allocated. Inspect the request in Operations before retrying unknown submissions. A pending request blocks duplicates for 15 minutes. Admin never replays credential-bearing messages automatically.

Only Admin writes desired state. Only Operations writes scoped configuration. Only Campus writes observations. Changes trigger the existing ten-second restart monitor. The supervisor must restart a cleanly exited host. Campus checks the exact request, deployment environment, scoped fields, MongoDB access and pinned bundle. It reports after startup every 30 seconds. Admin marks observations unknown after two minutes. Running describes a loaded module, not continuous database availability. A failed activation can be retried with Enable after correcting the prerequisite. Reprovisioning changes the approved request and requires Enable again. Disable never invokes teardown.

Library retains host-managed activation because other Campus facilities depend on it. Admission of additional modules requires reviewed code, bindings, dependency checks and a separate scoped slot. Bootstrap, reverse proxy trust, authorization and CI remain independent of the activation directories.

## External Relations under Federation

The optional overrides in [external-relations](external-relations/) extend the
existing activation mounts. For each service, layer its override **after** the
corresponding file above. Keep the existing desired and observed directories.
Each module has its own intent and confirmation filename. Only Operations writes
the separate scoped consumer volume. Admin never mounts it.

1. Use a matching Admin, Operations and full Campus Web release. Upgrade the
   worker separately, retaining its existing catalog, secrets and data. Verify
   that the Campus has Registry sign-in and administrator authorization configured.
2. Set CAMPUS_DEPLOYMENT_ID from the provisioned Campus record. Use the catalog
   ID of its federation-faculty for FEDERATION_DEPLOYMENT_ID. If the faculty is
   absent, the pinned production projection computes
   `7c6a10cb6fa9ec40c988f0b561648d014b4da5aaf8dc75825c6f2a1feed8aa42`.
   Use Institutions → Federation to register it under Campus once, then verify
   the catalog record and ancestry before provisioning the office. This step
   requests no infrastructure credentials. Do not duplicate an existing owner.
3. Pre-create the private volume named with ACTIVATION_PREFIX and the suffix
   -external-relations. Verify matching worker and Web file permissions. The
   Operations mount selects the production deployment identity for
   https://github.com/aetheric-forge/external-relations and external-relations.
   Keep other deployments with these resource IDs on separate MongoDB servers.
   The provider names the database user external-relations-discovery. Grant
   readWrite only on external_relations. No root credential goes to Web.
4. After the overrides and approved images are in place, provision External
   Relations from Admin. Refresh until the current revision succeeds. Enable
   it and confirm Running. The supervisor must restart Campus when the desired
   file changes. Check the directory and sidebar in administrator mode, then
   verify neither link appears in View as user. Disable to remove routes and
   links while retaining records. World Forge state is independent.

Changing production repository, ID or environment changes the catalog identity.
Recompute the consumer mount with InstitutionDeploymentAttempt.Identity before
using different bindings. The overrides do not submit requests or enable modules.
