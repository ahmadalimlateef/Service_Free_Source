using Microsoft.Data.SqlClient;
using OFACSdnService.Models;

namespace OFACSdnService;

public class DatabaseHelper(string connectionString)
{
    public async Task EnsureTablesAsync()
    {
        const string sql = """
            IF OBJECT_ID('SdnPlaceOfBirths',  'U') IS NOT NULL DROP TABLE SdnPlaceOfBirths;
            IF OBJECT_ID('SdnDateOfBirths',   'U') IS NOT NULL DROP TABLE SdnDateOfBirths;
            IF OBJECT_ID('SdnNationalities',  'U') IS NOT NULL DROP TABLE SdnNationalities;
            IF OBJECT_ID('SdnIds',            'U') IS NOT NULL DROP TABLE SdnIds;
            IF OBJECT_ID('SdnAddresses',      'U') IS NOT NULL DROP TABLE SdnAddresses;
            IF OBJECT_ID('SdnAkas',           'U') IS NOT NULL DROP TABLE SdnAkas;
            IF OBJECT_ID('SdnPrograms',       'U') IS NOT NULL DROP TABLE SdnPrograms;
            IF OBJECT_ID('SdnEntries',        'U') IS NOT NULL DROP TABLE SdnEntries;

            IF OBJECT_ID('tbl_goBAL_data', 'U') IS NULL
            CREATE TABLE tbl_goBAL_data (
                Id           INT IDENTITY PRIMARY KEY,
                ListType     NVARCHAR(MAX),
                Uid          NVARCHAR(MAX),
                FullName     NVARCHAR(MAX),
                SdnType      NVARCHAR(MAX),
                Program      NVARCHAR(MAX),
                Title        NVARCHAR(MAX),
                IdDetails    NVARCHAR(MAX),
                Alias        NVARCHAR(MAX),
                DateOfBirth  NVARCHAR(MAX),
                PlaceOfBirth NVARCHAR(MAX),
                Address      NVARCHAR(MAX),
                Nationality  NVARCHAR(MAX),
                Citizenship  NVARCHAR(MAX),
                VesselDetails NVARCHAR(MAX),
                Remarks      NVARCHAR(MAX),
                LastImported DATETIME2 DEFAULT GETDATE()
            );

            ALTER TABLE tbl_goBAL_data ALTER COLUMN ListType     NVARCHAR(MAX);
            ALTER TABLE tbl_goBAL_data ALTER COLUMN Uid          NVARCHAR(MAX);
            ALTER TABLE tbl_goBAL_data ALTER COLUMN FullName     NVARCHAR(MAX);
            ALTER TABLE tbl_goBAL_data ALTER COLUMN SdnType      NVARCHAR(MAX);
            ALTER TABLE tbl_goBAL_data ALTER COLUMN Program      NVARCHAR(MAX);
            ALTER TABLE tbl_goBAL_data ALTER COLUMN Title        NVARCHAR(MAX);
            ALTER TABLE tbl_goBAL_data ALTER COLUMN DateOfBirth  NVARCHAR(MAX);
            ALTER TABLE tbl_goBAL_data ALTER COLUMN PlaceOfBirth NVARCHAR(MAX);
            ALTER TABLE tbl_goBAL_data ALTER COLUMN Nationality  NVARCHAR(MAX);
            ALTER TABLE tbl_goBAL_data ALTER COLUMN Citizenship  NVARCHAR(MAX);

            IF OBJECT_ID('tbl_goBAL_data_Log', 'U') IS NULL
            CREATE TABLE tbl_goBAL_data_Log (
                Id             INT IDENTITY PRIMARY KEY,
                ListName       NVARCHAR(100),
                SourceUrl      NVARCHAR(1000),
                DownloadedCount INT,
                SavedCount     INT,
                Status         NVARCHAR(20),
                ErrorMessage   NVARCHAR(MAX),
                RunAt          DATETIME2 DEFAULT GETDATE()
            );

            IF OBJECT_ID('tbl_Regulatory_Enforcement', 'U') IS NULL
            CREATE TABLE tbl_Regulatory_Enforcement (
                Id           INT IDENTITY PRIMARY KEY,
                Source       NVARCHAR(50),
                EntityName   NVARCHAR(1000),
                ActionDate   NVARCHAR(50),
                Category     NVARCHAR(MAX),
                Details      NVARCHAR(MAX),
                ActionType   NVARCHAR(MAX),
                LastImported DATETIME2 DEFAULT GETDATE()
            );

            IF COL_LENGTH('tbl_goBAL_data_Log', 'StartTime') IS NULL
                ALTER TABLE tbl_goBAL_data_Log ADD StartTime DATETIME2 NULL;
            IF COL_LENGTH('tbl_goBAL_data_Log', 'EndTime') IS NULL
                ALTER TABLE tbl_goBAL_data_Log ADD EndTime DATETIME2 NULL;
            IF COL_LENGTH('tbl_goBAL_data_Log', 'DurationSeconds') IS NULL
                ALTER TABLE tbl_goBAL_data_Log ADD DurationSeconds INT NULL;

            IF OBJECT_ID('TBL_OFAC_SDN', 'U') IS NOT NULL
                DROP TABLE TBL_OFAC_SDN;

            CREATE TABLE TBL_OFAC_SDN (
                Id           INT IDENTITY PRIMARY KEY,
                ListType     NVARCHAR(50),
                Uid          NVARCHAR(50),
                FullName     NVARCHAR(1000),
                SdnType      NVARCHAR(100),
                Program      NVARCHAR(500),
                Title        NVARCHAR(500),
                IdDetails    NVARCHAR(MAX),
                Alias        NVARCHAR(MAX),
                DateOfBirth  NVARCHAR(500),
                PlaceOfBirth NVARCHAR(500),
                Address      NVARCHAR(MAX),
                Nationality  NVARCHAR(500),
                Citizenship  NVARCHAR(500),
                VesselDetails NVARCHAR(MAX),
                Remarks      NVARCHAR(MAX),
                LastImported DATETIME2 DEFAULT GETDATE()
            );

            -- Change tracking, kept across the delete-and-reload of each run:
            --   FirstSeenAt   when the record first appeared (added)
            --   LastChangedAt when its data last changed (added or updated)
            --   ChangeType    what the latest run did to it: New / Updated / Unchanged
            -- Rows already present when the columns are added get the migration time as their baseline.
            IF COL_LENGTH('tbl_goBAL_data_Log', 'NewCount') IS NULL
                ALTER TABLE tbl_goBAL_data_Log ADD NewCount INT NULL, UpdatedCount INT NULL, RemovedCount INT NULL;

            """;

        await using var conn = new SqlConnection(connectionString);
        await conn.OpenAsync();
        await using (var cmd = new SqlCommand(sql, conn))
            await cmd.ExecuteNonQueryAsync();

        foreach (var table in new[] { Global.Table, Enforcement.Table, Uae.Table })
        {
            await using var cmd = new SqlCommand($"""
                IF OBJECT_ID('{table}', 'U') IS NOT NULL AND COL_LENGTH('{table}', 'FirstSeenAt') IS NULL
                BEGIN
                    ALTER TABLE {table} ADD FirstSeenAt DATETIME2 NULL, LastChangedAt DATETIME2 NULL, ChangeType NVARCHAR(10) NULL;
                    EXEC sp_executesql N'UPDATE {table} SET FirstSeenAt = @n, LastChangedAt = @n', N'@n DATETIME2', @n = @Now;
                END
                """, conn);
            cmd.Parameters.Add("@Now", System.Data.SqlDbType.DateTime2).Value = Now();
            await cmd.ExecuteNonQueryAsync();
        }
    }

