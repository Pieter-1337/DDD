using System.Text.Json;
using BuildingBlocks.Application.Messaging;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shouldly;

namespace BuildingBlocks.Tests;

/// <summary>
/// MassTransit and Wolverine both serialize integration events with System.Text.Json. EventId and
/// OccurredOn must survive the trip, or a consumer cannot de-duplicate a redelivered event by its id.
/// </summary>
[TestClass]
public class IntegrationEventSerializationTests
{
    public static IEnumerable<object[]> SerializerOptions =>
    [
        [new JsonSerializerOptions()],
        [new JsonSerializerOptions(JsonSerializerDefaults.Web)]
    ];

    [TestMethod]
    [DynamicData(nameof(SerializerOptions))]
    public void EventId_And_OccurredOn_Should_SurviveSerialization(JsonSerializerOptions options)
    {
        var sent = new SampleEvent(Guid.NewGuid(), "Liv Bracke");

        var received = JsonSerializer.Deserialize<SampleEvent>(JsonSerializer.Serialize(sent, options), options)!;

        received.EventId.ShouldBe(sent.EventId);
        received.OccurredOn.ShouldBe(sent.OccurredOn);
        received.ShouldBe(sent);
    }

    [TestMethod]
    public void NewEvents_Should_GetTheirOwnEventId()
    {
        new SampleEvent(Guid.NewGuid(), "a").EventId.ShouldNotBe(new SampleEvent(Guid.NewGuid(), "b").EventId);
    }

    public record SampleEvent(Guid PatientId, string FullName) : IntegrationEventBase;
}
