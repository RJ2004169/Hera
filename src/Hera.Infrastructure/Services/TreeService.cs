using System.Data.Common;
using Hera.Core.Metadata;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Hera.Infrastructure.Services;

/// <summary>
/// Hierarchy for tree entities — the Chart of Accounts being the case that forced it.
///
/// Stored as an adjacency list: each row carries <c>parent_id</c> pointing at another row in
/// the same table. Subtree reads use a recursive query rather than a stored path column,
/// because a path has to be rewritten for every descendant whenever a node moves, and a
/// half-finished rewrite silently detaches records from their parent. Charts of accounts are
/// shallow, so the recursion is cheap and reorganising stays safe.
/// </summary>
public class TreeService
{
    private readonly HeraDbContext _context;

    public TreeService(HeraDbContext context)
    {
        _context = context;
    }

    /// <summary>
    /// Checks a proposed parent before a write.
    ///
    /// Two ways a tree gets corrupted: pointing at a parent that does not exist, and creating
    /// a cycle. A cycle is the dangerous one — every recursive query over the tree then runs
    /// forever, so it has to be impossible rather than merely discouraged.
    /// Returns an error message, or null when the parent is acceptable.
    /// </summary>
    public async Task<string?> ValidateParentAsync(
        EntityDefinition entity,
        Guid? recordId,
        Guid? parentId)
    {
        if (!entity.IsTree || parentId == null) return null;

        if (recordId.HasValue && parentId.Value == recordId.Value)
        {
            return "A record cannot be its own parent.";
        }

        if (!await ExistsAsync(entity, parentId.Value))
        {
            return "The chosen parent does not exist.";
        }

        // Walking up from the proposed parent must never arrive back at this record.
        if (recordId.HasValue && await IsDescendantAsync(entity, parentId.Value, recordId.Value))
        {
            return "That parent sits underneath this record, which would create a loop.";
        }

        return null;
    }

    private async Task<bool> ExistsAsync(EntityDefinition entity, Guid id)
    {
        await using var command = CreateCommand(
            $"SELECT 1 FROM \"{entity.TableName}\" WHERE \"id\" = @id LIMIT 1");
        AddParameter(command, "id", id);
        return await command.ExecuteScalarAsync() != null;
    }

    /// <summary>Whether <paramref name="candidateId"/> sits anywhere below <paramref name="ancestorId"/>.</summary>
    private async Task<bool> IsDescendantAsync(
        EntityDefinition entity,
        Guid candidateId,
        Guid ancestorId)
    {
        // Walks upward from the candidate. The depth guard is a safety net: if a cycle
        // already exists in the data, this must still terminate rather than hang.
        var sql = $"""
            WITH RECURSIVE ancestry AS (
                SELECT "id", "parent_id", 1 AS depth
                FROM "{entity.TableName}"
                WHERE "id" = @candidate
                UNION ALL
                SELECT t."id", t."parent_id", a.depth + 1
                FROM "{entity.TableName}" t
                JOIN ancestry a ON t."id" = a."parent_id"
                WHERE a.depth < 100
            )
            SELECT 1 FROM ancestry WHERE "id" = @ancestor LIMIT 1
            """;

        await using var command = CreateCommand(sql);
        AddParameter(command, "candidate", candidateId);
        AddParameter(command, "ancestor", ancestorId);

        return await command.ExecuteScalarAsync() != null;
    }

    /// <summary>
    /// Every id at or below a node. This is the query a financial report leans on — "total
    /// everything under Revenue" — which is why the storage choice was made for read
    /// correctness rather than write convenience.
    /// </summary>
    public async Task<List<Guid>> GetSubtreeIdsAsync(EntityDefinition entity, Guid rootId)
    {
        var sql = $"""
            WITH RECURSIVE subtree AS (
                SELECT "id", 1 AS depth
                FROM "{entity.TableName}"
                WHERE "id" = @root
                UNION ALL
                SELECT t."id", s.depth + 1
                FROM "{entity.TableName}" t
                JOIN subtree s ON t."parent_id" = s."id"
                WHERE s.depth < 100
            )
            SELECT "id" FROM subtree
            """;

        await using var command = CreateCommand(sql);
        AddParameter(command, "root", rootId);

        var ids = new List<Guid>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            ids.Add(reader.GetGuid(0));
        }
        return ids;
    }

    private DbCommand CreateCommand(string sql)
    {
        var connection = _context.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
        {
            connection.Open();
        }

        var command = connection.CreateCommand();
        command.CommandText = sql;

        var transaction = _context.Database.CurrentTransaction;
        if (transaction != null)
        {
            command.Transaction = transaction.GetDbTransaction();
        }

        return command;
    }

    private static void AddParameter(DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }
}
