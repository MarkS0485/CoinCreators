using Microsoft.EntityFrameworkCore;

namespace Foundry.Core.Data;

/// <summary>
/// Small helpers for classifying database exceptions provider-specifically. The app runs on SQLite;
/// a unique/PK/check violation surfaces as a <see cref="Microsoft.Data.Sqlite.SqliteException"/> with
/// the primary result code <c>SQLITE_CONSTRAINT</c> (19) wrapped in a <see cref="DbUpdateException"/>.
/// Used to turn "lost a uniqueness race" into a graceful retry / idempotent no-op rather than a 500.
/// </summary>
internal static class DbErrors
{
    /// <summary>True when the failed save was a constraint (unique/PK/check) violation.</summary>
    public static bool IsUniqueViolation(DbUpdateException ex)
        => ex.InnerException is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 19 };
}
