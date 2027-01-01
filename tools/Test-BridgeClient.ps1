# =============================================================================
# Test-BridgeClient.ps1 — 用戶端自我檢查（不需要服務，也不需要開 Power BI）
# =============================================================================
# 用法：
#   .\tools\Test-BridgeClient.ps1               # 只列出失敗的項目與總結
#   .\tools\Test-BridgeClient.ps1 -ShowPassed   # 連通過的也列出來
#
# 檢查的是兩類「壞了也不會有人發現」的問題：
#
#   ① 檔案層級的不變條件 —— 違反時症狀都很隱晦：
#        · .ps1 含中文卻沒有 UTF-8 BOM → PowerShell 5.1 把整份讀成亂碼
#        · .ps1 混進控制字元 → 實際發生過：正規表示式裡的「反斜線 b」被存成退格字元
#          (0x08)，Set-PbiMQuery 因此拒絕所有 M 腳本，直到真的要用才發現
#        · 啟動檔 .bat 出現非 ASCII 字元或 LF 行尾 → cmd 的 goto 會跳到錯的位置
#
#   ② 每個函式送出去的請求長什麼樣 —— 把 Invoke-PbiApi 換成記錄用的替身，逐一呼叫，
#      核對端點路徑與 body。伺服器不在場，所以這只能證明「用戶端這一半沒寫錯」；
#      伺服器那一半要開著服務跑 Test-DataGuard.ps1 與實際操作來驗證。
#
# 改過 tools\*.ps1、hook 或啟動檔之後跑一次。結束代碼：0 = 全過，1 = 有失敗。
# =============================================================================

param([switch]$ShowPassed)
# 輸出被程式擷取時改用 UTF-8，否則簡體字與符號會變成問號。要比任何輸出都早（說明在 PBI-Bridge.ps1 開頭）
try { if ([Console]::IsOutputRedirected) { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false } } catch { }

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$script:Pass     = 0
$script:Failures = New-Object System.Collections.ArrayList
$script:Covered  = @{}

function Check {
    param([string]$Name, [bool]$Ok, [string]$Detail)
    if ($Ok) {
        $script:Pass++
        if ($ShowPassed) { Write-Host "✅ $Name" -ForegroundColor Green }
    } else {
        [void]$script:Failures.Add($Name)
        Write-Host "❌ $Name" -ForegroundColor Red
        if ($Detail) { Write-Host "      $Detail" -ForegroundColor DarkGray }
    }
}

# =============================================================================
# ① 檔案層級的不變條件
# =============================================================================
Write-Host "① 檔案不變條件（BOM、控制字元、語法、啟動檔編碼）" -ForegroundColor Cyan

# 以 Latin-1 解讀位元組：每個位元組對到一個字元，可以直接用正規表示式找特定位元組
$latin1       = [System.Text.Encoding]::GetEncoding(28591)
$ctrlPattern  = '[\x00-\x08\x0B\x0C\x0E-\x1F\x7F]'
$bridgeBroken = $false

$scripts = @(Get-ChildItem -LiteralPath (Join-Path $root 'tools') -Filter *.ps1)
$hookDir = Join-Path $root '.claude\hooks'
if (Test-Path -LiteralPath $hookDir) { $scripts += @(Get-ChildItem -LiteralPath $hookDir -Filter *.ps1) }

foreach ($f in $scripts) {
    $rel    = $f.FullName.Substring($root.Length + 1)
    $bytes  = [System.IO.File]::ReadAllBytes($f.FullName)
    $raw    = $latin1.GetString($bytes)
    $hasBom = $bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF
    $body   = if ($hasBom) { $raw.Substring(3) } else { $raw }

    Check "${rel}：含非 ASCII 字元時必須有 UTF-8 BOM" ($hasBom -or -not [regex]::IsMatch($body, '[\x80-\xFF]')) `
          "PowerShell 5.1 會用系統碼頁讀沒有 BOM 的檔案，中文全部變亂碼"

    $ctrl  = [regex]::Matches($body, $ctrlPattern)
    $where = @($ctrl | Select-Object -First 5 | ForEach-Object {
        $line = ([regex]::Matches($body.Substring(0, $_.Index), "`n")).Count + 1
        "第 {0} 行 0x{1:X2}" -f $line, [int][char]$_.Value
    }) -join '、'
    Check "${rel}：沒有控制字元" ($ctrl.Count -eq 0) `
          "找到 $($ctrl.Count) 個：$where —— 常見成因是跳脫序列在產生檔案時被當成真的控制字元寫進去"

    $tokens = $null; $errors = $null
    [void][System.Management.Automation.Language.Parser]::ParseFile($f.FullName, [ref]$tokens, [ref]$errors)
    Check "${rel}：語法可解析" ($errors.Count -eq 0) `
          (($errors | Select-Object -First 3 | ForEach-Object { "第 $($_.Extent.StartLineNumber) 行：$($_.Message)" }) -join '；')
    if ($f.Name -eq 'PBI-Bridge.ps1' -and $errors.Count -gt 0) { $bridgeBroken = $true }
}

$bats = @(Get-ChildItem -LiteralPath $root -Filter *.bat)
Check "專案根目錄有啟動檔 .bat" ($bats.Count -ge 1) "找不到任何 .bat"
Check "啟動檔 .bat：只有一個，名稱是 PBI AI Bridge.bat" ($bats.Count -eq 1 -and $bats[0].Name -eq 'PBI AI Bridge.bat') `
      "實際是：$($bats.Name -join '、')"
# 舊的啟動檔名稱帶火箭圖示與「終極」。使用者照著畫面或文件找不到那個檔案，所以不能再出現。
# 這裡用字碼寫，否則這一行自己就會被找到。
$oldName = '🚀|終極'
$shown   = @(Get-ChildItem -LiteralPath $root -File | Where-Object { $_.Extension -in '.md', '.html' }) +
           @(Get-ChildItem -LiteralPath (Join-Path $root 'docs') -Filter *.md) +
           @(Get-ChildItem -LiteralPath (Join-Path $root 'tools') -File | Where-Object { $_.Extension -in '.ps1', '.txt' })
$shown  += @(Get-ChildItem -LiteralPath (Join-Path $root 'src\Console') -Filter *.html)
$stale   = @($shown | Where-Object { $_.Name -ne 'Test-BridgeClient.ps1' -and
                                     [regex]::IsMatch([IO.File]::ReadAllText($_.FullName, [Text.Encoding]::UTF8), $oldName) })
Check "文件與畫面：沒有舊的啟動檔名稱" ($stale.Count -eq 0) "還在用舊名稱：$($stale.Name -join '、')"
foreach ($b in $bats) {
    $raw = $latin1.GetString([System.IO.File]::ReadAllBytes($b.FullName))
    Check "啟動檔 .bat：只有 ASCII 字元" (-not [regex]::IsMatch($raw, '[\x80-\xFF]')) `
          "cmd 以位元組定位，多位元組字元會讓 goto 跳到錯的標籤（UTF-8 BOM 也算）"
    Check "啟動檔 .bat：行尾全部是 CRLF" (-not [regex]::IsMatch($raw, '(?<!\r)\n')) `
          "LF 行尾會讓 cmd 找不到標籤。Git Bash 的 sed -i 會把 CR 吃掉 —— 請用 PowerShell 編輯這個檔"
    Check "啟動檔 .bat：沒有控制字元" (-not [regex]::IsMatch($raw, $ctrlPattern)) ""
    Check "啟動檔 .bat：不產生、也不寫入 API 金鑰" (-not [regex]::IsMatch($raw, 'NewGuid|PUT_YOUR_OWN')) `
          "金鑰由服務第一次啟動時產生，存在使用者資料夾 —— 專案資料夾裡不該有任何一份"
}

# 啟動檔只在原始檔比上次編譯新時才重新編譯。漏看一個檔案，改了它卻會跑到舊的程式，畫面上也看不出來。
# 所以把 .bat 裡負責比對的那一行拿出來，對著假的專案資料夾實際跑（exit 換成 return，才不會結束這支腳本）。
$batText = ($bats | ForEach-Object { [System.IO.File]::ReadAllText($_.FullName) }) -join "`n"
$compare = [regex]::Match($batText, '(?m)^powershell -NoProfile -Command "(\$s=[^"\r\n]*\$env:STAMP[^"\r\n]*)"')
$misjudged = @()
if ($compare.Success) {
    $decide  = [scriptblock]::Create(($compare.Groups[1].Value -replace '\bexit (\d)', 'return $1'))
    $box     = Join-Path ([System.IO.Path]::GetTempPath()) "pbi-launcher-$PID\bin\app"     # 上層有 bin 也不能影響判斷
    $stamp   = 'src\Host\bin\Release\build.stamp'
    $sources = 'src\Host\Program.cs', 'src\Host\pbibridge_csharp.csproj', 'src\Host\Endpoints\A.cs',
               'src\Core\Core.csproj', 'src\Core\Guard\A.cs', 'src\Connectors\Desktop\A.cs'
    $others  = 'src\Host\obj\A.cs', 'src\Core\obj\A.cs', 'src\Core\bin\A.cs', 'src\Host\appsettings.json'
    $oldEnv  = $env:ROOT, $env:PROJECT, $env:STAMP
    try {
        $env:ROOT = "$box\"; $env:PROJECT = "$box\src\Host"; $env:STAMP = "$box\$stamp"
        $built = [DateTime]::SpecifyKind([DateTime]'2026-01-01', 'Utc')
        foreach ($f in @($sources) + $others + $stamp) {
            $path = Join-Path $box $f
            [void][System.IO.Directory]::CreateDirectory((Split-Path -Parent $path))
            [System.IO.File]::WriteAllText($path, '')
            [System.IO.File]::SetLastWriteTimeUtc($path, $built)
        }
        if ((& $decide) -ne 0) { $misjudged += '沒有任何修改' }
        foreach ($f in @($sources) + $others) {
            [System.IO.File]::SetLastWriteTimeUtc((Join-Path $box $f), $built.AddHours(1))
            if ((& $decide) -ne [int]($sources -contains $f)) { $misjudged += $f }
            [System.IO.File]::SetLastWriteTimeUtc((Join-Path $box $f), $built)
        }
    } finally {
        $env:ROOT, $env:PROJECT, $env:STAMP = $oldEnv
        $top = Join-Path ([System.IO.Path]::GetTempPath()) "pbi-launcher-$PID"
        if (Test-Path -LiteralPath $top) { [System.IO.Directory]::Delete($top, $true) }
    }
}
Check "啟動檔 .bat：比對範圍涵蓋所有 .cs 與 .csproj" ($compare.Success -and $misjudged.Count -eq 0) `
      $(if ($compare.Success) { "改了這些檔案時判斷錯誤：$($misjudged -join '、')" } else { "找不到比對修改時間的那一行" })

# 換過資料夾之後，啟動檔要把舊位置的設定與記錄帶過去。設定裡有保護的通用規則：沒帶到的話，
# 下一步會從範本建一份新的，使用者自己加的規則就不見了，畫面上也看不出來。一樣把那一行拿出來對著假的資料夾跑。
$moveOld  = [regex]::Match($batText, '(?m)^powershell -NoProfile -Command "(\$r=\$env:ROOT;[^"\r\n]*)"')
$moveBad  = @()
if ($moveOld.Success) {
    $carry  = [scriptblock]::Create(($moveOld.Groups[1].Value -replace '\bexit (\$n|\d+)', 'return $1'))
    $top    = Join-Path ([System.IO.Path]::GetTempPath()) "pbi-move-$PID"
    $put    = { param($rel, $text) $p = Join-Path $top $rel; [void][System.IO.Directory]::CreateDirectory((Split-Path -Parent $p)); [System.IO.File]::WriteAllText($p, $text) }
    $has    = { param($rel, $text) $p = Join-Path $top $rel; (Test-Path -LiteralPath $p) -and [System.IO.File]::ReadAllText($p) -eq $text }
    $pairs  = @(@('pbibridge_csharp\appsettings.json', 'src\Host\appsettings.json'), @('audit\a.tsv', 'my-data\audit\a.tsv'),
                @('snapshots\m\s.json', 'my-data\snapshots\m\s.json'), @('PowerQuery_Scripts\m\q.pq', 'my-data\PowerQuery_Scripts\m\q.pq'))
    $oldEnv = $env:ROOT
    try {
        $env:ROOT = "$top\"
        foreach ($p in $pairs) { & $put $p[0] 'old' }
        # 搬不動要停下來，不能當成沒事繼續往下做
        $lock = [System.IO.File]::Open((Join-Path $top $pairs[0][0]), 'Open', 'Read', 'None')
        try { if ((& $carry) -in 0, 10) { $moveBad += '檔案被開著時沒有回報失敗' } } finally { $lock.Dispose() }
        if (-not (& $has $pairs[0][0] 'old')) { $moveBad += '搬不動時舊的設定不見了' }
        if ((& $carry) -ne 10) { $moveBad += '沒有回報搬過' }
        foreach ($p in $pairs) { if (-not (& $has $p[1] 'old')) { $moveBad += "沒有搬到：$($p[1])" } }
        if ((& $carry) -ne 0) { $moveBad += '已經搬完還說搬過' }
        & $put $pairs[0][0] 'older'
        if ((& $carry) -ne 0 -or -not (& $has $pairs[0][1] 'old')) { $moveBad += '蓋掉了新位置的設定' }
    } catch { $moveBad += $_.Exception.Message } finally {
        $env:ROOT = $oldEnv
        if (Test-Path -LiteralPath $top) { [System.IO.Directory]::Delete($top, $true) }
    }
}
Check "啟動檔 .bat：舊位置的設定與記錄會搬到新的位置，不會蓋掉新的" ($moveOld.Success -and $moveBad.Count -eq 0) `
      $(if ($moveOld.Success) { $moveBad -join '、' } else { '找不到負責搬的那一行' })
Check "啟動檔 .bat：先搬舊的設定，才從範本建立新的" ($moveOld.Success -and $moveOld.Index -lt $batText.IndexOf('copy /y "%TEMPLATE%"')) "順序反了，舊的保護規則會被範本取代"

