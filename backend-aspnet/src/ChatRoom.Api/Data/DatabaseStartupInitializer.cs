using Microsoft.EntityFrameworkCore;

namespace ChatRoom.Api.Data;

public static class DatabaseStartupInitializer
{
    public static async Task InitializeAsync(AppDbContext db, CancellationToken ct = default)
    {
        var knownMigrations = db.Database.GetMigrations().ToArray();
        if (knownMigrations.Length == 0)
            throw new InvalidOperationException("No EF Core migrations were found. Refusing to start database seeding.");

        var pending = (await db.Database.GetPendingMigrationsAsync(ct)).ToArray();
        if (pending.Length > 0)
        {
            throw new InvalidOperationException(
                "The database has pending EF Core migrations: " + string.Join(", ", pending) +
                ". Review and apply them with `dotnet dotnet-ef database update` before starting the API.");
        }

        await SystemDataSeeder.SeedAsync(db, ct);
    }
}
