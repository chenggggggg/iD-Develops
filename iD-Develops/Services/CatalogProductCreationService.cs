using System.Security.Cryptography;
using System.Text;
using iD_Develops.Data;
using iD_Develops.Models;
using Microsoft.EntityFrameworkCore;

namespace iD_Develops.Services;

public sealed class CatalogProductCreationService(ApplicationDbContext db, ICatalogProductService products)
{
    public async Task<CatalogProduct> CreateAsync(CatalogProduct product, string userId, Guid requestId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        if (requestId == Guid.Empty) throw new ArgumentException("A creation request is required.", nameof(requestId));
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{userId}\0{requestId:N}")));
        var existing = await db.CatalogProducts.AsNoTracking().SingleOrDefaultAsync(item => item.CreationRequestKey == key, ct);
        if (existing != null) return existing;

        var tracked = db.ChangeTracker.Entries().Select(entry => entry.Entity).ToHashSet(ReferenceEqualityComparer.Instance);
        product.CreationRequestKey = key;
        try
        {
            return await products.CreateProductAsync(product, ct);
        }
        catch (DbUpdateException)
        {
            // A concurrent replay can lose the unique-key race after its initial read.
            // Detach only this attempt's inserts before resolving the committed winner.
            foreach (var entry in db.ChangeTracker.Entries().Where(entry => entry.State == EntityState.Added && !tracked.Contains(entry.Entity)).ToArray())
                entry.State = EntityState.Detached;
            existing = await db.CatalogProducts.AsNoTracking().SingleOrDefaultAsync(item => item.CreationRequestKey == key, ct);
            if (existing != null) return existing;
            throw;
        }
    }
}
