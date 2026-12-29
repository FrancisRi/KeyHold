param([string] $OutputDirectory = (Join-Path $PSScriptRoot '..\.build\desktop'))
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$executable = (Resolve-Path -LiteralPath (Join-Path $OutputDirectory 'KeyHold.exe')).Path
$app = Get-Process KeyHold -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -eq $executable -and $_.MainWindowHandle -ne [IntPtr]::Zero } |
    Select-Object -First 1
if (!$app) { throw 'Open the lightweight KeyHold configuration window first.' }

$window = [System.Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
$names = $window.FindAll([System.Windows.Automation.TreeScope]::Descendants,
    [System.Windows.Automation.Condition]::TrueCondition) | ForEach-Object { $_.Current.Name }
foreach ($pattern in '\u25CF\s+(\u5DF2\u6682\u505C|Paused)', 'X\s*=\s*-?\d+\s+Y\s*=\s*-?\d+',
        '\u9884\u8BBE\u6309\u952E|Preset keys', '\u624B\u724C\u6821\u51C6|Calibrate hand',
        '\u8F93\u5165\u8BCA\u65AD|Diagnostics',
        '\u542F\u52A8\u524D\u786E\u8BA4|Review timing',
        '\uFF0B\s*\u5F55\u5236|\+ Record', '\u5E26\u5165\u672C\u884C|Apply to row',
        '\u5F55\u5230\u672C\u884C|Record to row') {
    if (!($names -match $pattern)) { throw "Missing status or control: $pattern" }
}
$modules = @($app.Modules | ForEach-Object ModuleName)
foreach ($name in 'clr.dll','System.Windows.Forms*.dll','keyhold_worker.dll') {
    if (!($modules -like $name)) { throw "Missing module: $name" }
}
if ($modules -match '^(coreclr|Microsoft\.UI\.Xaml|Microsoft\.WinUI)\.dll$') { throw 'Unexpected bundled runtime.' }
if ((Join-Path $OutputDirectory 'keyhold_worker.dll' | Resolve-Path).Path -notin $app.Modules.FileName) {
    throw 'Worker loaded from the wrong folder.'
}
Write-Output 'PASS: WinForms, .NET Framework, local Rust DLL, paused state, live position, timing, calibration preset and recording controls.'
