using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Orbit.Application;
using Orbit.Core;

namespace Orbit.Infrastructure;

public sealed class SimulationStore(string path) : IStore
{
    private sealed class Entry
    {
        public int Id { get; set; }
        public required string Payload { get; set; }
    }

    private sealed class Database(string file) : DbContext
    {
        public DbSet<Entry> Entries => Set<Entry>();
        protected override void OnConfiguring(DbContextOptionsBuilder options) =>
            options.UseSqlite(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
    }

    public async Task<Snapshot> LoadAsync(CancellationToken token)
    {
        await using var db = new Database(path);
        await db.Database.EnsureCreatedAsync(token);
        var row = await db.Entries.SingleOrDefaultAsync(token);
        if (row is null)
            return new Snapshot(0, [
                new("direct", "原版生存服", Mode.Direct),
                new("mcdr", "Fabric 技术服", Mode.Mcdr)
            ]);
        return JsonSerializer.Deserialize<Snapshot>(row.Payload) ?? throw new InvalidDataException();
    }

    public async Task SaveAsync(Snapshot state, CancellationToken token)
    {
        await using var db = new Database(path);
        var row = await db.Entries.SingleOrDefaultAsync(token);
        var payload = JsonSerializer.Serialize(state);
        if (row is null) db.Add(new Entry { Id = 1, Payload = payload });
        else row.Payload = payload;
        await db.SaveChangesAsync(token);
    }
}
