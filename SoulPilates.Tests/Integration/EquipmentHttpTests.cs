using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.Core.Interfaces;
using SoulPilates.Tests.Fixtures;

namespace SoulPilates.Tests.Integration;

public sealed class EquipmentHttpFixture : ApiHttpFixture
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

public sealed class EquipmentHttpTests(EquipmentHttpFixture fixture) : IClassFixture<EquipmentHttpFixture>
{
    private const string Route = "/api/equipment";

    [Fact]
    public async Task Public_list_reads_legacy_documents_in_order_and_admin_routes_require_admin()
    {
        var collection = fixture.Db.GetCollection<BsonDocument>("Equipment");
        BsonDocument Legacy(string name, int order, int day, bool active = true) => new()
        {
            { "_id", ObjectId.GenerateNewId() }, { "Name", name }, { "SortOrder", order },
            { "CreatedAt", new DateTime(2025, 1, day, 0, 0, 0, DateTimeKind.Utc) }, { "IsActive", active }
        };
        await collection.InsertManyAsync([Legacy("Later", 1, 2), Legacy("First", 0, 3),
            Legacy("Earlier", 1, 1), Legacy("Hidden", 0, 1, false)]);
        using var guest = fixture.Client();
        using var customer = fixture.Client("Customer");
        using var admin = fixture.Client("Admin");
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.GetAsync(Route)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync(Route)).StatusCode);
        var list = await guest.GetFromJsonAsync<JsonElement[]>(Route + "/public");
        Assert.Equal(new[] { "First", "Earlier", "Later" }, list!.Select(x => x.GetProperty("name").GetString()));
        Assert.Equal(4, (await admin.GetFromJsonAsync<JsonElement[]>(Route))!.Length);
        using var indexes = await collection.Indexes.ListAsync();
        Assert.Contains(await indexes.ToListAsync(), x => x["name"] == "ix_active_sort_created");
    }

    [Fact]
    public async Task Admin_crud_and_image_lifecycle_preserve_the_wire_contract()
    {
        using var admin = fixture.Client("Admin");
        var invalid = await admin.PostAsJsonAsync(Route, new { name = " " });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var created = await admin.PostAsJsonAsync(Route, new { name = "Chair", imageUrl = "https://storage.test/old.webp" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var doc = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = doc.GetProperty("id").GetString();
        Assert.True(ObjectId.TryParse(id, out _));
        Assert.True(doc.GetProperty("isActive").GetBoolean());
        Assert.Equal(0, doc.GetProperty("sortOrder").GetInt32());
        Assert.Equal(JsonValueKind.Null, doc.GetProperty("updatedAt").ValueKind);
        var path = $"{Route}/{id}";
        Assert.Equal(path, created.Headers.Location!.OriginalString);
        var media = $"/api/media/equipment-image/{id}";
        fixture.Keys.Add("old.webp");
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="));
        file.Headers.ContentType = new("image/png");
        form.Add(file, "file", "chair.png");
        var upload = await admin.PostAsync(media, form);
        upload.EnsureSuccessStatusCode();
        var key = $"equipment-images/{id}.webp";
        Assert.Equal(key, Assert.Single(fixture.Keys));
        var edit = await admin.PutAsJsonAsync(path, new { name = "Reformer", description = "Test", isActive = false });
        edit.EnsureSuccessStatusCode();
        var updated = await admin.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal("Reformer", updated.GetProperty("name").GetString());
        Assert.Equal("Test", updated.GetProperty("description").GetString());
        Assert.Equal("https://storage.test/" + key, updated.GetProperty("imageUrl").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync(media)).StatusCode);
        Assert.Empty(fixture.Keys);
        Assert.Equal(JsonValueKind.Null, (await admin.GetFromJsonAsync<JsonElement>(path)).GetProperty("imageUrl").ValueKind);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsJsonAsync(path, new { name = "Missing" })).StatusCode);
    }
}
