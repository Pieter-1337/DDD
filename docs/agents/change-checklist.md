# Change checklist

What every change must include, per type of change, before it counts as done. Agents (and people) check this list before opening a pull request; `app-do-work` and `app-do-prd` follow it. A change is usually several types at once (a new screen with a new endpoint and a migration): do every row that applies.

How the work flows from idea to merged PR is in [workflow-manual.md](./workflow-manual.md), [workflow-automatic.md](./workflow-automatic.md) and [workflow-autonomous.md](./workflow-autonomous.md); the rules for the code are in [CLAUDE.md](../../CLAUDE.md).

## Always

- [ ] **Start from the lifecycle**: an issue exists ([tracker.md](./tracker.md)); a slice of a PRD goes through `app-do-prd`, a single issue through `app-do-work`. Claude may start both itself.
- [ ] **Own worktree with a slot**: `git worktree add .claude/worktrees/<name> -b <branch> origin/master`, then `scripts/worktree-init.ps1` inside it ([ADR-0002](../adr/0002-worktree-slots.md): slots 2–5, ports `base + 100 * (slot - 1)`, own databases `DDD_S{N}` and `IdentityDb_S{N}`). A worktree made by Claude (`claude --worktree`, agent `isolation: worktree`) gets the gitignored mkcert certs from `.worktreeinclude`; one made with `git worktree add` does not, so copy `certs/local-cert.pem` and `certs/local-key.pem` of `Frontend/Angular/Scheduling.AngularApp` and `Frontend/Vue/Scheduling.VueApp` from the main checkout, or the SPAs will not start. At most 4 at a time; after merge run `scripts/worktree-destroy.ps1` (drops the slot databases, releases the slot), then remove the worktree.
- [ ] **Build and test**: `dotnet build DDD.sln`, `dotnet test DDD.sln`. With Angular changes also `npm --prefix Frontend/Angular/Scheduling.AngularApp run build` and `npm --prefix Frontend/Angular/Scheduling.AngularApp test -- --watch=false`; with Vue changes `npm --prefix Frontend/Vue/Scheduling.VueApp run build` and `npm --prefix Frontend/Vue/Scheduling.VueApp run test:unit -- --run` (plain `vitest` watches and never ends).
- [ ] **All docs stay true** in the same PR, not only the docs the change touches: every overview that describes the area too (CLAUDE.md, README.md, docs/README.md, docs/SETUP.md, docs/PROGRESS.md, the phase docs and ADR notes that describe the current code, every diagram). Grep all docs for every name, route, term and number you changed or removed and fix each hit that describes the current state. Leave history alone: the decision body of an ADR and any passage marked as history or as an earlier plan stay as written; add a dated note that points to the current state instead. The prose is on you, and the reviewer pass and the merge review check it.
- [ ] **Conventional Commit**, PR to `master` with a summary, "Choices made" and test evidence (what you ran, what you saw).
- [ ] **Checks green**: DDD has no build CI on PRs, so the local build and test above are the gate. The `cubic · AI code reviewer` check must pass; address its real findings (`gh pr view <n> --repo Pieter-1337/DDD --comments`). Merge only with Pieter's OK.

## Running the app in your slot

Needed for every UI change and for API changes that a test cannot fully prove (auth, cookies, messaging between contexts).

