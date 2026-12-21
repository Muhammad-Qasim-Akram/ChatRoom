using ChatRoom.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace ChatRoom.Api.Data;

// Design-time factory used ONLY by the `dotnet ef` CLI (migrations add/script).
// At runtime the DbContext is created by DI in Program.cs instead.
// It reads only the explicit environment variable to avoid touching user-secrets
// during migration scaffolding.
public class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var workingDirectory = Directory.GetCurrentDirectory();
        var projectDirectory = File.Exists(Path.Combine(workingDirectory, "ChatRoom.Api.csproj"))
            ? workingDirectory
            : Path.Combine(workingDirectory, "src", "ChatRoom.Api");
        if (!File.Exists(Path.Combine(projectDirectory, "ChatRoom.Api.csproj")))
            projectDirectory = workingDirectory;

        var configuration = new ConfigurationBuilder()
            .SetBasePath(projectDirectory)
            .AddJsonFile("appsettings.json", optional: true)
            .AddEnvironmentVariables()
            .Build();

        var connectionString = configuration.GetConnectionString("Default");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "ConnectionStrings:Default is not set. Set the environment variable ConnectionStrings__Default.");
        }

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connectionString)
            .Options;

        return new AppDbContext(options);
    }
}
