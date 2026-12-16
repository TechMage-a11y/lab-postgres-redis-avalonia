using ProductCatalog.Models;

using System.Text.Json.Nodes;

namespace ProductCatalog.Services;

public sealed class ProductService
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(2);

    private readonly ProductRepository _repository;
    private readonly RedisCacheService _cache;

    public ProductService(ProductRepository repository, RedisCacheService cache)
    {
        _repository = repository;
        _cache = cache;
    }

    public async Task<(IReadOnlyList<Product> Items, bool FromCache)> GetProductsAsync(string? category, CancellationToken ct = default)
    {
        var version = await _cache.GetVersionAsync();
        var key = $"lab:products:v{version}:category:{category ?? "all"}";

        var cached = await _cache.GetAsync<List<Product>>(key);
        if (cached is not null)
            return (cached, true);

        var items = await _repository.GetByCategoryAsync(category, ct);
        await _cache.SetAsync(key, items.ToList(), CacheTtl);
        return (items, false);
    }

    public Task<IReadOnlyList<string>> GetCategoriesAsync(CancellationToken ct = default)
        => _repository.GetCategoriesAsync(ct);

    public Task<IReadOnlyList<Product>> FindByAttributeAsync(string key, string value, CancellationToken ct = default)
        => _repository.FindByAttributeAsync(key, value, ct);

    public async Task AddAsync(string name, string category, decimal price, JsonObject attributes, CancellationToken ct = default)
    {
        await _repository.InsertAsync(name, category, price, attributes, ct);
        await _cache.BumpVersionAsync();
    }

    public async Task UpdateAttributesAsync(long id, JsonObject attributes, CancellationToken ct = default)
    {
        await _repository.UpdateAttributesAsync(id, attributes, ct);
        await _cache.BumpVersionAsync();
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        await _repository.DeleteAsync(id, ct);
        await _cache.BumpVersionAsync();
    }
}
