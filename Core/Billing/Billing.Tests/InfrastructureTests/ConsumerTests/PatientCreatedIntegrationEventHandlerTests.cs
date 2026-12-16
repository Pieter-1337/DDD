using Billing.Domain.BillingProfiles;
using IntegrationEvents.Scheduling;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shouldly;

namespace Billing.Tests.InfrastructureTests.ConsumerTests;

/// <summary>
/// The Wolverine consumer, invoked in-process: integration event -> CreateBillingProfileCommand
/// through the full pipeline (validation + its own transaction). No broker involved.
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
        await GetMessageBus().InvokeAsync(message);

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
        await GetMessageBus().InvokeAsync(message);
        await Should.NotThrowAsync(async () => await GetMessageBus().InvokeAsync(message));

        // Assert
        var profiles = await Uow.RepositoryFor<BillingProfile>().GetAllAsListAsync(bp => bp.PatientId == message.PatientId);
        profiles.Count().ShouldBe(1);
    }
}
