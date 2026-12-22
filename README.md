# DDD Primer

A learning project for Domain-Driven Design and event-driven architecture in .NET 10. It builds one step at a time: tactical DDD in the Scheduling context, a second context (Billing) reacting to integration events, Duende IdentityServer for sign-in, and two SPAs (Angular, Vue) on top.

## What is in the repo

- `Core/Scheduling`, `Core/Billing`: bounded contexts (Domain, Application, Infrastructure, tests). Each has its own DbContext and migrations.
- `Shared/IntegrationEvents`, `Shared/Auth`: contracts shared between contexts and hosts.
- `BuildingBlocks/`: the shared plumbing (in-house mediator and pipeline, unit of work, messaging with Wolverine or MassTransit, auth, worktree slots).
- `WebApplications/`: the Scheduling, Billing and Identity hosts.
- `Frontend/Angular`, `Frontend/Vue`: the SPAs.
- `Aspire.AppHost`: starts everything locally, RabbitMQ included.

## Run it

```powershell
dotnet run --project Aspire.AppHost
```

First-time setup (user secrets, LocalDB, certificates) is in [docs/SETUP.md](docs/SETUP.md).

## Where to read next

- [docs/README.md](docs/README.md): the documentation index.
- [docs/PROGRESS.md](docs/PROGRESS.md): status of each phase.
- [docs/adr/](docs/adr/): the architecture decisions and why they were made.
- [docs/agents/change-checklist.md](docs/agents/change-checklist.md): what a change must include.
- [CLAUDE.md](CLAUDE.md): the rules that AI agents and contributors follow in this repo.
