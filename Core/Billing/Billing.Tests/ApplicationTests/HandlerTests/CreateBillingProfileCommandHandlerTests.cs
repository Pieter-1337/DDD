using BuildingBlocks.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Billing.Application.BillingProfiles.Commands;
using Billing.Domain.BillingProfiles;
using Shouldly;

namespace Billing.Tests.ApplicationTests.HandlerTests;

[TestClass]
public class CreateBillingProfileCommandHandlerTests : BillingDbTestBase
{
    [TestMethod]
    public async Task Handle_Should_CreateBillingProfile_ForValidRequest()
    {
        // Arrange
        var command = new CreateBillingProfileCommand(new CreateBillingProfileRequest
        {
            PatientId = Guid.NewGuid(),
            Email = "john.doe@example.com",
            FullName = "John Doe"
        });

        // Act
        StartStopwatch();
        var response = await GetMediator().Send(command);
        StopStopwatch();

        // Assert
        response.ShouldNotBeNull();
        response.Success.ShouldBeTrue();
        response.BillingProfileId.ShouldNotBe(Guid.Empty);

        // Verify persisted to database
        var profile = await Uow.RepositoryFor<BillingProfile>().GetByIdAsync(response.BillingProfileId);
        profile.ShouldNotBeNull();
        profile!.Email.ShouldBe("john.doe@example.com");
        profile.FullName.ShouldBe("John Doe");

        ElapsedSeconds().ShouldBeLessThan(1M);
    }

    [TestMethod]
    public async Task Handle_Should_ReturnExistingProfile_WhenDuplicate()
    {
        // Arrange - create first profile
        var patientId = Guid.NewGuid();
        var command = new CreateBillingProfileCommand(new CreateBillingProfileRequest
        {
            PatientId = patientId,
            Email = "john@example.com",
            FullName = "John Doe"
        });

        var firstResponse = await GetMediator().Send(command);

        // Act - send same patient ID again
        var duplicateCommand = new CreateBillingProfileCommand(new CreateBillingProfileRequest
        {
            PatientId = patientId,
            Email = "john@example.com",
            FullName = "John Doe"
        });

        var secondResponse = await GetMediator().Send(duplicateCommand);

        // Assert - should return same profile (idempotent)
        secondResponse.Success.ShouldBeTrue();
        secondResponse.BillingProfileId.ShouldBe(firstResponse.BillingProfileId);
        (await Uow.RepositoryFor<BillingProfile>().GetAllAsListAsync()).Count().ShouldBe(1);
    }

    [TestMethod]
    public async Task Database_Should_RejectASecondProfile_ForTheSamePatient()
    {
        // Arrange - two concurrent deliveries can both pass the handler's "already exists" check;
        // the unique index makes the second insert fail, so its retry finds the first profile
        var patientId = Guid.NewGuid();
        Uow.RepositoryFor<BillingProfile>().Add(BillingProfile.Create(patientId, "john@example.com", "John Doe"));
        await Uow.SaveChangesAsync();

        // Act
        Uow.RepositoryFor<BillingProfile>().Add(BillingProfile.Create(patientId, "john@example.com", "John Doe"));

        // Assert
        await Should.ThrowAsync<DbUpdateException>(async () => await Uow.SaveChangesAsync());
    }
}
