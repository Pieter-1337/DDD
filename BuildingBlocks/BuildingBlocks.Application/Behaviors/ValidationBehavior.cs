using BuildingBlocks.Enumerations;
using FluentValidation;
using FluentValidation.Results;
using BuildingBlocks.Application.Mediation;

namespace BuildingBlocks.Application.Behaviors
{
    public class ValidationBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse> where TRequest : notnull
    {
        protected readonly IEnumerable<IValidator<TRequest>> Validators;

        public ValidationBehavior(IEnumerable<IValidator<TRequest>> validators)
        {
            Validators = validators;
        }

        public virtual async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
        {
            if (Validators.Any())
            {
                await ValidateAsync(request, cancellationToken);
            }

            return await next();
        }

        protected virtual async Task ValidateAsync(TRequest request, CancellationToken cancellationToken)
        {
            var failures = new List<ValidationFailure>();

            foreach (var validator in Validators)
            {
                // A fresh context per validator: a shared one accumulates failures and reports earlier ones again.
                var result = await validator.ValidateAsync(new ValidationContext<TRequest>(request), cancellationToken);
                failures.AddRange(result.Errors.Where(f => f is not null));
            }

            if (failures.Count > 0)
            {
                // A caller who is not allowed to run the request learns only that: the other
                // failures would tell them, for example, whether an entity exists.
                var forbidden = failures.Where(f => f.ErrorCode == ErrorCode.Forbidden.Value).ToList();
                OnValidationFailure(request, forbidden.Count > 0 ? forbidden : failures);
            }
        }

        protected virtual void OnValidationFailure(TRequest request, List<ValidationFailure> failures)
            => throw new ValidationException(failures);
    }
}
