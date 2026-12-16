using ErrandRuns.Domain.Common;
using ErrandRuns.Domain.Vendors;

namespace ErrandRuns.Application;

public interface IMarketplaceEngagementRepository
{
    Task<VendorPromotion?> FindPromotion(Guid id, CancellationToken ct);
    Task<VendorPromotion?> ActivePromotion(Guid productId, DateTimeOffset now, CancellationToken ct);
    Task<IReadOnlyList<VendorPromotion>> ListPromotions(Guid vendorId, bool activeOnly,
        DateTimeOffset now, int skip, int take, CancellationToken ct);
    Task<int> CountPromotions(Guid vendorId, bool activeOnly, DateTimeOffset now, CancellationToken ct);
    Task<ProductWishlistItem?> FindWishlistItem(Guid customerId, Guid productId, CancellationToken ct);
    Task<IReadOnlyList<ProductWishlistItem>> ListWishlist(Guid customerId, int skip, int take, CancellationToken ct);
    Task<int> CountWishlist(Guid customerId, CancellationToken ct);
    void AddPromotion(VendorPromotion value);
    void RemovePromotion(VendorPromotion value);
    void AddWishlistItem(ProductWishlistItem value);
    void RemoveWishlistItem(ProductWishlistItem value);
    Task Save(CancellationToken ct);
}

public sealed record SaveVendorPromotion(Guid ProductId, string Title, string? Description,
    decimal PromotionalPrice, DateTimeOffset StartsAt, DateTimeOffset EndsAt, bool IsActive = true);
public sealed record VendorPromotionDetails(Guid Id, Guid VendorId, Guid ProductId, string ProductName,
    string Title, string Description, decimal OriginalPrice, decimal PromotionalPrice,
    decimal Savings, decimal DiscountPercentage, string Currency, DateTimeOffset StartsAt,
    DateTimeOffset EndsAt, bool IsActive, bool IsCurrentlyAvailable, string? ImageUrl,
    DateTimeOffset UpdatedAt);
public sealed record WishlistProductDetails(Guid WishlistId, DateTimeOffset AddedAt, Guid ProductId,
    Guid VendorId, string VendorName, string ProductName, string Description, decimal OriginalPrice,
    decimal EffectivePrice, decimal Savings, string Currency, string? ImageUrl, int StockQuantity,
    bool IsAvailable, string Department, string? PackageDescription, int EtaMinMinutes,
    int EtaMaxMinutes, Guid? PromotionId, DateTimeOffset? PromotionEndsAt);
public sealed record PagedVendorPromotions(IReadOnlyList<VendorPromotionDetails> Items, int Page,
    int PageSize, int TotalCount, int TotalPages);
public sealed record PagedWishlist(IReadOnlyList<WishlistProductDetails> Items, int Page,
    int PageSize, int TotalCount, int TotalPages);

