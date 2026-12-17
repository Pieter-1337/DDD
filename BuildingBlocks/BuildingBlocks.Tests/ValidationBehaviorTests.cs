using BuildingBlocks.Application.Behaviors;
using BuildingBlocks.Application.Cqrs;
using BuildingBlocks.Enumerations;
using FluentValidation;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shouldly;

namespace BuildingBlocks.Tests;

[TestClass]
public class ValidationBehaviorTests
{
    [TestMethod]
    public async Task TwoValidators_Should_EachReportTheirFailuresOnce()
    {
        var behavior = new ValidationBehavior<Sample, bool>([new FirstValidator(), new SecondValidator()]);

        var thrown = await Should.ThrowAsync<ValidationException>(async () =>
            await behavior.Handle(new Sample(""), () => Task.FromResult(true), CancellationToken.None));

        thrown.Errors.Select(e => e.ErrorCode).Order().ShouldBe([FirstValidator.Code, SecondValidator.Code]);
    }

    [TestMethod]
    public async Task ForbiddenFailure_Should_BeTheOnlyOneReported()
    {
        var behavior = new ValidationBehavior<Sample, bool>([new FirstValidator(), new ForbiddingValidator()]);

        var thrown = await Should.ThrowAsync<ValidationException>(async () =>
            await behavior.Handle(new Sample(""), () => Task.FromResult(true), CancellationToken.None));

        thrown.Errors.ShouldHaveSingleItem().ErrorCode.ShouldBe(ErrorCode.Forbidden.Value);
    }

    [TestMethod]
    public async Task ValidRequest_Should_ReachTheHandler()
    {
        var behavior = new ValidationBehavior<Sample, bool>([new FirstValidator(), new SecondValidator()]);

        (await behavior.Handle(new Sample("ok"), () => Task.FromResult(true), CancellationToken.None)).ShouldBeTrue();
    }

    private record Sample(string Name) : Query<bool>;

    private sealed class FirstValidator : AbstractValidator<Sample>
    {
        public const string Code = "ERR_FIRST";
        public FirstValidator() => RuleFor(s => s.Name).NotEmpty().WithErrorCode(Code);
    }

    private sealed class SecondValidator : AbstractValidator<Sample>
    {
        public const string Code = "ERR_SECOND";
        public SecondValidator() => RuleFor(s => s.Name).NotEmpty().WithErrorCode(Code);
    }

    private sealed class ForbiddingValidator : AbstractValidator<Sample>
    {
        public ForbiddingValidator() => RuleFor(s => s).Must(_ => false).WithErrorCode(ErrorCode.Forbidden.Value);
    }
}
