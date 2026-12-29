<#
  給 AI 工具的 MCP 設定用（.mcp.json 的 headersHelper）：連線時由 AI 工具自己執行，輸出連線用的標頭。
  這把權杖只開得了 /mcp，開不了 /api。AI 不需要執行這支腳本，也不要把輸出貼進對話。
#>
$path = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'PBI_AI_Bridge\mcp-token.txt'
if (-not (Test-Path -LiteralPath $path)) {
    [Console]::Error.WriteLine('MCP token not found. Start "PBI AI Bridge.bat" once, then reconnect.')
    exit 1
}
@{ Authorization = 'Bearer ' + [IO.File]::ReadAllText($path).Trim() } | ConvertTo-Json -Compress