    public record SaveResult(int New, int Updated, int Removed);

    // How a table's records are matched between runs (Key) and how a change is detected (Hash of the data columns)
    private record Tracking(string Table, string Key, string Hash);

    private static string HashOf(params string[] cols) =>
        $"HASHBYTES('SHA2_256', CONCAT_WS('|', {string.Join(", ", cols.Select(c => $"ISNULL(t.{c}, '')"))}))";

    private static readonly Tracking Global = new("tbl_goBAL_data",
        "COALESCE(NULLIF(t.Uid, ''), t.FullName)",
        HashOf("FullName", "SdnType", "Program", "Title", "IdDetails", "Alias", "DateOfBirth", "PlaceOfBirth",
               "Address", "Nationality", "Citizenship", "VesselDetails", "Remarks"));

    private static readonly Tracking Enforcement = new("tbl_Regulatory_Enforcement",
        "ISNULL(t.EntityName, '') + '|' + ISNULL(t.ActionDate, '')",
        HashOf("Category", "Details", "ActionType"));

    private static readonly Tracking Uae = new("TBL_UAELOCALLIST",
        "ISNULL(t.FullNameEnglish, '') + '|' + ISNULL(t.DOB, '') + '|' + ISNULL(t.IDNumber, '')",
        HashOf("Category", "Nationality", "FamilyNameArabic", "FamilyNameEnglish", "FullNameArabic", "PlaceofBirth",
               "ListedName", "Street", "City", "Country", "IDType", "PlaceofIssue", "DateofIssue", "ExpiryDate",
               "OtherInformation"));

