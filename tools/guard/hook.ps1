# PBI AI Bridge guard - the agent hook.
# One script for every coding agent. The contract is the same for all of them:
#   exit 0                      = allow
#   exit 2 + a reason on stderr = block
# Claude Code, Codex, Cursor (Grok Build), Gemini CLI and Copilot CLI all honour that contract.
# The rules come from tools/guard/policy.txt.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools/guard/hook.ps1 -Agent <claude|codex|cursor|gemini|copilot>
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools/guard/hook.ps1 -SelfTest
#
# Keep this file ASCII: Windows PowerShell 5.1 misreads non-ASCII text in files without a BOM.

param(
    [string]$Agent = 'claude',
    [switch]$SelfTest
)

$ErrorActionPreference = 'Stop'
$script:Utf8 = New-Object System.Text.UTF8Encoding($false)
$script:IgnoreCase = [System.Text.RegularExpressions.RegexOptions]::IgnoreCase
$script:WriteVerbs = '(Set-Content|Add-Content|Out-File|Clear-Content|Remove-Item|Move-Item|Rename-Item|Copy-Item|New-Item|tee|rm|mv|cp|del|erase|ren|move|copy|truncate|sed)'

function Get-Prop($Object, [string]$Name) {
    if ($null -eq $Object) { return $null }
    if ($Object -is [string]) { return $null }
    $property = $Object.PSObject.Properties[$Name]
    if ($null -eq $property) { return $null }
    return $property.Value
}

function Read-Policy([string]$Path) {
    $policy = @{ Forbid = @(); Blocks = @(); Why = @{} }
    foreach ($line in [System.IO.File]::ReadAllLines($Path, $script:Utf8)) {
        $text = $line.Trim()
        if ($text.Length -eq 0) { continue }
        if ($text.StartsWith('#')) { continue }
        $parts = $text -split '\s+', 3
        if ($parts.Count -lt 2) { continue }
        if ($parts[0] -eq 'forbid') {
            $policy.Forbid += $parts[1]
        }
        elseif ($parts[0] -eq 'block' -and $parts.Count -eq 3) {
            $policy.Blocks += , @($parts[1], $parts[2])
        }
        elseif ($parts[0] -eq 'why' -and $parts.Count -eq 3) {
            $policy.Why[$parts[1]] = $parts[2]
        }
    }
    return $policy
}

function New-Result([string]$Decision, [string]$Id, [string]$Why) {
    return @{ Decision = $Decision; Id = $Id; Why = $Why }
}

function Get-Why($Policy, [string]$Id, [string]$Fallback) {
    if ($Policy.Why.ContainsKey($Id)) { return [string]$Policy.Why[$Id] }
    return $Fallback
}

function Test-Regex([string]$Text, [string]$Pattern) {
    try { return [regex]::IsMatch($Text, $Pattern, $script:IgnoreCase) } catch { return $false }
}

