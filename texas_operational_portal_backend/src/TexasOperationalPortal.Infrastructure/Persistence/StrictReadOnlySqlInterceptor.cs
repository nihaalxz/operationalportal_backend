using System;
using System.Data.Common;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace TexasOperationalPortal.Infrastructure.Persistence;

/// <summary>
/// Enforces read-only SQL execution at the EF Core DbCommand layer.
/// Rejects INSERT, UPDATE, DELETE, MERGE, DDL, and stored-procedure calls before execution.
/// </summary>
public sealed class StrictReadOnlySqlInterceptor : DbCommandInterceptor
{
    private static readonly Regex CommentsRegex =
        new(@"(--[^\r\n]*|/\*[\s\S]*?\*/)", RegexOptions.Compiled);

    private static readonly Regex StringLiteralsRegex =
        new(@"'([^']|'')*'", RegexOptions.Compiled);

    private static readonly Regex BracketedIdentifiersRegex =
        new(@"\[[^\]]+\]", RegexOptions.Compiled);

    private static readonly Regex MutatingKeywordsRegex =
        new(@"(?<![A-Za-z0-9_])(INSERT|UPDATE|DELETE|MERGE|CREATE|ALTER|DROP|TRUNCATE|EXEC|EXECUTE|GRANT|REVOKE|DENY|BULK|DBCC|INTO\s+#)(?![A-Za-z0-9_])",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static bool ContainsMutatingSql(string? commandText)
    {
        if (string.IsNullOrWhiteSpace(commandText)) return false;

        var stripped = CommentsRegex.Replace(commandText, " ");
        stripped = StringLiteralsRegex.Replace(stripped, " '' ");
        stripped = BracketedIdentifiersRegex.Replace(stripped, " ");

        return MutatingKeywordsRegex.IsMatch(stripped);
    }

    private static void EnsureReadOnly(DbCommand command)
    {
        if (command.CommandType == System.Data.CommandType.StoredProcedure)
        {
            throw new InvalidOperationException("Strict read-only DbContext prohibits stored procedure execution.");
        }

        if (ContainsMutatingSql(command.CommandText))
        {
            throw new InvalidOperationException("Strict read-only DbContext rejected a mutating/DDL SQL command.");
        }
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result)
    {
        EnsureReadOnly(command);
        return base.ReaderExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        EnsureReadOnly(command);
        return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
    }

    public override InterceptionResult<int> NonQueryExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<int> result)
    {
        EnsureReadOnly(command);
        return base.NonQueryExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        EnsureReadOnly(command);
        return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
    }

    public override InterceptionResult<object> ScalarExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<object> result)
    {
        EnsureReadOnly(command);
        return base.ScalarExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<object> result,
        CancellationToken cancellationToken = default)
    {
        EnsureReadOnly(command);
        return base.ScalarExecutingAsync(command, eventData, result, cancellationToken);
    }
}