    // Before the delete: remember each existing record's dates and a hash of its data
    private static async Task SnapshotAsync(SqlConnection conn, SqlTransaction tx, Tracking tr, string where, string? filter)
    {
        // Created by a parameterless command so #prev lives on the connection. A command with parameters runs
        // inside sp_executesql, and a temp table made there is dropped as soon as that command ends.
        await using (var create = new SqlCommand(
            "CREATE TABLE #prev (K NVARCHAR(MAX), F DATETIME2, C DATETIME2, H VARBINARY(32))", conn, tx))
            await create.ExecuteNonQueryAsync();

        await using var cmd = new SqlCommand($"""
            INSERT INTO #prev (K, F, C, H)
            SELECT {tr.Key}, MIN(t.FirstSeenAt), MAX(t.LastChangedAt), MIN({tr.Hash})
            FROM {tr.Table} t {where} GROUP BY {tr.Key}
            """, conn, tx);
        if (filter != null) cmd.Parameters.AddWithValue("@F", filter);
        await cmd.ExecuteNonQueryAsync();
    }

    // After the insert: mark each record New, Updated or Unchanged against the snapshot, and count the removed ones
    private static async Task<SaveResult> StampAsync(SqlConnection conn, SqlTransaction tx, Tracking tr, string where,
                                                     string? filter, DateTime now)
    {
        var and = where.Length == 0 ? "WHERE" : where + " AND";
        await using var cmd = new SqlCommand($"""
            UPDATE t SET
                FirstSeenAt   = ISNULL(p.F, @Now),
                LastChangedAt = CASE WHEN p.K IS NULL OR p.H <> {tr.Hash} THEN @Now ELSE p.C END,
                ChangeType    = CASE WHEN p.K IS NULL THEN 'New' WHEN p.H <> {tr.Hash} THEN 'Updated' ELSE 'Unchanged' END
            FROM {tr.Table} t LEFT JOIN #prev p ON p.K = {tr.Key} {where};

            SELECT
                (SELECT COUNT(*) FROM {tr.Table} t {and} t.ChangeType = 'New'),
                (SELECT COUNT(*) FROM {tr.Table} t {and} t.ChangeType = 'Updated'),
                (SELECT COUNT(*) FROM #prev p WHERE NOT EXISTS (SELECT 1 FROM {tr.Table} t {and} {tr.Key} = p.K));

            DROP TABLE #prev;
            """, conn, tx);
        if (filter != null) cmd.Parameters.AddWithValue("@F", filter);
        cmd.Parameters.Add("@Now", System.Data.SqlDbType.DateTime2).Value = now;
        await using var r = await cmd.ExecuteReaderAsync();
        await r.ReadAsync();
        return new SaveResult(r.GetInt32(0), r.GetInt32(1), r.GetInt32(2));
    }

    // Local time to whole seconds, so it compares exactly once stored
    private static DateTime Now()
    {
        var n = DateTime.Now;
        return new DateTime(n.Year, n.Month, n.Day, n.Hour, n.Minute, n.Second);
    }

