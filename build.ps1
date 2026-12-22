$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { throw "csc.exe not found at $csc" }

$wvCore = Join-Path $root "lib\webview2\lib\net462\Microsoft.Web.WebView2.Core.dll"
$wvWinForms = Join-Path $root "lib\webview2\lib\net462\Microsoft.Web.WebView2.WinForms.dll"
$wvNative = Join-Path $root "lib\webview2\runtimes\win-x64\native\WebView2Loader.dll"

$distDir = Join-Path $root "dist"
$appOut = Join-Path $distDir "GameOS"
$testOut = Join-Path $distDir "tests"

New-Item -ItemType Directory -Force -Path $appOut | Out-Null
New-Item -ItemType Directory -Force -Path $testOut | Out-Null

Write-Host "[1/4] Compiling GameOS.Core.dll..."
$coreDll = Join-Path $appOut "GameOS.Core.dll"
& $csc /nologo /target:library /platform:x64 /optimize+ `
  /out:"$coreDll" `
  /r:System.dll `
  /r:System.Core.dll `
  /r:System.Drawing.dll `
  /r:System.Management.dll `
  /r:System.Web.Extensions.dll `
  "$root\src\PlayniteCompat\PlayniteSDKModels.cs" `
  "$root\src\Core\PortablePaths.cs" `
  "$root\src\Core\JsonHelper.cs" `
  "$root\src\Core\ConfigModels.cs" `
  "$root\src\Core\LibraryDatabase.cs" `
  "$root\src\Core\GameScannerEngine.cs" `
  "$root\src\Core\IconAndMetadataService.cs" `
  "$root\src\Core\ProcessTracker.cs" `
  "$root\src\Core\GameUninstaller.cs" `
  "$root\src\Core\XInputControllerService.cs"
if ($LASTEXITCODE -ne 0) { throw "Failed compiling GameOS.Core.dll" }

Write-Host "[2/4] Compiling GameOS.exe (Portable Console Launcher)..."
Copy-Item $wvCore $appOut -Force
Copy-Item $wvWinForms $appOut -Force
Copy-Item $wvNative $appOut -Force
"PORTABLE=1" | Out-File -FilePath (Join-Path $appOut "portable.cfg") -Encoding ASCII

$appExe = Join-Path $appOut "GameOS.exe"
$icoFile = Join-Path $root "assets\GameOS.ico"
& $csc /nologo /target:winexe /platform:x64 /optimize+ `
  /win32icon:"$icoFile" `
  /out:"$appExe" `
  /r:System.dll `
  /r:System.Core.dll `
  /r:System.Drawing.dll `
  /r:System.Windows.Forms.dll `
  /r:System.Web.Extensions.dll `
  /r:"$coreDll" `
  /r:"$wvCore" `
  /r:"$wvWinForms" `
  /res:"$root\src\App\UI\index.html,UI.index.html" `
  /res:"$root\src\App\UI\styles.css,UI.styles.css" `
  /res:"$root\src\App\UI\app.js,UI.app.js" `
  /res:"$icoFile,UI.favicon.ico" `
  /res:"$coreDll,GameOS.Core.dll" `
  /res:"$wvCore,Microsoft.Web.WebView2.Core.dll" `
  /res:"$wvWinForms,Microsoft.Web.WebView2.WinForms.dll" `
  /res:"$wvNative,WebView2Loader.dll" `
  "$root\src\App\WebBridge.cs" `
  "$root\src\App\MainForm.cs" `
  "$root\src\App\Program.cs"
if ($LASTEXITCODE -ne 0) { throw "Failed compiling GameOS.exe" }

Write-Host "[3/4] Packaging Portable Installer (GameOS-Installer.exe)..."
$stageDir = Join-Path $distDir "_stage"
if (Test-Path $stageDir) { Remove-Item $stageDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $stageDir | Out-Null
Copy-Item (Join-Path $appOut "*.exe") $stageDir -Force
Copy-Item (Join-Path $appOut "*.dll") $stageDir -Force
Copy-Item (Join-Path $appOut "portable.cfg") $stageDir -Force

$payloadZip = Join-Path $distDir "payload.zip"
if (Test-Path $payloadZip) { Remove-Item $payloadZip -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($stageDir, $payloadZip)
Remove-Item $stageDir -Recurse -Force

$installerExe = Join-Path $distDir "GameOS-Installer.exe"
& $csc /nologo /target:winexe /platform:anycpu /optimize+ `
  /win32icon:"$icoFile" `
  /out:"$installerExe" `
  /r:System.dll `
  /r:System.Core.dll `
  /r:System.Drawing.dll `
  /r:System.Windows.Forms.dll `
  /r:System.IO.Compression.dll `
  /r:System.IO.Compression.FileSystem.dll `
  /res:"$payloadZip,payload.zip" `
  "$root\src\Installer\InstallerProgram.cs"
if ($LASTEXITCODE -ne 0) { throw "Failed compiling GameOS-Installer.exe" }
Remove-Item $payloadZip -ErrorAction SilentlyContinue

Write-Host "[4/4] Compiling & Running GameOS.Tests.exe..."
Copy-Item $coreDll $testOut -Force
$testExe = Join-Path $testOut "GameOS.Tests.exe"
& $csc /nologo /target:exe /platform:x64 /optimize+ `
  /out:"$testExe" `
  /r:System.dll `
  /r:System.Core.dll `
  /r:System.Web.Extensions.dll `
  /r:"$coreDll" `
  "$root\tests\GameOSTests.cs"
if ($LASTEXITCODE -ne 0) { throw "Failed compiling GameOS.Tests.exe" }

& $testExe
if ($LASTEXITCODE -ne 0) { throw "Unit/Integration tests failed" }

Write-Host "`nBuild & Tests Succeeded!"
Write-Host "  Portable App:       $appExe"
Write-Host "  Portable Installer: $installerExe"
