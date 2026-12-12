using iD_Develops.Data;
using iD_Develops.Enums;
using iD_Develops.Models;
using iD_Develops.Services;
using iD_Develops.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace iD_Develops.Tests.Services;

public sealed class CatalogProductCreationTests
{
    private static CatalogProduct Template(string key = "standard") => new CatalogProductTemplateService().CreateProduct(key)!;
    private static CatalogProductCreationService Service(ApplicationDbContext db) => new(db, new CatalogProductService(db));

    [Fact]
    public async Task ReplayReturnsTheFirstProductEvenAfterRenameArchiveOrAnotherTemplateSelection()
    {
        using var factory = new SqliteTestDbFactory();
        await using var db = factory.CreateDbContext();
        var request = Guid.NewGuid();
        var product = await Service(db).CreateAsync(Template(), "staff-one", request);
        product.Name = "Renamed product";
        product.Slug = "renamed-product";
        product.Status = CatalogProductStatus.Archived;
        await db.SaveChangesAsync();

        var replay = await Service(db).CreateAsync(Template("booking"), "staff-one", request);
        Assert.Equal(product.Id, replay.Id);
        Assert.Equal("Renamed product", replay.Name);
        Assert.Equal(CatalogProductStatus.Archived, replay.Status);
        Assert.Equal(1, await db.CatalogProducts.CountAsync());
    }

    [Fact]
    public async Task NewIntentAndAnotherStaffAccountCanCreateIndependentProducts()
    {
        using var factory = new SqliteTestDbFactory();
        await using var db = factory.CreateDbContext();
        var request = Guid.NewGuid();
        var first = await Service(db).CreateAsync(Template(), "staff-one", request);
        var second = await Service(db).CreateAsync(Template(), "staff-one", Guid.NewGuid());
        var otherStaff = await Service(db).CreateAsync(Template(), "staff-two", request);
        Assert.NotEqual(first.Id, second.Id);
        Assert.NotEqual(first.Id, otherStaff.Id);
        Assert.Equal(3, await db.CatalogProducts.Select(product => product.CreationRequestKey).Distinct().CountAsync());
    }

    [Theory]
    [InlineData("booking")]
    [InlineData("signup")]
    [InlineData("credit")]
    [InlineData("free-download")]
    public async Task EveryTemplateUsesTheSameReplayProtection(string template)
    {
        using var factory = new SqliteTestDbFactory();
        await using var db = factory.CreateDbContext();
        var request = Guid.NewGuid();
        var first = await Service(db).CreateAsync(Template(template), "staff-one", request);
        var replay = await Service(db).CreateAsync(Template(template), "staff-one", request);
        Assert.Equal(first.Id, replay.Id);
        Assert.Equal(1, await db.CatalogProducts.CountAsync());
    }

    [Fact]
    public async Task ConcurrentWinnerIsReturnedAndFailedInsertsDoNotPoisonTheNextCreation()
    {
        using var factory = new SqliteTestDbFactory();
        var raced = false;
        var interceptor = new BeforeSave(async db =>
        {
            if (raced) return;
            var attempt = db.ChangeTracker.Entries<CatalogProduct>().Single(entry => entry.State == EntityState.Added).Entity;
            raced = true;
            await using var competing = factory.CreateDbContext();
            competing.CatalogProducts.Add(new CatalogProduct { Name = "Concurrent winner", Slug = "concurrent-winner", CreationRequestKey = attempt.CreationRequestKey });
            await competing.SaveChangesAsync();
        });
        await using var db = factory.CreateDbContext(options => options.AddInterceptors(interceptor));
        var winner = await Service(db).CreateAsync(Template(), "staff-one", Guid.NewGuid());
        Assert.True(raced);
        Assert.Equal("Concurrent winner", winner.Name);
        Assert.DoesNotContain(db.ChangeTracker.Entries(), entry => entry.State == EntityState.Added);
        await Service(db).CreateAsync(Template(), "staff-one", Guid.NewGuid());
        Assert.Equal(2, await db.CatalogProducts.CountAsync());
    }

    [Fact]
    public async Task FailedSaveCanBeRetriedWithTheSameRequest()
    {
        using var factory = new SqliteTestDbFactory();
        var fail = true;
        var interceptor = new BeforeSave(_ =>
        {
            if (fail) { fail = false; throw new DbUpdateException("Simulated unavailable write"); }
            return Task.CompletedTask;
        });
        await using var db = factory.CreateDbContext(options => options.AddInterceptors(interceptor));
        var request = Guid.NewGuid();
        await Assert.ThrowsAsync<DbUpdateException>(() => Service(db).CreateAsync(Template(), "staff-one", request));
        var retry = await Service(db).CreateAsync(Template(), "staff-one", request);
        Assert.True(retry.Id > 0);
        Assert.Equal(1, await db.CatalogProducts.CountAsync());
    }

    [Fact]
    public async Task EmptyRequestIsRejectedAndLegacyNullKeysRemainUsable()
    {
        using var factory = new SqliteTestDbFactory();
        await using var db = factory.CreateDbContext();
        await Assert.ThrowsAsync<ArgumentException>(() => Service(db).CreateAsync(Template(), "staff-one", Guid.Empty));
        await Assert.ThrowsAsync<ArgumentException>(() => Service(db).CreateAsync(Template(), "", Guid.NewGuid()));
        await new CatalogProductService(db).CreateProductAsync(Template());
        await new CatalogProductService(db).CreateProductAsync(Template());
        Assert.Equal(2, await db.CatalogProducts.CountAsync(product => product.CreationRequestKey == null));
    }

    private sealed class BeforeSave(Func<ApplicationDbContext, Task> action) : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await action((ApplicationDbContext)eventData.Context!);
            return result;
        }
    }
}
