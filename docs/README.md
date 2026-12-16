# DDD Learning Documentation

This directory contains learning notes, explanations, and progress tracking for the DDD & Event-Driven Architecture learning project.

## Structure

```
docs/
+-- README.md                    # This file
+-- SETUP.md                     # Fresh-machine setup checklist
+-- adr/                         # Architecture Decision Records
+-- PROGRESS.md                  # Overall progress tracker
+-- IMPROVEMENTS.md              # Identified gaps and future improvements
+-- ARCHITECTURE-COMPARISON.md   # DDD vs Layered Monolith (ref-arch) comparison
+-- phase-1-ddd-fundamentals/    # DDD tactical patterns
+-- phase-2-ef-core/             # Persistence with EF Core
+-- phase-3-cqrs/                # CQRS pattern
+-- phase-4-testing/             # Integration testing setup
+-- phase-5-event-driven/        # Event-driven architecture
+-- phase-6-integration/         # Complete system integration
+-- phase-7-frontend/            # Frontend (Blazor + Angular + Vue)
+-- phase-8-auth/                # Authentication & Authorization (planned)
+-- phase-9-api-gateway-bff/     # API Gateway (YARP) & BFF pattern (optional)
+-- worktree-slots/              # Dev tooling: run multiple live stacks side by side (see adr/0002)
```

## How to Use

Each phase directory contains:
- Concept explanations (the "why")
- Code examples with annotations
- Decisions made and reasoning
- Questions and answers from learning sessions

## Current Phase

**Phase 7: Frontend** - In Progress

Building user interfaces for the DDD learning project:
- Blazor Server with FluentUI components
- Angular SPA with Angular Material
- Vue SPA with PrimeVue + Tailwind + TanStack Query
- Patient management UI (list, create, detail, suspend, activate)
- API integration for all frontends

### Event Architecture (Established in Phase 5)

| Type | Purpose | Transport |
|------|---------|-----------|
| **Domain Events** | Internal decoupling within bounded context | `IDomainEventDispatcher` (in-process, no transport) |
| **Integration Events** | Cross-bounded-context communication | Wolverine over RabbitMQ or Azure Service Bus (`MessageBroker`) |

**Event Flow**: Entity raises domain event → SaveChangesAsync() { DispatchDomainEventsAsync() (in-process) → integration events written to the outbox → EF save } → transaction commit → FlushAfterCommitAsync() (Wolverine outbox → broker)

MassTransit and MediatR were removed in issue #37; Wolverine is the mediator and the only messaging framework. See [ADR-0004](./adr/0004-wolverine-only-messaging-and-mediator.md).

See [PROGRESS.md](./PROGRESS.md) for detailed status.
