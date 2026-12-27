using ShokoRelay.Config;
using ShokoRelay.Helpers;
using Xunit;

namespace ShokoRelay.Tests;

[CollectionDefinition("RelayStaticState", DisableParallelization = true)]
public sealed class RelayStaticStateCollection;

internal sealed class RelayTestSettings : IDisposable
{
    private readonly string _cacheDirectory = Path.Combine(Path.GetTempPath(), "shoko-relay-cache-" + Guid.NewGuid().ToString("N"));

    public RelayTestSettings(Action<RelayConfig>? configure = null)
    {
        var settings = new RelayConfig();
        configure?.Invoke(settings);
        Directory.CreateDirectory(_cacheDirectory);
        global::ShokoRelay.ShokoRelay.SetTestCacheDirectory(_cacheDirectory);
        global::ShokoRelay.ShokoRelay.SetTestSettings(settings);
        GroupMappingHelper.Reload();
    }

    public void Dispose()
    {
        GroupMappingHelper.Reload();
        global::ShokoRelay.ShokoRelay.SetTestSettings(null);
        global::ShokoRelay.ShokoRelay.SetTestCacheDirectory(null);
        try
        {
            if (Directory.Exists(_cacheDirectory))
                Directory.Delete(_cacheDirectory, recursive: true);
        }
        catch
        {
            // Leave a leftover test cache directory rather than failing teardown.
        }
    }
}
