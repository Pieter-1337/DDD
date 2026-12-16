using System.Reflection;
using BuildingBlocks.Application;
using BuildingBlocks.Application.Interfaces;
using BuildingBlocks.Application.Messaging;
using BuildingBlocks.Enumerations;
using BuildingBlocks.Infrastructure.Wolverine;
using BuildingBlocks.Infrastructure.Wolverine.Middleware;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shouldly;

namespace BuildingBlocks.Tests.Pipeline;

/// <summary>
/// End-to-end tests of the handler pipeline through a real Wolverine host (mediator-only):
/// the #35 transaction/outbox guarantees, validation and authorization, domain events,
/// orchestration, and the places where Wolverine deliberately differs from the old
/// MediatR pipeline (ADR-0004). The outbox seam (IEventBus / ICommitStrategy) is a probe here;
/// the real Wolverine implementations are covered by WolverineCommitStrategyTests.
/// </summary>
[TestClass]
public class WolverinePipelineTests : TestBase<TestDbContext>
{
    private PipelineProbe _probe = null!;

    protected override Assembly[] HandlerAssemblies => [typeof(WolverinePipelineTests).Assembly];

    protected override void RegisterBoundedContextServices(IServiceCollection services)
    {
        services.AddBoundedContext(typeof(WolverinePipelineTests).Assembly);
        services.AddSingleton<PipelineProbe>();
        services.AddSingleton<ILoggerProvider, ProbeLoggerProvider>();
        services.AddScoped<IEventBus, ProbeEventBus>();
        services.AddScoped<ICommitStrategy, ProbeCommitStrategy>();
    }

    [TestInitialize]
    public void ResetProbe()
    {
        _probe = GetService<PipelineProbe>();
        _probe.Reset();
    }

    private Task<bool> IsCommittedAsync(string name) => DbContext.TestEntities.AsNoTracking().AnyAsync(e => e.Name == name);

    // Commit and rollback

    [TestMethod]
    public async Task Command_Should_Commit_OnSuccess()
    {
        var result = await InvokeAsync(new CreateThing("a"));

        result.Id.ShouldNotBe(Guid.Empty);
        (await IsCommittedAsync("a")).ShouldBeTrue();
    }

    [TestMethod]
    public async Task Command_Should_RollBack_AndRethrowTheOriginalException_WhenTheHandlerThrowsAfterSaving()
    {
        var thrown = await Should.ThrowAsync<InvalidOperationException>(
            async () => await InvokeAsync(new CreateThing("a") { ThrowAfterSave = true }));

        thrown.Message.ShouldBe("handler failed after saving");
        (await IsCommittedAsync("a")).ShouldBeFalse();
    }

    [TestMethod]
    public async Task Command_Should_RollBack_WhenTheHandlerThrowsValidationExceptionAfterSaving()
    {
        await Should.ThrowAsync<ValidationException>(
            async () => await InvokeAsync(new CreateThing("a") { ThrowValidationAfterSave = true }));

        (await IsCommittedAsync("a")).ShouldBeFalse();
    }

    [TestMethod]
    public async Task FailedCommand_Should_NotBeRetried()
    {
        // Wolverine applies retry rules to inline invocations too; ours are scoped to integration events.
        await Should.ThrowAsync<InvalidOperationException>(
            async () => await InvokeAsync(new CreateThing("a") { ThrowAfterSave = true }));

        _probe.Logs.Count(l => l.Message == "Handling CreateThing").ShouldBe(1);
    }

    // Validation and authorization

    [TestMethod]
    public async Task Validator_Should_StopTheHandler_AndReportTheFailure()
    {
        var thrown = await Should.ThrowAsync<ValidationException>(async () => await InvokeAsync(new CreateThing("")));

        thrown.Errors.ShouldContain(e => e.ErrorCode == CreateThingValidator.NameRequired && e.PropertyName == "Name");
        (await DbContext.TestEntities.AsNoTracking().CountAsync()).ShouldBe(0);
        _probe.Flushes.ShouldBe(0);
    }

    [TestMethod]
    public async Task Validator_Should_SeeCommittedData_ThroughTheHandlersUnitOfWork()
    {
        await InvokeAsync(new CreateThing("a"));

        var thrown = await Should.ThrowAsync<ValidationException>(async () => await InvokeAsync(new CreateThing("a")));

        thrown.Errors.ShouldContain(e => e.ErrorCode == CreateThingValidator.NameTaken);
    }

    [TestMethod]
    public async Task UserValidator_Should_Forbid_WhenTheRoleIsMissing()
    {
        SetupUserRoles("Nurse");

        var thrown = await Should.ThrowAsync<ValidationException>(async () => await InvokeAsync(new CreateThingAsAdmin("a")));

        thrown.Errors.ShouldContain(e => e.ErrorCode == ErrorCode.Forbidden.Value);
        (await IsCommittedAsync("a")).ShouldBeFalse();
    }

