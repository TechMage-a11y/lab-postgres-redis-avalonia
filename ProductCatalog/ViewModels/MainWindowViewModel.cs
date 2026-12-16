using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using ProductCatalog.Models;
using ProductCatalog.Services;

using System.Collections.ObjectModel;
using System.Text.Json.Nodes;

namespace ProductCatalog.ViewModels;

public partial class MainWindowViewModel : ObservableObject
{
    public const string AllCategories = "Все категории";

    private readonly ProductService _service;
    private bool _suppressCategoryReload;

    public ObservableCollection<Product> Products { get; } = new();
    public ObservableCollection<string> Categories { get; } = new() { AllCategories };

    [ObservableProperty] private string? _selectedCategory = AllCategories;
    [ObservableProperty] private Product? _selectedProduct;
    [ObservableProperty] private string _status = "Загрузка...";

    [ObservableProperty] private string _newName = string.Empty;
    [ObservableProperty] private string _newCategory = string.Empty;
    [ObservableProperty] private decimal _newPrice;
    [ObservableProperty] private string _newAttributesJson = "{}";

    [ObservableProperty] private string _searchKey = string.Empty;
    [ObservableProperty] private string _searchValue = string.Empty;

    public MainWindowViewModel(ProductService service) => _service = service;

    public async Task InitializeAsync()
    {
        await ReloadCategoriesAsync();
        await LoadProductsAsync();
    }

    partial void OnSelectedCategoryChanged(string? value)
    {
        if (!_suppressCategoryReload)
            _ = LoadProductsAsync();
    }

    [RelayCommand]
    private async Task LoadProductsAsync()
    {
        await GuardAsync(async () =>
        {
            var category = SelectedCategory == AllCategories ? null : SelectedCategory;
            var (items, fromCache) = await _service.GetProductsAsync(category);
            ReplaceProducts(items);
            Status = fromCache
                ? $"Загружено из кэша Redis: {items.Count} товар(ов)"
                : $"Загружено из PostgreSQL: {items.Count} товар(ов)";
        });
    }

    [RelayCommand]
    private async Task SearchByAttributeAsync()
    {
        if (string.IsNullOrWhiteSpace(SearchKey))
        {
            Status = "Укажите ключ атрибута для поиска";
            return;
        }

        await GuardAsync(async () =>
        {
            var items = await _service.FindByAttributeAsync(SearchKey.Trim(), SearchValue.Trim());
            ReplaceProducts(items);
            Status = $"Найдено по атрибуту «{SearchKey}» = «{SearchValue}»: {items.Count}";
        });
    }

    [RelayCommand]
    private async Task AddProductAsync()
    {
        if (string.IsNullOrWhiteSpace(NewName) || string.IsNullOrWhiteSpace(NewCategory))
        {
            Status = "Укажите название и категорию товара";
            return;
        }

        JsonObject attributes;
        try
        {
            var raw = string.IsNullOrWhiteSpace(NewAttributesJson) ? "{}" : NewAttributesJson;
            attributes = JsonNode.Parse(raw) as JsonObject
                         ?? throw new FormatException("ожидался JSON-объект");
        }
        catch (Exception ex)
        {
            Status = $"Некорректные атрибуты JSON: {ex.Message}";
            return;
        }

        await GuardAsync(async () =>
        {
            await _service.AddAsync(NewName.Trim(), NewCategory.Trim(), NewPrice, attributes);
            NewName = string.Empty;
            NewCategory = string.Empty;
            NewPrice = 0;
            NewAttributesJson = "{}";
            await ReloadCategoriesAsync();
            await LoadProductsAsync();
            Status = "Товар добавлен. " + Status;
        });
    }

    [RelayCommand]
    private async Task DeleteSelectedProductAsync()
    {
        if (SelectedProduct is null)
        {
            Status = "Выберите товар в списке";
            return;
        }

        await GuardAsync(async () =>
        {
            await _service.DeleteAsync(SelectedProduct.Id);
            SelectedProduct = null;
            await ReloadCategoriesAsync();
            await LoadProductsAsync();
            Status = "Товар удалён. " + Status;
        });
    }

    private async Task ReloadCategoriesAsync()
    {
        var categories = await _service.GetCategoriesAsync();
        _suppressCategoryReload = true;
        try
        {
            var current = SelectedCategory;
            Categories.Clear();
            Categories.Add(AllCategories);
            foreach (var category in categories)
                Categories.Add(category);
            SelectedCategory = Categories.Contains(current ?? string.Empty) ? current : AllCategories;
        }
        finally
        {
            _suppressCategoryReload = false;
        }
    }

    private void ReplaceProducts(IEnumerable<Product> items)
    {
        Products.Clear();
        foreach (var product in items)
            Products.Add(product);
    }

    private async Task GuardAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            Status = $"Ошибка: {ex.Message}";
        }
    }
}