using CaptureHub.Application.Security;
using CaptureHub.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;

namespace CaptureHub.Tests.Integration;

/// <summary>
/// One real PostgreSQL 17 container for the whole test run (spec 10: no in-memory substitute).
/// Each test gets its own freshly created database, so tests are isolated and can run in any order.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    public const string Image = "postgres:17-bookworm";

    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder(Image).Build();

    public Task InitializeAsync() => _container.StartAsync();

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    public string AdminConnectionString => _container.GetConnectionString();

    /// <summary>Creates an empty database and returns its connection string.</summary>
    public async Task<string> CreateDatabaseAsync()
    {
        var name = "t_" + Guid.NewGuid().ToString("N");
        await using (var admin = new NpgsqlConnection(AdminConnectionString))
        {
            await admin.OpenAsync();
            await using var command = admin.CreateCommand();
            command.CommandText = $"CREATE DATABASE \"{name}\"";
            await command.ExecuteNonQueryAsync();
        }

        return new NpgsqlConnectionStringBuilder(AdminConnectionString) { Database = name, Pooling = false }.ToString();
    }

    /// <summary>Creates a database with the full schema applied through the real migrations.</summary>
    public async Task<string> CreateMigratedDatabaseAsync()
    {
        var connection = await CreateDatabaseAsync();
        await using var db = NewContext(connection);
        await db.Database.MigrateAsync();
        return connection;
    }

    /// <summary>A context for the database. With an owner context the owner query filters apply to that owner; without one they match nothing.</summary>
    public static AppDbContext NewContext(string connectionString, IOwnerContext? owner = null)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        DatabaseConfiguration.Configure(options, connectionString);
        return new AppDbContext(options.Options, owner);
    }

    /// <summary>A context acting for one owner, as a request for that owner would.</summary>
    public static AppDbContext NewContextFor(string connectionString, Guid ownerId)
    {
        var owner = new OwnerContext();
        owner.Set(ownerId);
        return NewContext(connectionString, owner);
    }
}

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}
