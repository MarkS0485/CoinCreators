using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Foundry.Core.Data;

/// <summary>
/// Applies per-connection SQLite PRAGMAs that can't live in the connection string. The important one
/// is <c>busy_timeout</c>: the app runs many background writers (build, payment, update, analytics)
/// plus the request path against a single SQLite file, which allows only one writer at a time. Without
/// a busy timeout a writer that can't immediately take the write lock throws <c>SQLITE_BUSY</c>
/// ("database is locked") and aborts the cycle; with it, the writer WAITS up to the timeout for the
/// lock to free  -  turning contention into a brief stall instead of an error. WAL (enabled once at
/// startup, persisted in the file header) handles read/write concurrency; this handles writer/writer
/// contention and must be set on every connection open.
/// </summary>
public sealed class SqlitePragmaInterceptor : DbConnectionInterceptor
{
    private const string Pragmas = "PRAGMA busy_timeout=5000;";

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        Apply(connection);
        base.ConnectionOpened(connection, eventData);
    }

    public override async Task ConnectionOpenedAsync(
        DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        await ApplyAsync(connection, cancellationToken);
        await base.ConnectionOpenedAsync(connection, eventData, cancellationToken);
    }

    private static void Apply(DbConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = Pragmas;
        cmd.ExecuteNonQuery();
    }

    private static async Task ApplyAsync(DbConnection connection, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = Pragmas;
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
