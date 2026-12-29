using ErrandRuns.Application;
using ErrandRuns.Domain.Common;
using ErrandRuns.Domain.Errands;
using ErrandRuns.Domain.Vendors;
using ErrandRuns.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace ErrandRuns.Api;

internal static class ErrandImageEndpoints
{
    public static void MapUpload(WebApplication app)
    {
        app.MapPost("/api/v1/errands/{errandId:guid}/images", async (Guid errandId, HttpRequest request,
            ICurrentUser actor, IClock clock, ErrandRunsDbContext db, CancellationToken ct) =>
        {
            var errand = await db.Errands.AsNoTracking().Where(x => x.Id == errandId)
                .Select(x => new { x.CustomerId, x.RunnerId }).SingleOrDefaultAsync(ct)
                ?? throw new KeyNotFoundException("Errand was not found.");
            if (actor.UserId != errand.CustomerId && actor.UserId != errand.RunnerId)
                throw new UnauthorizedAccessException();
            if (!request.HasFormContentType) throw new ArgumentException("Use multipart/form-data to upload an errand image.");
            var form = await request.ReadFormAsync(ct);
            var file = form.Files.GetFile("image") ?? throw new ArgumentException("An image is required.", "image");
            var upload = await ProfilePictureValidator.Read(file, ct, "Errand image");

            var image = new ErrandImage(Guid.NewGuid(), errandId, upload.Data, upload.ContentType, clock.UtcNow);
            db.ErrandImages.Add(image);
            await db.SaveChangesAsync(ct);
            return Results.Json(new { image.Id, image.ErrandId, image.CreatedAt }, statusCode: StatusCodes.Status201Created);
        }).WithTags("Errands").WithSummary("Attach an image to an errand as its customer or assigned runner")
            .Accepts<IFormFile>("multipart/form-data").RequireAuthorization();
    }

    public static void MapAdmin(RouteGroupBuilder api)
    {
        var images = api.MapGroup("/errands/{errandId:guid}/images").RequireAuthorization(AdminPermissions.ErrandsRead);
        images.MapGet("/{imageId:guid}", async (Guid errandId, Guid imageId, HttpContext http,
            ErrandRunsDbContext db, CancellationToken ct) =>
        {
            var image = await db.ErrandImages.AsNoTracking().Where(x => x.ErrandId == errandId && x.Id == imageId)
                .Select(x => new { x.Data, x.ContentType }).SingleOrDefaultAsync(ct);
            return image is null ? Results.NotFound() : Image(http, image.Data, image.ContentType);
        });
        images.MapGet("/products/{productId:guid}", async (Guid errandId, Guid productId, HttpContext http,
            ErrandRunsDbContext db, CancellationToken ct) =>
        {
            var image = await Products(db, errandId).Where(x => x.Id == productId && x.ImageData != null && x.ImageContentType != null)
                .Select(x => new { Data = x.ImageData!, ContentType = x.ImageContentType! }).SingleOrDefaultAsync(ct);
            return image is null ? Results.NotFound() : Image(http, image.Data, image.ContentType);
        });
    }

    public static async Task<IReadOnlyList<AdminErrandImage>> List(ErrandRunsDbContext db, Guid errandId, CancellationToken ct)
    {
        var prefix = $"/api/v1/admin/errands/{errandId:D}/images";
        var attached = await db.ErrandImages.AsNoTracking().Where(x => x.ErrandId == errandId)
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).Select(x => new { x.Id, x.CreatedAt }).ToListAsync(ct);
        var products = await Products(db, errandId)
            .Where(x => (x.ImageData != null && x.ImageContentType != null) || x.ImageUrl != null)
            .OrderBy(x => x.Name).ThenBy(x => x.Id)
            .Select(x => new { x.Id, x.Name, x.ImageUrl, HasImage = x.ImageData != null && x.ImageContentType != null })
            .ToListAsync(ct);
        var images = attached.Select(x => new AdminErrandImage(x.Id, "Attachment", $"{prefix}/{x.Id:D}", null, x.CreatedAt))
            .ToList();
        foreach (var product in products)
        {
            var url = product.HasImage ? $"{prefix}/products/{product.Id:D}" : WebImageUrl(product.ImageUrl);
            if (url is not null) images.Add(new(product.Id, "Product", url, product.Name, null));
        }
        return images;
    }

    private static IQueryable<VendorProduct> Products(ErrandRunsDbContext db, Guid errandId)
    {
        var orderedIds = db.VendorOrders.Where(x => x.ErrandId == errandId).SelectMany(x => x.Items).Select(x => x.ProductId);
        return db.VendorProducts.AsNoTracking().Where(x => orderedIds.Contains(x.Id));
    }

    private static string? WebImageUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" ? uri.AbsoluteUri : null;

    private static IResult Image(HttpContext http, byte[] data, string contentType)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        http.Response.Headers.XContentTypeOptions = "nosniff";
        return Results.File(data, contentType);
    }
}

public sealed record AdminErrandImage(Guid Id, string Kind, string Url, string? Caption, DateTimeOffset? CreatedAt);
