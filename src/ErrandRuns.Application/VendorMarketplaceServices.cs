using ErrandRuns.Domain.Common;
using ErrandRuns.Domain.Communications;
using ErrandRuns.Domain.Errands;
using ErrandRuns.Domain.Payments;
using ErrandRuns.Domain.Vendors;
namespace ErrandRuns.Application;

public interface IVendorMarketplaceRepository
{
    Task<Vendor?> FindVendor(Guid id,CancellationToken ct);Task<Vendor?> FindForOwner(Guid ownerId,CancellationToken ct);
    Task<IReadOnlyList<Vendor>> ListVendors(VendorType? type,int skip,int take,CancellationToken ct);Task<int> CountVendors(VendorType? type,CancellationToken ct);
    Task<VendorProduct?> FindProduct(Guid id,CancellationToken ct);Task<IReadOnlyList<VendorProduct>> ListProducts(Guid vendorId,bool publicOnly,int skip,int take,CancellationToken ct);Task<int> CountProducts(Guid vendorId,bool publicOnly,CancellationToken ct);
    Task<IReadOnlyList<TopRankedProduct>> TopRanked(VendorType? type,string? department,int limit,DateTimeOffset since,CancellationToken ct);
    Task<VendorOrder?> FindOrder(Guid id,CancellationToken ct);Task<bool> HasOrderForErrand(Guid errandId,CancellationToken ct);Task<Guid?> FindVendorOwnerForErrand(Guid errandId,CancellationToken ct);Task<IReadOnlyList<VendorOrder>> ListOrders(Guid id,bool vendor,int skip,int take,CancellationToken ct);Task<int> CountOrders(Guid id,bool vendor,CancellationToken ct);
    Task<VendorOrder?> FindOrderForErrand(Guid errandId, CancellationToken ct);
    Task<VendorAnalytics> Analytics(Guid vendorId,CancellationToken ct);void AddVendor(Vendor value);void AddProduct(VendorProduct value);void RemoveProduct(VendorProduct value);void AddOrder(VendorOrder value);Task Save(CancellationToken ct);
}
public sealed record CreateVendor(string Name,VendorType Type,string Address,decimal Latitude,decimal Longitude);
public sealed record UpdateVendor(string Name,VendorType Type,string Address,decimal Latitude,decimal Longitude,bool IsActive);
public sealed record SaveVendorProduct(string Name,string? Description,decimal Price,string? ImageUrl,int StockQuantity,bool IsAvailable=true,string Department="Other",string? PackageDescription=null,int EtaMinMinutes=15,int EtaMaxMinutes=45);
public sealed record PlaceVendorOrderItem(Guid ProductId,int Quantity);
public sealed record PlaceVendorOrder(Guid VendorId,IReadOnlyList<PlaceVendorOrderItem> Items,string DeliveryAddress,decimal Latitude,decimal Longitude,string? Notes);
public sealed record MarketplaceEstimate(MoneyDetails Merchandise,MoneyDetails ServiceFee,MoneyDetails Total,PricingBreakdown Breakdown,IReadOnlyList<VendorOrderItemDetails> Items);
public sealed record UpdateVendorOrderStatus(VendorOrderStatus Status);
public sealed record VendorDetails(Guid Id,string Name,VendorType Type,string Address,decimal Latitude,decimal Longitude,bool IsActive,DateTimeOffset CreatedAt,string? LogoUrl=null,string? BannerUrl=null,bool IsApproved=false);
public sealed record VendorProductDetails(Guid Id,Guid VendorId,string Name,string Description,decimal Price,string Currency,string? ImageUrl,int StockQuantity,bool IsAvailable,DateTimeOffset UpdatedAt,string Department="Other",string? PackageDescription=null,int EtaMinMinutes=15,int EtaMaxMinutes=45);
public sealed record VendorProductImage(byte[] Data,string ContentType);
public sealed record VendorBrandImage(byte[] Data,string ContentType);
public sealed record TopRankedProduct(int Rank,Guid Id,Guid StoreId,string Store,string Item,decimal Price,string Currency,string Eta,string Location,string? ImageUrl,string Department,string? PackageDescription,decimal RankingScore,int UnitsSold,int CompletedOrders,decimal Revenue);
public sealed record MarketplaceOrderTracking(Guid OrderId,VendorOrderStatus OrderStatus,Guid ErrandId,ErrandStatus ErrandStatus,int CompletedStops,int TotalStops,ErrandStopDetails? CurrentStop,Guid? RunnerId,DateTimeOffset UpdatedAt);
public sealed record VendorOrderDetails(Guid Id,Guid VendorId,Guid CustomerId,Guid ErrandId,string DeliveryAddress,decimal Subtotal,decimal DeliveryFee,decimal Total,string Currency,string? Notes,VendorOrderStatus Status,IReadOnlyList<VendorOrderItemDetails> Items,DateTimeOffset CreatedAt);
public sealed record VendorOrderItemDetails(Guid ProductId,string ProductName,int Quantity,decimal UnitPrice,decimal Total);
public sealed record VendorAnalytics(int ProductCount,int AvailableProductCount,int OrderCount,int CompletedOrderCount,decimal GrossRevenue,string Currency,IReadOnlyList<ProductPerformance> TopProducts);
public sealed record ProductPerformance(Guid ProductId,string Name,int UnitsSold,decimal Revenue);
public sealed record PagedVendors(IReadOnlyList<VendorDetails> Items,int Page,int PageSize,int TotalCount,int TotalPages);
public sealed record PagedVendorProducts(IReadOnlyList<VendorProductDetails> Items,int Page,int PageSize,int TotalCount,int TotalPages);
public sealed record PagedVendorOrders(IReadOnlyList<VendorOrderDetails> Items,int Page,int PageSize,int TotalCount,int TotalPages);
public static class ProductDepartmentCatalog
{
    public static readonly IReadOnlyList<string> All=["Fruits & Veggies","Meat, Poultry, and Fish","Milk & Dairy","Bakery","Pantry","Beverages","Frozen Foods","Snacks","Household","Personal Care","Meals","Fast Food","Desserts","Other"];
}

