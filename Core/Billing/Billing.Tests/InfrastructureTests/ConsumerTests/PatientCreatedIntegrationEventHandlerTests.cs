using Billing.Domain.BillingProfiles;
using Billing.Infrastructure.Consumers.Wolverine;
using IntegrationEvents.Scheduling;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shouldly;

namespace Billing.Tests.InfrastructureTests.ConsumerTests;

/// <summary>
/// The Wolverine consumer, called directly: integration event -> CreateBillingProfileCommand
/// through the mediator and the full pipeline (validation + transaction). No broker involved.
/// </summary>
[TestClass]
public class PatientCreatedIntegrationEventHandlerTests : BillingDbTestBase
{
    [TestMethod]
    public async Task Handle_Should_CreateBillingProfile_ForTheNewPatient()
    {
        // Arrange
        var message = new PatientCreatedIntegrationEvent(
            Guid.NewGuid(), "John", "Doe", "john.doe@example.com", new DateTime(1990, 1, 15));

        // Act
        await ConsumeAsync(message);

        // Assert
        var profile = await Uow.RepositoryFor<BillingProfile>().FirstOrDefaultAsync(bp => bp.PatientId == message.PatientId);
        profile.ShouldNotBeNull();
        profile!.Email.ShouldBe("john.doe@example.com");
        profile.FullName.ShouldBe("John Doe");
    }

    [TestMethod]
    public async Task Handle_Should_BeASuccessfulNoOp_WhenTheEventIsDeliveredTwice()
    {
        // Arrange - at-least-once delivery: the broker may redeliver the same event
        var message = new PatientCreatedIntegrationEvent(
            Guid.NewGuid(), "John", "Doe", "john.doe@example.com", new DateTime(1990, 1, 15));

        // Act
        await ConsumeAsync(message);
        await Should.NotThrowAsync(async () => await ConsumeAsync(message));

        // Assert
        var profiles = await Uow.RepositoryFor<BillingProfile>().GetAllAsListAsync(bp => bp.PatientId == message.PatientId);
        profiles.Count().ShouldBe(1);
    }

    private Task ConsumeAsync(PatientCreatedIntegrationEvent message) =>
        new PatientCreatedIntegrationEventHandler().Handle(
            message, GetMediator(), NullLogger<PatientCreatedIntegrationEventHandler>.Instance, CancellationToken.None);
}
