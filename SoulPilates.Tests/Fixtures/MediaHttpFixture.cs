using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace SoulPilates.Tests.Fixtures;

public sealed class MediaHttpFixture : ApiHttpFixture
{
    public HashSet<string> Keys { get; } = [];

    protected override void ConfigureTestServices(IServiceCollection services)
    {
        services.RemoveAll<IMediaStorage>();
        services.AddSingleton<IMediaStorage>(new TestStorage(Keys));
    }

    private sealed class TestStorage(HashSet<string> keys) : IMediaStorage
    {
        private const string Prefix = "https://storage.test/";
        public Task<string> UploadImageAsync(Stream input, string key, int? maxDimensionPx, CancellationToken ct)
        {
            keys.Add(key);
            return Task.FromResult(key);
        }

        public Task DeleteAsync(string key, CancellationToken ct)
        {
            keys.Remove(key);
            return Task.CompletedTask;
        }

        public string PublicUrlFor(string key) => Prefix + key;
        public string? KeyFromUrl(string? url) => url?.StartsWith(Prefix) == true ? url[Prefix.Length..] : null;
    }
}