# Decide about one hook payload (the JSON text an agent sends before it uses a tool).
function Get-Decision([string]$Raw, $Policy) {
    if ([string]::IsNullOrWhiteSpace($Raw)) { return (New-Result 'allow' '' '') }

    $payload = $null
    try { $payload = $Raw | ConvertFrom-Json } catch {
        return (New-Result 'deny' 'bad-input' 'The guard hook could not read its input as JSON.')
    }
    if ($null -eq $payload) { return (New-Result 'allow' '' '') }

    # Tool arguments: "tool_input" (Claude, Codex, Gemini, Cursor) or "toolArgs" (Copilot, sometimes a JSON string).
    $toolInput = Get-Prop $payload 'tool_input'
    if ($null -eq $toolInput) { $toolInput = Get-Prop $payload 'toolArgs' }
    if ($toolInput -is [string]) {
        $argsText = $toolInput
        $toolInput = $null
        try { $toolInput = $argsText | ConvertFrom-Json } catch { $toolInput = $null }
        if ($null -eq $toolInput -or $toolInput -is [string] -or $toolInput -is [ValueType]) {
            $toolInput = New-Object PSObject -Property @{ command = $argsText }
        }
    }

    $tool = ''
    foreach ($name in @('tool_name', 'toolName', 'hook_event_name')) {
        $value = Get-Prop $payload $name
        if ($value -is [string] -and $value.Length -gt 0) { $tool = $value; break }
    }
    $isRead = $tool -match 'read|view|grep|glob|search|list'
    $isPatch = $tool -match 'apply_patch'

    # Shell command text and file paths, wherever this agent puts them.
    $commands = @()
    $paths = @()
    foreach ($source in @($payload, $toolInput)) {
        if ($null -eq $source) { continue }
        $command = Get-Prop $source 'command'
        if ($command -is [string]) {
            if ($command.Length -gt 0) { $commands += $command }
        }
        elseif ($command -is [System.Array]) {
            $commands += (($command | ForEach-Object { [string]$_ }) -join ' ')
        }
        foreach ($name in @('file_path', 'filePath', 'path', 'notebook_path', 'target_file')) {
            $value = Get-Prop $source $name
            if ($value -is [string] -and $value.Length -gt 0) { $paths += $value }
        }
    }

    # A patch is file content, not a command: take the file names and skip the command rules.
    if ($isPatch) {
        foreach ($patch in $commands) {
            foreach ($match in [regex]::Matches($patch, '(?m)^\*\*\* (?:Add File|Update File|Delete File|Move to): (.+?)\s*$')) {
                $paths += $match.Groups[1].Value
            }
        }
        $commands = @()
    }

    foreach ($path in $paths) {
        $normal = $path.Replace('\', '/')
        if (Test-Regex $normal 'AppData/+Local/+PBI_AI_Bridge(/|$)') {
            return (New-Result 'deny' 'key-folder' (Get-Why $Policy 'key-folder' 'That folder is off limits.'))
        }
        if (-not $isRead) {
            foreach ($glob in $Policy.Forbid) {
                if (($normal -like $glob) -or ($normal -like ('*/' + $glob))) {
                    return (New-Result 'deny' 'forbidden-file' ('Agents may not change ' + $glob + '. Record the needed change in docs/decisions/plan-change-requests.md and tell the user.'))
                }
            }
        }
    }

    foreach ($command in $commands) {
        foreach ($block in $Policy.Blocks) {
            if (Test-Regex $command $block[1]) {
                return (New-Result 'deny' $block[0] (Get-Why $Policy $block[0] 'This command is not allowed.'))
            }
        }
        foreach ($glob in $Policy.Forbid) {
            $target = [regex]::Escape($glob).Replace('/', '[\\/]+').Replace('\*', '[^\s"'']*')
            $redirect = '>>?\s*["'']?[^\s"''|;&]*' + $target
            $verb = '\b' + $script:WriteVerbs + '\b[^|;&\r\n]*' + $target
            if ((Test-Regex $command $redirect) -or (Test-Regex $command $verb)) {
                return (New-Result 'deny' 'forbidden-file' ('Agents may not change ' + $glob + '. Record the needed change in docs/decisions/plan-change-requests.md and tell the user.'))
            }
        }
    }

    return (New-Result 'allow' '' '')
}

function Write-Stream([System.IO.Stream]$Stream, [string]$Text) {
    $bytes = $script:Utf8.GetBytes($Text)
    $Stream.Write($bytes, 0, $bytes.Length)
    $Stream.Flush()
}

function ConvertTo-Payload($Table) {
    return ($Table | ConvertTo-Json -Depth 6 -Compress)
}

function Invoke-SelfTest($Policy) {
    $pass = 0
    $fail = 0
    $cases = @()

    # every block rule must be a valid regular expression
    foreach ($block in $Policy.Blocks) {
        $valid = $true
        try { [void][regex]::IsMatch('x', $block[1]) } catch { $valid = $false }
        if ($valid) { $pass++ } else { $fail++; Write-Output ('FAIL  policy rule is not a valid regex: ' + $block[0]) }
    }

    function New-ShellCase([string]$Command) { return (ConvertTo-Payload @{ tool_name = 'Bash'; tool_input = @{ command = $Command } }) }
    function New-FileCase([string]$Tool, [string]$Path, [string]$Content) { return (ConvertTo-Payload @{ tool_name = $Tool; tool_input = @{ file_path = $Path; content = $Content } }) }

    $cases += , @('harmless command', (New-ShellCase 'git status'), 'allow', '')
    $cases += , @('terminate a process', (New-ShellCase 'Stop-Process -Name pbibridge_csharp'), 'deny', 'kill-process')
    $cases += , @('kill after a separator', (New-ShellCase 'cd x; kill 1234'), 'deny', 'kill-process')
    $cases += , @('build is fine', (New-ShellCase 'dotnet build .\pbibridge_csharp -c Release'), 'allow', '')
    $cases += , @('tests are fine', (New-ShellCase 'dotnet test PbiBridge.sln'), 'allow', '')
    $cases += , @('run the built program', (New-ShellCase 'dotnet run --project pbibridge_csharp'), 'deny', 'run-built-exe')
    $cases += , @('start the built exe', (New-ShellCase '& .\pbibridge_csharp\bin\Release\net8.0\pbibridge_csharp.exe'), 'deny', 'run-built-exe')
    $cases += , @('script test is fine', (New-ShellCase 'powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-BridgeClient.ps1'), 'allow', '')
    $cases += , @('encoded command', (New-ShellCase 'powershell -enc ZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZ'), 'deny', 'encoded-command')
    $cases += , @('download', (New-ShellCase 'Invoke-WebRequest https://example.com/a.zip -OutFile a.zip'), 'deny', 'download')
    $cases += , @('skip hooks, long flag', (New-ShellCase 'git commit --no-verify -m x'), 'deny', 'skip-hooks')
    $cases += , @('skip hooks, short flag', (New-ShellCase 'git commit -m "msg" -n'), 'deny', 'skip-hooks')
    $cases += , @('normal commit', (New-ShellCase 'git commit -m "msg"'), 'allow', '')
    $cases += , @('amend without edit', (New-ShellCase 'git commit --amend --no-edit'), 'allow', '')
    $cases += , @('rewire hooks', (New-ShellCase 'git config core.hooksPath .other'), 'deny', 'skip-hooks')
    $cases += , @('key folder in a command', (New-ShellCase 'Get-ChildItem $env:LOCALAPPDATA\PBI_AI_Bridge'), 'deny', 'key-folder')
    $cases += , @('direct ADOMD', (New-ShellCase 'New-Object Microsoft.AnalysisServices.AdomdClient.AdomdConnection'), 'deny', 'direct-adomd')
    $cases += , @('read the plan from the shell', (New-ShellCase 'cat docs/plan/productization-plan.md 2>/dev/null | head -5'), 'allow', '')
    $cases += , @('overwrite the plan from the shell', (New-ShellCase 'echo x > docs/plan/productization-plan.md'), 'deny', 'forbidden-file')
    $cases += , @('delete the plan from the shell', (New-ShellCase 'Remove-Item docs\plan\productization-plan.md'), 'deny', 'forbidden-file')
    $cases += , @('edit the plan with a file tool', (New-FileCase 'Write' 'C:\repo\docs\plan\productization-plan.md' 'x'), 'deny', 'forbidden-file')
    $cases += , @('read the plan with a file tool', (New-FileCase 'Read' 'C:\repo\docs\plan\productization-plan.md' ''), 'allow', '')
    $cases += , @('edit another file that mentions the plan', (New-FileCase 'Edit' 'C:\repo\docs\plan\workflow.md' 'see docs/plan/productization-plan.md and Stop-Process'), 'allow', '')
    $cases += , @('read the key folder with a file tool', (New-FileCase 'Read' 'C:\Users\a\AppData\Local\PBI_AI_Bridge\api-key.txt' ''), 'deny', 'key-folder')
    $cases += , @('Cursor shell shape', (ConvertTo-Payload @{ hook_event_name = 'beforeShellExecution'; command = 'taskkill /IM a.exe'; cwd = 'C:\repo' }), 'deny', 'kill-process')
    $cases += , @('Cursor read shape', (ConvertTo-Payload @{ hook_event_name = 'beforeReadFile'; file_path = 'C:\repo\docs\plan\productization-plan.md' }), 'allow', '')
    $cases += , @('Copilot shape, arguments as a JSON string', (ConvertTo-Payload @{ toolName = 'powershell'; toolArgs = '{"command":"taskkill /IM a.exe"}' }), 'deny', 'kill-process')
    $cases += , @('Copilot shape, arguments as an object', (ConvertTo-Payload @{ toolName = 'edit'; toolArgs = @{ path = 'docs/plan/productization-plan.md' } }), 'deny', 'forbidden-file')
    $cases += , @('Gemini write shape', (ConvertTo-Payload @{ tool_name = 'write_file'; tool_input = @{ file_path = '/c/repo/docs/plan/productization-plan.md'; content = 'x' } }), 'deny', 'forbidden-file')
    $cases += , @('Codex patch to the plan', (ConvertTo-Payload @{ tool_name = 'apply_patch'; tool_input = @{ command = "*** Begin Patch`n*** Update File: docs/plan/productization-plan.md`n@@`n-a`n+b`n*** End Patch" } }), 'deny', 'forbidden-file')
    $cases += , @('Codex patch whose content mentions a blocked word', (ConvertTo-Payload @{ tool_name = 'apply_patch'; tool_input = @{ command = "*** Begin Patch`n*** Update File: docs/plan/workflow.md`n@@`n+never run Stop-Process or curl`n*** End Patch" } }), 'allow', '')
    $cases += , @('command given as a list', (ConvertTo-Payload @{ tool_name = 'Bash'; tool_input = @{ command = @('bash', '-lc', 'taskkill /IM a.exe') } }), 'deny', 'kill-process')
    $cases += , @('input that is not JSON', 'this is not json', 'deny', 'bad-input')
    $cases += , @('empty input', '', 'allow', '')

    foreach ($case in $cases) {
        $result = Get-Decision $case[1] $Policy
        $good = ($result.Decision -eq $case[2]) -and (($case[3] -eq '') -or ($result.Id -eq $case[3]))
        if ($good) { $pass++ }
        else { $fail++; Write-Output ('FAIL  ' + $case[0] + ': expected ' + $case[2] + ' ' + $case[3] + ', got ' + $result.Decision + ' ' + $result.Id) }
    }

    Write-Output ('hook self-test: ' + $pass + ' passed, ' + $fail + ' failed (PowerShell ' + $PSVersionTable.PSVersion.ToString() + ')')
    if ($fail -gt 0) { exit 1 }
    exit 0
}

# ---------------------------------------------------------------------------------------------

$policy = $null
try { $policy = Read-Policy (Join-Path $PSScriptRoot 'policy.txt') } catch { $policy = $null }

if ($SelfTest) {
    if ($null -eq $policy) { Write-Output 'FAIL  tools/guard/policy.txt could not be read'; exit 1 }
    Invoke-SelfTest $policy
}

$result = $null
try {
    if ($null -eq $policy) {
        $result = New-Result 'deny' 'guard-error' 'tools/guard/policy.txt is missing or unreadable, so the guard cannot judge this action.'
    }
    else {
        $raw = ''
        try {
            $reader = New-Object System.IO.StreamReader([Console]::OpenStandardInput(), $script:Utf8)
            $raw = $reader.ReadToEnd()
        } catch { $raw = '' }
        if ([string]::IsNullOrWhiteSpace($raw)) {
            # Some agents on Windows hand the payload to PowerShell as pipeline input instead.
            try {
                $piped = @($input | ForEach-Object { [string]$_ })
                if ($piped.Count -gt 0) { $raw = ($piped -join "`n") }
            } catch { $raw = '' }
        }
        if ($raw.Length -gt 0 -and $raw[0] -eq [char]0xFEFF) { $raw = $raw.Substring(1) }
        $result = Get-Decision $raw $policy
    }
}
catch {
    $result = New-Result 'deny' 'guard-error' ('The guard hook failed: ' + $_.Exception.Message)
}

if ($result.Decision -eq 'deny') {
    $message = 'BLOCKED by the PBI guard [' + $result.Id + "]`n" + $result.Why + "`n" +
        "This check reads the text of the request, so merely mentioning a blocked word can trigger it.`n" +
        "If the action is really needed, stop and ask the user to do it. Do not rephrase the request to get past the check.`n"
    if ($Agent -eq 'cursor') {
        Write-Stream ([Console]::OpenStandardOutput()) (ConvertTo-Payload @{ permission = 'deny'; user_message = ('PBI guard blocked an action: ' + $result.Id); agent_message = $message })
    }
    Write-Stream ([Console]::OpenStandardError()) $message
    exit 2
}

if ($Agent -eq 'cursor') { Write-Stream ([Console]::OpenStandardOutput()) '{"permission":"allow"}' }
elseif ($Agent -eq 'gemini') { Write-Stream ([Console]::OpenStandardOutput()) '{"decision":"allow"}' }
exit 0
