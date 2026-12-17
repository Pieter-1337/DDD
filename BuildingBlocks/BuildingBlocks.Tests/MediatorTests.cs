using BuildingBlocks.Application;
using BuildingBlocks.Application.Cqrs;
using BuildingBlocks.Application.Mediation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shouldly;

namespace BuildingBlocks.Tests;

[TestClass]
public class MediatorTests
{
    [TestMethod]
    public async Task Send_Should_ReturnTheHandlersResponse()
    {
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();

        var result = await scope.ServiceProvider.GetRequiredService<IMediator>().Send(new Echo("hello"));

        result.ShouldBe("hello");
    }

    [TestMethod]
    public async Task Send_Should_RunBehaviors_InRegistrationOrder_OutermostFirst()
    {
        var log = new List<string>();
        using var provider = BuildProvider(services =>
        {
            services.AddSingleton(log);
            services.AddTransient(typeof(IPipelineBehavior<,>), typeof(FirstBehavior<,>));
            services.AddTransient(typeof(IPipelineBehavior<,>), typeof(SecondBehavior<,>));
        });
        using var scope = provider.CreateScope();

        await scope.ServiceProvider.GetRequiredService<IMediator>().Send(new Echo("x"));

        log.ShouldBe(["first:before", "second:before", "second:after", "first:after"]);
    }

    [TestMethod]
    public async Task Send_Should_ResolveNestedHandlers_FromTheCallersScope()
    {
        using var provider = BuildProvider(services => services.AddScoped<ScopeMarker>());
        using var scope = provider.CreateScope();

        var (outer, nested) = await scope.ServiceProvider.GetRequiredService<IMediator>().Send(new CompareScopes());

        nested.ShouldBeSameAs(outer);
        outer.ShouldBeSameAs(scope.ServiceProvider.GetRequiredService<ScopeMarker>());
    }

    [TestMethod]
    public async Task Send_Should_Throw_WhenNoHandlerIsRegistered()
    {
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();

        var exception = await Should.ThrowAsync<InvalidOperationException>(async () =>
            await scope.ServiceProvider.GetRequiredService<IMediator>().Send(new Unhandled()));

        exception.Message.ShouldContain(nameof(Unhandled));
    }

    [TestMethod]
    public async Task Send_Should_PropagateTheHandlersException_ThroughTheBehaviors()
    {
        var log = new List<string>();
        using var provider = BuildProvider(services =>
        {
            services.AddSingleton(log);
            services.AddTransient(typeof(IPipelineBehavior<,>), typeof(FirstBehavior<,>));
        });
        using var scope = provider.CreateScope();

        await Should.ThrowAsync<InvalidOperationException>(async () =>
            await scope.ServiceProvider.GetRequiredService<IMediator>().Send(new Echo(Echo.Fail)));

        log.ShouldBe(["first:before"]);
    }

    [TestMethod]
    public void AddDefaultPipelineBehaviors_CalledTwice_Should_RegisterEachBehaviorOnce()
    {
        var services = new ServiceCollection();

        services.AddDefaultPipelineBehaviors();
        services.AddDefaultPipelineBehaviors();

        var behaviors = services.Where(d => d.ServiceType == typeof(IPipelineBehavior<,>)).ToList();
        behaviors.Count.ShouldBe(5);
        behaviors.Select(d => d.ImplementationType).Distinct().Count().ShouldBe(5);
    }

    private static ServiceProvider BuildProvider(Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBoundedContext(typeof(MediatorTests).Assembly);
        configure?.Invoke(services);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    public record Echo(string Text) : Query<string>
    {
        public const string Fail = "fail";
    }

    public record CompareScopes : Query<(ScopeMarker Outer, ScopeMarker Nested)>;

    public record GetMarker : Query<ScopeMarker>;

    public record Unhandled : Query<int>;

    public sealed class ScopeMarker;

    internal sealed class EchoHandler : IRequestHandler<Echo, string>
    {
        public Task<string> Handle(Echo request, CancellationToken cancellationToken) =>
            request.Text == Echo.Fail ? throw new InvalidOperationException("handler failed") : Task.FromResult(request.Text);
    }

    internal sealed class CompareScopesHandler(ScopeMarker marker, IMediator mediator)
        : IRequestHandler<CompareScopes, (ScopeMarker Outer, ScopeMarker Nested)>
    {
        public async Task<(ScopeMarker Outer, ScopeMarker Nested)> Handle(CompareScopes request, CancellationToken cancellationToken) =>
            (marker, await mediator.Send(new GetMarker(), cancellationToken));
    }

    internal sealed class GetMarkerHandler(ScopeMarker marker) : IRequestHandler<GetMarker, ScopeMarker>
    {
        public Task<ScopeMarker> Handle(GetMarker request, CancellationToken cancellationToken) => Task.FromResult(marker);
    }

    private sealed class FirstBehavior<TRequest, TResponse>(List<string> log) : IPipelineBehavior<TRequest, TResponse>
        where TRequest : notnull
    {
        public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
        {
            log.Add("first:before");
            var response = await next();
            log.Add("first:after");
            return response;
        }
    }

    private sealed class SecondBehavior<TRequest, TResponse>(List<string> log) : IPipelineBehavior<TRequest, TResponse>
        where TRequest : notnull
    {
        public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
        {
            log.Add("second:before");
            var response = await next();
            log.Add("second:after");
            return response;
        }
    }
}
