namespace BuildingBlocks.Application.Cqrs
{
    /// <summary>
    /// Non-generic view of a command, so the pipeline can decide about the transaction
    /// without knowing the response type.
    /// </summary>
    public interface ICommand
    {
        bool SkipTransaction { get; }
    }
}
