using ErrandRuns.Domain.Common;
using ErrandRuns.Domain.Vendors;

namespace ErrandRuns.UnitTests;

public sealed class VendorPromotionTests
{
    [Fact]
    public void Promotion_requires_a_real_price_slash()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.Throws<DomainException>(() => new VendorPromotion(Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), "Weekend deal", null, 5000, 5000, now, now.AddDays(1), true, now));
    }

    [Fact]
    public void Promotion_is_available_only_inside_its_active_window()
    {
        var now = DateTimeOffset.UtcNow;
        var promotion = new VendorPromotion(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            "Weekend deal", "Save today", 4000, 5000, now.AddMinutes(5), now.AddDays(1), true, now);

        Assert.False(promotion.IsAvailableAt(now));
        Assert.True(promotion.IsAvailableAt(now.AddMinutes(10)));
        Assert.False(promotion.IsAvailableAt(now.AddDays(2)));
    }
}
