using System.Text.Json;
using Raun.Coverage.Runtime;
using Raun.Mtp;
using Xunit;

namespace Raun.Coverage.Test;

public sealed class ServiceCheckpointTests
{
    [Fact]
    public async Task CrashedServiceRetainsItsCheckpointAndCannotAcknowledgeWithAnOldFinal()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var hit = new StatementHits(Guid.NewGuid(), 3, "trace", "span", [1]);
            var checkpoint = new StatementSnapshot([], [hit], [], [], []);
            var batch = new ServiceBatch("instance", null, checkpoint);
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "instance.json"), JsonSerializer.Serialize(batch), TestContext.Current.CancellationToken);
            var stale = batch with { Acknowledgement = "old-session", Snapshot = checkpoint with { Hits = [] } };
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "instance.final"), JsonSerializer.Serialize(stale), TestContext.Current.CancellationToken);
            var result = Assert.Single(await ServiceCheckpointReader.FlushAsync("api", directory.FullName, TimeSpan.FromSeconds(1)));
            Assert.Equal("api", result.Resource);
            Assert.NotNull(result.Diagnostic);
            Assert.Equal(hit.Module, Assert.Single(result.Snapshot!.Hits).Module);
        }
        finally { directory.Delete(recursive: true); }
    }
}
