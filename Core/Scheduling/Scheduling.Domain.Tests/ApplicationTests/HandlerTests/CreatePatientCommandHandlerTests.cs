using BuildingBlocks.Enumerations;
using BuildingBlocks.Tests;
using FizzWare.NBuilder;
using FluentValidation;
using IntegrationEvents.Scheduling;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Scheduling.Application.Patients.Commands;
using Scheduling.Domain.Patients;
using Scheduling.Infrastructure.Persistence;
using Shouldly;

namespace Scheduling.Tests.ApplicationTests.HandlerTests;

[TestClass]
public class CreatePatientCommandHandlerTests : SchedulingDbTestBase
{
    [TestMethod]
    public async Task Handle_Should_CreatePatient_ForValidRequest()
    {
        // Arrange
        var request = Builder<CreatePatientRequest>.CreateNew()
            .With(p => p.FirstName = "John")
            .With(p => p.LastName = "Doe")
            .With(p => p.Email = "john.doe@example.com")
            .With(p => p.DateOfBirth = new DateTime(1990, 1, 15))
            .With(p => p.PhoneNumber = "+1234567890")
            .With(p => p.Status = PatientStatus.Active.Name)
            .Build();

        var command = new CreatePatientCommand(request);

        // Act
        StartStopwatch();
        var response = await GetMediator().Send(command);
        StopStopwatch();

        // Assert
        response.ShouldNotBeNull();
        response.Success.ShouldBeTrue();
        response.Message.ShouldNotBeNullOrEmpty();
        response.PatientId.ShouldNotBe(Guid.Empty);

        // Verify persisted to database
        var reloadedPatient = await Uow.RepositoryFor<Patient>().GetByIdAsync(response.PatientId);
        reloadedPatient.ShouldNotBeNull();
        reloadedPatient!.FirstName.ShouldBe("John");
        reloadedPatient.LastName.ShouldBe("Doe");
        reloadedPatient.Email.ShouldBe("john.doe@example.com");
        reloadedPatient.Status.ShouldBe(PatientStatus.Active);

        ElapsedSeconds().ShouldBeLessThan(1M);
    }

    [TestMethod]
    public async Task Handle_Should_QueuePatientCreatedIntegrationEvent_ForPublishing()
    {
        // Arrange
        var request = Builder<CreatePatientRequest>.CreateNew()
            .With(p => p.FirstName = "John")
            .With(p => p.LastName = "Doe")
            .With(p => p.Email = "john.doe@example.com")
            .With(p => p.DateOfBirth = new DateTime(1990, 1, 15))
            .With(p => p.Status = PatientStatus.Active.Name)
            .Build();

        // Act - command -> PatientCreatedEvent (domain) -> PatientCreatedEventHandler -> outbox
        var response = await GetMediator().Send(new CreatePatientCommand(request));

        // Assert
        var integrationEvent = PublishedIntegrationEvents.ShouldHaveSingleItem().ShouldBeOfType<PatientCreatedIntegrationEvent>();
        integrationEvent.PatientId.ShouldBe(response.PatientId);
        integrationEvent.Email.ShouldBe("john.doe@example.com");
    }

    [TestMethod]
    public async Task Handle_Should_CreatePatient_WithoutPhoneNumber()
    {
        // Arrange
        var request = Builder<CreatePatientRequest>.CreateNew()
            .With(p => p.FirstName = "Jane")
            .With(p => p.LastName = "Smith")
            .With(p => p.Email = "jane.smith@example.com")
            .With(p => p.DateOfBirth = new DateTime(1985, 6, 20))
            .With(p => p.PhoneNumber = null)
            .With(p => p.Status = PatientStatus.Active.Name)
            .Build();

        var command = new CreatePatientCommand(request);

        // Act
        var response = await GetMediator().Send(command);

        // Assert
        response.ShouldNotBeNull();
        response.Success.ShouldBeTrue();
        response.PatientId.ShouldNotBe(Guid.Empty);

        var reloadedPatient = await Uow.RepositoryFor<Patient>().GetByIdAsync(response.PatientId);
        reloadedPatient.ShouldNotBeNull();
        reloadedPatient!.PhoneNumber.ShouldBeNull();
    }

    [TestMethod]
    public async Task Handle_Should_NormalizeEmail_ToLowerCase()
    {
        // Arrange
        var request = Builder<CreatePatientRequest>.CreateNew()
            .With(p => p.FirstName = "Test")
            .With(p => p.LastName = "User")
            .With(p => p.Email = "TEST.USER@EXAMPLE.COM")
            .With(p => p.DateOfBirth = new DateTime(2000, 1, 1))
            .With(p => p.Status = PatientStatus.Active.Name)
            .Build();

        var command = new CreatePatientCommand(request);

        // Act
        var response = await GetMediator().Send(command);

        // Assert
        response.PatientId.ShouldNotBe(Guid.Empty);

        var reloadedPatient = await Uow.RepositoryFor<Patient>().GetByIdAsync(response.PatientId);
        reloadedPatient!.Email.ShouldBe("test.user@example.com");
    }

    [TestMethod]
    public async Task Handle_Should_BeForbidden_AndPersistNothing_WhenUserHasNoAllowedRole()
    {
        // Arrange - authenticated, but not a Nurse, Doctor or Admin
        SetupUserRoles("Receptionist");

        var request = Builder<CreatePatientRequest>.CreateNew()
            .With(p => p.FirstName = "John")
            .With(p => p.LastName = "Doe")
            .With(p => p.Email = "john.doe@example.com")
            .With(p => p.DateOfBirth = new DateTime(1990, 1, 15))
            .With(p => p.Status = PatientStatus.Active.Name)
            .Build();

        // Act
        var exception = await Should.ThrowAsync<ValidationException>(
            async () => await GetMediator().Send(new CreatePatientCommand(request)));

        // Assert
        exception.Errors.ShouldContain(e => e.ErrorCode == ErrorCode.Forbidden.Value);
        (await Uow.RepositoryFor<Patient>().GetAllAsListAsync()).ShouldBeEmpty();
        PublishedIntegrationEvents.ShouldBeEmpty();
    }

    [TestMethod]
    public async Task Handle_Should_RejectInvalidRequest_AndPersistNothing()
    {
        // Arrange
        var request = Builder<CreatePatientRequest>.CreateNew()
            .With(p => p.FirstName = "")
            .With(p => p.LastName = "Doe")
            .With(p => p.Email = "john.doe@example.com")
            .With(p => p.DateOfBirth = new DateTime(1990, 1, 15))
            .With(p => p.Status = PatientStatus.Active.Name)
            .Build();

        // Act
        var exception = await Should.ThrowAsync<ValidationException>(
            async () => await GetMediator().Send(new CreatePatientCommand(request)));

        // Assert
        exception.Errors.ShouldContain(e => e.ErrorCode == ErrorCode.FirstNameRequired.Value);
        (await Uow.RepositoryFor<Patient>().GetAllAsListAsync()).ShouldBeEmpty();
    }
}
