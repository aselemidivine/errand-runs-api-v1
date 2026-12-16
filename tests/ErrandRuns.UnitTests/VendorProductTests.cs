using ErrandRuns.Domain.Common;
using ErrandRuns.Domain.Vendors;

namespace ErrandRuns.UnitTests;

public sealed class VendorProductTests
{
    [Fact]
    public void Product_image_can_be_added_and_removed()
    {
        var product = new VendorProduct(Guid.NewGuid(), Guid.NewGuid(), "Jollof rice",
            "Smoky rice", 6500, null, 10, DateTimeOffset.UtcNow);
        product.SetImage(new byte[] { 0xff, 0xd8, 0xff, 1, 2, 3, 4, 5 },
            "image/jpeg", DateTimeOffset.UtcNow);
        Assert.NotNull(product.ImageData);
        Assert.Equal("image/jpeg", product.ImageContentType);
        product.RemoveImage(DateTimeOffset.UtcNow);
        Assert.Null(product.ImageData);
        Assert.Null(product.ImageContentType);
    }

    [Fact]
    public void Product_rejects_unsupported_image_content_type()
    {
        var product = new VendorProduct(Guid.NewGuid(), Guid.NewGuid(), "Rice",
            null, 3000, null, 5, DateTimeOffset.UtcNow);
        Assert.Throws<DomainException>(() => product.SetImage(new byte[8],
            "image/svg+xml", DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Reserved_stock_can_be_returned_before_an_unpaid_order_is_replaced()
    {
        var now = DateTimeOffset.UtcNow;
        var product = new VendorProduct(Guid.NewGuid(), Guid.NewGuid(), "Rice",
            null, 3000, null, 5, now);

        product.Reserve(3, now);
        Assert.Equal(2, product.StockQuantity);
        product.Restock(3, now.AddMinutes(1));

        Assert.Equal(5, product.StockQuantity);
        Assert.True(product.IsAvailable);
    }
}