1. Docker must run (RabbitMQ; `scripts/ensure-docker.ps1` checks it). LocalDB: `sqllocaldb start MSSQLLocalDB`. First time on a machine: [SETUP.md](../SETUP.md).
2. `dotnet run --project Aspire.AppHost` inside the worktree. The slot's databases are created and migrated on first boot (Development only).
3. Ports for slot N: Identity `7010`, Scheduling `7001`, Billing `7002`, Angular `7003`, Vue `7004`, each plus `100 * (N - 1)` (slot 2: 7110, 7101, 7102, 7103, 7104).
4. Log in and walk the UI with [scripts/verify](../../scripts/verify/README.md): `bff-login-create-patient.mjs` (seeded `admin@test.com`, `BASE_URL` = the slot's Scheduling port, `STATE_OUT` for the cookie), then `ui-walkthrough.mjs` with `STATE` set to that same file and `APP` set to the slot's Angular port (it defaults to slot 1's `7003`) (desktop and phone width, screenshots). The walkthrough covers the Angular app only; for a Vue change, walk the Vue app at the slot's Vue port with Playwright at the same two widths (reuse the cookie file as the browser's storage state). `CREATE_PATIENT=1` also exercises the cross-context messaging flow.
5. Put the result in the PR (what you checked, pass or fail). Delete the state file and the screenshots afterwards: the first is a live session cookie, the second show patient names. Stop the AppHost when done.

## Per type of change

| Change | Also do |
|---|---|
| **New or changed screen, dialog or layout** (Angular or Vue) | DDD has no mockup convention: run the app in your slot (above) and walk the screen at desktop and phone width; extend `ui-walkthrough.mjs` when an Angular screen is new. Angular forms extend `FormComponent` / `DialogFormComponent` (skill `ddd-frontend-form`); a new page uses `ddd-frontend-feature`. Role-gated actions are hidden through `AuthService.hasRole(...)` (Angular only; the Vue app has no role gating yet). |
| **New command, query or endpoint** | Skills `ddd-backend-slice` (and `ddd-backend-module` for a new aggregate). Role rules through `UserValidator<T>` with the names in `Shared/Auth` (`AppRoles`); `ERR_FORBIDDEN` maps to 403. Handler tests on SQLite (`ddd-backend-integration-test`) in `Scheduling.Domain.Tests` or `Billing.Tests`, validator tests (`ddd-backend-unit-test`). Run the app in your slot when auth or the BFF cookie is involved. |
| **New aggregate or entity** | Skill `ddd-backend-module`: private setters, `static Create(...)`, named mutators, domain events; domain tests through `Create(...)`. |
| **Database schema change** | Skill `ddd-ef-migration`, per context (Scheduling, Billing, Identity): generate only, never apply outside local LocalDB. Seed data through `ddd-ef-seed`. Your slot's own `DDD_S{N}` migrates on boot; check it does. |
| **Domain event** | Skill `ddd-domain-event`; the handler is `internal` in `Application/.../EventHandlers`; raised once (guard the no-op). |
| **Integration event or consumer** | Skill `ddd-integration-event`: contract in `Shared/IntegrationEvents`, consumer in both `Consumers/Wolverine` and `Consumers/MassTransit` (the framework is switchable), idempotent. Verify live in your slot with `CREATE_PATIENT=1` or the flow you touched; trace it in the Aspire dashboard (`aspire-trace-capture.mjs`). Update `docs/phase-5-event-driven` where the flow is described. |
| **Messaging framework or broker wiring** | Check both frameworks (`MessagingFramework`: Wolverine, MassTransit) and, when touched, both brokers (`MessageBroker`: RabbitMQ, Azure Service Bus); see `docs/phase-5-event-driven/09-broker-framework-matrix.md`. |
| **Auth (Identity host, OIDC, cookies, roles)** | `Identity.WebApi.Tests`; log in for real in your slot (`bff-login-create-patient.mjs`); never break slot cookie isolation (ADR-0002, `docs/worktree-slots/05-auth-isolation.md`). |
| **New domain term or changed meaning** | Settle it in a grill session (`matt-grill-with-docs`) and write it down in the phase docs (DDD has no `CONTEXT.md` yet; that skill creates one). |
| **Hard-to-reverse decision with real alternatives** | ADR in `docs/adr` (next number, or an amendment to an existing one); mention it in `docs/README.md` when it changes the current model. |
| **Worktree-slot tooling** (`BuildingBlocks.WorktreeSlots`, `AppHost.cs`, `scripts/worktree-*.ps1`) | `Aspire.AppHost.Tests`; boot two slots side by side once; update `docs/worktree-slots/` and ADR-0002. |
| **New document under `docs/`** | Add it to the structure in `docs/README.md` (or the phase folder's own index). |
| **Shared code with the Planner repo** (Angular `core/forms`, shared components, `ddd-*` skills) | Change both repos or neither; they are byte-identical. |
| **Cloud or third-party write** (Azure Service Bus namespace, any Azure resource, secrets, publishing) | Never without Pieter's explicit OK, asked with the exact command, what it changes and whether it can be undone. |
