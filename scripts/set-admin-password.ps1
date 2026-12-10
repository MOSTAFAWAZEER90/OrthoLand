# بيغيّر باسورد السوبر أدمن في appsettings.Production.json (الملف ده مش بيترفع على GitHub).
# بعدها اعمل Publish: الموقع بيبدّل الباسورد القديم المعروف بالجديد أول ما يشتغل.
param([string]$File = (Join-Path $PSScriptRoot '..\src\OrthoFlowAI.Web\appsettings.Production.json'))

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$known = 'Admin@123', 'Owner@123', 'Doctor@123', 'Patient@123', 'Staff@123', 'Password@123', 'P@ssw0rd', 'Aa@12345'
$line = '("SuperAdminPassword"\s*:\s*)"(?:[^"\\]|\\.)*"'

if (-not (Test-Path $File)) { Write-Host "الملف مش موجود: $File" -ForegroundColor Red; exit 1 }
$text = [IO.File]::ReadAllText((Resolve-Path $File), [Text.Encoding]::UTF8)
if ([regex]::Matches($text, $line).Count -ne 1) { Write-Host 'مش لاقي SuperAdminPassword في الملف.' -ForegroundColor Red; exit 1 }

Write-Host ''
$email = [regex]::Match($text, '"SuperAdminEmail"\s*:\s*"([^"]*)"').Groups[1].Value
Write-Host "باسورد جديد لصاحب الموقع ($email)" -ForegroundColor Cyan
Write-Host '8 حروف على الأقل: حرف كبير وحرف صغير ورقم ورمز زي ! أو #'
while ($true) {
    $new = Read-Host 'اكتب الباسورد الجديد'
    $bad = @()
    if ($new.Length -lt 8) { $bad += '8 حروف على الأقل' }
    if ($new -cnotmatch '[A-Z]') { $bad += 'حرف كبير' }
    if ($new -cnotmatch '[a-z]') { $bad += 'حرف صغير' }
    if ($new -notmatch '[0-9]') { $bad += 'رقم' }
    if ($new -notmatch '[^a-zA-Z0-9]') { $bad += 'رمز' }
    if ($known -ccontains $new) { $bad += 'باسورد غير ده، لأنه معروف' }
    if ($bad.Count -eq 0) { break }
    Write-Host ('ناقص: ' + ($bad -join '، ')) -ForegroundColor Yellow
}

$json = ConvertTo-Json $new
$put = [Text.RegularExpressions.MatchEvaluator] { param($m) $m.Groups[1].Value + $json }
[IO.File]::WriteAllText((Resolve-Path $File), [regex]::Replace($text, $line, $put), (New-Object Text.UTF8Encoding $false))

Write-Host ''
Write-Host 'اتحفظ. احفظه عندك في مكان أمين، وبعدها اعمل Publish من Visual Studio.' -ForegroundColor Green
