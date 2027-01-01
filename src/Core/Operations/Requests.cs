namespace PBIBridgeCSharp {

    // ── 請求型別 ────────────────────────────────────────────────────────────
    public record UpsertMeasureRequest(string TableName, string MeasureName, string Expression,
                                       string FormatString, string Description,
                                       string DisplayFolder, bool? IsHidden);
    public record MoveMeasureRequest(string FromTable, string MeasureName, string ToTable);
    // Expression 與 SourceColumn 擇一：前者是 DAX 計算資料行，後者是 M 輸出的來源資料行
    public record AddColumnRequest(string TableName, string ColumnName, string Expression, string DataType,
                                   string? SourceColumn = null);
    public record DeleteMeasureRequest(string TableName, string MeasureName);
    // 唯讀 DAX 查詢：讓 AI 寫完量值後能立即驗算結果
    //   AskUser  這句查詢被資料保護擋下時，在使用者的螢幕跳出確認視窗，由他決定要不要放行這一次
    public record DaxQueryRequest(string Query, int? MaxRows, int? TimeoutSeconds, bool? AskUser = null);
    // DMV 查詢：$SYSTEM 系統檢視，用於查中繼資料、儲存統計與記憶體佔用
    public record DmvQueryRequest(string Query, int? MaxRows, int? TimeoutSeconds);

    // 存檔 / 重新整理
    //   WaitSeconds 最多等幾秒（偵測到檔案寫完就提早回傳）
    //   Expect      存檔後必須出現在磁碟上的文字（例如剛寫入的量值名稱），只回傳找到與否
    //   VerifyOnly  不送 Ctrl+S，只檢查磁碟上的現況
    public record SaveRequest(int? WaitSeconds, string[]? Expect = null, bool? VerifyOnly = null);
    public record RefreshRequest(string TableName, string RefreshType);

    // 逐欄資料保護設定。Level：open / pseudonym / countOnly / aggregateOnly，或 default（拿掉逐欄設定，回到通用規則）
    public record ProtectionChange(string Table, string Column, string Level);
    public record ProtectionRequest(ProtectionChange[]? Changes, bool? Reset = null);
    // 整個模型的保護一鍵關閉（全開放）／恢復。AllOpen：true 關閉、false 恢復。
    //   Ticket  儀表板在使用者看過說明之後拿到的一次性票；從 API 用戶端送來的請求用不到它（會改走確認視窗）
    public record AllOpenRequest(bool? AllOpen, string? Ticket = null);

    // 暫停 Power Query 變更的確認幾分鐘（ConfirmPause.Minutes 裡的值，-1 沒有時限），0 立刻恢復
    public record ConfirmPauseRequest(int? Minutes);

    // 報表風格：Mode 是 default（照原報表）或一份風格文件的 id
    public record ReportStyleRequest(string? Mode);

    // 快照 / 還原
    public record SnapshotRequest(string Label);
    // 「寫入之前自動留快照」的開關（儀表板的「客製」分頁）
    public record AutoSnapshotRequest(bool? Enabled);
    public record RestoreRequest(string File, bool? DryRun, string[] Scope);

    // 關聯線
    public record RelationshipRequest(string FromTable, string FromColumn, string ToTable, string ToColumn,
                                      string FromCardinality, string ToCardinality,
                                      string CrossFilterDirection, bool? IsActive);
    public record RelationshipRefRequest(string FromTable, string FromColumn, string ToTable, string ToColumn);

    // 表格 / 資料行結構
    public record ColumnDef(string Name, string DataType, string SourceColumn);
    public record CreateTableRequest(string TableName, string Kind, string Expression, ColumnDef[] Columns, bool? IsHidden);
    public record UpdateMRequest(string TableName, string Expression);
    public record TableExpressionRequest(string TableName, string Expression);
    public record TableRefRequest(string TableName);
    public record ColumnRefRequest(string TableName, string ColumnName);
    public record RenameRequest(string ObjectType, string TableName, string OldName, string NewName, bool? DryRun);
    public record ColumnPropsRequest(string TableName, string ColumnName, string FormatString, string DisplayFolder,
                                     bool? IsHidden, string SortByColumn, string SummarizeBy,
                                     string DataCategory, string Description, string DataType);

    // 模型層級屬性
    public record ModelPropsRequest(bool? DiscourageImplicitMeasures, string Description);

    // 計算群組
    public record CalcGroupRequest(string TableName, string ColumnName, int? Precedence, bool? DiscourageImplicitMeasures);
    public record CalcItemRequest(string TableName, string ItemName, string Expression, string FormatStringExpression, int? Ordinal);
    public record CalcItemRefRequest(string TableName, string ItemName);

    // 資料列層級安全性
    public record TablePermissionDef(string TableName, string FilterExpression);
    public record RoleRequest(string RoleName, string ModelPermission, TablePermissionDef[] TablePermissions);
    public record RoleRefRequest(string RoleName);

    // Power Query 共用運算式（參數與函式）
    public record ExpressionRequest(string Name, string Expression, string Description);
    public record ExpressionRefRequest(string Name);

    // Desktop Bridge：從磁碟重新載入、擷取報表頁面
    //   ReloadModel  連模型定義一起重新載入。預設只載入報表，模型不動
    public record DesktopReloadRequest(bool? ReloadModel = null);
    //   Page     頁面的顯示名稱或 ID
    //   Visual   只截這個視覺（visuals 底下的資料夾名稱）
    //   Region   只截這一塊：x、y、寬、高，單位是 PBIR 的頁面座標。Visual 與 Region 擇一，都沒給就是整頁
    //   AskUser  這一頁會顯示受限欄位的內容時，在使用者的螢幕跳出確認視窗，由他決定要不要放行這一張
    public record DesktopScreenshotRequest(string? Page, string? Visual = null, double[]? Region = null,
                                           double? Scale = null, bool? AskUser = null, bool? Checked = null);

    // 批次
    public record BatchOp(string Op, System.Text.Json.JsonElement Args);
    public record BatchRequest(BatchOp[] Operations, bool? StopOnError, bool? SavePerOp, bool? DryRun);
}
