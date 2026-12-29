using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Orbit.Application;
using Orbit.Core;
using System.Text.Json;

namespace Orbit.Infrastructure;

public sealed class ServerRegistry(string path) : IServerRegistry
{
    private sealed class Row
    {
        public required string Id { get; init; }
        public required string Profile { get; set; }
        public bool Active { get; set; }
    }

    private sealed class RegistryDb(string path) : DbContext
    {
        public DbSet<Row> Servers => Set<Row>();
        protected override void OnConfiguring(DbContextOptionsBuilder options) =>
            options.UseSqlite(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
    }

    public async Task<IReadOnlyList<(ServerProfile Profile, bool Interrupted)>> ReadAsync(CancellationToken token)
    {
        await using var db = new RegistryDb(path);
        await db.Database.EnsureCreatedAsync(token);
        var rows = await db.Servers.ToListAsync(token);
        return rows.Select(row => (JsonSerializer.Deserialize<ServerProfile>(row.Profile)
            ?? throw new InvalidDataException(), row.Active)).ToList();
    }

    public async Task SaveAsync(ServerProfile profile, bool active, CancellationToken token)
    {
        await using var db = new RegistryDb(path);
        // MCDR start_command can include secrets. Resolve it from the approved config when needed.
        if (profile.Mode == Mode.Mcdr) profile = profile with { Entry = "" };
        var row = new Row { Id = profile.Id, Profile = JsonSerializer.Serialize(profile), Active = active };
        if (await db.Servers.AnyAsync(x => x.Id == profile.Id, token)) db.Update(row);
        else db.Add(row);
        await db.SaveChangesAsync(token);
    }
}
