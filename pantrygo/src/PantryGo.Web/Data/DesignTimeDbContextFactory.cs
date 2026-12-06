using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace PantryGo.Web.Data;

/// <summary>Used only by "dotnet ef migrations add": generating a migration needs the model, not a database connection.</summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseSqlServer("Server=design-time;Database=PantryGo", s => s.UseCompatibilityLevel(Infrastructure.DbSettings.DefaultCompatibilityLevel))
        .Options);
}