    public async Task<SaveResult> SaveEntriesAsync(List<SdnFlatEntry> entries)
    {
        await using var conn = new SqlConnection(connectionString);
        await conn.OpenAsync();
        await using var tx = conn.BeginTransaction();

        try
        {
            var listType  = entries.FirstOrDefault()?.ListType ?? "";
            var tableName = Global.Table;
            const string where = "WHERE t.ListType = @F";

            await SnapshotAsync(conn, tx, Global, where, listType);

            await using var del = new SqlCommand($"DELETE FROM {tableName} WHERE ListType = @LT", conn, tx);
            del.Parameters.AddWithValue("@LT", listType);
            await del.ExecuteNonQueryAsync();

            // Bulk insert: one round trip instead of one per row (matters on remote/Azure SQL)
            var dt = new System.Data.DataTable();
            string[] cols = ["ListType", "Uid", "FullName", "SdnType", "Program", "Title", "IdDetails", "Alias",
                             "DateOfBirth", "PlaceOfBirth", "Address", "Nationality", "Citizenship", "VesselDetails", "Remarks"];
            foreach (var c in cols) dt.Columns.Add(c, typeof(string));
            dt.Columns.Add("LastImported", typeof(DateTime));

            var now = Now();
            foreach (var e in entries)
                dt.Rows.Add(N(e.ListType), N(e.Uid), N(e.FullName), N(e.SdnType), N(e.Program), N(e.Title), N(e.IdDetails),
                            N(e.Alias), N(e.DateOfBirth), N(e.PlaceOfBirth), N(e.Address), N(e.Nationality), N(e.Citizenship),
                            N(e.VesselDetails), N(e.Remarks), now);

            using var bulk = new SqlBulkCopy(conn, SqlBulkCopyOptions.Default, tx)
            {
                DestinationTableName = tableName,
                BatchSize            = 5000,
                BulkCopyTimeout      = 0,
            };
            foreach (System.Data.DataColumn c in dt.Columns) bulk.ColumnMappings.Add(c.ColumnName, c.ColumnName);
            await bulk.WriteToServerAsync(dt);

            var result = await StampAsync(conn, tx, Global, where, listType, now);
            await tx.CommitAsync();
            return result;
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    public async Task<SaveResult> SaveEnforcementAsync(List<EnforcementEntry> entries)
    {
        await using var conn = new SqlConnection(connectionString);
        await conn.OpenAsync();
        await using var tx = conn.BeginTransaction();

        try
        {
            var source = entries.FirstOrDefault()?.Source ?? "";
            const string where = "WHERE t.Source = @F";
            var now = Now();

            await SnapshotAsync(conn, tx, Enforcement, where, source);

            await using var del = new SqlCommand("DELETE FROM tbl_Regulatory_Enforcement WHERE Source = @Src", conn, tx);
            del.Parameters.AddWithValue("@Src", source);
            await del.ExecuteNonQueryAsync();

            const string insertSql = """
                INSERT INTO tbl_Regulatory_Enforcement
                    (Source, EntityName, ActionDate, Category, Details, ActionType, LastImported)
                VALUES
                    (@Source, @EntityName, @ActionDate, @Category, @Details, @ActionType, GETDATE())
                """;

            foreach (var e in entries)
            {
                await using var ins = new SqlCommand(insertSql, conn, tx);
                ins.Parameters.AddWithValue("@Source",     N(e.Source));
                ins.Parameters.AddWithValue("@EntityName", N(e.EntityName));
                ins.Parameters.AddWithValue("@ActionDate", N(e.ActionDate));
                ins.Parameters.AddWithValue("@Category",   N(e.Category));
                ins.Parameters.AddWithValue("@Details",    N(e.Details));
                ins.Parameters.AddWithValue("@ActionType", N(e.ActionType));
                await ins.ExecuteNonQueryAsync();
            }

            var result = await StampAsync(conn, tx, Enforcement, where, source, now);
            await tx.CommitAsync();
            return result;
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    // Replaces the full UAE local list; RowID/id are numbered in file order
    public async Task<SaveResult> SaveUaeLocalListAsync(List<UaeLocalEntry> entries)
    {
        await using var conn = new SqlConnection(connectionString);
        await conn.OpenAsync();
        await using var tx = conn.BeginTransaction();

        try
        {
            var now = Now();
            await SnapshotAsync(conn, tx, Uae, "", null);

            await using var del = new SqlCommand("DELETE FROM TBL_UAELOCALLIST", conn, tx);
            await del.ExecuteNonQueryAsync();

            const string insertSql = """
                INSERT INTO TBL_UAELOCALLIST
                    (RowID, id, Category, Nationality, FamilyNameArabic, FamilyNameEnglish, FullNameArabic, FullNameEnglish,
                     DOB, PlaceofBirth, ListedName, Street, City, Country, IDType, IDNumber, PlaceofIssue, DateofIssue,
                     ExpiryDate, OtherInformation)
                VALUES
                    (@RowID, @id, @Category, @Nationality, @FamilyNameArabic, @FamilyNameEnglish, @FullNameArabic, @FullNameEnglish,
                     @DOB, @PlaceofBirth, @ListedName, @Street, @City, @Country, @IDType, @IDNumber, @PlaceofIssue, @DateofIssue,
                     @ExpiryDate, @OtherInformation)
                """;

            var rowId = 0;
            foreach (var e in entries)
            {
                rowId++;
                await using var ins = new SqlCommand(insertSql, conn, tx);
                ins.Parameters.AddWithValue("@RowID",             rowId);
                ins.Parameters.AddWithValue("@id",                rowId);
                ins.Parameters.AddWithValue("@Category",          N(e.Category,          255));
                ins.Parameters.AddWithValue("@Nationality",       N(e.Nationality,       255));
                ins.Parameters.AddWithValue("@FamilyNameArabic",  N(e.FamilyNameArabic,  500));
                ins.Parameters.AddWithValue("@FamilyNameEnglish", N(e.FamilyNameEnglish, 500));
                ins.Parameters.AddWithValue("@FullNameArabic",    N(e.FullNameArabic,    500));
                ins.Parameters.AddWithValue("@FullNameEnglish",   N(e.FullNameEnglish,   500));
                ins.Parameters.AddWithValue("@DOB",               N(e.DOB,               200));
                ins.Parameters.AddWithValue("@PlaceofBirth",      N(e.PlaceofBirth,      255));
                ins.Parameters.AddWithValue("@ListedName",        N(e.ListedName,        255));
                ins.Parameters.AddWithValue("@Street",            N(e.Street,            255));
                ins.Parameters.AddWithValue("@City",              N(e.City,              255));
                ins.Parameters.AddWithValue("@Country",           N(e.Country,           255));
                ins.Parameters.AddWithValue("@IDType",            N(e.IDType,            255));
                ins.Parameters.AddWithValue("@IDNumber",          N(e.IDNumber,          255));
                ins.Parameters.AddWithValue("@PlaceofIssue",      N(e.PlaceofIssue,      255));
                ins.Parameters.AddWithValue("@DateofIssue",       N(e.DateofIssue,       255));
                ins.Parameters.AddWithValue("@ExpiryDate",        N(e.ExpiryDate,        255));
                ins.Parameters.AddWithValue("@OtherInformation",  N(e.OtherInformation,  255));
                await ins.ExecuteNonQueryAsync();
            }

            var result = await StampAsync(conn, tx, Uae, "", null, now);
            await tx.CommitAsync();
            return result;
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    public async Task SaveLogAsync(string listName, string url, int downloadedCount, int savedCount, string status,
                                   DateTime startTime, string? errorMessage = null, SaveResult? changes = null)
    {
        const string sql = """
            INSERT INTO tbl_goBAL_data_Log
                (ListName, SourceUrl, DownloadedCount, SavedCount, NewCount, UpdatedCount, RemovedCount, Status, ErrorMessage,
                 RunAt, StartTime, EndTime, DurationSeconds)
            VALUES
                (@ListName, @SourceUrl, @DownloadedCount, @SavedCount, @NewCount, @UpdatedCount, @RemovedCount, @Status, @ErrorMessage,
                 @EndTime, @StartTime, @EndTime, @Duration)
            """;

        var endTime = DateTime.Now;

        await using var conn = new SqlConnection(connectionString);
        await conn.OpenAsync();
        await using var cmd = new SqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("@ListName",        listName);
        cmd.Parameters.AddWithValue("@SourceUrl",       url);
        cmd.Parameters.AddWithValue("@DownloadedCount", downloadedCount);
        cmd.Parameters.AddWithValue("@SavedCount",      savedCount);
        cmd.Parameters.AddWithValue("@NewCount",        (object?)changes?.New ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@UpdatedCount",    (object?)changes?.Updated ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@RemovedCount",    (object?)changes?.Removed ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Status",          status);
        cmd.Parameters.AddWithValue("@ErrorMessage",    string.IsNullOrEmpty(errorMessage) ? DBNull.Value : errorMessage);
        cmd.Parameters.AddWithValue("@StartTime",       startTime);
        cmd.Parameters.AddWithValue("@EndTime",         endTime);
        cmd.Parameters.AddWithValue("@Duration",        (int)Math.Round((endTime - startTime).TotalSeconds));
        await cmd.ExecuteNonQueryAsync();
    }

    private static object N(string? val) => string.IsNullOrEmpty(val) ? DBNull.Value : val;

    // Trims to the column's size so a long value can't fail the whole insert
    private static object N(string? val, int maxLen) =>
        string.IsNullOrEmpty(val) ? DBNull.Value : val.Length > maxLen ? val[..maxLen] : val;
}