    [TestMethod]
    public async Task ForbiddenCaller_Should_LearnNothingElse_AboutTheMessage()
    {
        SetupUserRoles("Nurse");

        var thrown = await Should.ThrowAsync<ValidationException>(async () => await InvokeAsync(new CreateThingAsAdmin("")));

        thrown.Errors.ShouldHaveSingleItem().ErrorCode.ShouldBe(ErrorCode.Forbidden.Value);
    }

    [TestMethod]
    public async Task AllowedCaller_Should_GetTheOtherValidationFailures()
    {
        SetupUserRoles(CreateThingAsAdminValidator.AdminRole);

        var thrown = await Should.ThrowAsync<ValidationException>(async () => await InvokeAsync(new CreateThingAsAdmin("")));

        thrown.Errors.ShouldHaveSingleItem().ErrorCode.ShouldBe(CreateThingAsAdminValidator.NameRequired);
    }

    [TestMethod]
    public async Task UserValidator_Should_Allow_WhenTheRoleIsPresent()
    {
        SetupUserRoles(CreateThingAsAdminValidator.AdminRole);

        await InvokeAsync(new CreateThingAsAdmin("a"));

        (await IsCommittedAsync("a")).ShouldBeTrue();
    }

    // Outbox

    [TestMethod]
    public async Task IntegrationEvent_Should_BeWrittenToTheOutbox_AndFlushedOnce_AfterTheCommit()
    {
        await InvokeAsync(new CreateThing("a") { QueueIntegrationEvent = true });

        _probe.PublishedIntegrationEvents.ShouldBe([nameof(TestIntegrationEvent)]);
        _probe.Flushes.ShouldBe(1);
    }

    [TestMethod]
    public async Task NothingIsFlushed_WhenTheCommandRollsBack()
    {
        await Should.ThrowAsync<InvalidOperationException>(
            async () => await InvokeAsync(new CreateThing("a") { QueueIntegrationEvent = true, ThrowAfterSave = true }));

        _probe.Flushes.ShouldBe(0);
        (await IsCommittedAsync("a")).ShouldBeFalse();
    }

    [TestMethod]
    public async Task FlushFailure_AfterTheCommit_Should_BeLogged_NotThrown()
    {
        _probe.FailFlush = true;

        var result = await InvokeAsync(new CreateThing("a") { QueueIntegrationEvent = true });

        result.Id.ShouldNotBe(Guid.Empty);
        (await IsCommittedAsync("a")).ShouldBeTrue();
        _probe.Logs.ShouldContain(l => l.Level == LogLevel.Error && l.Message.StartsWith("Flushing committed outbox messages failed"));
    }

    // Domain events

    [TestMethod]
    public async Task DomainEvents_IncludingCascadingOnes_Should_RunInTheCommandsUnitOfWork()
    {
        await InvokeAsync(new CreateThingWithEvents("first"));

        _probe.DomainEvents.ShouldBe(["first", "first-cascade"]);
        (await IsCommittedAsync("from-first")).ShouldBeTrue();
        (await IsCommittedAsync("from-first-cascade")).ShouldBeTrue();
    }

    [TestMethod]
    public async Task DomainEventHandlerChanges_Should_RollBack_WithTheCommand()
    {
        await Should.ThrowAsync<InvalidOperationException>(
            async () => await InvokeAsync(new CreateThingWithEvents("first") { ThrowAfterSave = true }));

        _probe.DomainEvents.ShouldBe(["first", "first-cascade"]);
        (await IsCommittedAsync("from-first")).ShouldBeFalse();
        (await DbContext.EventfulEntities.AsNoTracking().CountAsync()).ShouldBe(0);
    }

    // Orchestration and nesting

    [TestMethod]
    public async Task OrchestrationCommand_Should_GiveEachChildItsOwnTransaction()
    {
        // No transaction around the orchestration: "a" stays committed although "bad" fails afterwards.
        await Should.ThrowAsync<InvalidOperationException>(
            async () => await InvokeAsync(new CreateThings("a", CreateThingHandler.FailingName, "c")));

        (await IsCommittedAsync("a")).ShouldBeTrue();
        (await IsCommittedAsync(CreateThingHandler.FailingName)).ShouldBeFalse();
        (await IsCommittedAsync("c")).ShouldBeFalse();
    }

    [TestMethod]
    public async Task OrchestrationCommand_Should_KeepGoing_WhenItHandlesAChildFailure()
    {
        var created = await InvokeAsync(new CreateThings("a", CreateThingHandler.FailingName, "c") { SwallowChildFailures = true });

        created.ShouldBe(2);
        (await IsCommittedAsync("a")).ShouldBeTrue();
        (await IsCommittedAsync(CreateThingHandler.FailingName)).ShouldBeFalse();
        (await IsCommittedAsync("c")).ShouldBeTrue();
    }