public sealed class MarketplaceEngagementService(
    IMarketplaceEngagementRepository engagement,
    IVendorMarketplaceRepository marketplace,
    ICurrentUser current,
    IClock clock)
{
    public async Task<VendorPromotionDetails> CreatePromotion(SaveVendorPromotion request, CancellationToken ct)
    {
        var vendor = await Mine(ct);
        var product = await ProductForVendor(request.ProductId, vendor.Id, ct);
        var value = new VendorPromotion(Guid.NewGuid(), vendor.Id, product.Id, request.Title,
            request.Description, request.PromotionalPrice, product.Price, request.StartsAt,
            request.EndsAt, request.IsActive, clock.UtcNow);
        engagement.AddPromotion(value);
        await engagement.Save(ct);
        return Map(value, product);
    }

    public async Task<VendorPromotionDetails> UpdatePromotion(Guid id, SaveVendorPromotion request, CancellationToken ct)
    {
        var vendor = await Mine(ct);
        var value = await engagement.FindPromotion(id, ct) ?? throw new KeyNotFoundException("Promotion not found.");
        if (value.VendorId != vendor.Id) throw new UnauthorizedAccessException();
        if (request.ProductId != value.ProductId)
            throw new DomainException("A promotion's product cannot be changed. Create a new promotion instead.");
        var product = await ProductForVendor(value.ProductId, vendor.Id, ct);
        value.Update(request.Title, request.Description, request.PromotionalPrice, product.Price,
            request.StartsAt, request.EndsAt, request.IsActive, clock.UtcNow);
        await engagement.Save(ct);
        return Map(value, product);
    }

    public async Task DeletePromotion(Guid id, CancellationToken ct)
    {
        var vendor = await Mine(ct);
        var value = await engagement.FindPromotion(id, ct) ?? throw new KeyNotFoundException("Promotion not found.");
        if (value.VendorId != vendor.Id) throw new UnauthorizedAccessException();
        engagement.RemovePromotion(value);
        await engagement.Save(ct);
    }

    public async Task<PagedVendorPromotions> Promotions(Guid vendorId, bool vendorAccess, int page, int pageSize, CancellationToken ct)
    {
        if (vendorAccess)
        {
            var vendor = await Mine(ct);
            if (vendor.Id != vendorId) throw new UnauthorizedAccessException();
        }
        else
        {
            RequireCustomer();
            var vendor = await marketplace.FindVendor(vendorId, ct) ?? throw new KeyNotFoundException("Vendor not found.");
            if (!vendor.IsActive) throw new KeyNotFoundException("Vendor not found.");
        }
        page = Math.Max(1, page); pageSize = Math.Clamp(pageSize, 1, 100);
        var activeOnly = !vendorAccess;
        var total = await engagement.CountPromotions(vendorId, activeOnly, clock.UtcNow, ct);
        var values = await engagement.ListPromotions(vendorId, activeOnly, clock.UtcNow,
            (page - 1) * pageSize, pageSize, ct);
        var result = new List<VendorPromotionDetails>();
        foreach (var value in values)
        {
            var product = await marketplace.FindProduct(value.ProductId, ct);
            if (product is not null) result.Add(Map(value, product));
        }
        return new(result, page, pageSize, total, Pages(total, pageSize));
    }

    public async Task<PagedVendorPromotions> MyPromotions(int page, int pageSize, CancellationToken ct) =>
        await Promotions((await Mine(ct)).Id, true, page, pageSize, ct);

    public async Task<WishlistProductDetails> AddWishlist(Guid productId, CancellationToken ct)
    {
        RequireCustomer();
        var existing = await engagement.FindWishlistItem(current.UserId, productId, ct);
        var product = await marketplace.FindProduct(productId, ct) ?? throw new KeyNotFoundException("Product not found.");
        var vendor = await marketplace.FindVendor(product.VendorId, ct) ?? throw new KeyNotFoundException("Vendor not found.");
        if (!vendor.IsActive) throw new DomainException("This vendor is not currently accepting orders.");
        if (existing is null)
        {
            existing = new ProductWishlistItem(Guid.NewGuid(), current.UserId, productId, clock.UtcNow);
            engagement.AddWishlistItem(existing);
            await engagement.Save(ct);
        }
        return await MapWishlist(existing, product, vendor, ct);
    }

    public async Task RemoveWishlist(Guid productId, CancellationToken ct)
    {
        RequireCustomer();
        var value = await engagement.FindWishlistItem(current.UserId, productId, ct)
            ?? throw new KeyNotFoundException("Wishlist item not found.");
        engagement.RemoveWishlistItem(value);
        await engagement.Save(ct);
    }

    public async Task<PagedWishlist> Wishlist(int page, int pageSize, CancellationToken ct)
    {
        RequireCustomer(); page = Math.Max(1, page); pageSize = Math.Clamp(pageSize, 1, 100);
        var total = await engagement.CountWishlist(current.UserId, ct);
        var values = await engagement.ListWishlist(current.UserId, (page - 1) * pageSize, pageSize, ct);
        var result = new List<WishlistProductDetails>();
        foreach (var value in values)
        {
            var product = await marketplace.FindProduct(value.ProductId, ct);
            if (product is null) continue;
            var vendor = await marketplace.FindVendor(product.VendorId, ct);
            if (vendor is not null) result.Add(await MapWishlist(value, product, vendor, ct));
        }
        return new(result, page, pageSize, total, Pages(total, pageSize));
    }

    private async Task<WishlistProductDetails> MapWishlist(ProductWishlistItem item,
        VendorProduct product, Vendor vendor, CancellationToken ct)
    {
        var promotion = await engagement.ActivePromotion(product.Id, clock.UtcNow, ct);
        if (promotion is not null && promotion.PromotionalPrice >= product.Price) promotion = null;
        var price = promotion?.PromotionalPrice ?? product.Price;
        return new(item.Id, item.CreatedAt, product.Id, vendor.Id, vendor.Name, product.Name,
            product.Description, product.Price, price, product.Price - price, product.Currency,
            ProductImage(product), product.StockQuantity, vendor.IsActive && product.IsAvailable,
            product.Department, product.PackageDescription, product.EtaMinMinutes, product.EtaMaxMinutes,
            promotion?.Id, promotion?.EndsAt);
    }

    private async Task<Vendor> Mine(CancellationToken ct)
    {
        if (!current.IsInRole("Vendor")) throw new UnauthorizedAccessException();
        return await marketplace.FindForOwner(current.UserId, ct) ?? throw new KeyNotFoundException("Vendor profile not found.");
    }
    private void RequireCustomer() { if (!current.IsInRole("Customer")) throw new UnauthorizedAccessException(); }
    private async Task<VendorProduct> ProductForVendor(Guid id, Guid vendorId, CancellationToken ct)
    {
        var product = await marketplace.FindProduct(id, ct) ?? throw new KeyNotFoundException("Product not found.");
        if (product.VendorId != vendorId) throw new UnauthorizedAccessException();
        return product;
    }
    private VendorPromotionDetails Map(VendorPromotion x, VendorProduct product)
    {
        var savings = Math.Max(0, product.Price - x.PromotionalPrice);
        return new(x.Id, x.VendorId, x.ProductId, product.Name, x.Title, x.Description,
            product.Price, x.PromotionalPrice, savings,
            decimal.Round(savings / product.Price * 100m, 2), x.Currency, x.StartsAt, x.EndsAt,
            x.IsActive, x.IsAvailableAt(clock.UtcNow) && product.IsAvailable && savings > 0, ProductImage(product), x.UpdatedAt);
    }
    private static string? ProductImage(VendorProduct x) => x.ImageData is not null
        ? $"/api/v1/marketplace/products/{x.Id}/image" : x.ImageUrl;
    private static int Pages(int total, int size) => total == 0 ? 0 : (int)Math.Ceiling(total / (double)size);
}
