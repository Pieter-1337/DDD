using BuildingBlocks.Infrastructure.Wolverine;
using Microsoft.Extensions.Configuration;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using Shouldly;
using JasperFx;
using Wolverine.EntityFrameworkCore;

namespace BuildingBlocks.Tests;

/// <summary>
/// Wolverine seams that need no broker or SQL Server: the commit strategy and the message-storage startup policy.
/// </summary>
[TestClass]
public class WolverineCommitStrategyTests
{
    [TestMethod]
    public async Task FlushAsync_Should_OnlyFlush_NeverSaveOrCommit()
    {
        var outbox = new Mock<IDbContextOutbox<TestDbContext>>();
        var strategy = new WolverineCommitStrategy<TestDbContext>(outbox.Object);

        await strategy.FlushAsync();

        outbox.Verify(o => o.FlushOutgoingMessagesAsync(), Times.Once);
        outbox.Verify(o => o.SaveChangesAndFlushMessagesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public void AutoBuildMessageStorage_Should_DefaultToCreateOrUpdate_InDevelopment()
        => WolverineExtensions.ResolveAutoBuildMessageStorage(Config(null), isDevelopment: true)
            .ShouldBe(AutoCreate.CreateOrUpdate);

    [TestMethod]
    public void AutoBuildMessageStorage_Should_DefaultToNone_OutsideDevelopment()
        => WolverineExtensions.ResolveAutoBuildMessageStorage(Config(null), isDevelopment: false)
            .ShouldBe(AutoCreate.None);

    [TestMethod]
    public void AutoBuildMessageStorage_Should_HonourExplicitConfiguration()
    {
        WolverineExtensions.ResolveAutoBuildMessageStorage(Config("CreateOrUpdate"), isDevelopment: false)
            .ShouldBe(AutoCreate.CreateOrUpdate);
        WolverineExtensions.ResolveAutoBuildMessageStorage(Config("none"), isDevelopment: true)
            .ShouldBe(AutoCreate.None);
    }

    [TestMethod]
    public void AutoBuildMessageStorage_Should_RejectUnknownValues()
        => Should.Throw<InvalidOperationException>(() =>
            WolverineExtensions.ResolveAutoBuildMessageStorage(Config("bogus"), isDevelopment: true));

    [DataTestMethod]
    [DataRow("999")]
    [DataRow("1")]
    [DataRow("-1")]
    public void AutoBuildMessageStorage_Should_RejectNumericAndUndefinedValues(string value)
        => Should.Throw<InvalidOperationException>(() =>
            WolverineExtensions.ResolveAutoBuildMessageStorage(Config(value), isDevelopment: true));

    private static IConfiguration Config(string? value) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(value is null
                ? []
                : new Dictionary<string, string?> { [WolverineExtensions.AutoBuildMessageStorageKey] = value })
            .Build();
}
