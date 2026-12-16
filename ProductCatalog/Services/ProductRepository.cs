using Npgsql;

using NpgsqlTypes;

using ProductCatalog.Models;

using System.Text.Json.Nodes;

namespace ProductCatalog.Services;

public sealed class ProductRepository
{
    private const string SelectColumns =
        "SELECT id, name, category, price, attributes, created_at FROM products";

    private readonly NpgsqlDataSource _dataSource;

    public ProductRepository(NpgsqlDataSource dataSource) => _dataSource = dataSource;

    public async Task<IReadOnlyList<Product>> GetByCategoryAsync(string? category, CancellationToken ct = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = category is null
            ? $"{SelectColumns} ORDER BY id"
            : $"{SelectColumns} WHERE category = @category ORDER BY id";
        if (category is not null)
            command.Parameters.AddWithValue("category", category);
        return await ReadProductsAsync(command, ct);
    }

    public async Task<IReadOnlyList<Product>> FindByAttributeAsync(string key, string value, CancellationToken ct = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = $"{SelectColumns} WHERE attributes ->> @key = @value ORDER BY id";
        command.Parameters.AddWithValue("key", key);
        command.Parameters.AddWithValue("value", value);
        return await ReadProductsAsync(command, ct);
    }

    public async Task<IReadOnlyList<Product>> FindByFilterAsync(JsonObject filter, CancellationToken ct = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = $"{SelectColumns} WHERE attributes @> @filter::jsonb ORDER BY id";
        command.Parameters.AddWithValue("filter", NpgsqlDbType.Jsonb, filter.ToJsonString());
        return await ReadProductsAsync(command, ct);
    }

    public async Task<long> InsertAsync(string name, string category, decimal price, JsonObject attributes, CancellationToken ct = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO products (name, category, price, attributes)
            VALUES (@name, @category, @price, @attributes)
            RETURNING id
            """;
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("category", category);
        command.Parameters.AddWithValue("price", price);
        command.Parameters.AddWithValue("attributes", NpgsqlDbType.Jsonb, attributes.ToJsonString());
        var id = await command.ExecuteScalarAsync(ct);
        return Convert.ToInt64(id);
    }

    public async Task UpdateAttributesAsync(long id, JsonObject attributes, CancellationToken ct = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE products SET attributes = @attributes WHERE id = @id";
        command.Parameters.AddWithValue("attributes", NpgsqlDbType.Jsonb, attributes.ToJsonString());
        command.Parameters.AddWithValue("id", id);
        await command.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM products WHERE id = @id";
        command.Parameters.AddWithValue("id", id);
        await command.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<string>> GetCategoriesAsync(CancellationToken ct = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT DISTINCT category FROM products ORDER BY category";
        var result = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            result.Add(reader.GetString(0));
        return result;
    }

    private static async Task<IReadOnlyList<Product>> ReadProductsAsync(NpgsqlCommand command, CancellationToken ct)
    {
        var result = new List<Product>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result.Add(new Product
            {
                Id = reader.GetInt64(0),
                Name = reader.GetString(1),
                Category = reader.GetString(2),
                Price = reader.GetDecimal(3),
                Attributes = JsonNode.Parse(reader.GetString(4)) as JsonObject ?? new JsonObject(),
                CreatedAt = reader.GetFieldValue<DateTimeOffset>(5)
            });
        }
        return result;
    }
}
