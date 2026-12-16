using ErrandRuns.Application;
using ErrandRuns.Domain.Vendors;
using Microsoft.EntityFrameworkCore;

namespace ErrandRuns.Infrastructure;

public sealed class MarketplaceEngagementRepository(ErrandRunsDbContext db) : IMarketplaceEngagementRepository
{
    public Task<VendorPromotion?> FindPromotion(Guid id, CancellationToken ct) =>
        db.VendorPromotions.SingleOrDefaultAsync(x => x.Id == id, ct);

    public Task<VendorPromotion?> ActivePromotion(Guid productId, DateTimeOffset now, CancellationToken ct) =>
        db.VendorPromotions.AsNoTracking()
            .Where(x => x.ProductId == productId && x.IsActive && x.StartsAt <= now && x.EndsAt > now)
            .OrderBy(x => x.PromotionalPrice).ThenByDescending(x => x.UpdatedAt)
            .FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<VendorPromotion>> ListPromotions(Guid vendorId, bool activeOnly,
        DateTimeOffset now, int skip, int take, CancellationToken ct)
    {
        var query = db.VendorPromotions.AsNoTracking().Where(x => x.VendorId == vendorId);
        if (activeOnly) query = query.Where(x => x.IsActive && x.StartsAt <= now && x.EndsAt > now);
        return await query.OrderByDescending(x => x.IsActive).ThenBy(x => x.EndsAt)
            .Skip(skip).Take(Math.Clamp(take, 1, 100)).ToListAsync(ct);
    }

    public Task<int> CountPromotions(Guid vendorId, bool activeOnly, DateTimeOffset now, CancellationToken ct)
    {
        var query = db.VendorPromotions.Where(x => x.VendorId == vendorId);
        if (activeOnly) query = query.Where(x => x.IsActive && x.StartsAt <= now && x.EndsAt > now);
        return query.CountAsync(ct);
    }

    public Task<ProductWishlistItem?> FindWishlistItem(Guid customerId, Guid productId, CancellationToken ct) =>
        db.ProductWishlistItems.SingleOrDefaultAsync(x => x.CustomerId == customerId && x.ProductId == productId, ct);
    public async Task<IReadOnlyList<ProductWishlistItem>> ListWishlist(Guid customerId, int skip, int take, CancellationToken ct) =>
        await db.ProductWishlistItems.AsNoTracking().Where(x => x.CustomerId == customerId)
            .OrderByDescending(x => x.CreatedAt).Skip(skip).Take(Math.Clamp(take, 1, 100)).ToListAsync(ct);
    public Task<int> CountWishlist(Guid customerId, CancellationToken ct) =>
        db.ProductWishlistItems.CountAsync(x => x.CustomerId == customerId, ct);
    public void AddPromotion(VendorPromotion value) => db.VendorPromotions.Add(value);
    public void RemovePromotion(VendorPromotion value) => db.VendorPromotions.Remove(value);
    public void AddWishlistItem(ProductWishlistItem value) => db.ProductWishlistItems.Add(value);
    public void RemoveWishlistItem(ProductWishlistItem value) => db.ProductWishlistItems.Remove(value);
    public Task Save(CancellationToken ct) => db.SaveChangesAsync(ct);
}
