namespace BuildingBlocks.Application.Interfaces;

/// <summary>
/// Messaging-framework hook that runs AFTER the database transaction has committed.
/// The unit of work owns the commit itself; the strategy only delivers what the commit made durable.
/// </summary>
public interface ICommitStrategy
{
    /// <summary>
    /// Hands the outbox messages persisted by the committed save to the transport (e.g. Wolverine
    /// flushes its durable envelopes to the sending agents). The data is already committed when this runs,
    /// so it is deliberately not cancellable, and callers treat a failure as non-fatal: the persisted envelopes stay durable in the outbox.
    /// If the flush keeps failing, Wolverine likely only delivers them after the node restarts or is declared dead.
    /// </summary>
    Task FlushAsync();
}
