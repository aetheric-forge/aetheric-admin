# Governance and Federation pilot

## Boundaries and decisions for review

Admin registers two Campus faculties using RegisterFaculty. Governance manages councils
and effective appointments. Federation owns durable interaction revisions and activities.
A review is an AdrCampus.Core AdrProposal plus frozen mandate, policy, electorate,
comments and ballots. SourceDraftVersion carries the proposal revision. OrganizationId
and final DeciderId identify the council, and AuthorId and ProposerId identify Campus
principals. Each submission issues a fresh AdrId. The existing standalone ADR
Library and single-decider UI do not index these records. Do not copy them there
or call that UI to authorize execution.

For this single-host pilot a private v1 JSON file holds all these aggregates and
the action history. The existing FileStorage lock, expected version, flush and
atomic replacement keep the closing ballot and Federation transition together.
Back up the governance-state volume and the separate Campus journal. No SQL,
MongoDB or journal migration is required. Protect both from arbitrary writers.
A missing workflow file starts a new workspace. Verify mounts on every deployment.
Do not run replicas with independent volumes. Role changes require token renewal
or a fresh sign-in. Registry state is read for each operation.

An active human or agent needs the relevant faculty affiliation and exact
technical permissions, including resource read. Council administration requires
Governance participation and the relevant admin grant. An envoy acts for one
configured External Relations office. The configured responsible council prevents
envoys from selecting their own reviewers. Keep routing stable while proposals
are pending. The envoy's propose grant covers revision and submission through
Federation. There is no direct generic ADR proposal endpoint or separate
adr:propose grant. Vote covers comments. Outreach covers completion.
The existing admin role receives read, council administration, blocked-round
withdrawal and execution cancellation. It confers neither voting nor envoy powers.

Only active appointees at opening enter the electorate. Every frozen appointment
must cast one ballot. The last ballot closes immediately. A comment alone does
not count. Abstentions count toward quorum, including an all-abstain tie.
No deadline, proxy or casting vote applies. Inactive councils pause participation.
Revocation or suspension never deletes a ballot. A replacement appointment cannot
vote in an earlier round. An administrator may withdraw an incomplete round
with a reason if a frozen appointment or affiliation has lapsed. This preserves
the ADR and returns the proposal for a fresh round without deciding it.
Deadlock returns comment text to the office. Tell members before deliberation.
Individual ballots and full ADRs require Governance read access.
A rejection requires reopen before another submission. Revision always invalidates
approval. Discovery and outreach verify source, version, full content, council
and current accepted ADR. Record findings and outreach notes under that ADR.
External Relations Discovery, planning and Engagement remain independent office
records. No automatic synchronization, sending or contractual authority is included.

## Deployment

1. Publish the local Runtime and ADR commits before distributing the admin pin.
   Initialize admin's top-level submodules including decisions. Use the normal
   bootstrap and production admin image. Development authentication bypass does
   not expose these routes.
2. After provisioning the internal realm and clients, run the infrastructure
   reconciler from the infrastructure checkout. Supply KEYCLOAK_URL (HTTPS
   server base), KEYCLOAK_REALM, KEYCLOAK_INTERNAL_PROVISIONER_CLIENT_SECRET
   through protected environment injection, and CAMPUS_CLIENTS as comma-separated
   approved admin and agent client IDs. Override PROVISIONER_CLIENT and
   CAMPUS_ADMIN_ROLE if required. Run `python3 scripts/keycloak/bootstrap_campus.py`.
   It adds missing realm roles, composite edges and client mappers. It never
   assigns users or removes grants. Inspect unexpected existing grants separately.
   Verify effective role scope mappings permit the intended roles. Check
   `realm_access.roles` in the admin ID token and the agent access token and
   `campus-governance` in the latter’s audience without logging tokens.
   Before rollout, configure the admin client to include realm roles in its
   ID token and sign in again to refresh the authentication cookie.
3. Use the Runtime CAMPUS-PARTICIPATION guide on Vulcan. Resolve identities
   using verified issuer and subject. Verify the Governance institution ID.
   Admit Brian there first if approved. Admit Athena with an approved sponsor
   in that same institution. Verify or register Dusky before admission.
   For an agent envoy, use admit-agent for external-relations with an approved
   sponsor there. Any additional synced identity needs its own verified binding.
   Assign governance-council-member and federation-envoy independently through
   the existing identity administration process. Ensure the council administrator
   also participates in Governance. Use observers for read-only access.
4. Use the existing Compose project and production settings. Set CAMPUS_DIR
   to the protected directory on the journal host. On Vulcan the inspected
   mount source was /opt/aetheric/applications/campus-mcp/participation.
   Check the container UID can read it without broadening permissions.

```sh
docker compose -f compose.yaml -f compose.governance.yaml config --quiet
docker compose -f compose.yaml -f compose.governance.yaml up -d --build admin
```

5. Sign in at /governance. Review council.json and create the council using
   Title, Context and Decision for name, description and mandate. Appoint each
   verified principal by principal UUID. Verify the three appointments manually.
   Set FEDERATION_COUNCIL to the resulting council UUID and rerun Compose with
   up -d --no-build admin. Review this setting before enabling any submissions.
6. As the authorized envoy, copy genesis.json into the proposal fields. Confirm
   Propose, inspect the saved revision and council, then choose Submit separately.
   Reviewers sign in individually and record their own comments and ballots.
   No position is preselected for Dusky. After acceptance choose Discover,
   record discovery notes and only then consider Outreach within the mandate.

For agents, GET /api/governance with a Keycloak bearer access token. Use the
returned Version and only actions advertised in Controls. POST JSON to the
same endpoint. Supply Version and Action, plus Id for an existing target,
Principal for an appointment, and Reason for a comment or activity. The example
drafts omit Version deliberately. Add the latest value before submission.
Use the interaction UUID for submit and the ADR UUID for comment or ballot.
Refetch after a 409. Never automatically retry a vote. A 403 requires reviewing
claims, participation, appointment and state. Campus MCP can access the same workflow over the gRPC service below.

## Interactive capability service

The bearer-only service `campus.workflow.v1.InstitutionalWorkflow` is mapped
alongside the existing authenticated workflow endpoints. Route only its
Discover, Query and Execute methods through a trusted HTTP/2 TLS ingress.
Preserve Authorization and gRPC trailers. Keep the existing Keycloak issuer,
Campus journal, workflow volume, faculty keys and responsible council.
Do not route to a fresh empty volume. No separate gRPC writer is needed.

The web desk, HTTP API and gRPC adapter use the same locked transaction,
ParticipationRegister, Actor, Workflow.View and Workflow.Execute. The scoped
adapter limits the actor's permission set to one configured faculty before
constructing the view. Names, labels and input descriptions explain the
authorized controls. Execution checks the requested capability and target,
then the domain rechecks the version and workflow rules under the same lock.
The web shell can consume this service without implementing those checks.

Governance exposes councils, reviews and actions. Federation exposes interaction
drafts and stages, reviewing council and round links, the caller's participation
and accountability links, and actions. The shared Version is an optimistic
concurrency token for the whole pilot. It can advance after changes elsewhere.
No separate office directory, proxy mandate or recognition authority is implied.

Successful RPC commands add Origin to the existing history entry in the same
atomic write. By remains the Campus principal. Origin includes the authenticated
issuer, subject, client, participant, institution, capability, correlation,
applicable frozen appointment and registered operator link. The link does not
identify an acting operator. Older entries load with no Origin. Preserve history
when rolling back, since an older writer can discard unknown fields. Failed
attempts do not advance the workflow version. Keep operational logs private.
