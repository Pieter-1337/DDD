using Microsoft.AspNetCore.Mvc;
using BuildingBlocks.Infrastructure.Wolverine;
using Wolverine;
using Scheduling.Application.Patients.Commands;
using Scheduling.Application.Patients.Dtos;
using Scheduling.Application.Patients.Queries;
using Microsoft.AspNetCore.Authorization;

namespace Scheduling.WebApi.Controllers
{
    [Route("api/[controller]")]
    [AllowAnonymous]
    //[Authorize]
    [ApiController]
    public class PatientsController : ControllerBase
    {
        private readonly IMessageBus _bus;
        public PatientsController(IMessageBus bus)
        {
            _bus = bus;
        }

        [HttpGet("{patientId}")]
        [ProducesResponseType<PatientDto>(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        public async Task<IActionResult> GetPatientAsync(Guid patientId)
        {
            var response = await _bus.InvokeQueryAsync(new GetPatientQuery { Id = patientId });

            return Ok(response);
        }

        [HttpGet("")]
        [ProducesResponseType<IEnumerable<PatientDto>>(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        public async Task<IActionResult> GetAllPatientsAsync(string? status)
        {
            var response = await _bus.InvokeQueryAsync(new GetAllPatientsQuery { Status = status });

            return Ok(response);
        }

        [HttpPost("")]
        [ProducesResponseType<CreatePatientCommandResponse>(StatusCodes.Status201Created)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        public async Task<IActionResult> CreatePatientAsync(CreatePatientRequest request)
        {
            var response = await _bus.InvokeCommandAsync(new CreatePatientCommand(request));
            return CreatedAtAction(nameof(GetPatientAsync), new { patientId = response.PatientId }, response);
        }

        [HttpPost("{patientId}/suspend")]
        [ProducesResponseType<bool>(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        public async Task<IActionResult> SuspendPatientAsync(Guid patientId)
        {
            var response = await _bus.InvokeCommandAsync(new SuspendPatientCommand { Id = patientId });
            return Ok(response);
        }

        [HttpPost("{patientId}/activate")]
        [ProducesResponseType<bool>(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        public async Task<IActionResult> ActivatePatientAsync(Guid patientId)
        {
            var response = await _bus.InvokeCommandAsync(new ActivatePatientCommand { Id = patientId });
            return Ok(response);
        }

        [HttpDelete("{patientId}")]
        [ProducesResponseType<bool>(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        public async Task<IActionResult> DeletePatientAsync(Guid patientId)
        {
            var response = await _bus.InvokeCommandAsync(new DeletePatientCommand { Id = patientId });
            return Ok(response);
        }
    }
}
