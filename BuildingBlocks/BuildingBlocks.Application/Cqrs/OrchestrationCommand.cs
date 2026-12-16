using System.Text.Json.Serialization;

namespace BuildingBlocks.Application.Cqrs
{
    /// <summary>
    /// Base record for orchestration commands. These coordinate multiple child commands
    /// but do NOT get wrapped in a transaction themselves.
    ///
    /// Each child command dispatched via IMessageBus (InvokeCommandAsync) runs in its own scope
    /// with its own unit of work and its own transaction.
    ///
    /// Use this for:
    /// - Long-running workflows
    /// - Saga/Process Manager patterns
    /// - Operations involving external services
    /// - When you need independent transaction boundaries per step
    ///
    /// IMPORTANT: Orchestration handlers should ONLY dispatch other commands,
    /// never perform direct database operations. A transactional command must not dispatch
    /// another transactional command; compose them from an orchestration instead.
    /// </summary>
    /// <typeparam name="TResponse">The response type.</typeparam>
    public abstract record OrchestrationCommand<TResponse> : Command<TResponse>
    {
        /// <summary>
        /// Always true for orchestration commands - they never get wrapped in a transaction.
        /// </summary>
        [JsonIgnore]
        public override bool SkipTransaction
        {
            get => true;
            protected init { }
        }
    }
}