# 啟動檔畫面上的中文放在 tools\launcher-text.txt（.bat 只能有 ASCII），.bat 依代號印出。
# 代號對不上時 .bat 什麼都不印、也不報錯；提問行對不上更糟 —— choice 沒有執行，
# 上一個指令的 errorlevel 會被當成使用者的回答。
$textPath = Join-Path $root 'tools\launcher-text.txt'
$textOk   = Test-Path -LiteralPath $textPath
Check "啟動檔文字：tools\launcher-text.txt 存在" $textOk "沒有它，啟動檔只能印出一行英文的錯誤訊息"
if ($textOk -and $bats.Count -ge 1) {
    $batRaw = ($bats | ForEach-Object { [System.IO.File]::ReadAllText($_.FullName) }) -join "`n"
    Check "啟動檔文字：.bat 讀的是 tools\launcher-text.txt" ($batRaw -match 'set "TEXT=%ROOT%tools\\launcher-text\.txt"') ""

    $tBytes = [System.IO.File]::ReadAllBytes($textPath)
    $tText  = $null
    try { $tText = (New-Object System.Text.UTF8Encoding($false, $true)).GetString($tBytes) } catch { }
    Check "啟動檔文字：是合法的 UTF-8" ($null -ne $tText) "請存成 UTF-8（不要存成 ANSI / Big5），不然畫面會變亂碼"
    if ($tText) {
        $tLines = @($tText.TrimStart([char]0xFEFF) -split "\r?\n")
        # 有 BOM 時 cmd 會把它當成第一行的開頭 —— 第一行是註解就無害
        Check "啟動檔文字：第一行是註解" ($tLines[0].StartsWith('#')) "第一行如果是文字，存檔時多出的 BOM 會黏在代號前面，那一個代號就找不到"

        $entries = @{}; $noKey = @()
        for ($i = 0; $i -lt $tLines.Count; $i++) {
            $l = $tLines[$i]
            if ($l -eq '' -or $l.StartsWith('#')) { continue }
            $bar = $l.IndexOf('|')
            if ($bar -lt 1) { $noKey += "第 $($i + 1) 行"; continue }
            $k = $l.Substring(0, $bar)
            if (-not $entries.ContainsKey($k)) { $entries[$k] = New-Object System.Collections.ArrayList }
            [void]$entries[$k].Add($l.Substring($bar + 1))
        }
        Check "啟動檔文字：每一行都有代號" ($noKey.Count -eq 0) "這些行不會被印出來：$($noKey -join '、')"

        # rem 行裡的「call :SAY KEY」是說明用的範例，不算
        $batCode = (($batRaw -split "\r?\n") | Where-Object { $_ -notmatch '^\s*rem\b' }) -join "`n"
        $uses = @{}
        foreach ($m in [regex]::Matches($batCode, '(?im)call :(SAYN|SAY|ASK) ([A-Z0-9_]+)')) {
            $uses[$m.Groups[2].Value] = $m.Groups[1].Value.ToUpper()
        }
        $missing = @($uses.Keys | Where-Object { -not $entries.ContainsKey($_) } | Sort-Object)
        Check "啟動檔文字：.bat 用到的代號都有文字" ($missing.Count -eq 0) "找不到：$($missing -join '、')"
        $unused = @($entries.Keys | Where-Object { -not $uses.ContainsKey($_) } | Sort-Object)
        Check "啟動檔文字：沒有用不到的代號" ($unused.Count -eq 0) "可能是 .bat 改了代號、文字沒跟著改：$($unused -join '、')"

        # 同一行接結果（set /p）與提問（choice）都只能有一行，兩者都會吃掉行首的半形空白，也都包在雙引號裡
        $oneLine = @($uses.Keys | Where-Object { $uses[$_] -in 'SAYN', 'ASK' -and $entries.ContainsKey($_) } | Where-Object {
            $v = $entries[$_]
            $v.Count -ne 1 -or $v[0].Contains('"') -or $v[0] -match '^[ \t]'
        } | Sort-Object)
        Check "啟動檔文字：步驟行與提問行都是一行、沒有雙引號、開頭不是半形空白" ($oneLine.Count -eq 0) `
              "$($oneLine -join '、') —— 提問行要縮排請用全形空白「　」"

        # 編譯的時候畫面不會動。只說「大約 30 秒」，超過了使用者就以為當機（問題紀錄 P-050）
        $buildText = @($entries['R_BUILD']) -join ' '
        Check "啟動檔文字：編譯那一行講明可能要幾分鐘、不要關掉視窗" ($buildText -match '分鐘' -and $buildText -match '不要關掉') "現在寫的是：$buildText"

        # 中文字在主控台佔兩格。保守起見 U+1100 以上一律算兩格
        $tooWide = @(foreach ($k in $entries.Keys) {
            foreach ($v in $entries[$k]) {
                $w = 0; foreach ($ch in $v.ToCharArray()) { $w += $(if ([int]$ch -ge 0x1100) { 2 } else { 1 }) }
                if ($w -gt 80) { "$k（$w 格）" }
            }
        })
        Check "啟動檔文字：每行不超過 80 格" ($tooWide.Count -eq 0) "會在較窄的視窗裡斷行：$($tooWide -join '、')"
        Check "啟動檔文字：沒有 Tab 與控制字元" (-not [regex]::IsMatch($tText, '[\x00-\x08\x09\x0B\x0C\x0E-\x1F\x7F]')) `
              "Tab 在主控台的寬度不固定，排版會亂"
    }
}

# 金鑰不在專案資料夾裡：範本如果又長出金鑰欄位，啟動檔會把它原樣複製成 appsettings.json，
# 使用者就會以為要自己填一把（而服務根本不讀它）
$template = Join-Path $root 'src\Host\appsettings.template.json'
if (Test-Path -LiteralPath $template) {
    $cfg = $null
    try { $cfg = Get-Content -LiteralPath $template -Raw -Encoding UTF8 | ConvertFrom-Json } catch { }
    Check "設定範本：是合法的 JSON" ($null -ne $cfg) "啟動檔會把它原樣複製成 appsettings.json，壞掉的話服務起不來"
    if ($cfg) {
        $names = @(); if ($cfg.Security) { $names = @($cfg.Security.PSObject.Properties.Name) }
        Check "設定範本：沒有 API 金鑰欄位" (-not ($names -contains 'ApiKey')) "Security.ApiKey 已經不使用"
    }
}

# 套件的版本寫在三個地方：專案檔（真正生效的）、啟動檔（判斷要不要下載）、說明書（給 IT 放行用）。
# 啟動檔沒跟著改，升級之後會說「已經下載過」；說明書沒跟著改，IT 放行的是舊的套件。
$desktopProj = Join-Path $root 'src\Connectors\Desktop\Desktop.csproj'
if (Test-Path -LiteralPath $desktopProj) {
    $packages = @([regex]::Matches((Get-Content -LiteralPath $desktopProj -Raw -Encoding UTF8), '<PackageReference Include="([^"]+)" Version="([^"]+)"'))
    $amo      = @($packages | Where-Object { $_.Groups[1].Value -eq 'Microsoft.AnalysisServices' } | ForEach-Object { $_.Groups[2].Value })
    $libver   = [regex]::Match($batText, '(?m)^set "LIBVER=([^"]+)"').Groups[1].Value
    Check "套件版本：啟動檔和專案檔一致（$libver）" ($amo.Count -eq 1 -and $amo[0] -eq $libver) "專案檔是 $($amo -join '、')，啟動檔的 LIBVER 是 $libver"
    $manual   = Get-Content -LiteralPath (Join-Path $root 'docs\manual.md') -Raw -Encoding UTF8
    $unlisted = @($packages | Where-Object { -not $manual.Contains("| $($_.Groups[1].Value) | $($_.Groups[2].Value) |") } | ForEach-Object { $_.Groups[1].Value })
    Check "套件版本：說明書的放行清單和專案檔一致（$($packages.Count) 個）" ($packages.Count -gt 0 -and $unlisted.Count -eq 0) "說明書沒有或版本不同：$($unlisted -join '、')"
}

# API 說明要列出程式裡的每一個端點，文件提到的指令都要存在。改名或新增時最容易漏掉這兩件。
$apiSources = @(Get-ChildItem -LiteralPath (Join-Path $root 'src\Host\Endpoints') -Filter *.cs -ErrorAction SilentlyContinue) +
              @(Get-ChildItem -LiteralPath (Join-Path $root 'src\Host') -Filter *.cs -ErrorAction SilentlyContinue)
$apiPage = Join-Path $root 'src\Console\PowerBI_Visualizer.html'        # API 文件是儀表板的一個分頁，內容在 <template id="apiDoc"> 裡
if ($apiSources.Count -gt 0 -and (Test-Path -LiteralPath $apiPage)) {
    $inCode = @($apiSources | ForEach-Object { [regex]::Matches([System.IO.File]::ReadAllText($_.FullName), '\.Map(?:Get|Post|Put|Delete)\("(/api/[^"]+)"') } |
        ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
    $page   = [regex]::Match([System.IO.File]::ReadAllText($apiPage), '(?s)<template id="apiDoc">(.*?)</template>').Groups[1].Value
    $inPage = @([regex]::Matches($page, '/api/[a-z][a-z/-]*[a-z]') | ForEach-Object { $_.Value } | Sort-Object -Unique)
    $absent = @($inCode | Where-Object { $inPage -notcontains $_ })
    $ghost  = @($inPage | Where-Object { $inCode -notcontains $_ })
    Check "API 說明：端點和程式一致（$($inCode.Count) 個）" ($inCode.Count -gt 0 -and $absent.Count -eq 0 -and $ghost.Count -eq 0) `
          "沒寫到的：$($absent -join '、')；程式裡沒有的：$($ghost -join '、')"
    $said   = @([regex]::Matches($page, '(\d+) 個 API 端點') | ForEach-Object { $_.Groups[1].Value })
    Check "API 說明：寫的端點數是對的" (@($said | Where-Object { $_ -ne "$($inCode.Count)" }).Count -eq 0) "寫的是 $($said -join '、')，程式裡有 $($inCode.Count) 個"
}
$clientText = [System.IO.File]::ReadAllText((Join-Path $root 'tools\PBI-Bridge.ps1'))
$commands   = @([regex]::Matches($clientText, '(?m)^function ([\w-]+)') | ForEach-Object { $_.Groups[1].Value })
# 規範、手冊、儀表板頁面（含教學）、開發文件與風格範例。docs\decisions 是紀錄，會提到已經移除的指令，不查；計畫檔只在擁有者的電腦上。
$guides     = @('AGENTS.md', 'README.md', 'src\Console\PowerBI_Visualizer.html' | ForEach-Object { Join-Path $root $_ }) +
              @('docs', 'docs\plan', 'packs\style.neutral' | ForEach-Object { Get-ChildItem -LiteralPath (Join-Path $root $_) -Filter *.md -ErrorAction SilentlyContinue } |
                  Where-Object { $_.Name -ne 'productization-plan.md' } | ForEach-Object { $_.FullName })
$unknown    = @($guides | Where-Object { Test-Path -LiteralPath $_ } | ForEach-Object {
    $file = Split-Path $_ -Leaf
    [regex]::Matches([System.IO.File]::ReadAllText($_), '\b[A-Z][a-z]+-Pbi[A-Za-z]+|\bInvoke-Dax\b') | ForEach-Object { $_.Value } | Sort-Object -Unique |
        Where-Object { $commands -notcontains $_ } | ForEach-Object { "$file 的 $_" } })
Check "文件與儀表板頁面提到的指令都存在" ($commands.Count -gt 0 -and $unknown.Count -eq 0) "找不到：$($unknown -join '、')"
$help       = [regex]::Match($clientText, '(?s)function Get-PbiHelp \{.*?\n\}').Value
$unlistedFn = @($commands | Where-Object { $_ -notmatch '^Format-' -and $_ -notin 'Invoke-PbiApi', 'New-PbiError', 'Get-PbiApiKey', 'Get-PbiRootPath', 'Get-PbiHelp' -and -not $help.Contains($_) })
Check "Get-PbiHelp 列出每一個指令" ($unlistedFn.Count -eq 0) "沒列出：$($unlistedFn -join '、')"
# 批次可用的操作寫在三個地方：程式的派送表、Invoke-PbiBatch 的說明、API 說明。新增操作時後兩份最容易漏（P-044）。
$opsFile = Join-Path $root 'src\Connectors\Desktop\ModelOperations.cs'
if ((Test-Path -LiteralPath $opsFile) -and $page) {
    $opsCode = @([regex]::Matches([System.IO.File]::ReadAllText($opsFile), '(?m)^\s*"([a-z]+(?:-[a-z]+)*)"\s*=>\s*Op') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
    $opLists = [ordered]@{
        'Invoke-PbiBatch 的說明' = [regex]::Match($clientText, '(?s)可用的 Op：(.*?)\r?\n\s*\r?\n').Groups[1].Value
        'API 說明的批次'         = [regex]::Match($page, '(?s)可用的 Op：</strong>(.*?)</p>').Groups[1].Value }
    foreach ($name in $opLists.Keys) {
        $listed  = @([regex]::Matches(($opLists[$name] -replace '<[^>]+>', ' '), '[a-z]+(?:-[a-z]+)*') | ForEach-Object { $_.Value } | Sort-Object -Unique)
        $notList = @($opsCode | Where-Object { $listed -notcontains $_ })
        $notCode = @($listed | Where-Object { $opsCode -notcontains $_ })
        Check "${name}：批次可用的操作和程式一致（$($opsCode.Count) 個）" ($opsCode.Count -gt 0 -and $notList.Count -eq 0 -and $notCode.Count -eq 0) `
              "沒列出：$($notList -join '、')；程式裡沒有：$($notCode -join '、')"
    }
}

# 沒有人回答時，AI 讀到的那句話不能叫它再試一次（P-054）。使用者在頁面上看到的是另一句，寫在 refusalText。
$confirm = [System.IO.File]::ReadAllText((Join-Path $root 'src\Host\Approval\HumanConfirm.cs'))
$timeout = [regex]::Match($confirm, 'Answer\.Timeout\s*=>\s*\$"([^\r\n]*)"').Groups[1].Value
Check "確認視窗沒有人回答：請 AI 先告訴使用者，不叫它重送" ($timeout -match '他說可以之前不要再送' -and $timeout -notmatch '再試一次') $timeout

