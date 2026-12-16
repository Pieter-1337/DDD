namespace BuildingBlocks.Application.Cqrs
{
    /// <summary>
    /// Non-generic marker for queries, so the pipeline can recognise them without knowing the response type.
    /// </summary>
    public interface IQuery;
}
