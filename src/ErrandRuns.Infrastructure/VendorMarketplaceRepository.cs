using ErrandRuns.Application;
using ErrandRuns.Domain.Vendors;
using Microsoft.EntityFrameworkCore;
namespace ErrandRuns.Infrastructure;

public sealed class VendorMarketplaceRepository(ErrandRunsDbContext db) : IVendorMarketplaceRepository
{
    public Task<Vendor?> FindVendor(Guid id, CancellationToken ct) => db.Vendors.SingleOrDefaultAsync(x => x.Id == id, ct);
    public Task<Vendor?> FindForOwner(Guid ownerId, CancellationToken ct) => db.Vendors.SingleOrDefaultAsync(x => x.OwnerId == ownerId, ct);
    public async Task<IReadOnlyList<Vendor>> ListVendors(VendorType? type, int skip, int take, CancellationToken ct) => await db.Vendors.AsNoTracking().Where(x => x.IsActive && (type == null || x.Type == type)).OrderBy(x => x.Name).Skip(skip).Take(take).ToListAsync(ct);
    public Task<int> CountVendors(VendorType? type, CancellationToken ct) => db.Vendors.CountAsync(x => x.IsActive && (type == null || x.Type == type), ct);
    public Task<VendorProduct?> FindProduct(Guid id, CancellationToken ct) => db.VendorProducts.SingleOrDefaultAsync(x => x.Id == id, ct);
    public async Task<IReadOnlyList<VendorProduct>> ListProducts(Guid vendorId, bool publicOnly, int skip, int take, CancellationToken ct) => await db.VendorProducts.AsNoTracking().Where(x => x.VendorId == vendorId && (!publicOnly || x.IsAvailable)).OrderBy(x => x.Name).Skip(skip).Take(take).ToListAsync(ct);
    public Task<int> CountProducts(Guid vendorId, bool publicOnly, CancellationToken ct) => db.VendorProducts.CountAsync(x => x.VendorId == vendorId && (!publicOnly || x.IsAvailable), ct);
    public Task<VendorOrder?> FindOrder(Guid id, CancellationToken ct) => db.VendorOrders.Include(x => x.Items).SingleOrDefaultAsync(x => x.Id == id, ct);
    public Task<bool> HasOrderForErrand(Guid errandId,CancellationToken ct)=>db.VendorOrders.AnyAsync(x=>x.ErrandId==errandId,ct);
    public async Task<IReadOnlyList<VendorOrder>> ListOrders(Guid id, bool vendor, int skip, int take, CancellationToken ct) => await db.VendorOrders.AsNoTracking().Include(x => x.Items).Where(x => vendor ? x.VendorId == id : x.CustomerId == id).OrderByDescending(x => x.CreatedAt).Skip(skip).Take(take).ToListAsync(ct);
    public Task<int> CountOrders(Guid id, bool vendor, CancellationToken ct) => db.VendorOrders.CountAsync(x => vendor ? x.VendorId == id : x.CustomerId == id, ct);
    public async Task<VendorAnalytics> Analytics(Guid vendorId, CancellationToken ct)
    {
        var products = await db.VendorProducts.AsNoTracking().Where(x => x.VendorId == vendorId).ToListAsync(ct);
        var orders = await db.VendorOrders.AsNoTracking().Include(x => x.Items).Where(x => x.VendorId == vendorId).ToListAsync(ct);
        var completed = orders.Where(x => x.Status == VendorOrderStatus.Completed).ToList();
        var top = completed.SelectMany(x => x.Items).GroupBy(x => new { x.ProductId, x.ProductName }).Select(x => new ProductPerformance(x.Key.ProductId, x.Key.ProductName, x.Sum(i => i.Quantity), x.Sum(i => i.Quantity * i.UnitPrice))).OrderByDescending(x => x.Revenue).Take(10).ToList();
        return new(products.Count, products.Count(x => x.IsAvailable), orders.Count, completed.Count, completed.Sum(x => x.Subtotal), "NGN", top);
    }
    public void AddVendor(Vendor value) => db.Vendors.Add(value); public void AddProduct(VendorProduct value) => db.VendorProducts.Add(value); public void RemoveProduct(VendorProduct value) => db.VendorProducts.Remove(value); public void AddOrder(VendorOrder value) => db.VendorOrders.Add(value); public Task Save(CancellationToken ct) => db.SaveChangesAsync(ct);
}
