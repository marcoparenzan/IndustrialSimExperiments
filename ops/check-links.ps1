param([string]$Root = (Split-Path $PSScriptRoot -Parent))
$ErrorActionPreference = 'Stop'
$failures = @(); $checked = 0
Get-ChildItem $Root -Recurse -Filter '*.md' -File | Where-Object { $_.FullName -notmatch '[\\/](\.git|\.ralfai|bin|obj|node_modules)[\\/]' -and $_.Name -ne 'PROMPTS.md' } | ForEach-Object {
    $file = $_
    foreach ($match in [regex]::Matches((Get-Content $file.FullName -Raw), '\[[^\]]*\]\(([^\s)]+)(?:\s+"[^"]*")?\)')) {
        $url = $match.Groups[1].Value.Trim('<','>')
        if ($url -match '^(https?:|mailto:|#|data:)') { continue }
        $path = [Uri]::UnescapeDataString(($url -split '[#?]',2)[0])
        if (!$path) { continue }
        $checked++
        $target = Join-Path $file.DirectoryName $path
        if (!(Test-Path $target)) { $failures += "$($file.FullName.Substring($Root.Length+1)): $url" }
    }
}
$failures | ForEach-Object { Write-Output "BROKEN $_" }
Write-Output "Checked $checked local file links; broken=$($failures.Count). External URLs and fragment anchors are not checked."
if ($failures.Count) { exit 1 }
