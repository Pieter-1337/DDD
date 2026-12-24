# DDD Learning Documentation

This directory contains learning notes, explanations, and progress tracking for the DDD & Event-Driven Architecture learning project.

## Structure

```
docs/
+-- README.md                    # This file
+-- SETUP.md                     # Fresh-machine setup checklist
+-- adr/                         # Architecture Decision Records
+-- agents/                      # How agents work here: workflows, tracker, change-checklist.md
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
+-- phase-8-auth/                # Authentication & Authorization
+-- phase-9-api-gateway-bff/     # API Gateway (YARP) & BFF pattern (optional)
+-- worktree-slots/              # Dev tooling: run multiple live stacks side by side (see adr/0002)
+-- requirements/                # Requirement write-ups for framework and messaging changes (e.g. native-framework-flows.md)
```

## How to Use

Each phase directory contains:
- Concept explanations (the "why")
- Code examples with annotations
- Decisions made and reasoning
- Questions and answers from learning sessions

Before a change counts as done, go through the [change checklist](./agents/change-checklist.md): what every change must include, per type of change (build and test, running the app in your worktree slot, docs, PR).

## Current Phase

**Phase 9: API Gateway & BFF** - optional, not started. Phase 7 is in progress (Angular track complete, Vue track underway, Blazor track deferred); Phases 1–6 and 8 are complete.

### Messaging and CQRS (current model)

- Commands and queries go through the in-house mediator (`IMediator.Send`, MediatR's interfaces without MediatR; [ADR-0005](./adr/0005-in-house-mediator-and-framework-switch.md)), with the pipeline behaviours in `BuildingBlocks.Application/Behaviors`.
- Integration events go through a transactional outbox to the broker. The messaging framework is switchable per WebApi with `MessagingFramework`: **Wolverine** (default) or MassTransit. The broker is switchable with `MessageBroker`: RabbitMQ (default) or Azure Service Bus.

### Event Architecture (Established in Phase 5)

| Type | Purpose | Transport |
|------|---------|-----------|
| **Domain Events** | Internal decoupling within bounded context | `IDomainEventDispatcher` (in-process) |
| **Integration Events** | Cross-bounded-context communication | Outbox → Wolverine (default) or MassTransit → RabbitMQ / Azure Service Bus |

**Event Flow**: Entity raises domain event → SaveChangesAsync() → DispatchDomainEventsAsync() (IDomainEventDispatcher) → integration events written to the outbox in the same transaction → delivered to the broker after the commit

See [PROGRESS.md](./PROGRESS.md) for detailed status.