public sealed class VendorMarketplaceService(IVendorMarketplaceRepository repository,IMarketplaceEngagementRepository engagement,IErrandRepository errands,IPaymentRepository payments,IPricingService pricing,ICurrentUser current,IClock clock,INotificationPublisher notifications)
{
    public async Task<VendorDetails> CreateVendor(CreateVendor request,CancellationToken ct){RequireVendor();if(await repository.FindForOwner(current.UserId,ct) is not null)throw new DomainException("This account already has a vendor profile.");var value=new Vendor(Guid.NewGuid(),current.UserId,request.Name,request.Type,request.Address,request.Latitude,request.Longitude,clock.UtcNow);repository.AddVendor(value);await repository.Save(ct);return Map(value);}
    public async Task<VendorDetails> GetMine(CancellationToken ct)=>Map(await Mine(ct));
    public async Task<VendorDetails> UpdateMine(UpdateVendor request,CancellationToken ct){var value=await Mine(ct);var active=value.IsActive&&request.IsActive;value.Update(request.Name,request.Type,request.Address,request.Latitude,request.Longitude,active,clock.UtcNow);await repository.Save(ct);return Map(value);}
    public async Task<VendorDetails> UploadBrandImage(bool banner,byte[] data,string contentType,CancellationToken ct){var value=await Mine(ct);if(banner)value.SetBanner(data,contentType,clock.UtcNow);else value.SetLogo(data,contentType,clock.UtcNow);await repository.Save(ct);return Map(value);}
    public async Task RemoveBrandImage(bool banner,CancellationToken ct){var value=await Mine(ct);if(banner)value.RemoveBanner(clock.UtcNow);else value.RemoveLogo(clock.UtcNow);await repository.Save(ct);}
    public async Task<VendorBrandImage> BrandImage(Guid vendorId,bool banner,CancellationToken ct){var value=await repository.FindVendor(vendorId,ct)??throw new KeyNotFoundException("Vendor not found.");var data=banner?value.BannerData:value.LogoData;var contentType=banner?value.BannerContentType:value.LogoContentType;if(data is null||contentType is null)throw new KeyNotFoundException("Vendor image not found.");return new(data,contentType);}
    public async Task<PagedVendors> Vendors(VendorType? type,int page,int pageSize,CancellationToken ct){page=Math.Max(1,page);pageSize=Math.Clamp(pageSize,1,100);var count=await repository.CountVendors(type,ct);var values=await repository.ListVendors(type,(page-1)*pageSize,pageSize,ct);return new(values.Select(Map).ToList(),page,pageSize,count,Pages(count,pageSize));}
    public async Task<PagedVendorProducts> Products(Guid vendorId,int page,int pageSize,CancellationToken ct){page=Math.Max(1,page);pageSize=Math.Clamp(pageSize,1,100);var vendor=await repository.FindVendor(vendorId,ct)??throw new KeyNotFoundException("Vendor not found.");if(!vendor.IsActive)throw new KeyNotFoundException("Vendor not found.");var count=await repository.CountProducts(vendorId,true,ct);var values=await repository.ListProducts(vendorId,true,(page-1)*pageSize,pageSize,ct);return new(values.Select(Map).ToList(),page,pageSize,count,Pages(count,pageSize));}
    public async Task<PagedVendorProducts> MyProducts(int page,int pageSize,CancellationToken ct){var vendor=await Mine(ct);page=Math.Max(1,page);pageSize=Math.Clamp(pageSize,1,100);var count=await repository.CountProducts(vendor.Id,false,ct);var values=await repository.ListProducts(vendor.Id,false,(page-1)*pageSize,pageSize,ct);return new(values.Select(Map).ToList(),page,pageSize,count,Pages(count,pageSize));}
    public async Task<VendorProductDetails> AddProduct(SaveVendorProduct request,CancellationToken ct){var vendor=await Mine(ct);var value=new VendorProduct(Guid.NewGuid(),vendor.Id,request.Name,request.Description,request.Price,request.ImageUrl,request.StockQuantity,clock.UtcNow,request.Department,request.PackageDescription,request.EtaMinMinutes,request.EtaMaxMinutes);if(!request.IsAvailable)value.Update(request.Name,request.Description,request.Price,request.ImageUrl,request.StockQuantity,false,clock.UtcNow,request.Department,request.PackageDescription,request.EtaMinMinutes,request.EtaMaxMinutes);repository.AddProduct(value);await repository.Save(ct);return Map(value);}
    public async Task<VendorProductDetails> UpdateProduct(Guid id,SaveVendorProduct request,CancellationToken ct){var vendor=await Mine(ct);var value=await repository.FindProduct(id,ct)??throw new KeyNotFoundException("Product not found.");if(value.VendorId!=vendor.Id)throw new UnauthorizedAccessException();value.Update(request.Name,request.Description,request.Price,request.ImageUrl,request.StockQuantity,request.IsAvailable,clock.UtcNow,request.Department,request.PackageDescription,request.EtaMinMinutes,request.EtaMaxMinutes);await repository.Save(ct);return Map(value);}
    public Task<IReadOnlyList<TopRankedProduct>> TopProducts(VendorType? type,string? department,int limit,CancellationToken ct)=>repository.TopRanked(type,string.IsNullOrWhiteSpace(department)?null:department.Trim(),Math.Clamp(limit,1,50),clock.UtcNow.AddDays(-30),ct);
    public async Task<VendorProductDetails> UploadProductImage(Guid id,byte[] data,string contentType,CancellationToken ct){var vendor=await Mine(ct);var value=await repository.FindProduct(id,ct)??throw new KeyNotFoundException("Product not found.");if(value.VendorId!=vendor.Id)throw new UnauthorizedAccessException();value.SetImage(data,contentType,clock.UtcNow);await repository.Save(ct);return Map(value);}
    public async Task RemoveProductImage(Guid id,CancellationToken ct){var vendor=await Mine(ct);var value=await repository.FindProduct(id,ct)??throw new KeyNotFoundException("Product not found.");if(value.VendorId!=vendor.Id)throw new UnauthorizedAccessException();value.RemoveImage(clock.UtcNow);await repository.Save(ct);}
    public async Task<VendorProductImage> ProductImage(Guid id,CancellationToken ct){var value=await repository.FindProduct(id,ct)??throw new KeyNotFoundException("Product not found.");if(value.ImageData is null||value.ImageContentType is null)throw new KeyNotFoundException("Product image not found.");return new(value.ImageData,value.ImageContentType);}
    public async Task DeleteProduct(Guid id,CancellationToken ct){var vendor=await Mine(ct);var value=await repository.FindProduct(id,ct)??throw new KeyNotFoundException("Product not found.");if(value.VendorId!=vendor.Id)throw new UnauthorizedAccessException();repository.RemoveProduct(value);await repository.Save(ct);}
    public async Task<VendorOrderDetails> PlaceOrder(PlaceVendorOrder request,CancellationToken ct)
    {
        RequireCustomer();
        var (vendor,selected,quote)=await Prepare(request,ct);
        var subtotal=selected.Sum(x=>x.UnitPrice*x.Quantity);
        var fee=quote.Fee.Amount;
        var errand=new Errand(Guid.NewGuid(),current.UserId,$"Order from {vendor.Name}",vendor.Type==VendorType.Grocery?ErrandCategory.Grocery:ErrandCategory.FoodDelivery,preferredProvider:vendor.Name,specialInstructions:request.Notes,packageKind:PackageKind.Perishable);
        errand.AddStop(new ErrandStop(Guid.NewGuid(),1,StopType.Pickup,vendor.Address,new GeoPoint(vendor.Latitude,vendor.Longitude),"Collect prepared order"));
        errand.AddStop(new ErrandStop(Guid.NewGuid(),2,StopType.Delivery,request.DeliveryAddress,new GeoPoint(request.Latitude,request.Longitude),request.Notes));
        foreach(var line in selected)errand.AddItem(new ErrandItem(Guid.NewGuid(),line.Product.Name,line.Quantity,"item",line.UnitPrice));
        errand.RequestEstimate();errand.SetEstimate(new Money(fee),new Money(subtotal));
        var order=new VendorOrder(Guid.NewGuid(),vendor.Id,current.UserId,errand.Id,request.DeliveryAddress,request.Latitude,request.Longitude,subtotal,fee,request.Notes,clock.UtcNow);
        foreach(var line in selected){line.Product.Reserve(line.Quantity,clock.UtcNow);order.AddItem(new VendorOrderItem(Guid.NewGuid(),line.Product.Id,line.Product.Name,line.Quantity,line.UnitPrice));}
        await errands.Add(errand,ct);repository.AddOrder(order);await repository.Save(ct);
        await notifications.Publish(vendor.OwnerId,NotificationType.System,"New marketplace order",
            $"Order {order.Id} was placed. Payment is pending; wait for confirmation before preparing it.",errand.Id,ct);
        return Map(order);
    }
    public async Task<MarketplaceEstimate> EstimateOrder(PlaceVendorOrder request,CancellationToken ct)
    {
        RequireCustomer();
        var (_,selected,quote)=await Prepare(request,ct);
        var items=selected.Select(x=>new VendorOrderItemDetails(x.Product.Id,x.Product.Name,x.Quantity,x.UnitPrice,x.Quantity*x.UnitPrice)).ToList();
        var subtotal=items.Sum(x=>x.Total);
        return new(new(subtotal,"NGN"),new(quote.Fee.Amount,quote.Fee.Currency),new(subtotal+quote.Fee.Amount,quote.Fee.Currency),quote.Breakdown,items);
    }
    public async Task<VendorOrderDetails> UpdateCustomerOrder(Guid id,PlaceVendorOrder request,CancellationToken ct)
    {
        RequireCustomer();
        var order=await repository.FindOrder(id,ct)??throw new KeyNotFoundException("Order not found.");
        if(order.CustomerId!=current.UserId)throw new UnauthorizedAccessException();
        if(order.Status!=VendorOrderStatus.Placed)throw new DomainException("Only an unpaid placed order can be updated.");
        var errand=await errands.Find(order.ErrandId,ct)??throw new KeyNotFoundException("Delivery errand not found.");
        if(errand.Status!=ErrandStatus.PendingPayment)throw new DomainException("Only an order awaiting payment can be updated.");
        if(request.VendorId!=order.VendorId)throw new DomainException("An order cannot be moved to another vendor. Create a new order instead.");
        foreach(var old in order.Items)
        {
            var product=await repository.FindProduct(old.ProductId,ct);
            product?.Restock(old.Quantity,clock.UtcNow);
        }
        var (vendor,selected,quote)=await Prepare(request,ct);
        var subtotal=selected.Sum(x=>x.UnitPrice*x.Quantity);
        var replacement=new Errand(errand.Id,current.UserId,$"Order from {vendor.Name}",vendor.Type==VendorType.Grocery?ErrandCategory.Grocery:ErrandCategory.FoodDelivery,preferredProvider:vendor.Name,specialInstructions:request.Notes,packageKind:PackageKind.Perishable);
        replacement.AddStop(new ErrandStop(Guid.NewGuid(),1,StopType.Pickup,vendor.Address,new GeoPoint(vendor.Latitude,vendor.Longitude),"Collect prepared order"));
        replacement.AddStop(new ErrandStop(Guid.NewGuid(),2,StopType.Delivery,request.DeliveryAddress,new GeoPoint(request.Latitude,request.Longitude),request.Notes));
        foreach(var line in selected)replacement.AddItem(new ErrandItem(Guid.NewGuid(),line.Product.Name,line.Quantity,"item",line.UnitPrice));
        replacement.RequestEstimate();replacement.SetEstimate(quote.Fee,new Money(subtotal));errand.ReplaceUnpaid(replacement);
        var newItems=selected.Select(x=>new VendorOrderItem(Guid.NewGuid(),x.Product.Id,x.Product.Name,x.Quantity,x.UnitPrice)).ToList();
        foreach(var line in selected)line.Product.Reserve(line.Quantity,clock.UtcNow);
        order.ReplaceUnpaid(request.DeliveryAddress,request.Latitude,request.Longitude,subtotal,quote.Fee.Amount,request.Notes,newItems,clock.UtcNow);
        var payment=await payments.FindCurrentForErrand(order.ErrandId,ct);
        if(payment?.Status is PaymentStatus.Pending or PaymentStatus.Authorized)payment.MarkFailed(clock.UtcNow);
        await repository.Save(ct);return Map(order);
    }
    public async Task<PagedVendorOrders> MyOrders(bool vendor,int page,int pageSize,CancellationToken ct){if(vendor)RequireVendor();else if(!current.IsInRole("Customer"))throw new UnauthorizedAccessException();var id=vendor?(await Mine(ct)).Id:current.UserId;page=Math.Max(1,page);pageSize=Math.Clamp(pageSize,1,100);var count=await repository.CountOrders(id,vendor,ct);var values=await repository.ListOrders(id,vendor,(page-1)*pageSize,pageSize,ct);return new(values.Select(Map).ToList(),page,pageSize,count,Pages(count,pageSize));}
    public async Task<VendorOrderDetails> UpdateOrder(Guid id,UpdateVendorOrderStatus request,CancellationToken ct)
    {
        var vendor=await Mine(ct);
        var order=await repository.FindOrder(id,ct)??throw new KeyNotFoundException("Order not found.");
        if(order.VendorId!=vendor.Id)throw new UnauthorizedAccessException();
        if (request.Status == VendorOrderStatus.Cancelled && order.WalletCreditedAt is not null)
            throw new DomainException("A settled order cannot be cancelled.");
        order.ChangeStatus(request.Status,clock.UtcNow);
        await repository.Save(ct);

        var (title,body)=request.Status switch
        {
            VendorOrderStatus.Accepted=>("Order accepted","The vendor accepted your order."),
            VendorOrderStatus.Preparing=>("Order being prepared","The vendor is preparing your order."),
            VendorOrderStatus.ReadyForPickup=>("Order ready for pickup","Your order is ready for the runner to collect."),
            VendorOrderStatus.Completed=>("Marketplace order completed","Your marketplace order has been marked complete."),
            VendorOrderStatus.Cancelled=>("Marketplace order cancelled","The vendor cancelled your marketplace order. Check the order details for next steps."),
            _=>("Order updated",$"Your order status changed to {request.Status}.")
        };
        await notifications.Publish(order.CustomerId,NotificationType.ErrandUpdate,title,body,order.ErrandId,ct);
        var errand=await errands.Find(order.ErrandId,ct);
        if(errand?.RunnerId is Guid runnerId)
        {
            var runnerBody=request.Status switch
            {
                VendorOrderStatus.ReadyForPickup=>"The vendor has prepared this order. Proceed to the pickup location.",
                VendorOrderStatus.Cancelled=>"The vendor cancelled this marketplace order. Do not proceed with pickup.",
                VendorOrderStatus.Completed=>"The marketplace order has been marked complete.",
                _=>$"Marketplace order status changed to {request.Status}."
            };
            await notifications.Publish(runnerId,NotificationType.ErrandUpdate,
                request.Status==VendorOrderStatus.ReadyForPickup?"Order ready for pickup":"Marketplace order update",
                runnerBody,order.ErrandId,ct);
        }
        return Map(order);
    }
    public async Task<MarketplaceOrderTracking> TrackOrder(Guid id,bool vendorAccess,CancellationToken ct){var order=await repository.FindOrder(id,ct)??throw new KeyNotFoundException("Order not found.");if(vendorAccess){var vendor=await Mine(ct);if(order.VendorId!=vendor.Id)throw new UnauthorizedAccessException();}else if(!current.IsInRole("Customer")||order.CustomerId!=current.UserId)throw new UnauthorizedAccessException();var errand=await errands.Find(order.ErrandId,ct)??throw new KeyNotFoundException("Delivery errand not found.");var currentStop=errand.Stops.FirstOrDefault(x=>x.Status is StopStatus.Active or StopStatus.Pending);return new(order.Id,order.Status,order.ErrandId,errand.Status,errand.Stops.Count(x=>x.Status==StopStatus.Completed),errand.Stops.Count,currentStop is null?null:new(currentStop.Id,currentStop.Sequence,currentStop.Type,currentStop.Address,currentStop.Location.Latitude,currentStop.Location.Longitude,currentStop.Instructions,currentStop.Status,currentStop.CompletedAt),errand.RunnerId,order.UpdatedAt);}
    public async Task<VendorAnalytics> Analytics(CancellationToken ct)=>await repository.Analytics((await Mine(ct)).Id,ct);
    private async Task<(Vendor Vendor,List<(VendorProduct Product,int Quantity,decimal UnitPrice)> Selected,PricingQuote Quote)> Prepare(PlaceVendorOrder request,CancellationToken ct)
    {
        if(request.Items is null||request.Items.Count is <1 or >50)throw new DomainException("An order requires between 1 and 50 products.");
        if(request.Items.GroupBy(x=>x.ProductId).Any(x=>x.Count()>1)||request.Items.Any(x=>x.Quantity is <1 or >100))throw new DomainException("Products must be unique and quantities must be between 1 and 100.");
        _=new GeoPoint(request.Latitude,request.Longitude);
        var vendor=await repository.FindVendor(request.VendorId,ct)??throw new KeyNotFoundException("Vendor not found.");
        if(!vendor.IsActive)throw new DomainException("Vendor is not accepting orders.");
        var selected=new List<(VendorProduct Product,int Quantity,decimal UnitPrice)>();
        foreach(var line in request.Items)
        {
            var product=await repository.FindProduct(line.ProductId,ct)??throw new KeyNotFoundException("Product not found.");
            if(product.VendorId!=vendor.Id)throw new DomainException("All products must belong to the selected vendor.");
            if(!product.IsAvailable||product.StockQuantity<line.Quantity)throw new DomainException($"{product.Name} does not have enough stock.");
            var promotion=await engagement.ActivePromotion(product.Id,clock.UtcNow,ct);
            var effectivePrice=promotion is not null&&promotion.PromotionalPrice<product.Price?promotion.PromotionalPrice:product.Price;
            selected.Add((product,line.Quantity,effectivePrice));
        }
        var category=vendor.Type==VendorType.Grocery?ErrandCategory.Grocery:ErrandCategory.FoodDelivery;
        var route=new[]{new PricingPoint(vendor.Latitude,vendor.Longitude),new PricingPoint(request.Latitude,request.Longitude)};
        var quote=pricing.Quote(new(category,route,0,PackageKind.Perishable,clock.UtcNow));
        return(vendor,selected,quote);
    }
    private async Task<Vendor> Mine(CancellationToken ct){RequireVendor();return await repository.FindForOwner(current.UserId,ct)??throw new KeyNotFoundException("Vendor profile not found.");}private void RequireVendor(){if(!current.IsInRole("Vendor"))throw new UnauthorizedAccessException();}
    private void RequireCustomer(){if(!current.IsInRole("Customer"))throw new UnauthorizedAccessException();}
    private static int Pages(int total,int size)=>total==0?0:(int)Math.Ceiling(total/(double)size);private static VendorDetails Map(Vendor x)=>new(x.Id,x.Name,x.Type,x.Address,x.Latitude,x.Longitude,x.IsActive,x.CreatedAt,x.LogoData is null?null:$"/api/v1/marketplace/vendors/{x.Id}/logo",x.BannerData is null?null:$"/api/v1/marketplace/vendors/{x.Id}/banner",x.IsApproved);private static VendorProductDetails Map(VendorProduct x)=>new(x.Id,x.VendorId,x.Name,x.Description,x.Price,x.Currency,x.ImageData is not null?$"/api/v1/marketplace/products/{x.Id}/image":x.ImageUrl,x.StockQuantity,x.IsAvailable,x.UpdatedAt,x.Department,x.PackageDescription,x.EtaMinMinutes,x.EtaMaxMinutes);private static VendorOrderDetails Map(VendorOrder x)=>new(x.Id,x.VendorId,x.CustomerId,x.ErrandId,x.DeliveryAddress,x.Subtotal,x.DeliveryFee,x.Total,x.Currency,x.Notes,x.Status,x.Items.Select(i=>new VendorOrderItemDetails(i.ProductId,i.ProductName,i.Quantity,i.UnitPrice,i.Quantity*i.UnitPrice)).ToList(),x.CreatedAt);
}
