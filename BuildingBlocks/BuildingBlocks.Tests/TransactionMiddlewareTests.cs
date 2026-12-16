using BuildingBlocks.Application.Cqrs;
using BuildingBlocks.Application.Interfaces;
using BuildingBlocks.Infrastructure.Wolverine.Middleware;
using FluentValidation;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using Shouldly;
using Wolverine;

namespace BuildingBlocks.Tests;

/// <summary>
/// Tests for TransactionMiddleware against a mocked unit of work. RunAsync mirrors the code
/// Wolverine generates around a handler: Before, then try { handler; After } finally { Finally }.
/// The same guarantees are proven end to end, through a real Wolverine host, in WolverinePipelineTests.
/// </summary>
[TestClass]
public class TransactionMiddlewareTests
{
    private Mock<IUnitOfWork> _unitOfWorkMock = null!;

    [TestInitialize]
    public void Setup()
    {
        _unitOfWorkMock = new Mock<IUnitOfWork>();
    }

    private async Task RunAsync(ICommand command, Func<Task> handler, CancellationToken cancellationToken = default)
    {
        var middleware = new TransactionMiddleware();
        await middleware.BeforeAsync(new Envelope(command), _unitOfWorkMock.Object, cancellationToken);
        try
        {
            await handler();
            await middleware.AfterAsync(_unitOfWorkMock.Object);
        }
        finally
        {
            await middleware.FinallyAsync(_unitOfWorkMock.Object);
        }
    }

    private static Task Succeed() => Task.CompletedTask;

