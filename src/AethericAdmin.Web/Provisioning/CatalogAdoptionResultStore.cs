using System.Collections.Concurrent;
using AethericForge.Runtime.Abstractions.Interfaces.Post;
using AethericForge.Runtime.Abstractions.Interfaces.Post.Consumers;
using AethericForge.Runtime.Abstractions.Interfaces.Post.Primitives;

namespace AethericAdmin.Web.Provisioning;

public sealed class CatalogAdoptionResultStore
{
    private readonly ConcurrentDictionary<Guid, CatalogAdoptionCompleted> _results = new();

    public void Record(CatalogAdoptionCompleted result) => _results[result.RequestId] = result;

    public CatalogAdoptionCompleted? TryGet(Guid requestId) =>
        _results.TryGetValue(requestId, out var result) ? result : null;
}

public sealed class CatalogAdoptionResultConsumer(CatalogAdoptionResultStore store)
    : MessageConsumerBase<CatalogAdoptionCompleted>
{
    public override IPostContract Contract => CatalogAdoptionPost.ResultReference().Contract;

    public override Task ConsumeAsync(
        CatalogAdoptionCompleted message,
        IPostContext context,
        CancellationToken ct = default)
    {
        store.Record(message);
        return Task.CompletedTask;
    }
}