# 儀表板（PowerBI_Visualizer.html）。這三件事壞掉的時候沒有任何錯誤訊息：頁面連到外面去（這是管資料外流的工具）、
# 呼叫了服務沒有的端點、「資料保護」分頁的標題和服務認的那一串對不上
# （服務靠視窗標題判斷「一鍵關閉保護」是不是使用者本人在那一頁按的）。
$dashFile = Join-Path $root 'src\Console\PowerBI_Visualizer.html'
if ((Test-Path -LiteralPath $dashFile) -and @($inCode).Count -gt 0) {
    $dash     = [System.IO.File]::ReadAllText($dashFile)
    $outside  = @([regex]::Matches($dash, '(?i)(?:src|href)\s*=\s*["'']\s*(?:https?:)?//(?!localhost[:/])[^"'']+|@import|url\(\s*["'']?https?:') | ForEach-Object { $_.Value })
    Check "儀表板：不載入任何外部資源" ($outside.Count -eq 0) "找到：$($outside -join '、')"
    $called   = @([regex]::Matches($dash, '[''"`](/api/[a-z][a-z/-]*[a-z])') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
    $missing  = @($called | Where-Object { $inCode -notcontains $_ })
    Check "儀表板：呼叫的端點服務都有（$($called.Count) 個）" ($called.Count -gt 0 -and $missing.Count -eq 0) "服務沒有：$($missing -join '、')"
    $presence = [System.IO.File]::ReadAllText((Join-Path $root 'src\Host\Approval\HumanPresence.cs'))
    $mark     = [regex]::Match($presence, 'DashboardTitleMark\s*=\s*"([^"]+)"').Groups[1].Value
    $titles   = [regex]::Match($dash, '(?s)const PAGE_TITLE = \{(.*?)\};').Groups[1].Value
    $pairs    = @([regex]::Matches($titles, "(\w+):\s*'([^']*)'") | ForEach-Object { [pscustomobject]@{ View = $_.Groups[1].Value; Title = $_.Groups[2].Value } })
    $marked   = @($pairs | Where-Object { $_.Title.Contains($mark) } | ForEach-Object { $_.View })
    Check "儀表板：只有「資料保護」分頁的標題帶著服務認的那一串" ($mark -ne '' -and $pairs.Count -ge 2 -and $marked.Count -eq 1 -and $marked[0] -eq 'protection') `
          "服務認的是「$mark」，帶著它的分頁：$($marked -join '、')"

    # 開關在三個分頁都有，但服務只認「資料保護」分頁的標題：在別頁關掉保護時沒有先切過去，每次都會多跳一次確認視窗
    $onSwitch = [regex]::Match($dash, '(?s)async function onSwitch\(key[^)]*\) \{(.*?)\n        \}').Groups[1].Value
    Check "儀表板：關掉保護或讓 AI 直接改之前，先切到「資料保護」分頁" (
        $onSwitch -match "loosen && view !== 'protection'" -and $onSwitch.IndexOf("setView('protection')") -ge 0 -and
        $onSwitch.IndexOf("setView('protection')") -lt $onSwitch.IndexOf('askAllOpen()') -and $dash.Contains('role="switch"')) "服務會認不出是使用者本人按的"

    # 選好「一直開著」之後頁面剛好重畫，選單跳回 60 分鐘，打開的就不是使用者選的那一個
    Check "儀表板：選好要開多久，頁面重畫也不會忘記" ($dash -match "(?s)addEventListener\('change'.{0,200}data-pause-minutes.{0,80}pauseChoice = Number") "選單會跳回預設值"
    # 選單只在關著的時候出現的話，打開之後就看不到、也改不了時間（問題紀錄 P-052）
    Check "儀表板：「讓 AI 直接改」開著的時候也有時間選單，選了就生效" (
        $dash -match 'extra: pauseMenu\(paused\)' -and $dash -match "(?s)data-pause-minutes\].{0,300}pausedUntil > Date\.now\(\)\) onSwitch\('ask', true\)") "打開之後選單不見了，或選了沒有反應"

    # 下面四件事壞掉時畫面看起來正常，要到特定操作才出錯（問題紀錄 P-026）
    $loadStart  = [regex]::Match($dash, '(?s)async function fetchSchema\(\) \{(.*?)\bawait\b').Groups[1].Value
    Check "儀表板：讀新的模型之前先清掉上一份" ($loadStart -match 'tables\s*=\s*\[\]' -and $loadStart -match 'activeTable\s*=\s*null') `
          "換檔案失敗或還在讀的時候，搜尋會把上一份模型的資料表畫出來"
    $loose      = @([regex]::Matches($dash, '(?:if \(|!)\s*PAGE_TITLE\[') | ForEach-Object { $_.Value })
    Check "儀表板：網址的 # 只認自己的分頁名稱" ($loose.Count -eq 0 -and $dash.Contains('Object.hasOwn(PAGE_TITLE')) "#constructor 這類字會被當成分頁"
    Check "儀表板：對話框開著或儲存中，後面的頁面不能操作" ($dash -match '\.inert\s*=') "鍵盤還走得到檔案選單，等確認的那幾輪會送到另一份檔案"
    $narrow     = [regex]::Match($dash, '(?s)@media \(max-width: 900px\) \{(.*?)\n        \}').Groups[1].Value
    $hiddenOnes = @([regex]::Matches($narrow, '([^{}]+)\{[^}]*display:\s*none[^}]*\}') | ForEach-Object { $_.Groups[1].Value })
    $navButtons = @([regex]::Matches($dash, '<button class="vs"[^>]*>') | ForEach-Object { $_.Value })
    Check "儀表板：窄螢幕的分頁按鈕還有名稱，模型分頁選得到資料表" (
        $narrow -ne '' -and @($hiddenOnes | Where-Object { $_ -match '\.vs \.lbl' }).Count -eq 0 -and
        $navButtons.Count -ge 4 -and @($navButtons | Where-Object { $_ -notmatch 'title="' }).Count -eq 0 -and
        $narrow -match 'data-view="model"\] \.sidebar') "按鈕只剩圖示、沒有名稱，或資料表清單被整個藏起來"
}

# 報表風格是「風格文件」，不綁任何一家公司（2026-12-17 的決定）。程式、頁面與給 AI 的規範裡不該再出現公司名稱；
# 說明書裡交代舊版模式怎麼接續的那幾句不在這裡檢查。
$neutralFiles = @('src\Console\PowerBI_Visualizer.html', 'AGENTS.md', 'tools\PBI-Bridge.ps1', 'tools\Build-ShareBundle.ps1',
                  'packs\README.md', 'packs\style.neutral\pack.yaml', 'packs\style.neutral\guide.md', 'packs\style.neutral\theme.json', 'packs\style.neutral\README.md') +
                 @(Get-ChildItem -LiteralPath (Join-Path $root 'src\Host\Endpoints'), (Join-Path $root 'src\Host\Stores'), (Join-Path $root 'src\Core\Packs') -Filter *.cs |
                   ForEach-Object { $_.FullName.Substring($root.Length).TrimStart('\') })
$named = @($neutralFiles | Where-Object { $p = Join-Path $root $_; (Test-Path -LiteralPath $p) -and [System.IO.File]::ReadAllText($p) -match '(?i)moxa' })
Check "報表風格：程式、頁面與規範不出現公司名稱（$($neutralFiles.Count) 個檔案）" ($neutralFiles.Count -gt 12 -and $named.Count -eq 0) "出現在：$($named -join '、')"

# .NET 的版本也寫在好幾個地方。啟動檔的輸出路徑沒跟著改，會一直跑舊版的服務而沒有任何錯誤訊息。
$projects = @('src\Host\pbibridge_csharp.csproj', 'src\Core\Core.csproj', 'src\Connectors\Desktop\Desktop.csproj', 'tests\Core.Tests\Core.Tests.csproj' |
    ForEach-Object { Join-Path $root $_ } | Where-Object { Test-Path -LiteralPath $_ })
if ($projects.Count -gt 0) {
    $tfms  = @($projects | ForEach-Object { [regex]::Match((Get-Content -LiteralPath $_ -Raw -Encoding UTF8), '<TargetFramework>net(\d+)\.0<').Groups[1].Value } | Sort-Object -Unique)
    $major = $tfms[0]
    $named = @([regex]::Matches($batText, 'DotNet\.SDK\.(\d+)|GEQ (\d+) set|"TFM=net(\d+)\.0"|download/dotnet/(\d+)\.0') |
        ForEach-Object { @($_.Groups[1].Value, $_.Groups[2].Value, $_.Groups[3].Value, $_.Groups[4].Value) -ne '' })
    $ci    = Join-Path $root '.github\workflows\check.yml'
    if (Test-Path -LiteralPath $ci) { $named += [regex]::Match((Get-Content -LiteralPath $ci -Raw -Encoding UTF8), 'dotnet-version: (\d+)\.0\.x').Groups[1].Value }
    $other = @($named | Where-Object { $_ -ne $major } | Sort-Object -Unique)
    Check ".NET 版本：專案、啟動檔與 CI 一致（.NET $major，$($named.Count) 處）" ($tfms.Count -eq 1 -and $named.Count -ge 4 -and $other.Count -eq 0) "專案檔是 $($tfms -join '、')，其他地方還有 $($other -join '、')"
}

# AGENTS.md 是所有代理共用的規範，每次對話都會載入，所以有上限；其餘章節在 docs\ 讓 AI 用到才讀。
# 指過去的路徑不能是斷的，否則那一類工作的規範等於不存在。
# 位元組上限是 Antigravity 的：規則檔超過 24,000 位元組的部分會被截掉，後面的規則就等於沒有。
$rulesMd = Join-Path $root 'AGENTS.md'
if (Test-Path -LiteralPath $rulesMd) {
    $text    = Get-Content -LiteralPath $rulesMd -Raw -Encoding UTF8
    $chars   = ($text -replace "`r", '').Length
    $bytes   = [System.Text.Encoding]::UTF8.GetByteCount($text)
    Check "AGENTS.md 沒有超過上限（$chars 字元、$bytes 位元組）" ($chars -le 9000 -and $bytes -le 24000) "上限是 9,000 字元、24,000 位元組。把細節搬到 docs\"
    $claude  = Get-Content -LiteralPath (Join-Path $root 'CLAUDE.md') -Raw -Encoding UTF8
    Check "CLAUDE.md 只引用 AGENTS.md，沒有另一份規範" ($claude -match '(?m)^@AGENTS\.md\s*$' -and $claude.Length -le 500) "規範只寫在 AGENTS.md，兩邊各寫一份會不一致"
    $refs    = @([regex]::Matches($text, 'docs\\([\w\-]+\.md)') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
    $missing = @($refs | Where-Object { -not (Test-Path -LiteralPath (Join-Path $root "docs\$_")) })
    Check "AGENTS.md 指到的 docs\ 文件都存在（$($refs.Count) 份）" ($refs.Count -gt 0 -and $missing.Count -eq 0) "找不到：$($missing -join '、')"
}

# 文件之間的指路不能斷：刪掉或搬走一份文件時，還指著它的地方要一起改。
# 檢查三種寫法：Markdown 連結（含頁內的標題錨點）、反引號裡的 docs 路徑、反引號裡只寫檔名的 .md。
# docs\decisions 是歷史記錄，不檢查；匯出的計畫只放在維護者的電腦，所以略過。
$docFiles = @('README.md', 'CLAUDE.md', 'AGENTS.md' | ForEach-Object { Join-Path $root $_ } | Where-Object { Test-Path -LiteralPath $_ })
$docFiles += @('docs', 'docs\plan' | ForEach-Object { Join-Path $root $_ } | Where-Object { Test-Path -LiteralPath $_ } |
    ForEach-Object { Get-ChildItem -LiteralPath $_ -Filter *.md -File } | Where-Object { $_.Name -ne 'productization-plan.md' } |
    ForEach-Object { $_.FullName })
function Get-HeadingAnchors([string]$Path) {
    foreach ($line in (Get-Content -LiteralPath $Path -Encoding UTF8)) {
        if ($line -match '^#+\s+(.+?)\s*$') { (($Matches[1] -replace '[^\w\- ]', '') -replace ' ', '-').ToLowerInvariant() }
    }
}
$knownNames = @($docFiles | ForEach-Object { Split-Path -Leaf $_ }) + @(Get-ChildItem -LiteralPath (Join-Path $root 'docs\decisions') -Filter *.md -File -ErrorAction SilentlyContinue | ForEach-Object { $_.Name })
$otherNames = @('GEMINI.md', 'SKILL.md', 'productization-plan.md', 'guide.md')      # 別的工具的檔案、不進 repo 的計畫，以及每份風格文件裡的指南
$broken = @(); $linkCount = 0
foreach ($file in $docFiles) {
    $text = Get-Content -LiteralPath $file -Raw -Encoding UTF8
    $name = $file.Substring($root.Length).TrimStart('\')
    foreach ($m in [regex]::Matches($text, '\]\((?!https?:)([^)#\s]*)(?:#([^)\s]+))?\)')) {
        $linkCount++
        $target = $file
        if ($m.Groups[1].Value) { $target = Join-Path (Split-Path -Parent $file) ($m.Groups[1].Value -replace '/', '\') }
        if (-not (Test-Path -LiteralPath $target)) { $broken += "$name → $($m.Groups[1].Value)"; continue }
        if ($m.Groups[2].Success -and @(Get-HeadingAnchors $target) -notcontains $m.Groups[2].Value) { $broken += "$name → #$($m.Groups[2].Value)" }
    }
    foreach ($m in [regex]::Matches($text, '`(docs[\\/][\w\-\\/]+\.md)`')) {
        $path = $m.Groups[1].Value -replace '/', '\'
        if ($path -match 'phase-N-|productization-plan') { continue }
        $linkCount++
        if (-not (Test-Path -LiteralPath (Join-Path $root $path))) { $broken += "$name → $path" }
    }
    foreach ($m in [regex]::Matches($text, '`([\w\-]+\.md)`')) {
        $leaf = $m.Groups[1].Value
        if ($leaf -match 'phase-N-' -or $otherNames -contains $leaf) { continue }
        $linkCount++
        if ($knownNames -notcontains $leaf) { $broken += "$name → $leaf" }
    }
}
Check "文件之間的連結都指得到（$linkCount 個）" ($linkCount -gt 0 -and $broken.Count -eq 0) "斷掉的：$($broken -join '、')"

# =============================================================================
# ② 載入橋接函式
# =============================================================================
Write-Host "② 用戶端函式（請求路徑與 body）" -ForegroundColor Cyan

if ($bridgeBroken) {
    # 載入一份解析不了的檔案只會噴出整頁亂碼 —— 上面已經指出是哪一行，這裡直接收尾
    Check 'PBI-Bridge.ps1 可以載入' $false "語法解析失敗（見上），略過函式檢查"
    Write-Host ""
    Write-Host ("結果：{0} 通過 / {1} 失敗" -f $script:Pass, $script:Failures.Count) -ForegroundColor Red
    exit 1
}

$oldQuiet = $env:PBI_BRIDGE_QUIET
$env:PBI_BRIDGE_QUIET = '1'
try     { . (Join-Path $PSScriptRoot 'PBI-Bridge.ps1') }
finally { $env:PBI_BRIDGE_QUIET = $oldQuiet }

# ── ②-a 真的 Invoke-PbiApi：編碼與標頭 ─────────────────────────────────────
# 這是整個工具最容易踩的坑（PowerShell 5.1 送字串 body 不是 UTF-8），所以拿真的函式來測，
# 只把最底層的 Invoke-RestMethod 與金鑰讀取換掉 —— 不發出任何網路請求，也不讀真的金鑰。

# 換掉之前先看一眼真的那個：金鑰只該從使用者資料夾讀（只看原始碼，不執行它）
$keyReader = (Get-Command Get-PbiApiKey).Definition
Check 'Get-PbiApiKey 從使用者資料夾讀金鑰，不讀專案資料夾' `
      (($keyReader -match 'LocalApplicationData') -and ($keyReader -notmatch 'appsettings|Get-PbiRootPath')) `
      "金鑰由服務產生，存在 %LOCALAPPDATA%\PBI_AI_Bridge\api-key.txt；專案資料夾裡沒有金鑰"

$script:Rest = $null
function Get-PbiApiKey { 'TEST-KEY-NOT-REAL' }
function Invoke-RestMethod {
    param($Uri, $Method, $Headers, $ContentType, $Body, $TimeoutSec)
    $script:Rest = [PSCustomObject]@{
        Uri = "$Uri"; Method = "$Method"; Headers = $Headers; ContentType = "$ContentType"; Body = $Body
    }
    [PSCustomObject]@{ ok = $true }
}

$script:PbiTarget = $null
$null = Invoke-PbiApi -Path '/api/schema'
Check 'Invoke-PbiApi GET：網址正確、帶金鑰、沒選目標時不帶 X-PBI-Target' (
    $script:Rest.Uri -eq 'http://localhost:5500/api/schema' -and
    $script:Rest.Headers['X-API-Key'] -eq 'TEST-KEY-NOT-REAL' -and
    -not $script:Rest.Headers.ContainsKey('X-PBI-Target')) "實際送出的網址：$($script:Rest.Uri)"

$script:PbiTarget = '55820'
$null = Invoke-PbiApi -Path '/api/upsert-measure' -Method POST -Body @{
    TableName = '量值'; MeasureName = '銷售總額'; Expression = "SUM('訂單'[金額])"
}
$sent    = $script:Rest.Body
$decoded = if ($sent -is [byte[]]) { [System.Text.Encoding]::UTF8.GetString($sent) | ConvertFrom-Json } else { $null }
Check 'Invoke-PbiApi POST：body 以位元組送出（不是字串）' ($sent -is [byte[]]) `
      "送字串的話 PowerShell 5.1 會用系統碼頁編碼，中文在傳輸中損毀"
Check 'Invoke-PbiApi POST：中文經過 UTF-8 編碼後原樣還原' (
    $decoded -and $decoded.TableName -ceq '量值' -and $decoded.MeasureName -ceq '銷售總額' -and
    $decoded.Expression -ceq "SUM('訂單'[金額])") ""
Check 'Invoke-PbiApi POST：Content-Type 標明 charset=utf-8' ($script:Rest.ContentType -match 'charset=utf-8') ""
Check 'Invoke-PbiApi：選定目標後帶上 X-PBI-Target' ($script:Rest.Headers['X-PBI-Target'] -eq '55820') ""
$script:PbiTarget = $null
# 丟字串的話 PowerShell 會把整段說明印三次（訊息、CategoryInfo、FullyQualifiedErrorId）。403 的說明很長，只該印一次
function Invoke-RestMethod { throw '連不上服務' }
$apiError = $null; try { $null = Invoke-PbiApi -Path '/api/schema' } catch { $apiError = $_ }
Check 'Invoke-PbiApi：錯誤的說明只在訊息裡出現一次，不重複印在錯誤代號與分類上' (
    $apiError -and "$apiError" -match '^API 錯誤 \(/api/schema\): .*連不上服務' -and
    $apiError.FullyQualifiedErrorId -eq 'PbiApi' -and "$($apiError.CategoryInfo)" -notmatch '連不上服務') "代號：$($apiError.FullyQualifiedErrorId)"
Remove-Item function:Invoke-RestMethod

# ── ②-b 把 Invoke-PbiApi 換成記錄用的替身，逐一核對每個函式送出的請求 ──────────
$script:Calls  = New-Object System.Collections.ArrayList
$script:Canned = @{}          # 端點路徑 → 要回傳的假資料

function Invoke-PbiApi {
    param([string]$Path, [string]$Method = 'GET', [hashtable]$Body,
          [int]$TimeoutSec = 120, [switch]$NoRetry)
    # 和真的一樣走一遍 JSON 序列化再解回來：核對的是「伺服器會收到的東西」，不是 PowerShell 物件
    $json = $null
    if ($Method -eq 'POST') { $json = ($Body | ConvertTo-Json -Compress -Depth 10) | ConvertFrom-Json }
    [void]$script:Calls.Add([PSCustomObject]@{
        Path = $Path; Method = $Method; Body = $Body; Json = $json
    })
    if ($script:Canned.ContainsKey($Path)) {
        $canned = $script:Canned[$Path]
        if ($canned -is [scriptblock]) { return (& $canned $json) }      # 回應要看送了什麼的時候用
        return $canned
    }
    [PSCustomObject]@{ message = 'ok' }
}

function Test-Same($Actual, $Expected) {
    if ($Expected -is [array]) {
        return ($Actual -is [array]) -and ((@($Actual) -join "`n") -ceq (@($Expected) -join "`n"))
    }
    if ($Expected -is [bool]) { return ($Actual -is [bool]) -and ($Actual -eq $Expected) }
    return "$Actual" -ceq "$Expected"
}

function Expect-Call {
    <#  執行 $Act，核對它送出的最後一個請求：路徑、body 裡該有的值、不該出現的鍵  #>
    param([string]$Fn, [string]$Name, [scriptblock]$Act, [string]$Path,
          [hashtable]$Has = @{}, [string[]]$Lacks = @())
    $script:Covered[$Fn] = $true
    $n = $script:Calls.Count
    try { $null = & $Act 6>$null } catch { Check "${Fn}：$Name" $false "丟出例外：$_"; return }
    if ($script:Calls.Count -eq $n) { Check "${Fn}：$Name" $false "沒有呼叫任何端點"; return }
    $c = $script:Calls[$script:Calls.Count - 1]
    $problems = @()
    if ($c.Path -ne $Path) { $problems += "端點是 $($c.Path)，預期 $Path" }
    foreach ($k in $Has.Keys) {
        # 不能寫成 $actual = if (...) { $c.Json.$k }：if 當運算式用時輸出會經過管線，
        # 單一元素的陣列被攤平成純量 —— 剛好把「是不是陣列」這個要檢查的東西弄丟。
        $actual = $null
        if ($c.Json) { $actual = $c.Json.$k }
        if (-not (Test-Same $actual $Has[$k])) {
            $problems += "body.$k = [$(@($actual) -join ',')]（$(if ($null -eq $actual) { 'null' } else { $actual.GetType().Name })），預期 [$(@($Has[$k]) -join ',')]"
        }
    }
    foreach ($k in $Lacks) {
        if ($c.Json -and ($c.Json.PSObject.Properties.Name -contains $k)) { $problems += "body 不該有 $k（沒指定的參數不能送出去蓋掉原值）" }
    }
    Check "${Fn}：$Name" ($problems.Count -eq 0) ($problems -join '；')
}

function Expect-Throw {
    <#  $Act 必須在本機就丟出例外，而且不能有任何請求送出去  #>
    param([string]$Fn, [string]$Name, [scriptblock]$Act)
    $script:Covered[$Fn] = $true
    $n = $script:Calls.Count
    $threw = $false
    try { $null = & $Act 6>$null } catch { $threw = $true }
    Check "${Fn}：$Name" ($threw -and $script:Calls.Count -eq $n) `
          $(if (-not $threw) { '應該要被擋下，卻沒有丟出例外' } else { '丟了例外，但請求已經送出去了' })
}

# ── 讀取 ────────────────────────────────────────────────────────────────────
Expect-Call Get-PbiSchema        '端點' { Get-PbiSchema }        '/api/schema'
Expect-Call Get-PbiRelationships '端點' { Get-PbiRelationships } '/api/relationships'
Expect-Call Get-PbiRoles         '端點' { Get-PbiRoles }         '/api/roles'
Expect-Call Get-PbiExpressions   '端點' { Get-PbiExpressions }   '/api/expressions'
Expect-Call Test-PbiModel        '端點' { Test-PbiModel }        '/api/validate'
Expect-Call Test-PbiReport       '端點' { Test-PbiReport }       '/api/validate-report'
Expect-Call Get-PbiInfo          '端點' { Get-PbiInfo }          '/api/pbi-info'
Expect-Call Get-PbiDesktopState  '端點' { Get-PbiDesktopState }  '/api/desktop-state'
Expect-Call Update-PbiReport     '預設只載入報表' { Update-PbiReport } '/api/desktop-reload' -Has @{ ReloadModel = $false }
Expect-Call Update-PbiReport     '-Model 連模型一起' { Update-PbiReport -Model -SkipCheck } '/api/desktop-reload' -Has @{ ReloadModel = $true }
Expect-Call Get-PbiScreenshot    '整頁不送範圍' { Get-PbiScreenshot -Page 總覽 } '/api/desktop-screenshot' -Has @{ Page = '總覽'; Scale = 1 } -Lacks 'Region', 'Visual', 'AskUser'
Expect-Call Get-PbiScreenshot    '範圍是四個數字的陣列' { Get-PbiScreenshot -Page 總覽 -Region 0, 480, 1280, 300 } '/api/desktop-screenshot' -Has @{ Region = @(0, 480, 1280, 300) } -Lacks 'Visual'
Expect-Call Get-PbiScreenshot    '-Visual 與 -AskUser' { Get-PbiScreenshot -Page 總覽 -Visual abc123 -AskUser } '/api/desktop-screenshot' -Has @{ Visual = 'abc123'; AskUser = $true } -Lacks 'Region'
# 重新載入之前先跑報表健檢：有錯誤就不能送出重新載入
$script:Canned['/api/validate-report'] = [PSCustomObject]@{ errorCount = 2; warningCount = 0 }
$n = $script:Calls.Count; $thrown = $null
try { $null = Update-PbiReport } catch { $thrown = "$_" }
Check 'Update-PbiReport：報表健檢有錯誤就不重新載入' (
    $thrown -match '2 個錯誤' -and @($script:Calls | Select-Object -Skip $n | Where-Object { $_.Path -eq '/api/desktop-reload' }).Count -eq 0) "例外：$thrown"
# 截圖：報表檔改過（服務回 needsCheck）才跑健檢，有錯誤就不帶 Checked 重送，服務也就不會重新載入（P-038）
$script:Canned['/api/desktop-screenshot'] = { param($sent) if ($sent.Checked) { [PSCustomObject]@{ file = 'C:\temp\shot.png'; page = '總覽'; bytes = 45000; visuals = 2; reloaded = $true } } else { [PSCustomObject]@{ needsCheck = $true } } }
$n = $script:Calls.Count; $thrown = $null
try { $null = Get-PbiScreenshot -Page 總覽 } catch { $thrown = "$_" }
$sent = @($script:Calls | Select-Object -Skip $n | Where-Object { $_.Path -eq '/api/desktop-screenshot' })
Check 'Get-PbiScreenshot：報表檔改過而健檢有錯誤，就不重新載入也不截圖' (
    $thrown -match '2 個錯誤' -and $sent.Count -eq 1 -and -not $sent[0].Json.Checked) "例外：$thrown；送了 $($sent.Count) 次"
$script:Canned['/api/validate-report'] = [PSCustomObject]@{ errorCount = 0; warningCount = 0 }
$n = $script:Calls.Count
$shot = @(Get-PbiScreenshot -Page 總覽)
$sent = @($script:Calls | Select-Object -Skip $n | Where-Object { $_.Path -eq '/api/desktop-screenshot' })
Check 'Get-PbiScreenshot：報表檔改過而健檢通過，帶 Checked 再送一次' (
    $sent.Count -eq 2 -and $sent[1].Json.Checked -eq $true -and $shot[0] -ceq 'C:\temp\shot.png' -and $shot[1] -match '重新載入') "送了 $($sent.Count) 次；輸出：$($shot -join ' | ')"
$n = $script:Calls.Count
$null = Get-PbiScreenshot -Page 總覽 -SkipCheck
$after = @($script:Calls | Select-Object -Skip $n)
Check 'Get-PbiScreenshot：-SkipCheck 直接帶 Checked，不跑健檢' (
    $after.Count -eq 1 -and $after[0].Json.Checked -eq $true) "呼叫：$(($after | ForEach-Object Path) -join ', ')"
$script:Canned['/api/desktop-screenshot'] = [PSCustomObject]@{ file = 'C:\temp\shot.png'; page = '總覽'; bytes = 45000; visuals = 2 }
$n = $script:Calls.Count
$null = Get-PbiScreenshot -Page 總覽
$after = @($script:Calls | Select-Object -Skip $n)
Check 'Get-PbiScreenshot：報表檔沒改過就不跑健檢，只呼叫一次' (
    $after.Count -eq 1 -and $after[0].Path -eq '/api/desktop-screenshot' -and -not $after[0].Json.Checked) "呼叫：$(($after | ForEach-Object Path) -join ', ')"
$script:Canned.Remove('/api/desktop-screenshot')
$script:Canned.Remove('/api/validate-report')
$script:Canned['/api/desktop-reload'] =[PSCustomObject]@{ message = '已從磁碟重新載入報表（模型沒有動）'; seconds = 0.9 }
$line = @(Update-PbiReport)
Check 'Update-PbiReport：成功時只回一行' ($line.Count -eq 1 -and $line[0] -match '重新載入' -and $line[0] -match '0\.9 秒' -and $line[0] -match '報表健檢 0 個錯誤') "輸出：$($line -join ' | ')"
$script:Canned.Remove('/api/desktop-reload')
$script:Canned['/api/desktop-state'] = [PSCustomObject]@{ available = $true; file = 'C:\work\Sample.pbip'; kind = 'PBIP'; hasUnsavedChanges = $true }
Check 'Get-PbiDesktopState -Text：一行講檔名與有沒有未存檔的變更' ((Get-PbiDesktopState -Text) -ceq 'Sample.pbip（PBIP）：有未存檔的變更') "輸出：$(Get-PbiDesktopState -Text)"
$script:Canned['/api/desktop-state'] = [PSCustomObject]@{ available = $false; reason = '連不上' }
Check 'Get-PbiDesktopState -Text：連不上時講原因' ((Get-PbiDesktopState -Text) -match '連不上') ''
# P-037：Power BI 開著對話框。不要說成連不上，照服務給的說明請使用者關掉
$script:Canned['/api/desktop-state'] = [PSCustomObject]@{ available = $false; blocked = $true; reason = '❌ Power BI 現在不接受操作。多半是它開著一個對話框' }
$state = Get-PbiDesktopState -Text
Check 'Get-PbiDesktopState：Power BI 開著對話框時照實講，不說成連不上' ($state -match '對話框' -and $state -notmatch '連不上') "輸出：$state"
$script:Canned.Remove('/api/desktop-state')
$script:Canned['/api/desktop-screenshot'] = [PSCustomObject]@{ file = 'C:\temp\shot.png'; page = '總覽'; region = @(0, 480, 1280, 300); bytes = 45000; visuals = 2; asked = $false }
$shot = @(Get-PbiScreenshot -Page 總覽 -Region 0, 480, 1280, 300)
Check 'Get-PbiScreenshot：第一行是檔案路徑，第二行是說明' ($shot.Count -eq 2 -and $shot[0] -ceq 'C:\temp\shot.png' -and $shot[1] -match '2 個視覺' -and $shot[1] -match '44 KB') "輸出：$($shot -join ' | ')"
# P-033：不在螢幕上的範圍是一張空白的圖。直接講，不要讓 AI 把空白的圖讀進對話
$script:Canned['/api/desktop-screenshot'] = [PSCustomObject]@{ file = 'C:\temp\shot.png'; page = '總覽'; region = @(0, 1220, 1280, 392); bytes = 1560; width = 976; height = 299; visuals = 2; asked = $false; reloaded = $false; settled = $true; waitedMs = 0; blank = $true }
$shot = @(Get-PbiScreenshot -Page 總覽 -Region 0, 1220, 1280, 392)
Check 'Get-PbiScreenshot：空白的圖多一行，講那一塊不在螢幕上' ($shot.Count -eq 3 -and $shot[1] -match '976x299' -and $shot[2] -match '空白' -and $shot[2] -match '不用開') "輸出：$($shot -join ' | ')"
# P-032：剛重新載入，等到上限畫面還在變
$script:Canned['/api/desktop-screenshot'] = [PSCustomObject]@{ file = 'C:\temp\shot.png'; page = '總覽'; bytes = 45000; visuals = 2; asked = $false; reloaded = $true; settled = $false; waitedMs = 15200; blank = $false }
$shot = @(Get-PbiScreenshot -Page 總覽)
Check 'Get-PbiScreenshot：畫面還在變時多一行，講再截一次' ($shot.Count -eq 3 -and $shot[1] -match '重新載入' -and $shot[2] -match '15 秒' -and $shot[2] -match '再截一次') "輸出：$($shot -join ' | ')"
$script:Canned['/api/desktop-screenshot'] = [PSCustomObject]@{ file = 'C:\temp\shot.png'; page = '總覽'; bytes = 45000; visuals = 2; asked = $false; settled = $false; single = $true; frames = 1; restored = $true }
$shot = @(Get-PbiScreenshot -Page 總覽)
Check 'Get-PbiScreenshot：不是目前顯示的頁只截一張，輸出講明沒有比對' ($shot.Count -eq 3 -and $shot[2] -match '不是目前顯示的頁' -and $shot[2] -match '沒有比對' -and $shot[2] -notmatch '還在變') "輸出：$($shot -join ' | ')"
Check 'Get-PbiScreenshot：視窗原本縮到最小時講已經還原' ($shot[1] -match '縮到最小' -and $shot[1] -match '還原') "輸出：$($shot[1])"
$script:Canned.Remove('/api/desktop-screenshot')
Expect-Call Get-PbiModelProps    '端點' { Get-PbiModelProps }    '/api/model-props'

$script:Canned['/api/snapshots'] = [PSCustomObject]@{ Snapshots = @('a.json', 'b.json') }
Expect-Call Get-PbiSnapshots '端點' { Get-PbiSnapshots } '/api/snapshots'

$script:Canned['/api/schema'] = [PSCustomObject]@{ Tables = @(
    [PSCustomObject]@{
        Name     = 'Dim 產品'
        Columns  = @([PSCustomObject]@{ Name = '類別'; DataType = 'String' },
                     [PSCustomObject]@{ Name = '單價'; DataType = 'Double' })
        Measures = @([PSCustomObject]@{ Name = '銷售總額'; Expression = 'SUM(x)'; FormatString = '#,0'; DisplayFolder = ''; Description = '' })
    },
    [PSCustomObject]@{ Name = '空表'; Columns = @(); Measures = @() }
) }
$script:Covered['Get-PbiMeasures'] = $true
$m = @(Get-PbiMeasures)
Check 'Get-PbiMeasures：攤平成一列一個量值，格式欄位叫 Format（與 Set-PbiMeasure -Format 對應）' (
    $m.Count -eq 1 -and $m[0].Table -eq 'Dim 產品' -and $m[0].Measure -eq '銷售總額' -and $m[0].Format -eq '#,0') ""
Check 'Get-PbiMeasures：-TableFilter 會過濾資料表' (@(Get-PbiMeasures -TableFilter '空*').Count -eq 0) ""

# 計算表公式：改之前要讀得到，改錯了才有舊公式可以寫回去（P-045）
$keepSchema = $script:Canned['/api/schema']
$script:Covered['Get-PbiTableExpression'] = $true
$script:Canned['/api/schema'] = [PSCustomObject]@{ Tables = @(
    [PSCustomObject]@{ Name = '日期表'; Expression = 'CALENDAR(DATE(2026,1,1), DATE(2026,12,31))'; MQuery = $null },
    [PSCustomObject]@{ Name = '銷售';   Expression = $null; MQuery = 'let x = 1 in x' }) }
$got = & { try { Get-PbiTableExpression '日期表' } catch { "例外：$_" } }
Check 'Get-PbiTableExpression：回傳計算表的公式' ("$got" -ceq 'CALENDAR(DATE(2026,1,1), DATE(2026,12,31))') "得到：$got"
$got = & { try { Get-PbiTableExpression '銷售'; '沒有丟出例外' } catch { "$_" } }
Check 'Get-PbiTableExpression：M 表會被拒絕，並指向 Get-PbiMQuery' ("$got" -match 'Get-PbiMQuery') "得到：$got"
$script:Canned['/api/schema'] = [PSCustomObject]@{ Tables = @([PSCustomObject]@{ Name = '日期表'; MQuery = $null }) }
$got = & { try { Get-PbiTableExpression '日期表'; '沒有丟出例外' } catch { "$_" } }
Check 'Get-PbiTableExpression：服務還是舊版時說要重新啟動，不說成不是計算表' ("$got" -match '重新啟動') "得到：$got"
$script:Canned['/api/schema'] = $keepSchema

# ── 實例切換 ────────────────────────────────────────────────────────────────
$script:Covered['Get-PbiInstances'] = $true
$script:Covered['Use-PbiInstance']  = $true
$one = [PSCustomObject]@{ port = 51111; fileName = '銷售報表.pbix'; filePath = 'C:\a\銷售報表.pbix'; windowTitle = '銷售報表'; kind = 'PBIX' }
$two = [PSCustomObject]@{ port = 52222; fileName = '銷售預測.pbip'; filePath = 'C:\b\銷售預測.pbip'; windowTitle = '銷售預測'; kind = 'PBIP' }
$script:Canned['/api/instances'] = [PSCustomObject]@{ Instances = @($one) }
$r = Get-PbiInstances
Check 'Get-PbiInstances：只有一個實例時仍是陣列（.Count = 1）' (($r -is [array]) -and $r.Count -eq 1) ""
$script:Canned['/api/instances'] = [PSCustomObject]@{ Instances = @($one, $two) }
$null = Use-PbiInstance 預測 6>$null
Check 'Use-PbiInstance：檔名片段唯一符合 → 記住 Port 與完整路徑' (
    $script:PbiTarget -eq '52222' -and $script:PbiTargetPath -eq 'C:\b\銷售預測.pbip') ""
$null = Use-PbiInstance 6>$null
Check 'Use-PbiInstance：不帶參數會清除選擇' ($null -eq $script:PbiTarget -and $null -eq $script:PbiTargetPath) ""
$null = Use-PbiInstance 銷售 6>$null
Check 'Use-PbiInstance：片段同時符合兩個實例 → 不選（不猜）' ($null -eq $script:PbiTarget) ""
$null = Use-PbiInstance 不存在的檔 6>$null
Check 'Use-PbiInstance：沒有符合的實例 → 不選' ($null -eq $script:PbiTarget) ""
$null = Use-PbiInstance 51111 6>$null
Check 'Use-PbiInstance：用 Port 精確指定' ($script:PbiTarget -eq '51111') ""
$null = Use-PbiInstance 6>$null

# ── 查詢 ────────────────────────────────────────────────────────────────────
# 呼叫端沒有任何「自己放行」的開關：欄位能不能讀、能不能用代號分組，由使用者替那一欄設的等級決定；
# 單一句查詢要例外放行，是伺服器在使用者的螢幕跳確認視窗（-AskUser 只是請伺服器去問）
Expect-Call Invoke-Dax '一般查詢（不帶任何放寬用的旗標）' { Invoke-Dax 'EVALUATE ROW("結果", [銷售總額])' } '/api/query' `
    -Has @{ Query = 'EVALUATE ROW("結果", [銷售總額])'; TimeoutSeconds = 60 } -Lacks Pseudonymize, AskUser, MaxRows
foreach ($gone in 'Pseudonymize', 'DetailToken') {
    Check "Invoke-Dax：沒有 -$gone 參數" (-not (Get-Command Invoke-Dax).Parameters.ContainsKey($gone)) `
          "這種開關或代碼等於讓呼叫端自己決定看不看得到；放行改由使用者在確認視窗決定"
}
$script:Covered['Invoke-Dax'] = $true
Expect-Call Invoke-Dax '整表查詢原樣送給伺服器判斷（本機不再另外擋一層）' { Invoke-Dax "EVALUATE 'Sales'" } '/api/query' `
    -Has @{ Query = "EVALUATE 'Sales'" } -Lacks AskUser
Expect-Call Invoke-Dax '明確的 -MaxRows：照送' { Invoke-Dax "EVALUATE 'Sales'" -MaxRows 5000 } '/api/query' `
    -Has @{ MaxRows = 5000 } -Lacks AskUser
Expect-Call Invoke-Dax '-AskUser：請伺服器去問使用者；沒指定列數就不送 MaxRows' { Invoke-Dax "EVALUATE 'Sales'" -AskUser } '/api/query' `
    -Has @{ Query = "EVALUATE 'Sales'"; AskUser = $true } -Lacks MaxRows
Expect-Call Invoke-Dax '-AskUser 加上明確的 -MaxRows：照送' { Invoke-Dax "EVALUATE 'Sales'" -AskUser -MaxRows 20 } '/api/query' `
    -Has @{ AskUser = $true; MaxRows = 20 }
Expect-Call  Invoke-PbiDmv '端點與參數' { Invoke-PbiDmv 'SELECT * FROM $SYSTEM.DISCOVER_STORAGE_TABLES' } '/api/dmv' `
    -Has @{ Query = 'SELECT * FROM $SYSTEM.DISCOVER_STORAGE_TABLES'; MaxRows = 10000 }

$script:Covered['Get-PbiModelStats'] = $true
$script:Canned['/api/dmv'] = [PSCustomObject]@{ Truncated = $false; RowCount = 3; Rows = @(
    [PSCustomObject]@{ DIMENSION_NAME = 'A'; COLUMN_ID = 'c1'; USED_SIZE = 1MB },
    [PSCustomObject]@{ DIMENSION_NAME = 'A'; COLUMN_ID = 'c2'; USED_SIZE = 2MB },
    [PSCustomObject]@{ DIMENSION_NAME = 'B'; COLUMN_ID = 'c1'; USED_SIZE = 1MB }) }
$stats = @(Get-PbiModelStats)
Check 'Get-PbiModelStats：按資料表加總並由大到小排序' (
    $stats.Count -eq 2 -and $stats[0].Table -eq 'A' -and $stats[0].SizeMB -eq 3 -and $stats[0].Columns -eq 2) ""
$script:Canned.Remove('/api/dmv')

# ── 資料保護：每個欄位的等級 ─────────────────────────────────────────────────
$script:Covered['Get-PbiProtection'] = $true
$script:Canned['/api/protection'] = [PSCustomObject]@{
    enabled = $true; problem = $null
    summary = [PSCustomObject]@{ open = 2; countOnly = 1; pseudonym = 1; aggregateOnly = 0 }
    tables = @(
        [PSCustomObject]@{ name = '客戶'; columns = @(
            [PSCustomObject]@{ name = '客戶名稱'; dataType = 'String'; level = 'countOnly'; source = 'explicit'; rule = $null },
            [PSCustomObject]@{ name = '地區';     dataType = 'String'; level = 'open';      source = 'default';  rule = $null }) },
        [PSCustomObject]@{ name = '訂單'; columns = @(
            [PSCustomObject]@{ name = '業務員';   dataType = 'String'; level = 'pseudonym'; source = 'explicit'; rule = $null },
            [PSCustomObject]@{ name = '數量';     dataType = 'Int64';  level = 'open';      source = 'default';  rule = $null }) })
}
$p = @(Get-PbiProtection)
Check 'Get-PbiProtection：預設只列受限的欄位' (
    $p.Count -eq 2 -and $p[0].Table -eq '客戶' -and $p[0].Column -eq '客戶名稱' -and $p[0].Level -eq 'countOnly' -and $p[1].Level -eq 'pseudonym') ""
Check 'Get-PbiProtection：-All 列出全部，-Table 可以過濾' (
    @(Get-PbiProtection -All).Count -eq 4 -and @(Get-PbiProtection -All -Table '訂單').Count -eq 2) ""
Check 'Get-PbiProtection：-Raw 回傳伺服器的原始回應' ((Get-PbiProtection -Raw).summary.countOnly -eq 1) ""
# 使用者在儀表板按了「一鍵關閉保護」：每一欄都是 open、source 是 allOpen、underlying 是恢復後的等級
$script:Canned['/api/protection'] = [PSCustomObject]@{
    enabled = $true; problem = $null; allOpen = $true; allOpenSince = '2026-10-23 14:20:00'
    summary = [PSCustomObject]@{ open = 2; countOnly = 0; pseudonym = 0; aggregateOnly = 0 }
    underlyingSummary = [PSCustomObject]@{ open = 1; countOnly = 1; pseudonym = 0; aggregateOnly = 0 }
    tables = @(
        [PSCustomObject]@{ name = '客戶'; columns = @(
            [PSCustomObject]@{ name = '客戶名稱'; dataType = 'String'; level = 'open'; source = 'allOpen'; rule = $null; underlying = 'countOnly'; underlyingSource = 'explicit' },
            [PSCustomObject]@{ name = '地區';     dataType = 'String'; level = 'open'; source = 'allOpen'; rule = $null; underlying = 'open';      underlyingSource = 'default' }) })
}
$w = @(Get-PbiProtection 3>&1 | Where-Object { $_ -is [System.Management.Automation.WarningRecord] })
Check 'Get-PbiProtection：全開放時提出警告，預設清單沒有受限的欄位' (
    $w.Count -eq 1 -and "$($w[0].Message)".Contains('全開放') -and @(Get-PbiProtection 3>$null).Count -eq 0) "警告：$($w.Count) 則"
$a = @(Get-PbiProtection -All 3>$null)
Check 'Get-PbiProtection：全開放時 -All 多一欄 Underlying（恢復後的等級）' (
    $a.Count -eq 2 -and $a[0].Level -eq 'open' -and $a[0].Source -eq 'allOpen' -and $a[0].Underlying -eq 'countOnly') ""
$script:Canned.Remove('/api/protection')
$script:Covered['Set-PbiProtection'] = $true
$null = Set-PbiProtection -Table '客戶' -Column '電話' -Level countOnly
$sp = $script:Calls[$script:Calls.Count - 1]
Check 'Set-PbiProtection：只改一欄時 Changes 仍是陣列，表名、欄名、等級完整送出' (
    $sp.Path -eq '/api/protection' -and $sp.Method -eq 'POST' -and ($sp.Json.Changes -is [array]) -and $sp.Json.Changes.Count -eq 1 -and
    $sp.Json.Changes[0].Table -ceq '客戶' -and $sp.Json.Changes[0].Column -ceq '電話' -and $sp.Json.Changes[0].Level -ceq 'countOnly') ""
$null = Set-PbiProtection -Table '客戶' -Column '電話', '地址' -Level pseudonym
Check 'Set-PbiProtection：多個欄位各一筆變更' ($script:Calls[$script:Calls.Count - 1].Json.Changes.Count -eq 2) ""
Expect-Throw Set-PbiProtection '不認得的等級 → 本機先擋下' { Set-PbiProtection -Table T -Column c -Level readable }

# ── 報表風格（風格文件）──────────────────────────────────────────────────────
Expect-Call  Get-PbiReportStyle '端點' { Get-PbiReportStyle } '/api/report-style'
Expect-Call  Set-PbiReportStyle '送出選的那一份' { Set-PbiReportStyle acme } '/api/report-style' -Has @{ Mode = 'acme' }
Expect-Call  Set-PbiReportStyle '-Style 是同一個參數' { Set-PbiReportStyle -Style default } '/api/report-style' -Has @{ Mode = 'default' }
Expect-Throw Set-PbiReportStyle '不像 id 的值 → 本機先擋下' { Set-PbiReportStyle '..\secret' }

# ── 資料表剖析（改 M 前後的量化比對）─────────────────────────────────────────
$script:Covered['Get-PbiTableProfile']     = $true
$script:Covered['Compare-PbiTableProfile'] = $true
$script:Canned['/api/query'] = [PSCustomObject]@{ Rows = @([PSCustomObject]@{
    '[n]' = 100; '[b0]' = 0; '[d0]' = 7; '[b1]' = 2; '[d1]' = 40; '[s1]' = 1234.5 }) }
$before = Get-PbiTableProfile 'Dim 產品' -Columns 類別, 單價
$q = $script:Calls[$script:Calls.Count - 1].Body.Query
Check 'Get-PbiTableProfile：產生的 DAX 把表名加上單引號、只對數值欄位加總' (
    $q.Contains("COUNTROWS('Dim 產品')") -and $q.Contains("COUNTBLANK('Dim 產品'[類別])") -and
    $q.Contains("SUM('Dim 產品'[單價])") -and -not $q.Contains("SUM('Dim 產品'[類別])")) "實際查詢：$q"
Check 'Get-PbiTableProfile：結果攤成屬性，別名對回欄名' (
    $before.列數 -eq 100 -and $before.'相異_類別' -eq 7 -and $before.'總和_單價' -eq 1234.5 -and $before.欄位數 -eq 2) ""
# 別名不能帶欄名：欄名符合保護樣式（amount、customer…）時，帶欄名的別名會被當成那個受限欄位擋下來
Check 'Get-PbiTableProfile：查詢裡的別名不含欄名' (-not ($q -match '"[^"]*(類別|單價)[^"]*"\s*,')) "實際查詢：$q"
# 這一項可以讀 schema（要靠它才知道欄位存不存在），但不能有查詢送出去
$queriesBefore = @($script:Calls | Where-Object { $_.Path -eq '/api/query' }).Count
$threw = $false
try { $null = Get-PbiTableProfile 'Dim 產品' -Columns 不存在 } catch { $threw = $true }
Check 'Get-PbiTableProfile：欄位不存在 → 丟出例外，而且沒有查詢送出去' (
    $threw -and @($script:Calls | Where-Object { $_.Path -eq '/api/query' }).Count -eq $queriesBefore) ""
$script:Canned['/api/query'] = [PSCustomObject]@{ Rows = @([PSCustomObject]@{
    '[n]' = 70; '[b0]' = 0; '[d0]' = 7; '[b1]' = 2; '[d1]' = 40; '[s1]' = 1234.5 }) }
$after = Get-PbiTableProfile 'Dim 產品' -Columns 類別, 單價
$diff  = @(Compare-PbiTableProfile $before $after 6>$null)
Check 'Compare-PbiTableProfile：只列出有變動的指標，並算出變化比例' (
    $diff.Count -eq 1 -and $diff[0].項目 -eq '列數' -and $diff[0].變化 -eq '-30.0%') "實際：$($diff | ForEach-Object { "$($_.項目) $($_.變化)" })"
Check 'Compare-PbiTableProfile：沒有變動時不輸出任何列' (@(Compare-PbiTableProfile $before $before 6>$null).Count -eq 0) ""
$script:Canned.Remove('/api/query')

# ── 存檔 / 重新整理 ─────────────────────────────────────────────────────────
Expect-Call Save-PbiModel '預設：最多等 30 秒，不帶 Expect / VerifyOnly' { Save-PbiModel } '/api/save' `
    -Has @{ WaitSeconds = 30 } -Lacks Expect, VerifyOnly
Expect-Call Save-PbiModel '-Expect 只給一個值時，送出去的仍是陣列' { Save-PbiModel -Expect '銷售總額' } '/api/save' `
    -Has @{ Expect = @('銷售總額') }
Expect-Call Save-PbiModel '-Expect 多個值' { Save-PbiModel -Expect '甲', '乙' -WaitSeconds 60 } '/api/save' `
    -Has @{ Expect = @('甲', '乙'); WaitSeconds = 60 }
Expect-Call Save-PbiModel '-VerifyOnly' { Save-PbiModel -VerifyOnly -Expect 'x' } '/api/save' -Has @{ VerifyOnly = $true }
Expect-Call Invoke-PbiRefresh '預設 full、不指定表' { Invoke-PbiRefresh } '/api/refresh' -Has @{ RefreshType = 'full' } -Lacks TableName
Expect-Call Invoke-PbiRefresh '指定表與類型' { Invoke-PbiRefresh -Table '日期表' -RefreshType calculate } '/api/refresh' `
    -Has @{ RefreshType = 'calculate'; TableName = '日期表' }

# ── 快照 ────────────────────────────────────────────────────────────────────
Expect-Call New-PbiSnapshot '標籤' { New-PbiSnapshot -Label '改版前' } '/api/snapshot' -Has @{ Label = '改版前' }
Expect-Call Restore-PbiSnapshot '預設不是 DryRun、不送 Scope' { Restore-PbiSnapshot 'a.json' } '/api/restore' `
    -Has @{ File = 'a.json'; DryRun = $false } -Lacks Scope
Expect-Call Restore-PbiSnapshot '-Scope 只給一個值時仍是陣列' { Restore-PbiSnapshot 'a.json' -DryRun -Scope measures } '/api/restore' `
    -Has @{ DryRun = $true; Scope = @('measures') }

# ── 量值 ────────────────────────────────────────────────────────────────────
Expect-Call Set-PbiMeasure '只送出有指定的屬性' {
    Set-PbiMeasure -Table '量值' -Name '銷售總額' -Expression 'SUM(F[Amount])' -Format '#,0'
} '/api/upsert-measure' -Has @{ TableName = '量值'; MeasureName = '銷售總額'; Expression = 'SUM(F[Amount])'; FormatString = '#,0' } `
  -Lacks Description, DisplayFolder, IsHidden
Expect-Call Set-PbiMeasure '-IsHidden $false 要送出去（明確取消隱藏）' {
    Set-PbiMeasure -Table '量值' -Name 'x' -IsHidden $false
} '/api/upsert-measure' -Has @{ IsHidden = $false } -Lacks Expression
Expect-Call Remove-PbiMeasure '端點' { Remove-PbiMeasure -Table '量值' -Name 'x' } '/api/delete-measure' -Has @{ TableName = '量值'; MeasureName = 'x' }
Expect-Call Move-PbiMeasure '端點' { Move-PbiMeasure -FromTable A -Name x -ToTable B } '/api/move-measure' -Has @{ FromTable = 'A'; MeasureName = 'x'; ToTable = 'B' }

# ── 資料行 ──────────────────────────────────────────────────────────────────
Expect-Call Add-PbiColumn 'DAX 計算資料行' { Add-PbiColumn -Table T -Name 毛利 -Expression 'T[a]-T[b]' -DataType decimal } '/api/add-column' `
    -Has @{ TableName = 'T'; ColumnName = '毛利'; Expression = 'T[a]-T[b]'; DataType = 'decimal' } -Lacks SourceColumn
Expect-Call Add-PbiColumn '來源資料行（M 輸出的欄位）' { Add-PbiColumn -Table T -Name region -SourceColumn region } '/api/add-column' `
    -Has @{ ColumnName = 'region'; SourceColumn = 'region'; DataType = 'text' } -Lacks Expression
Expect-Throw Add-PbiColumn '兩種都沒給 → 本機先擋下' { Add-PbiColumn -Table T -Name x }
Expect-Throw Add-PbiColumn '兩種都給 → 本機先擋下'   { Add-PbiColumn -Table T -Name x -Expression '1' -SourceColumn y }
Expect-Call Remove-PbiColumn '端點' { Remove-PbiColumn -Table T -Name x } '/api/delete-column' -Has @{ TableName = 'T'; ColumnName = 'x' }
Expect-Call Set-PbiColumn '只送出有指定的屬性' { Set-PbiColumn -Table T -Name x -Format '0%' -IsHidden $true } '/api/set-column-props' `
    -Has @{ FormatString = '0%'; IsHidden = $true } -Lacks SortByColumn, SummarizeBy, DataType, DisplayFolder
Expect-Call Set-PbiColumn '-SortByColumn 空字串要送出去（代表清除排序依據）' { Set-PbiColumn -Table T -Name x -SortByColumn '' } '/api/set-column-props' `
    -Has @{ SortByColumn = '' }

# ── Power Query M ───────────────────────────────────────────────────────────
$goodM = "let`r`n    Source = Table.FromRows({{1}}, {`"a`"}),`r`n    Kept = Table.SelectRows(Source, each [a] > 0)`r`nin`r`n    Kept"
Expect-Call Set-PbiMQuery '完整的 let … in 會送出去，內容原樣不變' { Set-PbiMQuery '訂單' -Expression $goodM } '/api/update-m' `
    -Has @{ TableName = '訂單'; Expression = $goodM }
Expect-Call Set-PbiMQuery '開頭有空白行與縮排也接受' { Set-PbiMQuery '訂單' -Expression ("`r`n  " + $goodM) } '/api/update-m'
Expect-Call Set-PbiMQuery '單行寫法也接受' { Set-PbiMQuery '訂單' -Expression 'let Source = 1 in Source' } '/api/update-m'
Expect-Throw Set-PbiMQuery '片段（沒有 let … in）→ 本機先擋下' { Set-PbiMQuery '訂單' -Expression 'Table.SelectRows(Source, each [a] > 0)' }
Expect-Throw Set-PbiMQuery '只有 let 沒有 in → 本機先擋下'      { Set-PbiMQuery '訂單' -Expression 'let Source = 1' }
Expect-Throw Set-PbiMQuery '只是字裡含有 let / in 的文字 → 本機先擋下' { Set-PbiMQuery '訂單' -Expression 'letter = "x" inside' }
Expect-Call Set-PbiExpression '共用運算式' { Set-PbiExpression -Name '起始日' -Expression '#date(2026,1,1)' } '/api/upsert-expression' `
    -Has @{ Name = '起始日'; Expression = '#date(2026,1,1)' } -Lacks Description
Expect-Call Remove-PbiExpression '端點' { Remove-PbiExpression -Name '起始日' } '/api/delete-expression' -Has @{ Name = '起始日' }

# ── 關聯 / 表格 / 改名 ──────────────────────────────────────────────────────
Expect-Call Set-PbiRelationship '預設 many → one、單向、啟用' {
    Set-PbiRelationship -FromTable Sales -FromColumn DateKey -ToTable '日期' -ToColumn DateKey
} '/api/upsert-relationship' -Has @{ FromCardinality = 'many'; ToCardinality = 'one'; CrossFilterDirection = 'single'; IsActive = $true; ToTable = '日期' }
Expect-Call Remove-PbiRelationship '端點' {
    Remove-PbiRelationship -FromTable Sales -FromColumn DateKey -ToTable '日期' -ToColumn DateKey
} '/api/delete-relationship' -Has @{ FromTable = 'Sales'; ToColumn = 'DateKey' }
$script:Canned['/api/create-table'] = [PSCustomObject]@{ message = "計算表 '日期表' 已建立並計算完成：365 列"; Calculated = $true; Rows = 365; ElapsedMs = 40 }
Expect-Call New-PbiTable '計算表' { New-PbiTable -Name '日期表' -Expression 'CALENDARAUTO()' } '/api/create-table' `
    -Has @{ TableName = '日期表'; Kind = 'calculated'; Expression = 'CALENDARAUTO()'; IsHidden = $false } -Lacks Columns
$script:Covered['New-PbiTable'] = $true
$null = New-PbiTable -Name 'T' -Kind m -Expression 'let s = 1 in s' -Columns @(@{ Name = 'a'; DataType = 'int' })
$cols = $script:Calls[$script:Calls.Count - 1].Json.Columns
Check 'New-PbiTable：-Columns 只給一欄時，送出去的仍是陣列' (($cols -is [array]) -and $cols.Count -eq 1 -and $cols[0].Name -eq 'a') ""

# 計算表建立時就要算好：沒算過就寫引用它的量值，Desktop 曾經卡在「執行中」、存不了檔（P-047）
$out = @(New-PbiTable -Name '日期表' -Expression 'CALENDARAUTO()' 3>&1)
$w   = @($out | Where-Object { $_ -is [System.Management.Automation.WarningRecord] })
$got = @($out | Where-Object { $_ -isnot [System.Management.Automation.WarningRecord] })
Check 'New-PbiTable：計算表算完了 → 不警告，回應的列數原樣交出來' ($w.Count -eq 0 -and $got.Count -eq 1 -and $got[0].Rows -eq 365) "警告：$($w -join '；')"
$script:Canned['/api/create-table'] = [PSCustomObject]@{ message = "表格 '日期表' 已建立（calculated）" }    # 舊版服務：只建表、不計算
$w = @(New-PbiTable -Name '日期表' -Expression 'CALENDARAUTO()' 3>&1 | Where-Object { $_ -is [System.Management.Automation.WarningRecord] })
Check 'New-PbiTable：服務是舊版、計算表沒算 → 警告先 Invoke-PbiRefresh 那張表，並說要重新啟動' (
    $w.Count -eq 1 -and "$w" -match "Invoke-PbiRefresh -Table '日期表'" -and "$w" -match '重新啟動') "警告：$($w -join '；')"
$w = @(New-PbiTable -Name 'T' -Kind m -Expression 'let s = 1 in s' -Columns @(@{ Name = 'a'; DataType = 'int' }) 3>&1 |
       Where-Object { $_ -is [System.Management.Automation.WarningRecord] })
Check 'New-PbiTable：-Kind m 照舊，不因為沒計算而警告' ($w.Count -eq 0) "警告：$($w -join '；')"
$script:Canned.Remove('/api/create-table')
Expect-Call Set-PbiTableExpression '端點' { Set-PbiTableExpression -Name '日期表' -Expression 'CALENDAR(DATE(2026,1,1), DATE(2026,12,31))' } '/api/set-table-expression' `
    -Has @{ TableName = '日期表'; Expression = 'CALENDAR(DATE(2026,1,1), DATE(2026,12,31))' }
Expect-Call Remove-PbiTable '端點' { Remove-PbiTable -Name 'T' } '/api/delete-table' -Has @{ TableName = 'T' }
Expect-Call Rename-PbiObject '-DryRun' { Rename-PbiObject -Type measure -Table '量值' -OldName a -NewName b -DryRun } '/api/rename' `
    -Has @{ ObjectType = 'measure'; TableName = '量值'; OldName = 'a'; NewName = 'b'; DryRun = $true }
Expect-Call Rename-PbiObject '預設不是 DryRun' { Rename-PbiObject -Type table -OldName a -NewName b } '/api/rename' -Has @{ DryRun = $false }
Expect-Throw Rename-PbiObject '改量值／資料行卻沒給 -Table → 本機先擋下' { Rename-PbiObject -Type measure -OldName a -NewName b }

# ── 模型屬性 / 計算群組 / 角色 ──────────────────────────────────────────────
Expect-Call  Set-PbiModelProps '端點' { Set-PbiModelProps -DiscourageImplicitMeasures $true } '/api/set-model-props' `
    -Has @{ DiscourageImplicitMeasures = $true } -Lacks Description
Expect-Throw Set-PbiModelProps '什麼都沒指定 → 本機先擋下' { Set-PbiModelProps }
Expect-Call New-PbiCalcGroup '預設不開 DiscourageImplicitMeasures' { New-PbiCalcGroup -Name '時間智慧' } '/api/upsert-calc-group' `
    -Has @{ TableName = '時間智慧'; ColumnName = '計算項目'; DiscourageImplicitMeasures = $false }
Expect-Call Set-PbiCalcItem '只送出有指定的屬性' { Set-PbiCalcItem -Group '時間智慧' -Name YTD -Expression 'CALCULATE(SELECTEDMEASURE(), DATESYTD(D[Date]))' } `
    '/api/upsert-calc-item' -Has @{ TableName = '時間智慧'; ItemName = 'YTD' } -Lacks Ordinal, FormatStringExpression
Expect-Call Remove-PbiCalcItem '端點' { Remove-PbiCalcItem -Group '時間智慧' -Name YTD } '/api/delete-calc-item' -Has @{ ItemName = 'YTD' }
$script:Covered['Set-PbiRole'] = $true
$null = Set-PbiRole -Name '業務員' -TablePermissions @(@{ TableName = 'F'; FilterExpression = '[Owner] = USERPRINCIPALNAME()' })
$role = $script:Calls[$script:Calls.Count - 1]
Check 'Set-PbiRole：端點、預設權限 read、TablePermissions 只給一條時仍是陣列' (
    $role.Path -eq '/api/upsert-role' -and $role.Json.ModelPermission -eq 'read' -and
    ($role.Json.TablePermissions -is [array]) -and $role.Json.TablePermissions[0].TableName -eq 'F') ""
Expect-Call Remove-PbiRole '端點' { Remove-PbiRole -Name '業務員' } '/api/delete-role' -Has @{ RoleName = '業務員' }

# ── 批次 ────────────────────────────────────────────────────────────────────
$script:Covered['Invoke-PbiBatch'] = $true
$null = Invoke-PbiBatch @(
    @{ Op = 'upsert-measure'; Args = @{ TableName = '量值'; MeasureName = '銷售總額'; Expression = "SUM('訂單'[金額])" } }
)
$batch = $script:Calls[$script:Calls.Count - 1]
Check 'Invoke-PbiBatch：只有一個操作時 Operations 仍是陣列，巢狀的中文參數完整保留' (
    $batch.Path -eq '/api/batch' -and ($batch.Json.Operations -is [array]) -and
    $batch.Json.Operations[0].Op -eq 'upsert-measure' -and
    $batch.Json.Operations[0].Args.MeasureName -ceq '銷售總額' -and
    $batch.Json.Operations[0].Args.Expression -ceq "SUM('訂單'[金額])") ""
Check 'Invoke-PbiBatch：預設任一步失敗就整批不套用（StopOnError = true、不逐步存檔、不是 DryRun）' (
    $batch.Json.StopOnError -eq $true -and $batch.Json.SavePerOp -eq $false -and $batch.Json.DryRun -eq $false) ""

# ── 開工摘要 ────────────────────────────────────────────────────────────────
# 一次呼叫看完實例、模型大小、健檢、保護等級。只能輸出結構與計數：M 腳本和公式不能跟著出來。
$script:Covered['Get-PbiOverview'] = $true
$nopath = [PSCustomObject]@{ port = 53333; fileName = '週報'; filePath = $null; windowTitle = '週報'; kind = 'Unknown' }
$script:Canned['/api/instances'] = [PSCustomObject]@{ Instances = @($nopath) }
$script:Canned['/api/schema'] = [PSCustomObject]@{ Tables = @(
    [PSCustomObject]@{
        Name = '客戶'; IsHidden = $false; MQuery = 'let 機密連線字串 = 1 in 機密連線字串'
        Columns  = @([PSCustomObject]@{ Name = '客戶名稱' }, [PSCustomObject]@{ Name = '地區' })
        Measures = @([PSCustomObject]@{ Name = '客戶數'; Expression = 'COUNTROWS(客戶)' })
    },
    [PSCustomObject]@{
        Name = '訂單'; IsHidden = $true; MQuery = $null
        Columns  = @([PSCustomObject]@{ Name = '業務員' }, [PSCustomObject]@{ Name = '數量' })
        Measures = @()
    }) }
$script:Canned['/api/validate'] = [PSCustomObject]@{ totalRelationships = 1; findings = [PSCustomObject]@{
    brokenObjects               = @([PSCustomObject]@{ object = "'客戶'[壞掉的量值]"; kind = 'Measure'; error = '語法錯誤' })
    biDirectionalRelationships  = @(); manyToManyRelationships = @(); inactiveRelationships = @()
    duplicateMeasureNames       = @(); measuresWithoutFormat = @("'客戶'[客戶數]"); islandTables = @()
    possiblyUnusedColumns       = @('a', 'b'); calcColumnsUsingAggregation = @(); autoDateTableCount = 0 } }
$script:Canned['/api/protection'] = [PSCustomObject]@{
    enabled = $true; problem = $null; configured = $false; inheritedFrom = $null; stale = @()
    tables = @(
        [PSCustomObject]@{ name = '客戶'; columns = @(
            [PSCustomObject]@{ name = '客戶名稱'; level = 'countOnly' },
            [PSCustomObject]@{ name = '地區';     level = 'open' }) },
        [PSCustomObject]@{ name = '訂單'; columns = @(
            [PSCustomObject]@{ name = '業務員';   level = 'pseudonym' },
            [PSCustomObject]@{ name = '數量';     level = 'open' }) })
}
$script:PbiTarget = $null
$n = $script:Calls.Count
$o = @(Get-PbiOverview) -join "`n"
$paths = @($script:Calls | Select-Object -Skip $n | ForEach-Object { $_.Path })
Check 'Get-PbiOverview：一次呼叫讀完實例、結構、健檢、保護等級' (
    ($paths -contains '/api/instances') -and ($paths -contains '/api/schema') -and
    ($paths -contains '/api/validate') -and ($paths -contains '/api/protection')) "實際呼叫：$($paths -join ', ')"
Check 'Get-PbiOverview：模型大小與每張表的計數（資料行／量值／受限）' (
    $o.Contains('2 張表／4 個資料行／1 個量值／1 條關聯') -and $o.Contains('客戶：2／1／1') -and
    $o.Contains('訂單：2／0／1  [隱藏]')) $o
Check 'Get-PbiOverview：壞掉的公式列出名稱，其他建議只列有數量的項目' (
    $o.Contains('1 個壞掉的公式') -and $o.Contains("'客戶'[壞掉的量值]") -and $o.Contains('沒設格式的量值 1') -and
    $o.Contains('可能沒用到的資料行 2') -and -not $o.Contains('雙向關聯')) $o
Check 'Get-PbiOverview：各等級的欄數，並提醒「還沒設定過」與「路徑不明」' (
    $o.Contains('開放 2／換成代號 1／只能計數 1／只能彙總 0') -and $o.Contains('還沒設定過') -and $o.Contains('路徑不明')) $o
Check 'Get-PbiOverview：不輸出 M 腳本、公式與引擎的錯誤訊息' (
    -not $o.Contains('機密連線字串') -and -not $o.Contains('COUNTROWS') -and -not $o.Contains('語法錯誤')) ""
Check 'Get-PbiOverview：報表風格沒設過 → 照原報表' ($o.Contains('報表風格：照原報表') -and -not $o.Contains('風格文件「')) $o

$script:Canned['/api/protection'].configured = $true
$script:Canned['/api/protection'].inheritedFrom = 'C:\舊位置\週報.pbix'
$script:Canned['/api/report-style'] = [PSCustomObject]@{ mode = 'acme'; style = [PSCustomObject]@{ id = 'acme'; found = $true; name = 'Acme 風格'; guide = 'C:\tools\packs\style.acme\guide.md' } }
$o = @(Get-PbiOverview -Tables 1) -join "`n"
Check 'Get-PbiOverview：設定是靠內容認回來的時候會講；-Tables 限制清單長度' (
    $o.Contains('C:\舊位置\週報.pbix') -and -not $o.Contains('還沒設定過') -and
    $o.Contains('還有 1 張') -and -not $o.Contains('訂單：')) $o
Check 'Get-PbiOverview：選了風格文件 → 指向要先讀的那一份' ($o.Contains('報表風格：照風格文件「Acme 風格」') -and $o.Contains('C:\tools\packs\style.acme\guide.md')) $o
# 選過的那一份不見了，或服務是舊版只回模式名稱：都要講出來，不能悄悄當成照原報表
foreach ($gone in ([PSCustomObject]@{ mode = 'legacy'; style = [PSCustomObject]@{ id = 'legacy'; found = $false; name = 'legacy' } }), ([PSCustomObject]@{ mode = 'legacy' })) {
    $script:Canned['/api/report-style'] = $gone
    $o = @(Get-PbiOverview -Tables 1) -join "`n"
    Check "Get-PbiOverview：選的風格文件找不到 → 講出來（$(if ($gone.style) { '服務說找不到' } else { '舊版服務' })）" (
        $o.Contains('風格文件「legacy」') -and $o.Contains('找不到') -and -not $o.Contains('報表風格：照原報表')) $o
}

# ── 給 AI 讀的文字輸出（Get-PbiMap、-Text）────────────────────────────────────
# PowerShell 預設的表格只印多行公式的第一行，查詢結果只印前幾列，而且都不會說少了什麼。
# 這裡核對的是「該有的一個都沒少」，不只是長度。
$script:Covered['Get-PbiMap'] = $true
$script:Covered['Format-PbiName'] = $true; $script:Covered['Format-PbiRows'] = $true     # 由下面 Get-PbiMap 與 Invoke-Dax -Text 的檢查涵蓋
$before = @{}; foreach ($k in '/api/schema', '/api/relationships', '/api/protection') { $before[$k] = $script:Canned[$k] }
$script:Canned['/api/schema'] = [PSCustomObject]@{ Tables = @(
    [PSCustomObject]@{
        Name = "客戶's"; IsHidden = $false; IsCalculationGroup = $false; MQuery = 'let 機密連線字串 = 1 in 機密連線字串'
        Columns  = @([PSCustomObject]@{ Name = '客戶名稱'; DataType = 'String' }, [PSCustomObject]@{ Name = 'a]b'; DataType = 'Int64' },
                     [PSCustomObject]@{ Name = '新欄位'; DataType = 'String' }, [PSCustomObject]@{ Name = '地區'; DataType = 'String'; IsHidden = $true })
        Measures = @([PSCustomObject]@{ Name = '成長率'; Expression = "VAR t = 1`r`nRETURN`r`n    t + 2"; FormatString = '0.0%' },
                     [PSCustomObject]@{ Name = '客戶數'; Expression = 'COUNTROWS(x)'; FormatString = '' })
    },
    [PSCustomObject]@{ Name = '時間'; IsHidden = $true; IsCalculationGroup = $true; Columns = @([PSCustomObject]@{ Name = '項目'; DataType = 'String' })
        Measures = @(); CalculationItems = @([PSCustomObject]@{ Name = 'YTD'; Expression = '機密運算式' }) },
    [PSCustomObject]@{ Name = '日期'; IsHidden = $false; IsCalculationGroup = $false; Expression = 'CALENDAR(機密日期, 1)'; MQuery = $null
        Columns = @([PSCustomObject]@{ Name = 'Date'; DataType = 'DateTime' }); Measures = @() }) }
$script:Canned['/api/relationships'] = [PSCustomObject]@{ Relationships = @(
    [PSCustomObject]@{ FromTable = '訂單'; FromColumn = 'k'; ToTable = "客戶's"; ToColumn = 'k'; IsActive = $true; Cardinality = 'Many -> One'; CrossFilterDirection = 'OneDirection' },
    [PSCustomObject]@{ FromTable = '訂單'; FromColumn = 'd'; ToTable = '時間'; ToColumn = 'd'; IsActive = $false; Cardinality = 'Many -> Many'; CrossFilterDirection = 'BothDirections' }) }
$script:Canned['/api/protection'] = [PSCustomObject]@{ enabled = $true; problem = $null; allOpen = $false; configured = $true; tables = @(
    [PSCustomObject]@{ name = "客戶's"; columns = @([PSCustomObject]@{ name = '客戶名稱'; level = 'pseudonym' }, [PSCustomObject]@{ name = 'a]b'; level = 'aggregateOnly' },
                                                  [PSCustomObject]@{ name = '地區'; level = 'countOnly' }) },
    [PSCustomObject]@{ name = '時間'; columns = @([PSCustomObject]@{ name = '項目'; level = 'open' }) }) }
$map = @(Get-PbiMap) -join "`n"
Check 'Get-PbiMap：每張表一行，名稱是可以直接貼進 DAX 的寫法（跳脫單引號與右中括號）' (
    $map.Contains("'客戶''s'") -and $map.Contains('[a]]b]+') -and $map.Contains('[成長率]') -and $map.Contains('[YTD]') -and $map.Contains("'時間' [隱藏]")) $map
Check 'Get-PbiMap：受限的欄位有記號，開放的沒有，查不到等級的標問號而不是當成開放' (
    $map.Contains('[客戶名稱]~') -and $map.Contains('[地區]#') -and $map.Contains('[新欄位]?') -and $map.Contains('[項目]') -and -not $map.Contains('[項目]?')) $map
Check 'Get-PbiMap：關聯線只標出不尋常的（停用、雙向、不是多對一）' (
    $map.Contains("'訂單'[k] → '客戶''s'[k]`n") -and $map.Contains("'訂單'[d] → '時間'[d]（停用、雙向、Many -> Many）")) $map
Check 'Get-PbiMap：不輸出 M 腳本與公式' (-not $map.Contains('機密') -and -not $map.Contains('COUNTROWS')) ""
Check 'Get-PbiMap：計算表標 [計算表]，看得出公式要用 Get-PbiTableExpression 讀' ($map.Contains("'日期' [計算表]") -and -not $map.Contains("'客戶''s' [計算表]")) $map
# 大模型的完整地圖動輒幾萬字元：沒指定表時先給目錄，要哪張再讀哪張
$savedSchema = $script:Canned['/api/schema']
$script:Canned['/api/schema'] = [PSCustomObject]@{ Tables = @(1..40 | ForEach-Object { $n = $_
    [PSCustomObject]@{ Name = "大表$n"; Columns = @(1..30 | ForEach-Object { [PSCustomObject]@{ Name = "很長的欄位名稱_${n}_$_"; DataType = 'String' } })
                       Measures = @([PSCustomObject]@{ Name = "量值$n"; Expression = '1' }) } }) }
$big = @(Get-PbiMap) -join "`n"
Check 'Get-PbiMap：模型很大時只列每張表的欄位數與量值數，並講怎麼看單一張表' (
    $big.Length -lt 3000 -and $big.Contains("'大表7'") -and $big.Contains('欄位 30') -and $big.Contains('量值 1') -and
    $big.Contains('Get-PbiMap -Table') -and -not $big.Contains('很長的欄位名稱_7_1')) "長度 $($big.Length)"
Check 'Get-PbiMap：模型很大時 -Table 與 -All 照樣印出欄位' (
    (@(Get-PbiMap -Table '大表7') -join "`n").Contains('[很長的欄位名稱_7_1]') -and (@(Get-PbiMap -All) -join "`n").Contains('[很長的欄位名稱_40_30]')) ""
$manyText = @(Get-PbiMeasures -Text) -join "`n"
Check 'Get-PbiMeasures -Text：量值很多時只列名稱，並講怎麼看公式' (
    $manyText.Contains('共 40 個量值') -and $manyText.Contains('[量值7]') -and $manyText.Contains('-Name') -and -not $manyText.Contains('── ')) "長度 $($manyText.Length)"
Check 'Get-PbiMeasures -Text：量值很多時 -Name 與 -All 照樣印出公式' (
    (@(Get-PbiMeasures -Name '量值7' -Text) -join "`n").Contains("'大表7'`n── [量值7]") -and @(Get-PbiMeasures -Text -All | Where-Object { $_ -like '── *' }).Count -eq 40) ""
$script:Canned['/api/schema'] = [PSCustomObject]@{ Tables = @([PSCustomObject]@{ Name = '很長的資料表名稱'; Columns = @()
    Measures = @(1..3 | ForEach-Object { [PSCustomObject]@{ Name = "量值$_"; Expression = '1'; FormatString = '#,0' } }) }) }
$grouped = @(Get-PbiMeasures -Text)
Check 'Get-PbiMeasures -Text：表名每張表只印一次，不是每個量值都重複一次' (
    $grouped[0] -eq "'很長的資料表名稱'" -and @($grouped | Where-Object { $_.Contains('很長的資料表名稱') }).Count -eq 1 -and
    @($grouped | Where-Object { $_.StartsWith('── [量值') }).Count -eq 3) "$($grouped -join ' / ')"
$script:Canned['/api/schema'] = $savedSchema
$oneTable = @(Get-PbiMap -Table '時*') -join "`n"
Check 'Get-PbiMap：-Table 只留那張表與接到它的關聯線' ($oneTable.Contains("'時間'") -and $oneTable.Contains("'訂單'[d]") -and -not $oneTable.Contains('[成長率]') -and -not $oneTable.Contains('[k]')) $oneTable
$script:Canned['/api/protection'].allOpen = $true
Check 'Get-PbiMap：使用者關掉保護時，開頭就講' ("$(@(Get-PbiMap)[0])".Contains('全開放')) ""
$saved = $script:Canned['/api/protection']; $script:Canned['/api/protection'] = [PSCustomObject]@{ enabled = $true; problem = '壞了'; tables = @() }
$bad = @(Get-PbiMap) -join "`n"
Check 'Get-PbiMap：讀不到等級時講明，而且每一欄都標問號' ($bad.Contains('⚠️') -and $bad.Contains('[客戶名稱]?') -and $bad.Contains('[項目]?')) $bad
$script:Canned['/api/protection'] = $saved

$mt = @(Get-PbiMeasures -Name '成長*' -Text) -join "`n"
Check 'Get-PbiMeasures：-Text 印出完整的多行公式，-Name 只留指名的量值' (
    $mt.Contains("'客戶''s'`n── [成長率]") -and $mt.Contains('0.0%') -and $mt.Contains("VAR t = 1`nRETURN`n    t + 2") -and -not $mt.Contains('客戶數')) $mt
Check 'Get-PbiMeasures：沒加 -Text 時照舊回物件' (@(Get-PbiMeasures -Name '客戶數').Count -eq 1 -and (Get-PbiMeasures -Name '客戶數').Expression -eq 'COUNTROWS(x)') ""

$script:Canned['/api/query'] = [PSCustomObject]@{ Columns = @('S[a]', 'S[d]', '[v]'); RowCount = 3; Truncated = $true; Pseudonymized = @('S[a]'); ApprovedByUser = $false; Rows = @(
    [PSCustomObject]@{ 'S[a]' = 'ID_1'; 'S[d]' = '2026-01-02T00:00:00'; '[v]' = 1234567.891234 },
    [PSCustomObject]@{ 'S[a]' = "x`ty`r`nz"; 'S[d]' = '2026-01-02T03:04:05'; '[v]' = $null },
    [PSCustomObject]@{ 'S[a]' = ''; 'S[d]' = $null; '[v]' = 0 }) }
$q = @(Invoke-Dax 'EVALUATE S' -Text)
Check 'Invoke-Dax：-Text 的欄名只出現一次，每列一行，數字不四捨五入' (
    (($q -join "`n") -split 'S\[d\]').Count -eq 2 -and ($q -contains "S[a]`tS[d]`t[v]") -and ($q -contains "ID_1`t2026-01-02`t1234567.891234")) ($q -join "`n")
Check 'Invoke-Dax：-Text 分得出空白與空字串，值裡的 Tab 與換行不會拆成別的欄或列' (
    ($q -contains "x\ty\nz`t2026-01-02T03:04:05`t") -and ($q -contains "`"`"`t`t0")) ($q -join "`n")
Check 'Invoke-Dax：-Text 第一行就講被截斷，並列出哪些欄位是代號' ($q[0].Contains('後面還有') -and ($q -join "`n").Contains('代號')) ($q -join "`n")
$script:Canned['/api/query'] = [PSCustomObject]@{ Columns = @('[v]'); RowCount = 0; Truncated = $false; Pseudonymized = @(); ApprovedByUser = $true; Rows = @() }
$q = @(Invoke-Dax 'EVALUATE S' -Text)
Check 'Invoke-Dax：-Text 沒有資料時寫 0 列；使用者放行的結果要講明是真實內容' ($q[0].StartsWith('0 列') -and ($q -join "`n").Contains('使用者放行') -and $q[-1] -eq '[v]') ($q -join "`n")
$script:Canned.Remove('/api/query')

$hc = @(Test-PbiModel -Text) -join "`n"
Check 'Test-PbiModel：-Text 列出壞掉的公式與錯誤，只列有東西的項目' ($hc.Contains("'客戶'[壞掉的量值]") -and $hc.Contains('語法錯誤') -and $hc.Contains("'客戶'[客戶數]") -and -not $hc.Contains('雙向關聯')) $hc
# 引擎的錯誤訊息會引用資料（型別轉換失敗時，引號裡就是那個值）
$script:Canned['/api/validate'].findings.brokenObjects[0].error = "無法將類型 Text 的值 '機密客戶' 轉換為類型 Number"
$hc = @(Test-PbiModel -Text) -join "`n"
Check 'Test-PbiModel：-Text 的錯誤訊息遮掉引號裡的內容' (-not $hc.Contains('機密客戶') -and $hc.Contains('轉換為類型 Number')) $hc
$script:Canned['/api/validate'].findings.brokenObjects[0].error = '語法錯誤'
# 實機看到的兩種多餘內容：自動日期表的關聯線（每條都帶一長串代碼）、同一張表的名稱重複幾十次
$script:Canned['/api/relationships'] = [PSCustomObject]@{ Relationships = @(
    [PSCustomObject]@{ FromTable = '訂單'; FromColumn = 'k'; ToTable = "客戶's"; ToColumn = 'k'; IsActive = $true; Cardinality = 'Many -> One'; CrossFilterDirection = 'OneDirection' },
    [PSCustomObject]@{ FromTable = '訂單'; FromColumn = '下單日'; ToTable = 'LocalDateTable_2ef85ea3-925a-4be7-bc85-1bde45257e4e'; ToColumn = 'Date'; IsActive = $true; Cardinality = 'Many -> One'; CrossFilterDirection = 'OneDirection' },
    [PSCustomObject]@{ FromTable = '訂單'; FromColumn = '出貨日'; ToTable = 'LocalDateTable_e793c1f5-d96c-4c18-a756-0c94391a9577'; ToColumn = 'Date'; IsActive = $true; Cardinality = 'Many -> One'; CrossFilterDirection = 'OneDirection' }) }
$auto = @(Get-PbiMap) -join "`n"
Check 'Get-PbiMap：自動日期表的關聯線合併成一行，不列出那些表的名稱' (
    -not $auto.Contains('LocalDateTable_') -and $auto.Contains("'訂單' [下單日] [出貨日]") -and $auto.Contains("'訂單'[k] → '客戶''s'[k]")) $auto
$unusedBefore = $script:Canned['/api/validate'].findings.possiblyUnusedColumns
$script:Canned['/api/validate'].findings.possiblyUnusedColumns = @(
    [PSCustomObject]@{ path = "'客戶''s'[a]" }, [PSCustomObject]@{ path = "'客戶''s'[b]]c]" }, [PSCustomObject]@{ path = "'訂單'[x]" })
$hc = @(Test-PbiModel -Text) -join "`n"
Check 'Test-PbiModel：-Text 同一張表的項目只寫一次表名' ($hc.Contains("3：'客戶''s' [a] [b]]c]、'訂單'[x]")) $hc
$script:Canned['/api/validate'].findings.possiblyUnusedColumns = $unusedBefore
# 物件輸出超過 4 個欄位會變成一欄一行，陣列還會被截成「...」（實機看到 7 個錯誤只印出 4 個）。要讀的都要有 -Text
$pt = @(Get-PbiProtection -Text) -join "`n"
Check 'Get-PbiProtection：-Text 每個等級一行，只列受限的欄位' (
    $pt.Contains("換成代號 1：'客戶''s'[客戶名稱]") -and $pt.Contains("只能彙總 1：'客戶''s'[a]]b]") -and $pt.Contains('只能計數 1') -and -not $pt.Contains('項目')) $pt
$script:Canned['/api/validate-report'] = [PSCustomObject]@{ report = 'X.Report'; pages = 2; visuals = 9; errorCount = 3; warningCount = 1
    errors = @([PSCustomObject]@{ page = '第 1 頁'; visual = 'pivotTable「A」'; kind = '引用不存在的欄位'; detail = "資料表 'T' 不存在（引用的是 [年]）" },
               [PSCustomObject]@{ page = '第 1 頁'; visual = 'pivotTable「A」'; kind = '引用不存在的欄位'; detail = "資料表 'T' 不存在（引用的是 [季]）" },
               [PSCustomObject]@{ page = '第 2 頁'; visual = 'card「B」'; kind = 'JSON 格式錯誤'; detail = '第 3 行' })
    warnings = @([PSCustomObject]@{ page = '第 2 頁'; visual = 'card「B」'; kind = '超出頁面'; detail = '右邊超出 12' })
    notes = @('這段說明每次都一樣') }
$keep = $script:Canned['/api/validate-report']
$script:Canned['/api/validate-report'] = [PSCustomObject]@{ report = 'X.Report'; pages = 2; visuals = 3; errorCount = 0; warningCount = 0; errors = @(); warnings = @()
    layout = @([PSCustomObject]@{ page = '總覽'; visual = 'bbb'; type = 'barChart'; title = '月趨勢'; x = 16; y = 200; w = 600; h = 300; pageW = 1280; pageH = 720; hidden = $false; grouped = $false },
               [PSCustomObject]@{ page = '總覽'; visual = 'aaa'; type = 'card'; title = $null; x = 16; y = 70; w = 300; h = 120; pageW = 1280; pageH = 720; hidden = $true; grouped = $false },
               [PSCustomObject]@{ page = '明細'; visual = 'ccc'; type = 'tableEx'; title = '清單'; x = 0; y = 0; w = 1280; h = 720; pageW = 1280; pageH = 720; hidden = $false; grouped = $false }) }
$lay = @(Test-PbiReport -Page 總覽)
Check 'Test-PbiReport：-Page 列出那一頁每個視覺的位置與大小，由上到下，不列別頁' (
    $lay.Count -eq 4 -and $lay[1] -match '「總覽」1280x720，2 個視覺' -and $lay[2] -match '16,70 300x120\s+card\s+aaa（隱藏）' -and
    $lay[3] -match '16,200 600x300\s+barChart「月趨勢」\s+bbb' -and ($lay -join ' ') -notmatch 'ccc') "輸出：$($lay -join ' | ')"
$lay = @(Test-PbiReport -Page 沒有這一頁)
Check 'Test-PbiReport：-Page 找不到頁面時講明沒有列出版面' ($lay[-1] -match '找不到' -and $lay[-1] -match '沒有這一頁') "輸出：$($lay -join ' | ')"
Check 'Test-PbiReport：不加 -Text 也不加 -Page 時回傳物件' ((Test-PbiReport).layout.Count -eq 3) ''
$script:Canned['/api/validate-report'] = $keep
$rt = @(Test-PbiReport -Text) -join "`n"
Check 'Test-PbiReport：-Text 列出每一個錯誤與警告，同一個視覺只寫一次，不印固定的說明' (
    $rt.Contains('2 頁／9 個視覺：3 個錯誤、1 個警告') -and $rt.Contains('[年]') -and $rt.Contains('[季]') -and $rt.Contains('第 3 行') -and $rt.Contains('右邊超出 12') -and
    ([regex]::Matches($rt, 'pivotTable「A」').Count -eq 1) -and -not $rt.Contains('每次都一樣')) $rt
$script:Canned.Remove('/api/validate-report')

# 輸出被程式擷取時（AI 代理、管線）要是 UTF-8。系統碼頁沒有的字會變成問號，其他代理會整段讀成亂碼。
# 主控台的編碼在第一次輸出之後就改不動，所以要比任何輸出都早。
$encodingProblems = @()
foreach ($f in 'PBI-Bridge.ps1', 'Test-BridgeClient.ps1', 'Test-DataGuard.ps1', 'Build-ShareBundle.ps1') {
    $scriptText = [IO.File]::ReadAllText((Join-Path $PSScriptRoot $f))
    $setAt = $scriptText.IndexOf('[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false')
    $firstOutput = [regex]::Match($scriptText, '(?m)^[ \t]*(Write-Host|Write-Output|Write-Warning)\b')
    if ($setAt -lt 0) { $encodingProblems += "$f 沒有設定" }
    elseif ($firstOutput.Success -and $firstOutput.Index -lt $setAt) { $encodingProblems += "$f 在設定之前就有輸出" }
}
Check '輸出被程式擷取時改用 UTF-8（四支腳本，都在第一次輸出之前）' ($encodingProblems.Count -eq 0) ($encodingProblems -join '；')
Check '輸出被程式擷取時，載入只印一行，不印整份指令清單' (
    [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'PBI-Bridge.ps1')) -match '\$pbiBrief\s*=\s*\$script:PbiCaptured') ""
foreach ($k in $before.Keys) { if ($null -eq $before[$k]) { $script:Canned.Remove($k) } else { $script:Canned[$k] = $before[$k] } }

# 規範與說明書教的寫法不能用會把公式截斷的那一種
$cut = @('AGENTS.md', 'docs\manual.md', 'docs\model-editing.md', 'docs\data-protection.md', 'tools\PBI-Bridge.ps1' | Where-Object {
    (Get-Content -LiteralPath (Join-Path $root $_) -Raw -Encoding UTF8) -match 'Get-PbiMeasures[^\r\n]*Select-Object[^\r\n]*Expression' })
Check '文件教的讀公式寫法不會截斷多行公式' ($cut.Count -eq 0) "這些檔案要改成 Get-PbiMeasures -Text：$($cut -join '、')"

# 使用者按了「一鍵關閉保護」：要講明是他關的、恢復後幾欄受限，而且不再提醒「還沒設定過」
$script:Canned['/api/protection'] | Add-Member -NotePropertyName allOpen -NotePropertyValue $true -Force
$script:Canned['/api/protection'] | Add-Member -NotePropertyName allOpenSince -NotePropertyValue '2026-10-23 14:20:00' -Force
$script:Canned['/api/protection'] | Add-Member -NotePropertyName underlyingSummary -Force `
    -NotePropertyValue ([PSCustomObject]@{ open = 2; countOnly = 1; pseudonym = 1; aggregateOnly = 0 })
$script:Canned['/api/protection'].configured = $false
$o = @(Get-PbiOverview) -join "`n"
Check 'Get-PbiOverview：全開放時講明是使用者關的、恢復後幾欄受限，不再提醒「還沒設定過」' (
    $o.Contains('全開放') -and $o.Contains('2026-10-23 14:20') -and $o.Contains('2 欄受限') -and
    $o.Contains('C:\舊位置\週報.pbix') -and -not $o.Contains('還沒設定過')) $o
$script:Canned['/api/protection'].allOpen = $false

$script:Canned['/api/instances'] = [PSCustomObject]@{ Instances = @($one, $two) }
$n = $script:Calls.Count
$o = @(Get-PbiOverview) -join "`n"
$paths = @($script:Calls | Select-Object -Skip $n | ForEach-Object { $_.Path })
Check 'Get-PbiOverview：開了多個而沒選定 → 只列清單，不去讀任何模型' (
    $o.Contains('還沒選定') -and $o.Contains('51111') -and $o.Contains('52222') -and
    -not ($paths -contains '/api/schema')) "輸出：$o；呼叫：$($paths -join ', ')"
$o = @(Get-PbiOverview 預測 6>$null) -join "`n"
Check 'Get-PbiOverview：給了目標 → 先選定那一個再讀' (
    $script:PbiTarget -eq '52222' -and $o.Contains('銷售預測.pbip') -and $o.Contains('C:\b\銷售預測.pbip') -and
    -not $o.Contains('路徑不明')) $o
$null = Use-PbiInstance 6>$null
foreach ($p in '/api/instances', '/api/schema', '/api/validate', '/api/protection', '/api/report-style') { $script:Canned.Remove($p) }

# =============================================================================
# ②-c 指令送出的欄位，服務都要認得
# =============================================================================
# 服務解析請求時會略過不認得的欄位，不會報錯：指令這邊改了名稱而服務沒跟著改，那個參數就悄悄失效。
# 這裡直接讀兩邊的原始碼核對，不靠上面的測試有沒有剛好用到那個參數。
$recordFields = @{}
foreach ($m in [regex]::Matches([IO.File]::ReadAllText((Join-Path $root 'src\Core\Operations\Requests.cs')), '(?s)public record (\w+)\((.*?)\);')) {
    $recordFields[$m.Groups[1].Value] = @([regex]::Matches($m.Groups[2].Value, '(\w+)\s*(?:=[^,]*)?(?:,|$)') | ForEach-Object { $_.Groups[1].Value })
}
$routeRecord = @{}
foreach ($f in Get-ChildItem (Join-Path $root 'src\Host\Endpoints') -Filter *.cs) {
    foreach ($m in [regex]::Matches([IO.File]::ReadAllText($f.FullName), 'MapPost\("(/api/[a-z-]+)",\s*(?:async\s*)?\((\w+)\??\s+\w+')) {
        $routeRecord[$m.Groups[1].Value] = $m.Groups[2].Value
    }
}
$clientAst = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot 'PBI-Bridge.ps1'), [ref]$null, [ref]$null)
$senders = 0; $unknownFields = @()
foreach ($fn in $clientAst.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $false)) {
    foreach ($call in $fn.FindAll({ param($n) ($n -is [System.Management.Automation.Language.CommandAst]) -and $n.GetCommandName() -eq 'Invoke-PbiApi' }, $true)) {
        $path = $null; $body = $null; $el = $call.CommandElements
        for ($i = 1; $i -lt $el.Count - 1; $i++) {
            if ($el[$i] -is [System.Management.Automation.Language.CommandParameterAst]) {
                if ($el[$i].ParameterName -eq 'Path') { $path = $el[$i + 1] } elseif ($el[$i].ParameterName -eq 'Body') { $body = $el[$i + 1] }
            }
        }
        if (-not $body -or -not ($path -is [System.Management.Automation.Language.StringConstantExpressionAst])) { continue }
        $keys = @()
        if ($body -is [System.Management.Automation.Language.HashtableAst]) { $keys += $body.KeyValuePairs | ForEach-Object { "$($_.Item1)" } }
        elseif ($body -is [System.Management.Automation.Language.VariableExpressionAst]) {
            $v = $body.VariablePath.UserPath
            foreach ($as in $fn.FindAll({ param($n) $n -is [System.Management.Automation.Language.AssignmentStatementAst] }, $true)) {
                $left = $as.Left
                if (($left -is [System.Management.Automation.Language.VariableExpressionAst]) -and $left.VariablePath.UserPath -eq $v) {
                    $table = $as.Right.Find({ param($n) $n -is [System.Management.Automation.Language.HashtableAst] }, $false)
                    if ($table) { $keys += $table.KeyValuePairs | ForEach-Object { "$($_.Item1)" } } else { $keys += "（看不懂的寫法：$($as.Right.Extent.Text)）" }
                }
                elseif (($left -is [System.Management.Automation.Language.IndexExpressionAst]) -and "$($left.Target)" -eq "`$$v") { $keys += "$($left.Index.Value)" }
                elseif (($left -is [System.Management.Automation.Language.MemberExpressionAst]) -and "$($left.Expression)" -eq "`$$v") { $keys += "$($left.Member.Value)" }
            }
        } else { $keys += "（看不懂的寫法：$($body.Extent.Text)）" }
        $senders++
        $record = $routeRecord[$path.Value]
        if (-not $record) { $unknownFields += "$($fn.Name)：$($path.Value) 沒有對應的請求型別"; continue }
        foreach ($k in ($keys | Select-Object -Unique)) {
            if ($recordFields[$record] -notcontains $k) { $unknownFields += "$($fn.Name) 送出 $k，$record 沒有這個欄位" }
        }
    }
}
Check "指令送出的欄位服務都認得（$senders 個會送資料的指令）" ($senders -ge 25 -and $unknownFields.Count -eq 0) ($unknownFields -join '；')

# =============================================================================
# ③ 涵蓋率：PBI-Bridge.ps1 裡的每個函式都要有人管
# =============================================================================
# 新增函式卻沒在這裡加檢查的話，下面這項會失敗 —— 這份自我檢查才不會隨著時間變成擺設。
$notOffline = @{
    'Get-PbiRootPath' = '純路徑計算，載入本檔時已經用到'
    'New-PbiError'    = '由上面 Invoke-PbiApi 的錯誤檢查涵蓋'
    'Get-PbiApiKey'   = '讀真的金鑰檔；自我檢查不碰金鑰'
    'Invoke-PbiApi'   = '已在 ②-a 用真的函式測過'
    'Test-PbiBridge'  = '直接連服務的 /ping，需要服務在跑'
    'Get-PbiMQuery'   = '會把 M 腳本寫進 my-data\PowerQuery_Scripts\，自我檢查不產生檔案'
    'Get-PbiHelp'     = '只印指令清單'
}
$tokens = $null; $errors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot 'PBI-Bridge.ps1'), [ref]$tokens, [ref]$errors)
$defined = @($ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $false) |
             ForEach-Object { $_.Name })
$unchecked = @($defined | Where-Object { -not $script:Covered.ContainsKey($_) -and -not $notOffline.ContainsKey($_) })
Check "PBI-Bridge.ps1 的 $($defined.Count) 個函式都有對應的檢查" ($unchecked.Count -eq 0) "沒有檢查的函式：$($unchecked -join '、')"

# =============================================================================
Write-Host ""
$failed = $script:Failures.Count
Write-Host ("結果：{0} 通過 / {1} 失敗" -f $script:Pass, $failed) -ForegroundColor $(if ($failed -eq 0) { 'Green' } else { 'Red' })
if ($failed -gt 0) { exit 1 }
