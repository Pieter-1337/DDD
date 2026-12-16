using BuildingBlocks.Application.Cqrs;
using BuildingBlocks.Application.Dtos;
using BuildingBlocks.Enumerations;
using FluentValidation;
using FluentValidation.Validators;

namespace Billing.Application.BillingProfiles.Commands
{
    public record CreateBillingProfileCommand(CreateBillingProfileRequest billingProfile) : Command<CreateBillingProfileCommandResponse>;

    public class CreateBillingProfileRequest
    {
        public Guid PatientId { get; set; }
        public string Email { get; set; }
        public string FullName { get; set; }
    }

    public class CreateBillingProfileCommandResponse : SuccessOrFailureDto
    {
        public Guid BillingProfileId { get; set; }
    }


    #region Validators
    internal class CreateBillingProfileCommandValidator : AbstractValidator<CreateBillingProfileCommand>
    {
        public CreateBillingProfileCommandValidator(IValidator<CreateBillingProfileRequest> createBillingProfileRequestValidator)
        {
            RuleFor(c => c.billingProfile).Cascade(CascadeMode.Stop)
                .NotNull()
                .SetValidator(createBillingProfileRequestValidator);
        }
    }

    internal class CreateBillingProfileRequestValidator : AbstractValidator<CreateBillingProfileRequest>
    {
        // No "already exists" rule on purpose: PatientCreatedIntegrationEvent is delivered at least once,
        // so a duplicate is a successful no-op in the handler, not a validation failure.
        public CreateBillingProfileRequestValidator()
        {
            RuleFor(x => x.PatientId)
                .NotEmpty()
                .WithErrorCode(ErrorCode.Required.Value)
                .WithMessage(ErrorCode.Required.Message);

            RuleFor(x => x.Email)
                .NotEmpty()
                .WithErrorCode(ErrorCode.EmailRequired.Value)
                .WithMessage(ErrorCode.EmailRequired.Message)
                .EmailAddress(EmailValidationMode.AspNetCoreCompatible)
                .WithErrorCode(ErrorCode.InvalidEmail.Value)
                .WithMessage(ErrorCode.InvalidEmail.Message);

            RuleFor(x => x.FullName)
                .NotEmpty()
                .WithErrorCode(ErrorCode.Required.Value)
                .WithMessage(ErrorCode.Required.Message);
        }
    }
    #endregion Validators
}
