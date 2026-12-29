$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$outExe = "$root\SwiftFind.exe"

# Copy WebView2 DLLs alongside exe
Copy-Item "$root\lib\Microsoft.Web.WebView2.Core.dll" "$root\" -Force
Copy-Item "$root\lib\Microsoft.Web.WebView2.WinForms.dll" "$root\" -Force
Copy-Item "$root\lib\WebView2Loader.dll" "$root\" -Force

$refs = @(
    'System.dll',
    'System.Core.dll',
    'System.Drawing.dll',
    'System.Windows.Forms.dll',
    'System.IO.Compression.dll',
    'System.IO.Compression.FileSystem.dll',
    'System.Web.Extensions.dll',
    "$root\lib\Microsoft.Web.WebView2.Core.dll",
    "$root\lib\Microsoft.Web.WebView2.WinForms.dll"
)

$refArgs = $refs | ForEach-Object { "/reference:$_" }
$sources = @(
    "$root\src\Program.cs",
    "$root\src\EverythingIpc.cs",
    "$root\src\FilePreviewer.cs",
    "$root\src\MainForm.cs"
)

& $csc /nologo /target:winexe /platform:x64 /optimize+ /out:$outExe @refArgs @sources
if ($LASTEXITCODE -ne 0) {
    throw "csc compilation failed with exit code $LASTEXITCODE"
}
Write-Host "Build succeeded: $outExe"

# Create Desktop shortcut
$desktop = [Environment]::GetFolderPath('Desktop')
$lnkPath = Join-Path $desktop '瞬搜 SwiftFind.lnk'
$wsh = New-Object -ComObject WScript.Shell
$sc = $wsh.CreateShortcut($lnkPath)
$sc.TargetPath = $outExe
$sc.WorkingDirectory = $root
$sc.Description = '瞬搜 SwiftFind - 极速 Everything 本地搜索'
$sc.Save()
Write-Host "Desktop shortcut created: $lnkPath"
