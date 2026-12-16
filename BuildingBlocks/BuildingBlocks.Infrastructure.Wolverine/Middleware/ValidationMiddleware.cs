using BuildingBlocks.Enumerations;
using FluentValidation;
using FluentValidation.Results;
using JasperFx;
using JasperFx.CodeGeneration;
using JasperFx.CodeGeneration.Frames;
using Wolverine.Configuration;
using Wolverine.Runtime.Handlers;

namespace BuildingBlocks.Infrastructure.Wolverine.Middleware;

/// <summary>
/// Runs every FluentValidation validator registered for the message before its handler and
/// throws <see cref="ValidationException"/> with all failures. UserValidator role rules are
/// ordinary validator rules, so authorization (ERR_FORBIDDEN) is enforced here too; when that rule
/// fails, it is the only failure reported.
/// </summary>
public static class ValidationMiddleware
{
    public static async Task ValidateAsync<T>(T message, IEnumerable<IValidator<T>> validators, CancellationToken cancellationToken)
    {
        var context = new ValidationContext<T>(message);
        var failures = new List<ValidationFailure>();

        foreach (var validator in validators)
        {
            var result = await validator.ValidateAsync(context, cancellationToken);
            failures.AddRange(result.Errors.Where(f => f is not null));
        }

        if (failures.Count == 0)
        {
            return;
        }

        // A caller who is not allowed to run the message learns only that: reporting the other
        // failures as well would tell them, for example, whether an entity exists.
        var forbidden = failures.Where(f => f.ErrorCode == ErrorCode.Forbidden.Value).ToList();

        throw new ValidationException(forbidden.Count > 0 ? forbidden : failures);
    }
}

/// <summary>
/// Adds a typed <see cref="ValidationMiddleware.ValidateAsync{T}"/> call to every handler chain.
/// </summary>
internal sealed class ValidationPolicy : IHandlerPolicy
{
    public void Apply(IReadOnlyList<HandlerChain> chains, GenerationRules rules, IServiceContainer container)
    {
        var validate = typeof(ValidationMiddleware).GetMethod(nameof(ValidationMiddleware.ValidateAsync))!;

        foreach (var chain in chains)
        {
            chain.Middleware.Add(new MethodCall(typeof(ValidationMiddleware), validate.MakeGenericMethod(chain.MessageType)));
        }
    }
}