    [TestMethod]
    public async Task TransactionalCommand_DispatchedInsideAnother_Should_BeRejected_AndRollBackTheOuter()
    {
        var thrown = await Should.ThrowAsync<InvalidOperationException>(
            async () => await InvokeAsync(new CreateThingThenDispatch("outer")));

        thrown.Message.ShouldContain("OrchestrationCommand");
        (await IsCommittedAsync("outer")).ShouldBeFalse();
        (await IsCommittedAsync("outer-nested")).ShouldBeFalse();
    }

    [TestMethod]
    public async Task CaughtNestedFailure_Should_NotCommitTheOuterCommand()
    {
        var thrown = await Should.ThrowAsync<InvalidOperationException>(
            async () => await InvokeAsync(new CreateThingThenDispatch("outer") { SwallowNestedFailure = true }));

        thrown.Message.ShouldContain("rolled back");
        (await IsCommittedAsync("outer")).ShouldBeFalse();
        (await IsCommittedAsync("outer-nested")).ShouldBeFalse();
    }

    [TestMethod]
    public async Task Query_DispatchedInsideATransactionalCommand_Should_BeRejected_AndRollBackTheCommand_EvenWhenCaught()
    {
        var thrown = await Should.ThrowAsync<InvalidOperationException>(
            async () => await InvokeAsync(new CreateThingThenQuery("a") { SwallowQueryRejection = true }));

        thrown.Message.ShouldContain("rolled back");
        (await IsCommittedAsync("a")).ShouldBeFalse();
    }

    [TestMethod]
    public async Task Query_DispatchedInsideATransactionalCommand_Should_BeRejected_AndRollBackTheCommand()
    {
        var thrown = await Should.ThrowAsync<InvalidOperationException>(
            async () => await InvokeAsync(new CreateThingThenQuery("a")));

        thrown.Message.ShouldContain("IUnitOfWork");
        (await IsCommittedAsync("a")).ShouldBeFalse();
    }

    [TestMethod]
    public async Task EveryDispatchedMessage_Should_GetItsOwnScope_SharedByItsValidatorsAndHandler()
    {
        var scopes = await InvokeAsync(new DescribeScopes());
        await InvokeAsync(new CreateThing("a"));

        scopes.OuterUnitOfWork.ShouldNotBe(scopes.NestedUnitOfWork);
        // One validator instance, built with the very unit of work its handler then used to save "a".
        _probe.ValidatorUnitsOfWork.Count.ShouldBe(1);
        _probe.HandlerUnitsOfWork.Count.ShouldBe(1);
        _probe.ValidatorUnitsOfWork.Single().ShouldBe(_probe.HandlerUnitsOfWork.Single());
        (await IsCommittedAsync("a")).ShouldBeTrue();
    }

    // Queries, integration events, logging

    [TestMethod]
    public async Task Query_Should_ReturnItsResponse()
    {
        await InvokeAsync(new CreateThing("a"));

        (await InvokeAsync(new ThingExists("a"))).ShouldBeTrue();
        (await InvokeAsync(new ThingExists("b"))).ShouldBeFalse();
    }

    [TestMethod]
    public async Task IntegrationEventHandler_Should_DispatchItsCommand_InItsOwnTransaction()
    {
        await GetMessageBus().InvokeAsync(new ThingImported("imported"));

        (await IsCommittedAsync("imported")).ShouldBeTrue();
    }

    [TestMethod]
    public async Task SuccessfulMessage_Should_LogHandlingAndHandled()
    {
        await InvokeAsync(new CreateThing("a"));

        var category = typeof(LoggingMiddleware).FullName;
        _probe.Logs.Where(l => l.Category == category).Select(l => l.Message)
            .ShouldBe(["Handling CreateThing", "Handled CreateThing"]);
    }

    [TestMethod]
    public async Task FailedMessage_Should_BeLoggedOnce_ByWolverine()
    {
        await Should.ThrowAsync<InvalidOperationException>(
            async () => await InvokeAsync(new CreateThing("a") { ThrowAfterSave = true }));

        var errors = _probe.Logs.Where(l => l.Level == LogLevel.Error).ToList();
        errors.Count.ShouldBe(1);
        errors[0].Exception.ShouldBeOfType<InvalidOperationException>();
        _probe.Logs.ShouldNotContain(l => l.Message == "Handled CreateThing");
    }

    [TestMethod]
    public async Task SlowMessage_Should_LogAWarning()
    {
        await InvokeAsync(new SlowQuery(PerformanceMiddleware.ThresholdMilliseconds + 100));
        await InvokeAsync(new SlowQuery(0));

        _probe.Logs.Count(l => l.Level == LogLevel.Warning && l.Message.StartsWith("Long running request: SlowQuery")).ShouldBe(1);
    }
}
