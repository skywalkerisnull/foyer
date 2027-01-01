using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Prospera.Server.Data;

/// <summary>A category whose bills one person keeps off their own calendar. What is hidden is kept, and not what shows, so a new category shows until they say otherwise.</summary>
public sealed class CalendarHiddenCategoryEntity
{
    public Guid PersonId { get; set; }
    public Guid CategoryId { get; set; }
}

internal sealed class CalendarHiddenCategoryConfiguration : IEntityTypeConfiguration<CalendarHiddenCategoryEntity>
{
    public void Configure(EntityTypeBuilder<CalendarHiddenCategoryEntity> e)
    {
        e.ToTable("calendar_hidden_categories");
        e.HasKey(h => new { h.PersonId, h.CategoryId });
        e.Property(h => h.PersonId).HasColumnName("person_id");
        e.Property(h => h.CategoryId).HasColumnName("category_id");
        e.HasOne<PersonEntity>().WithMany().HasForeignKey(h => h.PersonId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<CategoryEntity>().WithMany().HasForeignKey(h => h.CategoryId).OnDelete(DeleteBehavior.Cascade);
    }
}
