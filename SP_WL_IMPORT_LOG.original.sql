
-- [1] ------------------------------------------------------------------------------------------------------------------
CREATE   PROCEDURE dbo.SP_WL_IMPORT_LOG
    @Lists NVARCHAR(1000)
AS
BEGIN
    SET NOCOUNT ON;
    SELECT TOP 1000 l.Id, l.ListName, l.SourceUrl, l.DownloadedCount, l.SavedCount, l.Status, l.ErrorMessage, l.RunAt,
           l.StartTime, l.EndTime, l.DurationSeconds
    FROM dbo.tbl_goBAL_data_Log l
    WHERE l.ListName IN (SELECT LTRIM(RTRIM(value)) FROM STRING_SPLIT(ISNULL(@Lists, ''), ','))
    ORDER BY l.RunAt DESC;
END