    [TestMethod]
    public async Task ShouldBeginTransaction_ForCommand()
    {
        await RunAsync(new TestCommand(), Succeed);

        _unitOfWorkMock.Verify(u => u.BeginTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task ShouldNotBeginOrCloseTransaction_WhenSkipTransactionIsTrue()
    {
        await RunAsync(new TestCommandWithoutTransaction(), Succeed);

        _unitOfWorkMock.Verify(u => u.BeginTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
        _unitOfWorkMock.Verify(u => u.CloseTransactionAsync(It.IsAny<Exception?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task ShouldCommitTransaction_ExactlyOnce_OnSuccess()
    {
        await RunAsync(new TestCommand(), Succeed);

        _unitOfWorkMock.Verify(u => u.CloseTransactionAsync(null, It.IsAny<CancellationToken>()), Times.Once);
        _unitOfWorkMock.Verify(u => u.CloseTransactionAsync(It.IsAny<Exception?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task ShouldRollbackTransaction_AndRethrowTheOriginalException_OnException()
    {
        var expectedException = new InvalidOperationException("Test exception");

        var thrownException = await Should.ThrowAsync<InvalidOperationException>(
            async () => await RunAsync(new TestCommand(), () => throw expectedException));

        thrownException.ShouldBeSameAs(expectedException);
        _unitOfWorkMock.Verify(u => u.CloseTransactionAsync(It.IsNotNull<Exception>(), It.IsAny<CancellationToken>()), Times.Once);
        _unitOfWorkMock.Verify(u => u.CloseTransactionAsync(null, It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task ShouldRollbackTransaction_OnValidationException()
    {
        // A handler that saved and then threw ValidationException must not commit: the client gets a 400.
        await Should.ThrowAsync<ValidationException>(
            async () => await RunAsync(new TestCommand(), () => throw new ValidationException("Validation failed")));

        _unitOfWorkMock.Verify(u => u.CloseTransactionAsync(It.IsNotNull<Exception>(), It.IsAny<CancellationToken>()), Times.Once);
        _unitOfWorkMock.Verify(u => u.CloseTransactionAsync(null, It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task ShouldCloseWithNoneToken_SoCancellationCannotAbortCommitOrRollback()
    {
        using var cts = new CancellationTokenSource();

        await RunAsync(new TestCommand(), Succeed, cts.Token);
        await Should.ThrowAsync<InvalidOperationException>(async () =>
            await RunAsync(new TestCommand(), () => throw new InvalidOperationException(), cts.Token));

        _unitOfWorkMock.Verify(u => u.BeginTransactionAsync(cts.Token), Times.Exactly(2));
        _unitOfWorkMock.Verify(
            u => u.CloseTransactionAsync(It.IsAny<Exception?>(), CancellationToken.None),
            Times.Exactly(2));
    }

    [TestMethod]
    public async Task ShouldNotCloseTransaction_WhenBeginFails()
    {
        _unitOfWorkMock.Setup(u => u.BeginTransactionAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("pool"));
        var handlerRan = false;

        await Should.ThrowAsync<TimeoutException>(async () =>
            await RunAsync(new TestCommand(), () => { handlerRan = true; return Task.CompletedTask; }));

        handlerRan.ShouldBeFalse();
        _unitOfWorkMock.Verify(u => u.CloseTransactionAsync(It.IsAny<Exception?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task ShouldNotCloseAgain_WhenCommitFails()
    {
        // The unit of work has already rolled back inside the failed commit.
        var commitFailure = new InvalidOperationException("commit failed");
        _unitOfWorkMock.Setup(u => u.CloseTransactionAsync(null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(commitFailure);

        var thrown = await Should.ThrowAsync<InvalidOperationException>(async () => await RunAsync(new TestCommand(), Succeed));

        thrown.ShouldBeSameAs(commitFailure);
        _unitOfWorkMock.Verify(u => u.CloseTransactionAsync(It.IsAny<Exception?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task OrchestrationCommand_ShouldNotBeginTransaction()
    {
        await RunAsync(new TestOrchestration(), Succeed);

        _unitOfWorkMock.Verify(u => u.BeginTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
        _unitOfWorkMock.Verify(u => u.CloseTransactionAsync(It.IsAny<Exception?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public void OrchestrationCommand_SkipTransaction_ShouldBeTrue_ThroughBaseCommandType()
    {
        Command<TestResponse> command = new TestOrchestration();
        ICommand nonGeneric = new TestOrchestration();

        command.SkipTransaction.ShouldBeTrue();
        nonGeneric.SkipTransaction.ShouldBeTrue();
    }

    [TestMethod]
    public async Task OrchestrationCommand_ChildCommands_ShouldEachGetTheirOwnTransaction()
    {
        await RunAsync(new TestOrchestration(), async () =>
        {
            await RunAsync(new TestCommand(), Succeed);
            await RunAsync(new TestCommand(), Succeed);
        });

        _unitOfWorkMock.Verify(u => u.BeginTransactionAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));
        _unitOfWorkMock.Verify(u => u.CloseTransactionAsync(null, It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [TestMethod]
    public async Task TransactionalCommand_DispatchedInsideAnother_ShouldBeRejected_AndTheOuterRolledBack()
    {
        // Through the bus the inner command would get its own scope, DbContext and transaction,
        // so it could never share the outer one (ADR-0004).
        var innerHandlerRan = false;

        var thrown = await Should.ThrowAsync<InvalidOperationException>(async () =>
            await RunAsync(new TestCommand(), async () =>
                await RunAsync(new TestCommand(), () => { innerHandlerRan = true; return Task.CompletedTask; })));

        thrown.Message.ShouldContain("OrchestrationCommand");
        innerHandlerRan.ShouldBeFalse();
        _unitOfWorkMock.Verify(u => u.BeginTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
        _unitOfWorkMock.Verify(u => u.CloseTransactionAsync(It.IsNotNull<Exception>(), It.IsAny<CancellationToken>()), Times.Once);
        _unitOfWorkMock.Verify(u => u.CloseTransactionAsync(null, It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task CaughtNestedTransactionalCommand_ShouldStillRollBackTheOuter_AndThrow()
    {
        // Rollback-only: swallowing the rejection must not let the outer command commit.
        var thrown = await Should.ThrowAsync<InvalidOperationException>(async () =>
            await RunAsync(new TestCommand(), async () =>
            {
                try
                {
                    await RunAsync(new TestCommand(), Succeed);
                }
                catch (InvalidOperationException)
                {
                }
            }));

        thrown.Message.ShouldContain("rolled back");
        _unitOfWorkMock.Verify(u => u.CloseTransactionAsync(It.IsNotNull<Exception>(), It.IsAny<CancellationToken>()), Times.Once);
        _unitOfWorkMock.Verify(u => u.CloseTransactionAsync(null, It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task NonTransactionalCommand_DispatchedInsideATransactionalOne_ShouldBeAllowed()
    {
        await RunAsync(new TestCommand(), async () => await RunAsync(new TestCommandWithoutTransaction(), Succeed));

        _unitOfWorkMock.Verify(u => u.BeginTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
        _unitOfWorkMock.Verify(u => u.CloseTransactionAsync(null, It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task TransactionalCommands_OneAfterAnother_ShouldNotTripTheNestingGuard()
    {
        await RunAsync(new TestCommand(), Succeed);
        await Should.ThrowAsync<InvalidOperationException>(async () =>
            await RunAsync(new TestCommand(), () => throw new InvalidOperationException()));
        await RunAsync(new TestCommand(), Succeed);

        _unitOfWorkMock.Verify(u => u.BeginTransactionAsync(It.IsAny<CancellationToken>()), Times.Exactly(3));
    }

    #region Test Classes

    private record TestCommand : Command<TestResponse>;

    private record TestCommandWithoutTransaction : Command<TestResponse>
    {
        public TestCommandWithoutTransaction() => SkipTransaction = true;
    }

    private record TestOrchestration : OrchestrationCommand<TestResponse>;

    private record TestResponse;

    #endregion
}
