using System.Data;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using Microsoft.Data.SqlClient;

namespace CMSAPI.Data.Services;

/// <summary>
/// Reads the bot's dbo.llm_call_log with one bounded SELECT (by time and by row count). The table belongs to the bot
/// (Whatsapp-Webhook sql/schema.sql); nothing is ever written.
/// </summary>
public class SqlBotCallLogStore : IBotCallLogStore
{
    private const int InvalidObjectName = 208;   // the table does not exist (yet) in this database

    private readonly string _connectionString;

    public SqlBotCallLogStore(WhatsAppBotConnection connection)
    {
        _connectionString = connection.ConnectionString;
    }

    public async Task<BotCallLogRead> RecentAsync(int hours, int maxRows)
    {
        var result = new BotCallLogRead();
        try
        {
            await using var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandTimeout = 30;
            cmd.CommandText =
                "SELECT TOP (@limit) created_at, task, ok, provider, fell_back, total_ms, attempts_json " +
                "FROM dbo.llm_call_log WHERE created_at >= DATEADD(hour, -@hours, SYSUTCDATETIME()) ORDER BY created_at DESC";
            cmd.Parameters.Add("@limit", SqlDbType.Int).Value = maxRows + 1;   // one more than we keep, to know it was cut
            cmd.Parameters.Add("@hours", SqlDbType.Int).Value = hours;
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                if (result.Rows.Count == maxRows) { result.Truncated = true; break; }
                result.Rows.Add(new BotCallLogRow
                {
                    CreatedAt = DateTime.SpecifyKind(r.GetDateTime(0), DateTimeKind.Utc),
                    Task = r.GetString(1),
                    Ok = r.GetBoolean(2),
                    Provider = r.IsDBNull(3) ? null : r.GetString(3),
                    FellBack = r.GetBoolean(4),
                    TotalMs = r.GetInt32(5),
                    AttemptsJson = r.IsDBNull(6) ? null : r.GetString(6),
                });
            }
        }
        catch (SqlException ex) when (ex.Number == InvalidObjectName)
        {
            return new BotCallLogRead { TableMissing = true };
        }
        catch (SqlException ex)
        {
            throw new WhatsAppBotUnavailableException("The WhatsApp bot's call log could not be read: " + ex.Message, ex);
        }
        catch (InvalidOperationException ex)
        {
            throw new WhatsAppBotUnavailableException("The WhatsApp bot's database is not set up for the CMS: " + ex.Message, ex);
        }
        return result;
    }
}
