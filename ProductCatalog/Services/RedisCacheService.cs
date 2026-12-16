using StackExchange.Redis;

using System.Text.Json;

namespace ProductCatalog.Services;

public sealed class RedisCacheService : IDisposable
{
    private const string VersionKey = "lab:products:version";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly ConnectionMultiplexer _connection;
    private readonly IDatabase _database;

    public RedisCacheService(string connectionString)
    {
        _connection = ConnectionMultiplexer.Connect(connectionString);
        _database = _connection.GetDatabase();
    }

    public async Task<T?> GetAsync<T>(string key)
    {
        var value = await _database.StringGetAsync(key);
        if (value.IsNullOrEmpty)
            return default;
        return JsonSerializer.Deserialize<T>(value.ToString(), JsonOptions);
    }

    public Task SetAsync<T>(string key, T value, TimeSpan? expiry = null)
    {
        var json = JsonSerializer.Serialize(value, JsonOptions);
        return expiry is { } ttl
            ? _database.StringSetAsync(key, json, ttl)
            : _database.StringSetAsync(key, json);
    }


    public async Task<long> GetVersionAsync()
    {
        var value = await _database.StringGetAsync(VersionKey);
        return value.IsNullOrEmpty ? 0 : (long)value;
    }

    public Task<long> BumpVersionAsync() => _database.StringIncrementAsync(VersionKey);

    public void Dispose() => _connection.Dispose();
}
