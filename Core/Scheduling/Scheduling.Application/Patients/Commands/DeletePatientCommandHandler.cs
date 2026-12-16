using BuildingBlocks.Application.Interfaces;
using Scheduling.Domain.Patients;

namespace Scheduling.Application.Patients.Commands;

public class DeletePatientCommandHandler
{
    private readonly IUnitOfWork _uow;

    public DeletePatientCommandHandler(IUnitOfWork unitOfWork)
    {
        _uow = unitOfWork;
    }

    public async Task<DeletePatientCommandResponse> Handle(DeletePatientCommand cmd, CancellationToken cancellationToken)
    {
        var patient = await _uow.RepositoryFor<Patient>().GetByIdAsync(cmd.Id, cancellationToken);

        patient!.Delete();

        await _uow.SaveChangesAsync(cancellationToken);

        return new DeletePatientCommandResponse
        {
            Success = true,
            Message = "Patient successfully deleted"
        };
    }
}
