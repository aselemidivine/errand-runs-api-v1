using ErrandRuns.Domain.Common;
using ErrandRuns.Domain.Errands;
namespace ErrandRuns.Domain.Vendors;
public enum VendorType{Grocery,Restaurant}
public enum VendorOrderStatus{Placed,Accepted,Preparing,ReadyForPickup,Completed,Cancelled}
public sealed class Vendor
{
    private Vendor(){Name=Address="";}
    public Vendor(Guid id,Guid ownerId,string name,VendorType type,string address,decimal latitude,decimal longitude,DateTimeOffset now){Id=id;OwnerId=ownerId;Apply(name,type,address,latitude,longitude,true,now);CreatedAt=now;}
    public Guid Id{get;private set;} public Guid OwnerId{get;private set;} public string Name{get;private set;}=""; public VendorType Type{get;private set;} public string Address{get;private set;}=""; public decimal Latitude{get;private set;} public decimal Longitude{get;private set;} public bool IsActive{get;private set;} public DateTimeOffset CreatedAt{get;private set;} public DateTimeOffset UpdatedAt{get;private set;}
    public void Update(string name,VendorType type,string address,decimal latitude,decimal longitude,bool active,DateTimeOffset now)=>Apply(name,type,address,latitude,longitude,active,now);
    private void Apply(string name,VendorType type,string address,decimal latitude,decimal longitude,bool active,DateTimeOffset now){_=new GeoPoint(latitude,longitude);if(string.IsNullOrWhiteSpace(name)||name.Trim().Length>160)throw new DomainException("Vendor name is required and cannot exceed 160 characters.");if(string.IsNullOrWhiteSpace(address)||address.Trim().Length>500)throw new DomainException("Vendor address is required and cannot exceed 500 characters.");Name=name.Trim();Type=type;Address=address.Trim();Latitude=latitude;Longitude=longitude;IsActive=active;UpdatedAt=now;}
}
public sealed class VendorProduct
{
    private VendorProduct(){Name=Description=Currency="";}
    public VendorProduct(Guid id,Guid vendorId,string name,string? description,decimal price,string? imageUrl,int stockQuantity,DateTimeOffset now){Id=id;VendorId=vendorId;Update(name,description,price,imageUrl,stockQuantity,true,now);CreatedAt=now;}
    public Guid Id{get;private set;} public Guid VendorId{get;private set;} public string Name{get;private set;}=""; public string Description{get;private set;}=""; public decimal Price{get;private set;} public string Currency{get;private set;}="NGN"; public string? ImageUrl{get;private set;} public int StockQuantity{get;private set;} public bool IsAvailable{get;private set;} public DateTimeOffset CreatedAt{get;private set;} public DateTimeOffset UpdatedAt{get;private set;}
    public void Update(string name,string? description,decimal price,string? imageUrl,int stockQuantity,bool available,DateTimeOffset now){if(string.IsNullOrWhiteSpace(name)||name.Trim().Length>160)throw new DomainException("Product name is required and cannot exceed 160 characters.");if((description?.Trim().Length??0)>2000)throw new DomainException("Product description cannot exceed 2000 characters.");if(price<=0)throw new DomainException("Product price must be greater than zero.");if(stockQuantity<0)throw new DomainException("Stock quantity cannot be negative.");if((imageUrl?.Trim().Length??0)>2048)throw new DomainException("Product image URL is too long.");Name=name.Trim();Description=description?.Trim()??"";Price=price;ImageUrl=string.IsNullOrWhiteSpace(imageUrl)?null:imageUrl.Trim();StockQuantity=stockQuantity;IsAvailable=available&&stockQuantity>0;UpdatedAt=now;}
    public void Reserve(int quantity,DateTimeOffset now){if(!IsAvailable||quantity<1||StockQuantity<quantity)throw new DomainException($"{Name} does not have enough stock.");StockQuantity-=quantity;IsAvailable=StockQuantity>0;UpdatedAt=now;}
}
public sealed class VendorOrder
{
    private readonly List<VendorOrderItem> _items=[];private VendorOrder(){DeliveryAddress=Currency="";}
    public VendorOrder(Guid id,Guid vendorId,Guid customerId,Guid errandId,string address,decimal latitude,decimal longitude,decimal subtotal,decimal fee,string? notes,DateTimeOffset now){_=new GeoPoint(latitude,longitude);if(string.IsNullOrWhiteSpace(address)||address.Trim().Length>500)throw new DomainException("Delivery address is required and cannot exceed 500 characters.");if((notes?.Trim().Length??0)>1000)throw new DomainException("Order notes cannot exceed 1000 characters.");Id=id;VendorId=vendorId;CustomerId=customerId;ErrandId=errandId;DeliveryAddress=address.Trim();DeliveryLatitude=latitude;DeliveryLongitude=longitude;Subtotal=subtotal;DeliveryFee=fee;Notes=string.IsNullOrWhiteSpace(notes)?null:notes.Trim();Status=VendorOrderStatus.Placed;CreatedAt=UpdatedAt=now;}
    public Guid Id{get;private set;} public Guid VendorId{get;private set;} public Guid CustomerId{get;private set;} public Guid ErrandId{get;private set;} public string DeliveryAddress{get;private set;} public decimal DeliveryLatitude{get;private set;} public decimal DeliveryLongitude{get;private set;} public decimal Subtotal{get;private set;} public decimal DeliveryFee{get;private set;} public decimal Total=>Subtotal+DeliveryFee;public string Currency{get;private set;}="NGN";public string? Notes{get;private set;}public VendorOrderStatus Status{get;private set;}public DateTimeOffset CreatedAt{get;private set;}public DateTimeOffset UpdatedAt{get;private set;}public IReadOnlyList<VendorOrderItem> Items=>_items;
    public void AddItem(VendorOrderItem item)=>_items.Add(item);
    public void ChangeStatus(VendorOrderStatus status,DateTimeOffset now){var valid=(Status,status) switch{(VendorOrderStatus.Placed,VendorOrderStatus.Accepted or VendorOrderStatus.Cancelled)=>true,(VendorOrderStatus.Accepted,VendorOrderStatus.Preparing or VendorOrderStatus.Cancelled)=>true,(VendorOrderStatus.Preparing,VendorOrderStatus.ReadyForPickup)=>true,(VendorOrderStatus.ReadyForPickup,VendorOrderStatus.Completed)=>true,_=>false};if(!valid)throw new DomainException($"Order cannot move from {Status} to {status}.");Status=status;UpdatedAt=now;}
}
public sealed class VendorOrderItem
{
    private VendorOrderItem(){ProductName="";}public VendorOrderItem(Guid id,Guid productId,string name,int quantity,decimal unitPrice){Id=id;ProductId=productId;ProductName=name;Quantity=quantity;UnitPrice=unitPrice;}public Guid Id{get;private set;}public Guid ProductId{get;private set;}public string ProductName{get;private set;}public int Quantity{get;private set;}public decimal UnitPrice{get;private set;}
}
