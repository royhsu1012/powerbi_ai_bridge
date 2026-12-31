namespace PBIBridgeCSharp {

    partial class Program {

        static void MapCatalog(WebApplication app, string projectRoot) {

            // 資料表說明：整份一次給，搜尋在頁面上做。唯讀，不需要開著 Power BI
            app.MapGet("/api/catalog", () => {
                try {
                    var folder = DataCatalog.Find(projectRoot);
                    return Results.Ok(new {
                        Folder   = folder,                                                  // null＝沒有這個資料夾
                        Expected = Path.Combine(projectRoot, DataCatalog.FolderName),       // 沒有的話放在這裡
                        Pages    = folder == null ? new List<DataCatalog.Page>() : DataCatalog.Read(folder)
                    });
                } catch (Exception ex) {
                    return Results.Problem(detail: ex.Message, statusCode: 500);
                }
            });
        }
    }
}
