// مسیر: SampleRepo/ProductRepository.cs
namespace SampleRepo;

public record Product(int Id, string Name, decimal Price);

public interface IProductRepository
{
    Task<Product?> GetByIdAsync(int id, CancellationToken ct = default);
}

public class ProductRepository : IProductRepository
{
    private static readonly List<Product> _db =
    [
        new(1, "Mechanical Keyboard", 120m),
        new(2, "Gaming Mouse", 65m)
    ];

    public async Task<Product?> GetByIdAsync(int id, CancellationToken ct = default)
    {
        await Task.Delay(50, ct); // شبیه‌سازی تاخیر دیتابیس
        return _db.FirstOrDefault(p => p.Id == id);
    }
}