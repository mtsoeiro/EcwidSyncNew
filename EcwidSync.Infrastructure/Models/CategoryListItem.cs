namespace EcwidSync.Infrastructure.Models
{
    public sealed record CategoryListItem(
     int Id,
     int? ParentId,
     string Name,
     bool Enabled,
     int ProductCount,
     DateTime? Updated
 );
}
