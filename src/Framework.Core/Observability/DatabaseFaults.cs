using System.Data.Common;

namespace Framework.Observability;

/// <summary>Database failures that the alert rules watch for (docs/guides/observability-alerting.md).</summary>
public enum DatabaseFaultKind
{
    None,
    /// <summary>PostgreSQL aborted the transaction to break a deadlock (SQLSTATE 40P01).</summary>
    Deadlock,
    /// <summary>No connection became free in the pool within the connection timeout.</summary>
    PoolExhausted,
}

/// <summary>
/// Recognises deadlocks and connection pool exhaustion in an exception chain without referencing the database driver:
/// the SQLSTATE comes from <see cref="DbException.SqlState"/>, and pool exhaustion from the driver's message
/// ("The connection pool has been exhausted, ..." in Npgsql).
/// </summary>
public static class DatabaseFaults
{
    public const string DeadlockSqlState = "40P01";
    private const string PoolExhaustedMessage = "connection pool has been exhausted";

    public static DatabaseFaultKind Classify(Exception? exception)
    {
        var depth = 0;
        for (var current = exception; current is not null && depth < 16; current = current.InnerException, depth++)
        {
            if (current is DbException db && string.Equals(db.SqlState, DeadlockSqlState, StringComparison.Ordinal))
                return DatabaseFaultKind.Deadlock;
            if (current.Message.Contains(PoolExhaustedMessage, StringComparison.OrdinalIgnoreCase))
                return DatabaseFaultKind.PoolExhausted;
            if (current is AggregateException aggregate)
            {
                foreach (var inner in aggregate.InnerExceptions)
                {
                    var kind = Classify(inner);
                    if (kind != DatabaseFaultKind.None) return kind;
                }
            }
        }
        return DatabaseFaultKind.None;
    }

    /// <summary>Classifies the exception and adds one to the matching counter. Returns what was recorded.</summary>
    public static DatabaseFaultKind Record(Exception? exception)
    {
        var kind = Classify(exception);
        switch (kind)
        {
            case DatabaseFaultKind.Deadlock: FrogFrameTelemetry.DbDeadlocks.Add(1); break;
            case DatabaseFaultKind.PoolExhausted: FrogFrameTelemetry.DbPoolExhausted.Add(1); break;
        }
        return kind;
    }
}
