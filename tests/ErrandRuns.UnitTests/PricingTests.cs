using ErrandRuns.Application;
using ErrandRuns.Domain.Errands;
namespace ErrandRuns.UnitTests;
public sealed class PricingTests
{
    [Fact] public void Applies_stops_and_membership_discount(){var result=new PricingService().Estimate(4,10);Assert.Equal(3600m,result.Amount);Assert.Equal("NGN",result.Currency);}
    [Fact] public void Dynamic_quote_accounts_for_distance_weight_handling_and_peak_traffic()
    {
        var pricing=new PricingService();var route=new[]{new PricingPoint(6.5244m,3.3792m),new PricingPoint(6.6018m,3.3515m)};
        var normal=pricing.Quote(new(ErrandCategory.DocumentCollection,route,1,PackageKind.Document,new DateTimeOffset(2026,12,2,12,0,0,TimeSpan.FromHours(1))));
        var peak=pricing.Quote(new(ErrandCategory.DocumentCollection,route,12,PackageKind.Fragile,new DateTimeOffset(2026,12,2,17,0,0,TimeSpan.FromHours(1))));
        Assert.True(normal.Breakdown.DistanceKm>2);Assert.True(peak.Breakdown.WeightFee>0);Assert.Equal(1.15m,peak.Breakdown.TrafficMultiplier);Assert.True(peak.Fee.Amount>normal.Fee.Amount);
    }
}
