using BuildingBlocks.Enumerations;
using BuildingBlocks.Tests;
using FluentValidation;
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
        var response = await InvokeAsync(command);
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

        var firstResponse = await InvokeAsync(command);

        // Act - call the handler directly with the same patient ID: through the pipeline the
        // validator rejects the duplicate first (see the next test)
        var duplicateCommand = new CreateBillingProfileCommand(new CreateBillingProfileRequest
        {
            PatientId = patientId,
            Email = "john@example.com",
            FullName = "John Doe"
        });

        var secondResponse = await new CreateBillingProfileCommandHandler(Uow).Handle(duplicateCommand, CancellationToken.None);

        // Assert - should return same profile (idempotent)
        secondResponse.Success.ShouldBeTrue();
        secondResponse.BillingProfileId.ShouldBe(firstResponse.BillingProfileId);
    }

    [TestMethod]
    public async Task Handle_Should_BeRejectedByValidation_WhenDuplicate()
    {
        // Arrange
        var command = new CreateBillingProfileCommand(new CreateBillingProfileRequest
        {
            PatientId = Guid.NewGuid(),
            Email = "john@example.com",
            FullName = "John Doe"
        });

        await InvokeAsync(command);

        // Act
        var exception = await Should.ThrowAsync<ValidationException>(async () => await InvokeAsync(command));

        // Assert
        exception.Errors.ShouldContain(e => e.ErrorCode == ErrorCode.Conflict.Value);
        (await Uow.RepositoryFor<BillingProfile>().GetAllAsListAsync()).Count().ShouldBe(1);
    }
}
