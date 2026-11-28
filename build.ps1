param(
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'dist'),
    [switch]$Verify
)
$ErrorActionPreference = 'Stop'
if ([Environment]::OSVersion.Platform -ne 'Win32NT') { throw 'Build this project on Windows.' }
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $framework 'csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { throw 'The 64-bit .NET Framework 4.x C# compiler was not found.' }
$name = 'Black Hole ASCII Wallpaper'
$assets = Join-Path $PSScriptRoot 'assets'
$sources = Join-Path $PSScriptRoot 'src'
$buildRoot = [IO.Path]::GetFullPath($OutputDirectory)
$appDirectory = Join-Path $buildRoot 'app'
New-Item -ItemType Directory -Path $buildRoot,$appDirectory -Force | Out-Null
$renderer = Join-Path $appDirectory ($name + '.exe')
$installer = Join-Path $buildRoot ($name + '.exe')
$manifest = Join-Path $sources 'app.manifest'
$scene = Join-Path $assets 'scene.bin'
$preview = Join-Path $buildRoot 'Desktop preview.png'
$common = @('/nologo','/target:winexe','/platform:x64','/optimize+',"/win32manifest:$manifest",
    '/reference:System.Windows.Forms.dll','/reference:System.Drawing.dll')
$rendererInputs = @('/unsafe+',"/out:$renderer","/resource:$scene,BlackHoleAscii.scene.bin",
    (Join-Path $sources 'Renderer.cs'),(Join-Path $sources 'DesktopTheme.cs'))
$installerInputs = @("/out:$installer","/resource:$renderer,Renderer.exe","/resource:$preview,Preview.png",
    (Join-Path $sources 'Setup.cs'))
& $csc @common @rendererInputs
if ($LASTEXITCODE -ne 0) { throw "Renderer build failed ($LASTEXITCODE)." }
$previewJob = Start-Process -FilePath $renderer -WindowStyle Hidden -Wait -PassThru -ArgumentList @(
    '--snapshot', '1920', '1080', '3.8', ('"' + $preview + '"'))
if ($previewJob.ExitCode -ne 0 -or !(Test-Path -LiteralPath $preview)) { throw 'Could not render the theme preview.' }
& $csc @common @installerInputs
if ($LASTEXITCODE -ne 0) { throw "Installer build failed ($LASTEXITCODE)." }
if ($Verify) {
    $check = Join-Path $buildRoot ('verify-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $check -Force | Out-Null
    $report = Join-Path $check 'result.txt'
    $test = Start-Process -FilePath $installer -WindowStyle Hidden -ArgumentList @('--self-test', ('"' + $report + '"')) -Wait -PassThru
    if (Test-Path -LiteralPath $report) { Get-Content -LiteralPath $report }
    if ($test.ExitCode -ne 0) { throw "Installer verification failed ($($test.ExitCode))." }
}
Write-Output ('Installer: ' + $installer)

