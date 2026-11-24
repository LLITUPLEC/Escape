[CmdletBinding()]
param([string]$OutputDirectory)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $root '.cache/qa/escape-privacy' }
$source = Join-Path $root 'Docs/Release/PrivacyPolicy.ru.md'
$policy = Get-Content -LiteralPath $source -Raw
if ($policy -notmatch '(?m)^# Политика конфиденциальности' -or $policy -notmatch '\(mailto:[^)]+\)') {
    throw 'The policy needs its heading and an operator contact.'
}
$html = (ConvertFrom-Markdown -InputObject $policy).Html
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$page = @"
<!doctype html>
<html lang="ru">
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>Политика конфиденциальности · Шахта - три в ряд</title>
<link rel="canonical" href="https://prokrust-play.ru/escape/privacy/">
<style>
    :root { color-scheme: dark; background: #101519; color: #eef0ef; }
    body { margin: 0; font: 1rem/1.65 system-ui, sans-serif; }
    main { max-width: 50rem; margin: 0 auto; padding: 2rem clamp(1rem, 4vw, 3rem) 4rem; }
    h1, h2 { line-height: 1.2; color: #ffe3ac; }
    h1 { font-size: clamp(1.75rem, 6vw, 2.6rem); }
    h2 { margin-top: 2.4rem; }
    a { color: #a5e4d7; overflow-wrap: anywhere; }
    table { width: 100%; border-collapse: collapse; font-size: .95rem; }
    td, th { text-align: left; vertical-align: top; padding: .65rem; border: 1px solid #52616a; }
    li + li { margin-top: .65rem; }
</style>
<main>
$html
</main>
</html>
"@
$destination = Join-Path (Resolve-Path -LiteralPath $OutputDirectory).Path 'index.html'
[IO.File]::WriteAllText($destination, $page, [Text.UTF8Encoding]::new($false))
Write-Output $destination
