try {
  $ErrorActionPreference = 'Stop'
  $root = $PSScriptRoot
  if ([string]::IsNullOrEmpty($root)) { $root = (Get-Location).Path }
  Set-Location $root
  $env:PATH = "$root;$env:PATH"

  Add-Type -Path "$root\Microsoft.Web.WebView2.Core.dll"
  Add-Type -Path "$root\Microsoft.Web.WebView2.WinForms.dll"

  $files = @(
    "$root\src\Program.cs",
    "$root\src\EverythingIpc.cs",
    "$root\src\FilePreviewer.cs",
    "$root\src\MainForm.cs"
  )

  $usings = New-Object 'System.Collections.Generic.HashSet[string]'
  $bodies = New-Object 'System.Collections.Generic.List[string]'
  foreach ($f in $files) {
    $lines = [System.IO.File]::ReadAllLines($f, [System.Text.Encoding]::UTF8)
    $sb = New-Object System.Text.StringBuilder
    foreach ($line in $lines) {
      if ($line -match '^\s*using\s+[A-Za-z0-9_.]+;\s*$') {
        [void]$usings.Add($line.Trim())
      } else {
        [void]$sb.AppendLine($line)
      }
    }
    $bodies.Add($sb.ToString())
  }

  $code = (($usings | Sort-Object) -join "`r`n") + "`r`n`r`n" + ($bodies -join "`r`n")

  Add-Type -TypeDefinition $code -ReferencedAssemblies @(
    'System.dll',
    'System.Core.dll',
    'System.Drawing.dll',
    'System.Windows.Forms.dll',
    'System.IO.Compression.dll',
    'System.IO.Compression.FileSystem.dll',
    'System.Web.Extensions.dll',
    "$root\Microsoft.Web.WebView2.Core.dll",
    "$root\Microsoft.Web.WebView2.WinForms.dll"
  )

  # Global exception guards so UI never crashes silently
  [System.Windows.Forms.Application]::SetUnhandledExceptionMode([System.Windows.Forms.UnhandledExceptionMode]::CatchException)
  [System.Windows.Forms.Application]::add_ThreadException({
    param($s, $e)
    try { [System.IO.File]::AppendAllText("$root\crash.log", (Get-Date -Format 'HH:mm:ss') + ' UIThread: ' + $e.Exception.ToString() + "`r`n") } catch {}
  })

  # Single-instance mutex check
  $createdNew = $false
  $mutex = New-Object System.Threading.Mutex($true, 'Global\SwiftFind_SingleInstance_Mutex_v3', [ref]$createdNew)
  if (-not $createdNew) {
    $user32 = Add-Type -MemberDefinition '[DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);' -Name SFWake3 -Namespace Win32 -PassThru
    [void]$user32::PostMessage([IntPtr]0xFFFF, [SwiftFind.Program]::ShowMessageId, [IntPtr]::Zero, [IntPtr]::Zero)
    exit 0
  }

  try {
      # Enable Per-Monitor V2 DPI awareness before WinForms/WebView2 creation
  try {
    $dpiApi = Add-Type -MemberDefinition '[DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr dpiFlag);' -Name SFDpi -Namespace Win32 -PassThru
    [void]$dpiApi::SetProcessDpiAwarenessContext([IntPtr](-4))
  } catch {}
    [System.Windows.Forms.Application]::EnableVisualStyles()
    [System.Windows.Forms.Application]::SetCompatibleTextRenderingDefault($false)
    $form = New-Object SwiftFind.MainForm
    [System.Windows.Forms.Application]::Run($form)
  } finally {
    $mutex.ReleaseMutex()
    $mutex.Dispose()
  }
} catch {
  $logDir = if ($PSScriptRoot) { $PSScriptRoot } else { (Get-Location).Path }
  ($_ | Out-String) | Set-Content (Join-Path $logDir 'runtime.log') -Encoding UTF8
}