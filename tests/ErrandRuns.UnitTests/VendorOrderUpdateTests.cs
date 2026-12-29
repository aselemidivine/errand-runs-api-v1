using ErrandRuns.Domain.Common;
using ErrandRuns.Domain.Vendors;

namespace ErrandRuns.UnitTests;

public sealed class VendorOrderUpdateTests
{
    [Fact]
    public void Placed_order_can_replace_delivery_and_items_before_payment()
    {
        var now = DateTimeOffset.UtcNow;
        var order = new VendorOrder(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), "Old address", 6.45m, 3.47m, 3000, 2500, null, now);
        order.AddItem(new VendorOrderItem(Guid.NewGuid(), Guid.NewGuid(), "Rice", 1, 3000));
        var replacement = new VendorOrderItem(Guid.NewGuid(), Guid.NewGuid(), "Tomatoes", 2, 1500);

        order.ReplaceUnpaid("New address", 6.46m, 3.48m, 3000, 3200,
            "Call me", [replacement], now.AddMinutes(1));

        Assert.Equal("New address", order.DeliveryAddress);
        Assert.Equal(6200, order.Total);
        Assert.Single(order.Items);
        Assert.Equal("Tomatoes", order.Items[0].ProductName);
    }

    [Fact]
    public void Accepted_order_cannot_be_replaced()
    {
        var now = DateTimeOffset.UtcNow;
        var order = new VendorOrder(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), "Address", 6.45m, 3.47m, 3000, 2500, null, now);
        order.ChangeStatus(VendorOrderStatus.Accepted, now.AddMinutes(1));

        Assert.Throws<DomainException>(() => order.ReplaceUnpaid("New address", 6.46m, 3.48m,
            3000, 3200, null, [new VendorOrderItem(Guid.NewGuid(), Guid.NewGuid(), "Rice", 1, 3000)],
            now.AddMinutes(2)));
    }
}
