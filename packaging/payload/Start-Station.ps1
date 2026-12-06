[CmdletBinding()]
param(
    [ValidateSet('Start', 'Autostart', 'Diagnose', 'Install', 'Uninstall')]
    [string]$Mode = 'Start'
)

$ErrorActionPreference = 'Stop'

function Get-StationArchitecture {
    $processArch = [Environment]::GetEnvironmentVariable('PROCESSOR_ARCHITECTURE')
    $nativeArch = [Environment]::GetEnvironmentVariable('PROCESSOR_ARCHITEW6432')
    if (-not $nativeArch) { $nativeArch = $processArch }
    if (-not $nativeArch) { throw 'Windows did not report its processor architecture.' }
    switch ($nativeArch.ToUpperInvariant()) {
        'ARM64' { return 'ARM64' }
        'AMD64' { return 'AMD64' }
        'X86' { return 'X86' }
        default { throw "Unsupported Windows architecture: $nativeArch" }
    }
}

function Get-StationPeArchitecture {
    param([Parameter(Mandatory = $true)][string]$Path)
    $stream = [IO.File]::Open($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try {
        $reader = New-Object IO.BinaryReader($stream)
        if ($stream.Length -lt 64 -or $reader.ReadUInt16() -ne 0x5A4D) {
            throw "Invalid or incomplete executable: $Path"
        }
        $stream.Position = 0x3C
        $offset = $reader.ReadUInt32()
        if ($offset -lt 64 -or $offset -gt ($stream.Length - 6)) {
            throw "Invalid executable header: $Path"
        }
        $stream.Position = $offset
        if ($reader.ReadUInt32() -ne 0x00004550) {
            throw "Invalid executable signature: $Path"
        }
        switch ($reader.ReadUInt16()) {
            0x014C { return 'X86' }
            0x8664 { return 'AMD64' }
            0xAA64 { return 'ARM64' }
            default { throw "Unsupported executable architecture: $Path" }
        }
    } finally {
        $stream.Dispose()
    }
}

function Resolve-StationExecutable {
    param(
        [Parameter(Mandatory = $true)][string]$Root,
        [string]$Architecture = (Get-StationArchitecture)
    )
    # ARM64 Windows 10 supports x86 emulation; x64 emulation requires Windows 11.
    $candidates = @(switch ($Architecture) {
        'ARM64' { 'win-arm64'; 'win-x86' }
        'AMD64' { 'win-x64'; 'win-x86' }
        'X86' { 'win-x86' }
        default { throw "Unsupported Windows architecture: $Architecture" }
    })
    $failures = New-Object 'System.Collections.Generic.List[string]'
    foreach ($folder in $candidates) {
        $expectedArchitecture = switch ($folder) { 'win-arm64' { 'ARM64' }; 'win-x64' { 'AMD64' }; 'win-x86' { 'X86' } }
        $path = Join-Path $Root ('FileTransferStation\' + $folder + '\FileTransferStation.exe')
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { continue }
        try {
            $actualArchitecture = Get-StationPeArchitecture -Path $path
            if ($actualArchitecture -ne $expectedArchitecture) {
                throw "Executable in $folder has architecture $actualArchitecture, expected $expectedArchitecture"
            }
            return [IO.Path]::GetFullPath($path)
        } catch {
            $failures.Add($_.Exception.Message)
        }
    }
    $details = if ($failures.Count) { ': ' + ($failures -join '; ') } else { '' }
    throw "No valid executable for $Architecture under $Root$details. Extract the complete package again."
}

function Get-StationLogPath {
    $test=[Environment]::GetEnvironmentVariable('FILE_TRANSFER_STATION_TEST_ROOT')
    if($test){return Join-Path (Get-StationTestContext) 'logs\launcher.log'}
    $dataRoot = Get-StationUserDataRoot
    $logRoot = if($dataRoot){Join-Path $dataRoot 'Local\FileTransferStation'}else{Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'FileTransferStation'}
    return Join-Path $logRoot 'launcher.log'
}

function Get-StationUserDataRoot {
    $configRoot = if($script:StationPermissionRoot){$script:StationPermissionRoot}else{$PSScriptRoot}
    $config = Join-Path $configRoot 'station-user-data-root.txt'
    if(-not [IO.File]::Exists($config)){return $null}
    $dataRoot = [IO.File]::ReadAllText($config).Trim()
    if($dataRoot -notmatch '^[A-Za-z]:[\\/]'){throw 'Invalid station user data root.'}
    $dataRoot = [IO.Path]::GetFullPath($dataRoot)
    if(-not [IO.Directory]::Exists($dataRoot) -or ((Get-Item -LiteralPath $dataRoot -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Station user data root is missing or linked.'}
    return $dataRoot
}

function Get-StationApplicationLogPath {
    $dataRoot = Get-StationUserDataRoot
    if($dataRoot){return Join-Path $dataRoot 'Roaming\FileTransferStation\FileTransferStation.log'}
    return Join-Path ([Environment]::GetFolderPath('ApplicationData')) 'FileTransferStation\FileTransferStation.log'
}

function Write-StationLog {
    param([string]$Message)
    try {
        $logPath = Get-StationLogPath
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($logPath)) | Out-Null
        if ((Test-Path -LiteralPath $logPath) -and (Get-Item -LiteralPath $logPath).Length -gt 1048576) {
            Move-Item -LiteralPath $logPath -Destination ($logPath + '.previous') -Force
        }
        $line = '[{0}] {1}{2}' -f [DateTimeOffset]::Now.ToString('o'), $Message, [Environment]::NewLine
        [IO.File]::AppendAllText($logPath, $line, (New-Object Text.UTF8Encoding($false)))
    } catch {
        # A logging failure must not prevent launching from a read-only package folder.
        $Host.UI.WriteErrorLine('Launcher log unavailable: ' + $_.Exception.Message)
    }
}

function Get-StationReadyName {
    param([switch]$Watch)
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    try {
        $kind = if ($Watch) { 'LauncherReady' } else { 'Ready' }
        $suffix = ''
        $testRoot = [Environment]::GetEnvironmentVariable('FILE_TRANSFER_STATION_TEST_ROOT')
        if ($testRoot) {
            $testRoot = [IO.Path]::GetFullPath($testRoot).TrimEnd('\')
            if (-not (Test-Path -LiteralPath (Join-Path $testRoot '.fts-test-root')) -or [IO.File]::ReadAllText((Join-Path $testRoot '.fts-test-root')) -ne 'FileTransferStation isolated test v1') { throw 'Invalid isolated test root.' }
            $sha = [Security.Cryptography.SHA256]::Create()
            try { $hash = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($testRoot.ToUpperInvariant()))).Replace('-','') }
            finally { $sha.Dispose() }
            $suffix = '-Test-' + $hash.Substring(0,16)
        }
        return 'Local\FileTransferStation_' + $kind + '_' + $identity.User.Value + $suffix
    } finally {
        $identity.Dispose()
    }
}

function Test-StationReady {
    param([switch]$Watch)
    $ready = $null
    try {
        $ready = [Threading.EventWaitHandle]::OpenExisting((Get-StationReadyName -Watch:$Watch))
        return $ready.WaitOne(0)
    } catch [Threading.WaitHandleCannotBeOpenedException] {
        return $false
    } finally {
        if ($ready) { $ready.Dispose() }
    }
}

function Start-StationApplication {
    param(
        [Parameter(Mandatory = $true)][string]$Root,
        [ValidateRange(100, 180000)][int]$ReadyTimeoutMilliseconds = 180000,
        [switch]$Background,
        [switch]$Watch
    )
    $exe = Resolve-StationExecutable -Root $Root
    Write-StationLog ('Starting ' + $exe)
    # Windows PowerShell's Start-Process interprets [] in WorkingDirectory as wildcards.
    $startInfo = New-Object Diagnostics.ProcessStartInfo
    $startInfo.FileName = $exe
    if ($Background) { $startInfo.Arguments = '--background' }
    if ($Watch) { $startInfo.Arguments = '--watch-space' }
    $startInfo.WorkingDirectory = [IO.Path]::GetDirectoryName($exe)
    $startInfo.UseShellExecute = $true
    $startInfo.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
    $process = [Diagnostics.Process]::Start($startInfo)
    try {
        $launchTimer = [Diagnostics.Stopwatch]::StartNew()
        $extractionRetries = 0
        $ready = $null
        try {
            while ($launchTimer.ElapsedMilliseconds -lt $ReadyTimeoutMilliseconds) {
                # A secondary process may exit 0 after activating the existing primary.
                # The primary's UI-ready event, not a window handle or elapsed delay, is the handshake.
                if ($process.WaitForExit(100) -and $process.ExitCode -ne 0) {
                    # Retry only the host's bundle-extraction I/O failure. This
                    # can occur before managed startup and its application log.
                    if ($process.ExitCode -eq -2147450720 -and $extractionRetries -lt 2) {
                        $extractionRetries++
                        Write-StationLog ('Single-file extraction I/O failed; retry ' + $extractionRetries + '/2')
                        $process.Dispose()
                        Start-Sleep -Milliseconds (300 * $extractionRetries)
                        $process = [Diagnostics.Process]::Start($startInfo)
                        continue
                    }
                    $appLog = Get-StationApplicationLogPath
                    throw "FileTransferStation exited with code $($process.ExitCode). App log: $appLog"
                }
                if (-not $ready) {
                    try {
                        $ready = [Threading.EventWaitHandle]::OpenExisting((Get-StationReadyName -Watch:$Watch))
                    } catch [Threading.WaitHandleCannotBeOpenedException] { }
                }
                if ($ready -and $ready.WaitOne(100)) {
                    Write-StationLog ('UI ready; launch process id ' + $process.Id)
                    return
                }
                if (-not $ready -and $process.HasExited) { Start-Sleep -Milliseconds 100 }
            }
            throw "FileTransferStation UI did not become ready within $($ReadyTimeoutMilliseconds / 1000) seconds. Check the application log; use the current package rather than an old work executable."
        } finally {
            if ($ready) { $ready.Dispose() }
            $launchTimer.Stop()
        }
    } finally {
        $process.Dispose()
    }
}

function Get-StationAutostartName {
    return [string]::Concat([char]0x6587, [char]0x4EF6, [char]0x4E2D, [char]0x8F6C, [char]0x7AD9) + '.lnk'
}

function Get-StationPowerShellPath {
    # Resolve from the real Windows directory, not PATH, which may contain other programs.
    return Join-Path ([Environment]::GetFolderPath('Windows')) 'System32\WindowsPowerShell\v1.0\powershell.exe'
}

function Install-StationAutostart {
    param(
        [Parameter(Mandatory = $true)][string]$Root,
        [Parameter(Mandatory = $true)][string]$StartupFolder,
        [string[]]$PreviousRoots=@()
    )
    $scheduled=$false
    $runBackup=$false
    if(Test-StationManualMode){return New-StationManualStartup '保留用户此前暂不开启的选择。'}
    try {
        $null=Install-StationResidentTask -Root $Root
        $scheduled=$true
    }catch{
        if(-not (Test-StationCapabilityError $_)){throw}
        Add-StationNotice '计划任务受限' $_.Exception.Message
        $choice=Request-StationPermission -Feature StartupFallback -Question '系统未允许创建后台计划任务。是否允许使用“当前用户开机启动”，让登录后长按空格仍可启动文件中转站？' -AllowDescription '允许创建当前用户的开机入口，不申请管理员权限。' -DeclineDescription '暂不开启空格启动，保留手动打开界面。'
        if($choice -ne 'Allow'){Undo-StationListenerRegistration -Root $Root;return New-StationManualStartup '用户未允许使用备用开机入口。'}
    }
    try {
        $null=Install-StationRunBackup -Root $Root -PreviousRoots $PreviousRoots
        $runBackup=$true
    }catch {
        Add-StationNotice '开机备用入口受限' $_.Exception.Message
        $choice=Request-StationPermission -Feature RunBackup -Question '系统拒绝写入当前用户的开机启动入口。请先由你或电脑管理员允许该权限，再选择“是”重试。' -AllowDescription '按当前权限重试一次，不修改系统安全策略。' -DeclineDescription $(if($scheduled){'保留已就绪的计划任务，不创建备用入口。'}else{'暂不开启空格启动，使用手动打开界面。'}) -Force
        if($choice -eq 'Allow'){
            try{$null=Install-StationRunBackup -Root $Root -PreviousRoots $PreviousRoots;$runBackup=$true}catch{Add-StationNotice '开机入口重试仍受限' $_.Exception.Message}
        }
        if(-not $scheduled -and -not $runBackup){Undo-StationListenerRegistration -Root $Root;return New-StationManualStartup '当前用户开机启动权限尚未允许。'}
    }
    if(-not $scheduled){
        try{Start-StationBrokeredListener -Root $Root}catch{
            Add-StationNotice '后台监听启动受限' $_.Exception.Message
            $choice=Request-StationPermission -Feature ListenerStart -Question '系统未允许独立启动空格监听。请先确认程序已被安全软件或电脑管理策略允许，再选择“是”重试。' -AllowDescription '重试启动监听。' -DeclineDescription '暂不开启空格启动，使用手动打开界面。' -Force
            if($choice -eq 'Allow'){Start-StationBrokeredListener -Root $Root}
            else{Undo-StationListenerRegistration -Root $Root;return New-StationManualStartup '用户暂不允许启动后台监听。'}
        }
    }
    $script:StationPermissions['StartupEnabled']='Allow'
    return [pscustomobject]@{Backend=$(if($scheduled){'ScheduledTask'}else{'CurrentUserRun'});RunBackup=$runBackup;ListenerReady=(Test-StationReady -Watch)}
}

function Get-StationAutostartStatus {
    param([Parameter(Mandatory = $true)][string]$Root)
    $task=Get-StationOptionalTask -Root $Root
    $run=Get-StationRunValue
    if($task -and $task.Enabled){return 'ScheduledTask; current-user startup backup: '+([bool]$run -and (Test-StationOwnedRunValue $run @($Root)))}
    if($run -and (Test-StationOwnedRunValue $run @($Root))){return 'Current-user startup (Task Scheduler restricted)'}
    $shortcutPath = Join-Path ([Environment]::GetFolderPath('Startup')) (Get-StationAutostartName)
    if (-not (Test-Path -LiteralPath $shortcutPath -PathType Leaf)) { return 'Not installed (on-demand mode)' }
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $null
    try {
        $shortcut = $shell.CreateShortcut($shortcutPath)
        if (-not (Test-Path -LiteralPath $shortcut.TargetPath -PathType Leaf)) {
            return 'Broken target. Run Install-Autostart.cmd from the current package folder.'
        }
        $expectedLauncher = Join-Path $Root 'Start-Station.ps1'
        if ($shortcut.Arguments -like '*Start-Station.ps1*') {
            if ($shortcut.Arguments.IndexOf('"' + $expectedLauncher + '"', [StringComparison]::OrdinalIgnoreCase) -lt 0) {
                return 'Shortcut points to a different package folder. Reinstall after moving the package.'
            }
            if ($shortcut.Arguments -notmatch '-Mode\s+Autostart') { return 'Legacy foreground startup. Run Install-Autostart.cmd to use background startup.' }
            return 'Installed (space launcher, architecture resolved at login)'
        }
        return 'Legacy shortcut points directly to an executable. Reinstall to use the current launcher.'
    } finally {
        if ($shortcut) { [Runtime.InteropServices.Marshal]::FinalReleaseComObject($shortcut) | Out-Null }
        [Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell) | Out-Null
    }
}

. (Join-Path $PSScriptRoot 'StationCompatibility.ps1')
. (Join-Path $PSScriptRoot 'StationAutostart.ps1')
. (Join-Path $PSScriptRoot 'StationPermissions.ps1')

# Dot-sourcing exposes the same resolver to verification without launching or installing anything.
if ($MyInvocation.InvocationName -eq '.') { return }

try {
    $packageRoot = [IO.Path]::GetFullPath($PSScriptRoot)
    $script:StationPermissionRoot=$packageRoot
    $script:StationPermissionInteractive=($Mode -in @('Start','Install'))
    $script:StationPermissions=@{}
    $script:InstallerWindow=0
    switch ($Mode) {
        'Start' {
            if(Test-Path -LiteralPath (Join-Path $packageRoot '.fts-install.json')){
                if(-not (Test-StationManualMode)){try{Ensure-StationListener -Root $packageRoot}catch{Add-StationNotice '空格监听启动失败' $_.Exception.Message}}
            }
            Start-StationApplication -Root $packageRoot
        }
        'Autostart' {
            if(-not (Test-StationManualMode)){Ensure-StationListener -Root $packageRoot}
        }
        'Diagnose' {
            $autostartStatus=try{Get-StationAutostartStatus -Root $packageRoot}catch{'Restricted: '+$_.Exception.Message}
            $diagnosticFile=Join-Path ([IO.Path]::GetDirectoryName((Get-StationLogPath))) 'diagnostics.json'
            $result = [ordered]@{
                WindowsVersion = [Environment]::OSVersion.VersionString
                PackageRoot = $packageRoot
                NativeArchitecture = Get-StationArchitecture
                Executable = Resolve-StationExecutable -Root $packageRoot
                Autostart = $autostartStatus
                LauncherLog = Get-StationLogPath
                ApplicationLog = Get-StationApplicationLogPath
                UserInterfaceReady = Test-StationReady
                SpaceLauncherReady = Test-StationReady -Watch
                ResidentTask = if(Get-StationOptionalTask -Root $packageRoot){'Installed'}else{'Missing or restricted'}
                InstallReport = Join-Path $packageRoot 'install-status.json'
                DiagnosticReport = $diagnosticFile
                PowerShell = $PSVersionTable.PSVersion.ToString()
            }
            $output = $result | ConvertTo-Json
            Write-StationLog ('Diagnostics: ' + ($output -replace '[\r\n]', ' '))
            [IO.File]::WriteAllText($diagnosticFile,$output,(New-Object Text.UTF8Encoding($true)))
            Write-Output $output
        }
        'Install' {
            $script:StationIgnoreSavedPermissions=$true
            # Do not replace a working startup shortcut when this package cannot initialize.
            $shortcutPath = Install-StationAutostart -Root $packageRoot -StartupFolder ([Environment]::GetFolderPath('Startup'))
            Write-StationLog ('Autostart installed: ' + $shortcutPath)
            Write-Output ('Autostart installed for the current user: ' + $shortcutPath)
            $statusPath=Join-Path $packageRoot 'install-status.json'
            if([IO.File]::Exists($statusPath)){
                $status=[IO.File]::ReadAllText($statusPath)|ConvertFrom-Json
                $status.Autostart=$shortcutPath
                $status|Add-Member -MemberType NoteProperty -Name Permissions -Value $script:StationPermissions -Force
                [IO.File]::WriteAllText($statusPath,($status|ConvertTo-Json -Depth 7),(New-Object Text.UTF8Encoding($true)))
            }
        }
        'Uninstall' {
            # Use the same ownership checks and normal shutdown as the installer.
            & (Get-StationPowerShellPath) -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File (Join-Path $packageRoot 'InstallerSupport.ps1') -Mode Uninstall -Root $packageRoot
            if($LASTEXITCODE -ne 0){throw '卸载维护未完成，请查看安装日志。'}

        }
    }
    exit 0
} catch {
    $message = $_.Exception.Message
    Write-StationLog ('FAILED ' + $Mode + ': ' + $_.Exception.ToString())
    $Host.UI.WriteErrorLine($message)
    $Host.UI.WriteErrorLine('Launcher log: ' + (Get-StationLogPath))
    if ($Mode -ne 'Diagnose') {
        try {
            Add-Type -AssemblyName System.Windows.Forms
            [Windows.Forms.MessageBox]::Show($message + "`r`n`r`nLauncher log: " + (Get-StationLogPath), 'FileTransferStation', 'OK', 'Error') | Out-Null
        } catch { }
    }
    exit 1
}


