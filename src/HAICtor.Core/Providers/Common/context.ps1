# Written by HAICtor. Session start hook of Codex and Mistral Vibe: gives the agent the common instructions.
# Reads HAICtor.md and the rules at each session start, so nothing is copied. Works while HAICtor is closed.
param([Parameter(Mandatory = $true)][ValidateSet('codex', 'vibe')][string]$Agent)
$ErrorActionPreference = 'Stop'

$source = Split-Path -Parent $PSScriptRoot
$common = Join-Path $source 'HAICtor.md'
if (-not (Test-Path -LiteralPath $common)) { exit 0 }

function Read-Rule([string]$path) {
    $text = [IO.File]::ReadAllText($path).Trim()
    $filters = @()
    if ($text -match '(?s)\A---\r?\n(.*?)\r?\n---[ \t]*(?:\r?\n|\z)') {
        $header = $Matches[1]
        $body = $text.Substring($Matches[0].Length).Trim()
        if ($header -match '(?m)^paths:[ \t]*(.*(?:\r?\n[ \t]*-[^\r\n]*)*)') {
            $value = $Matches[1]
            $items = if ($value -match '(?m)^[ \t]*-') { $value -split '\r?\n' -replace '^[ \t]*-', '' } else { , $value.Trim() }
            $filters = @($items | ForEach-Object { $_.Trim().Trim('"', "'") } | Where-Object { $_ })
        }
        $text = $body
    }
    [pscustomobject]@{ Path = $path; Text = $text; Filters = $filters }
}

$parts = New-Object System.Collections.Generic.List[string]
$parts.Add("Common instructions of the user, from ${common}:`n`n" + [IO.File]::ReadAllText($common).Trim())
$folder = Join-Path $source 'rules'
if (Test-Path -LiteralPath $folder) {
    $rules = @(Get-ChildItem -LiteralPath $folder -Filter '*.md' -File -Recurse | Sort-Object FullName | ForEach-Object { Read-Rule $_.FullName })
    foreach ($rule in $rules | Where-Object { $_.Filters.Count -eq 0 }) {
        $parts.Add("Rule from $($rule.Path):`n`n" + $rule.Text)
    }
    $filtered = @($rules | Where-Object { $_.Filters.Count -gt 0 })
    if ($filtered.Count -gt 0) {
        $list = $filtered | ForEach-Object { "- $($_.Path): $($_.Filters -join ', ')" }
        $parts.Add("Rules by file type. Before you read, write or discuss a file that matches one of the patterns, read the rule file first. Do not read it otherwise.`n" + ($list -join "`n"))
    }
}

$context = $parts -join "`n`n"
$output = if ($Agent -eq 'codex') {
    @{ hookSpecificOutput = @{ hookEventName = 'SessionStart'; additionalContext = $context } }
} else {
    @{ hook_specific_output = @{ additional_context = $context } }
}
# ASCII only: the shell of the agent may not read UTF-8.
$json = ConvertTo-Json -InputObject $output -Compress -Depth 4
[regex]::Replace($json, '[^\x00-\x7F]', { param($m) '\u{0:x4}' -f [int][char]$m.Value })
