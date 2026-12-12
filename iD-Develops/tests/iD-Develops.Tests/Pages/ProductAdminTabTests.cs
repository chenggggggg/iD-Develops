using iD_Develops.Data;
using iD_Develops.Enums;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc.RazorPages;
using iD_Develops.Models;
using iD_Develops.Pages.Portal.Admin.Products;
using iD_Develops.Services;
using iD_Develops.Tests.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;

namespace iD_Develops.Tests.Pages;

public sealed class ProductAdminTabTests
{
    [Fact]
    public void BuildProductTabs_SeparatesArchivedProductsAndGroupsCurrentTypes()
    {
        var products = new[]
        {
            Product(1, CatalogProductType.Standard, CatalogProductStatus.Published),
            Product(2, CatalogProductType.Booking, CatalogProductStatus.Draft),
            Product(3, CatalogProductType.ExternalBooking, CatalogProductStatus.Published),
            Product(4, CatalogProductType.Enrollment, CatalogProductStatus.Draft),
            Product(5, CatalogProductType.Credit, CatalogProductStatus.Published),
            Product(6, CatalogProductType.FreeDownload, CatalogProductStatus.Draft),
            Product(7, CatalogProductType.Standard, CatalogProductStatus.Archived)
        };

        var tabs = IndexModel.BuildProductTabs(products).ToDictionary(tab => tab.Key);

        Assert.Equal([1, 2, 3, 4, 5, 6], tabs[ProductAdminTab.AllKey].Products.Select(product => product.Id));
        Assert.Equal([1], tabs["standard"].Products.Select(product => product.Id));
        Assert.Equal([2, 3], tabs["booking"].Products.Select(product => product.Id));
        Assert.Equal([4], tabs["signup"].Products.Select(product => product.Id));
        Assert.Equal([5], tabs["credit"].Products.Select(product => product.Id));
        Assert.Equal([6], tabs["free-download"].Products.Select(product => product.Id));
        Assert.Equal([7], tabs[ProductAdminTab.ArchivedKey].Products.Select(product => product.Id));
    }

    [Theory]
    [InlineData("ARCHIVED", "archived")]
    [InlineData("booking", "booking")]
    [InlineData("unknown", "all")]
    [InlineData(null, "all")]
    public void NormalizeTabKey_OnlyAllowsKnownProductTabs(string? requestedTab, string expectedTab)
    {
        Assert.Equal(expectedTab, IndexModel.NormalizeTabKey(requestedTab));
    }

    [Fact]
    public async Task ArchiveAndRestore_MoveProductBetweenCurrentAndArchivedTabs()
    {
        using var factory = new SqliteTestDbFactory();
        await using var dbContext = factory.CreateDbContext();
        var product = Product(0, CatalogProductType.Booking, CatalogProductStatus.Published);
        dbContext.CatalogProducts.Add(product);
        await dbContext.SaveChangesAsync();

        var model = CreateModel(new CatalogProductService(dbContext), dbContext);
        var archiveResult = Assert.IsType<RedirectToPageResult>(
            await model.OnPostArchiveAsync(product.Id, "booking", CancellationToken.None));

        Assert.Equal("booking", archiveResult.RouteValues!["tab"]);
        dbContext.ChangeTracker.Clear();
        Assert.Equal(
            CatalogProductStatus.Archived,
            (await dbContext.CatalogProducts.SingleAsync(item => item.Id == product.Id)).Status);

        var restoreResult = Assert.IsType<RedirectToPageResult>(
            await model.OnPostRestoreAsync(product.Id, "archived", CancellationToken.None));

        Assert.Equal("archived", restoreResult.RouteValues!["tab"]);
        dbContext.ChangeTracker.Clear();
        Assert.Equal(
            CatalogProductStatus.Draft,
            (await dbContext.CatalogProducts.SingleAsync(item => item.Id == product.Id)).Status);
    }

    [Theory]
    [InlineData("standard", "PortalProductEdit")]
    [InlineData("free-download", "PortalFreeDownloadsEdit")]
    public async Task CreationReplayKeepsTheFirstProductAndItsEditorDestination(string template, string route)
    {
        using var factory = new SqliteTestDbFactory();
        await using var db = factory.CreateDbContext();
        var model = CreateModel(new CatalogProductService(db), db);
        var request = Guid.NewGuid();
        var first = Assert.IsType<RedirectToRouteResult>(await model.OnPostCreateAsync(template, request, CancellationToken.None));
        var replay = Assert.IsType<RedirectToRouteResult>(await model.OnPostCreateAsync("booking", request, CancellationToken.None));
        Assert.Equal(route, first.RouteName);
        Assert.Equal(route, replay.RouteName);
        Assert.Equal(1, await db.CatalogProducts.CountAsync());
    }

    [Fact]
    public async Task GetReusesAFailedCreationIntentAndKeepsTheSelectedTab()
    {
        using var factory = new SqliteTestDbFactory();
        await using var db = factory.CreateDbContext();
        var model = CreateModel(new CatalogProductService(db), db);
        var request = Guid.NewGuid();
        model.TempData["ProductCreationRetryId"] = request.ToString();
        await model.OnGetAsync("booking", CancellationToken.None);
        Assert.Equal(request, model.CreationRequestId);
        Assert.Equal("booking", model.ActiveTabKey);
    }

    [Fact]
    public async Task CreationRequiresAnIdentifiedStaffAccountAndARequestId()
    {
        using var factory = new SqliteTestDbFactory();
        await using var db = factory.CreateDbContext();
        var model = CreateModel(new CatalogProductService(db), db);
        Assert.IsType<RedirectToPageResult>(await model.OnPostCreateAsync("standard", Guid.Empty, CancellationToken.None));
        model.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity());
        Assert.IsType<ForbidResult>(await model.OnPostCreateAsync("standard", Guid.NewGuid(), CancellationToken.None));
        Assert.Equal(0, await db.CatalogProducts.CountAsync());
    }

    private static CatalogProduct Product(int id, CatalogProductType type, CatalogProductStatus status)
        => new()
        {
            Id = id,
            Name = $"Product {id}",
            Slug = $"product-{id}",
            ProductType = type,
            Status = status
        };

    private static IndexModel CreateModel(ICatalogProductService service, ApplicationDbContext db)
    {
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "test-admin")], "test"))
        };
        return new(service, new CatalogProductTemplateService(), new CatalogProductCreationService(db, service))
        {
            PageContext = new PageContext { HttpContext = context },
            TempData = new TempDataDictionary(context, new TestTempDataProvider())
        };
    }

    private sealed class TestTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context)
            => new Dictionary<string, object>();

        public void SaveTempData(HttpContext context, IDictionary<string, object> values)
        {
        }
    }
}
