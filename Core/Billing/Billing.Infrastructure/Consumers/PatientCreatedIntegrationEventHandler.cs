using Billing.Application.BillingProfiles.Commands;
using IntegrationEvents.Scheduling;
using BuildingBlocks.Infrastructure.Wolverine;
using Microsoft.Extensions.Logging;
using Wolverine;

namespace Billing.Infrastructure.Consumers;

public class PatientCreatedIntegrationEventHandler
{
    public async Task Handle(
        PatientCreatedIntegrationEvent message,
        IMessageBus bus,
        ILogger<PatientCreatedIntegrationEventHandler> logger,
        CancellationToken cancellationToken)
    {
        logger.LogInformation(
            "Creating billing profile for patient {PatientId} ({FullName})",
            message.PatientId,
            $"{message.FirstName} {message.LastName}");

        var command = new CreateBillingProfileCommand(
            new CreateBillingProfileRequest
            {
                PatientId = message.PatientId,
                Email = message.Email,
                FullName = $"{message.FirstName} {message.LastName}"
            });

        await bus.InvokeCommandAsync(command, cancellationToken);
    }
}
