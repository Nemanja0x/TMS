using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Tms.Domain;

namespace Tms.Infrastructure.Persistence.Postgres;

internal static class TableMap
{
    /// <summary>Jedan agregat je jedna tabela; ugnežđene liste idu u jsonb (OwnsMany + ToJson).</summary>
    public static void Map<T>(this ModelBuilder model, string table, Action<EntityTypeBuilder<T>>? configure = null) where T : Entity
    {
        var e = model.Entity<T>();
        e.ToTable(table); e.HasKey(x => x.Id);
        // Verzija je i uslov izmene u bazi: red koji je u međuvremenu promenio neko drugi se ne prepisuje.
        e.Property(x => x.Version).IsConcurrencyToken();
        configure?.Invoke(e);
    }
}
