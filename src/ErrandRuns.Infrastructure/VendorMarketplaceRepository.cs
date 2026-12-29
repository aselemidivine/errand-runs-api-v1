using ErrandRuns.Application;
using ErrandRuns.Domain.Common;
using ErrandRuns.Domain.Vendors;
using Microsoft.EntityFrameworkCore;
namespace ErrandRuns.Infrastructure;

public sealed class VendorMarketplaceRepository(ErrandRunsDbContext db) : IVendorMarketplaceRepository
{
    public Task<Vendor?> FindVendor(Guid id, CancellationToken ct) => db.Vendors.SingleOrDefaultAsync(x => x.Id == id, ct);
    public Task<Vendor?> FindForOwner(Guid ownerId, CancellationToken ct) => db.Vendors.SingleOrDefaultAsync(x => x.OwnerId == ownerId, ct);
    public async Task<IReadOnlyList<Vendor>> ListVendors(VendorType? type, int skip, int take, CancellationToken ct) => await db.Vendors.AsNoTracking().Where(x => x.IsActive && x.IsApproved && (type == null || x.Type == type)).OrderBy(x => x.Name).Skip(skip).Take(take).ToListAsync(ct);
    public Task<int> CountVendors(VendorType? type, CancellationToken ct) => db.Vendors.CountAsync(x => x.IsActive && x.IsApproved && (type == null || x.Type == type), ct);
    public Task<VendorProduct?> FindProduct(Guid id, CancellationToken ct) => db.VendorProducts.SingleOrDefaultAsync(x => x.Id == id, ct);
    public async Task<IReadOnlyList<VendorProduct>> ListProducts(Guid vendorId, bool publicOnly, int skip, int take, CancellationToken ct) => await db.VendorProducts.AsNoTracking().Where(x => x.VendorId == vendorId && (!publicOnly || x.IsAvailable)).OrderBy(x => x.Name).Skip(skip).Take(take).ToListAsync(ct);
    public Task<int> CountProducts(Guid vendorId, bool publicOnly, CancellationToken ct) => db.VendorProducts.CountAsync(x => x.VendorId == vendorId && (!publicOnly || x.IsAvailable), ct);
    public async Task<IReadOnlyList<TopRankedProduct>> TopRanked(VendorType? type,string? department,int limit,DateTimeOffset since,CancellationToken ct)
    {
        var query=db.VendorProducts.AsNoTracking().Join(db.Vendors.AsNoTracking(),p=>p.VendorId,v=>v.Id,(p,v)=>new{Product=p,Vendor=v}).Where(x=>x.Vendor.IsActive&&x.Product.IsAvailable);
        if(type is not null)query=query.Where(x=>x.Vendor.Type==type);
        if(department is not null)query=query.Where(x=>x.Product.Department==department);
        var products=await query.Select(x=>new{x.Product.Id,x.Product.Name,x.Product.Price,x.Product.Currency,x.Product.Department,x.Product.PackageDescription,x.Product.EtaMinMinutes,x.Product.EtaMaxMinutes,x.Product.UpdatedAt,HasImage=x.Product.ImageData!=null,VendorId=x.Product.VendorId,Store=x.Vendor.Name,Location=x.Vendor.Address}).Take(500).ToListAsync(ct);
        var orders=await db.VendorOrders.AsNoTracking().Include(x=>x.Items).Where(x=>x.Status==VendorOrderStatus.Completed&&x.CreatedAt>=since).ToListAsync(ct);
        var sales=orders.SelectMany(o=>o.Items.Select(i=>new{o.Id,i.ProductId,i.Quantity,i.UnitPrice})).GroupBy(x=>x.ProductId).ToDictionary(g=>g.Key,g=>new{Units=g.Sum(x=>x.Quantity),Orders=g.Select(x=>x.Id).Distinct().Count(),Revenue=g.Sum(x=>x.Quantity*x.UnitPrice)});
        var now=DateTimeOffset.UtcNow;
        var ranked=products.Select(p=>{sales.TryGetValue(p.Id,out var sale);var units=sale?.Units??0;var completed=sale?.Orders??0;var revenue=sale?.Revenue??0;var recency=Math.Clamp(1m-(decimal)(now-p.UpdatedAt).TotalDays/30m,0m,1m);var score=45m*(decimal)Math.Log10(1+units)+30m*(decimal)Math.Log10(1+completed)+20m*(decimal)Math.Log10(1+(double)(revenue/1000m))+5m*recency;return new{p,units,completed,revenue,score};}).OrderByDescending(x=>x.score).ThenByDescending(x=>x.units).ThenByDescending(x=>x.p.UpdatedAt).Take(limit).ToList();
        return ranked.Select((x,index)=>new TopRankedProduct(index+1,x.p.Id,x.p.VendorId,x.p.Store,x.p.Name,x.p.Price,x.p.Currency,$"{x.p.EtaMinMinutes}–{x.p.EtaMaxMinutes} min",x.p.Location,x.p.HasImage?$"/api/v1/marketplace/products/{x.p.Id}/image":null,x.p.Department,x.p.PackageDescription,decimal.Round(x.score,2),x.units,x.completed,x.revenue)).ToList();
    }
    public Task<VendorOrder?> FindOrder(Guid id, CancellationToken ct) => db.VendorOrders.Include(x => x.Items).SingleOrDefaultAsync(x => x.Id == id, ct);
    public Task<VendorOrder?> FindOrderForErrand(Guid errandId, CancellationToken ct) =>
        db.VendorOrders.SingleOrDefaultAsync(x => x.ErrandId == errandId, ct);
    public Task<bool> HasOrderForErrand(Guid errandId,CancellationToken ct)=>db.VendorOrders.AnyAsync(x=>x.ErrandId==errandId,ct);
    public Task<Guid?> FindVendorOwnerForErrand(Guid errandId,CancellationToken ct)=>db.VendorOrders.Where(x=>x.ErrandId==errandId).Join(db.Vendors,vendorOrder=>vendorOrder.VendorId,vendor=>vendor.Id,(vendorOrder,vendor)=> (Guid?)vendor.OwnerId).SingleOrDefaultAsync(ct);
    public async Task<IReadOnlyList<VendorOrder>> ListOrders(Guid id, bool vendor, int skip, int take, CancellationToken ct) => await db.VendorOrders.AsNoTracking().Include(x => x.Items).Where(x => vendor ? x.VendorId == id : x.CustomerId == id).OrderByDescending(x => x.CreatedAt).Skip(skip).Take(take).ToListAsync(ct);
    public Task<int> CountOrders(Guid id, bool vendor, CancellationToken ct) => db.VendorOrders.CountAsync(x => vendor ? x.VendorId == id : x.CustomerId == id, ct);
    public async Task<VendorAnalytics> Analytics(Guid vendorId, CancellationToken ct)
    {
        var products = await db.VendorProducts.AsNoTracking().Where(x => x.VendorId == vendorId).ToListAsync(ct);
        var orders = db.VendorOrders.AsNoTracking().Where(x => x.VendorId == vendorId);
        var orderCount = await orders.CountAsync(ct);
        var completed = await orders.Where(x => x.WalletCreditedAt != null).Include(x => x.Items).ToListAsync(ct);
        var top = completed.SelectMany(x => x.Items).GroupBy(x => new { x.ProductId, x.ProductName }).Select(x => new ProductPerformance(x.Key.ProductId, x.Key.ProductName, x.Sum(i => i.Quantity), x.Sum(i => i.Quantity * i.UnitPrice))).OrderByDescending(x => x.Revenue).Take(10).ToList();
        return new(products.Count, products.Count(x => x.IsAvailable), orderCount, completed.Count, completed.Sum(x => x.Subtotal), "NGN", top);
    }
    public void AddVendor(Vendor value) => db.Vendors.Add(value);
    public void AddProduct(VendorProduct value) => db.VendorProducts.Add(value);
    public void RemoveProduct(VendorProduct value) => db.VendorProducts.Remove(value);
    public void AddOrder(VendorOrder value) => db.VendorOrders.Add(value);
    public async Task Save(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException)
        { throw new ConcurrencyConflictException("The resource was updated by another request."); }
    }
}
