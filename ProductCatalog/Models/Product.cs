using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace ProductCatalog.Models;

public sealed class Product
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public decimal Price { get; set; }
    public JsonObject Attributes { get; set; } = new();
    public DateTimeOffset CreatedAt { get; set; }

    [JsonIgnore]
    public string AttributesJson => Attributes.ToJsonString();
}
