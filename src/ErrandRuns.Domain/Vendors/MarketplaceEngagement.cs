using ErrandRuns.Domain.Common;

namespace ErrandRuns.Domain.Vendors;

public sealed class VendorPromotion
{
    private VendorPromotion() { Title = Description = Currency = ""; }

    public VendorPromotion(Guid id, Guid vendorId, Guid productId, string title,
        string? description, decimal promotionalPrice, decimal regularPrice,
        DateTimeOffset startsAt, DateTimeOffset endsAt, bool isActive, DateTimeOffset now)
    {
        Id = id;
        VendorId = vendorId;
        ProductId = productId;
        CreatedAt = now;
        Update(title, description, promotionalPrice, regularPrice, startsAt, endsAt, isActive, now);
    }

    public Guid Id { get; private set; }
    public Guid VendorId { get; private set; }
    public Guid ProductId { get; private set; }
    public string Title { get; private set; } = "";
    public string Description { get; private set; } = "";
    public decimal PromotionalPrice { get; private set; }
    public string Currency { get; private set; } = "NGN";
    public DateTimeOffset StartsAt { get; private set; }
    public DateTimeOffset EndsAt { get; private set; }
    public bool IsActive { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public bool IsAvailableAt(DateTimeOffset now) => IsActive && StartsAt <= now && EndsAt > now;

    public void Update(string title, string? description, decimal promotionalPrice,
        decimal regularPrice, DateTimeOffset startsAt, DateTimeOffset endsAt,
        bool isActive, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(title) || title.Trim().Length > 160)
            throw new DomainException("Promotion title is required and cannot exceed 160 characters.");
        if ((description?.Trim().Length ?? 0) > 1000)
            throw new DomainException("Promotion description cannot exceed 1000 characters.");
        if (promotionalPrice <= 0 || promotionalPrice >= regularPrice)
            throw new DomainException("Promotional price must be greater than zero and lower than the product price.");
        if (endsAt <= startsAt)
            throw new DomainException("Promotion end time must be later than its start time.");
        if (endsAt <= now)
            throw new DomainException("Promotion end time must be in the future.");

        Title = title.Trim();
        Description = description?.Trim() ?? "";
        PromotionalPrice = promotionalPrice;
        StartsAt = startsAt;
        EndsAt = endsAt;
        IsActive = isActive;
        UpdatedAt = now;
    }
}

public sealed class ProductWishlistItem
{
    private ProductWishlistItem() { }
    public ProductWishlistItem(Guid id, Guid customerId, Guid productId, DateTimeOffset now)
    {
        Id = id;
        CustomerId = customerId;
        ProductId = productId;
        CreatedAt = now;
    }

    public Guid Id { get; private set; }
    public Guid CustomerId { get; private set; }
    public Guid ProductId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
}
