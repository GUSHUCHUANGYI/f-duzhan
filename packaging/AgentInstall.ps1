#requires -Version 5.1
[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'Medium')]
param(
    [ValidateSet('Install', 'Check')]
    [string]$Action = 'Install',
    [switch]$Quiet
)

$ErrorActionPreference = 'Stop'
$script:PackageRoot = [IO.Path]::GetFullPath($PSScriptRoot)
$script:PayloadRoot = Join-Path $script:PackageRoot 'payload'
$script:Version = '1.3.9'
$script:AppId = 'A55866EF-1B38-430F-975E-BA0D7093CE99'


function Write-DesignPluginInstallation([string]$Product, [string]$Root, [string]$Entry) {
    $full = [IO.Path]::GetFullPath($Root).TrimEnd('\')
    $entryPath = [IO.Path]::GetFullPath((Join-Path $full $Entry))
    if (-not $entryPath.StartsWith(($full+'\'), [StringComparison]::OrdinalIgnoreCase) -or -not [IO.File]::Exists($entryPath)) { throw 'Installed entry path is invalid.' }
    $record = [ordered]@{schemaVersion=1;productId=$Product;root=$full;entryRelative=$Entry;ownerSid=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value;revision='R21-20261105-HistoryRecovery';entrySha256=(Get-FileHash -LiteralPath $entryPath -Algorithm SHA256).Hash}
    # CreateSubKey preserves an existing key and its unrelated values.
    $key = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey(('Software\GushuCreative\DesignPlugins\'+$Product))
    try { $key.SetValue('CurrentInstallation', ($record | ConvertTo-Json -Compress), [Microsoft.Win32.RegistryValueKind]::String) } finally { $key.Dispose() }
}

function Stop-WithMessage([string]$Message) { throw $Message }
function Get-Sha256([string]$Path) { return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash }

function Resolve-SafeChild([string]$Root, [string]$Relative) {
    if ([String]::IsNullOrWhiteSpace($Relative) -or [IO.Path]::IsPathRooted($Relative) -or
        $Relative -match '(^|[\\/])\.\.([\\/]|$)' -or $Relative.Contains(':')) {
        Stop-WithMessage ('清单含有不安全路径：' + $Relative)
    }
    $base = [IO.Path]::GetFullPath($Root).TrimEnd('\') + '\'
    $full = [IO.Path]::GetFullPath((Join-Path $Root ($Relative.Replace('/', [IO.Path]::DirectorySeparatorChar))))
    if (-not $full.StartsWith($base, [StringComparison]::OrdinalIgnoreCase)) {
        Stop-WithMessage ('清单路径越界：' + $Relative)
    }
    return $full
}

function Read-And-Verify-Package {
    $manifestPath = Join-Path $script:PackageRoot 'agent-manifest.json'
    if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
        Stop-WithMessage '缺少 Agent 清单；请解压完整 ZIP 后再运行。'
    }
    $manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($manifest.Schema -ne 1 -or $manifest.Product -ne 'FileTransferStation' -or
        $manifest.Version -ne $script:Version -or $manifest.Variant -ne 'Agent' -or $manifest.Architecture -notin @('AMD64','Universal')) {
        Stop-WithMessage 'Agent 包版本、产品或架构信息不匹配。'
    }
    $nativeArch = [Environment]::GetEnvironmentVariable('PROCESSOR_ARCHITEW6432')
    if (-not $nativeArch) { $nativeArch = [Environment]::GetEnvironmentVariable('PROCESSOR_ARCHITECTURE') }
    if ([string]::IsNullOrWhiteSpace($nativeArch)) { Stop-WithMessage 'Windows 未报告处理器架构。' }
    switch ($nativeArch.ToUpperInvariant()) {
        'AMD64' { $script:InstallArchitecture = 'win-x64' }
        'X86' { $script:InstallArchitecture = 'win-x86' }
        'ARM64' { $script:InstallArchitecture = 'win-arm64' }
        default { Stop-WithMessage ('此安装包不支持当前 Windows 架构：' + $nativeArch) }
    }
    if ($manifest.Architecture -eq 'AMD64' -and $script:InstallArchitecture -ne 'win-x64') { Stop-WithMessage '此安装包只包含 x64 运行文件。' }

    foreach ($support in $manifest.SupportFiles) {
        $path = Resolve-SafeChild $script:PackageRoot $support.Path
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { Stop-WithMessage ('支持文件缺失：' + $support.Path) }
        $item = Get-Item -LiteralPath $path
        if ($item.Length -ne [long]$support.Bytes -or (Get-Sha256 $path) -ne $support.SHA256) {
            Stop-WithMessage ('支持文件校验失败：' + $support.Path)
        }
    }

    $appManifestPath = Join-Path $script:PayloadRoot 'install-manifest.json'
    $appManifest = Get-Content -LiteralPath $appManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($appManifest.Version -ne $script:Version) { Stop-WithMessage '程序清单版本不匹配。' }
    $expected = @($appManifest.Files | Where-Object { $_.Architecture -eq 'common' -or $_.Architecture -in @('win-x64','win-x86','win-arm64') })
    $listed = @($manifest.Files | Where-Object { $_.Architecture -ne 'metadata' })
    if ($expected.Count -ne $listed.Count) { Stop-WithMessage 'payload 文件数与程序清单不一致。' }
    $installManifestEntries = @($manifest.Files | Where-Object { $_.Architecture -eq 'metadata' -and $_.Path -eq 'install-manifest.json' })
    if ($installManifestEntries.Count -ne 1) { Stop-WithMessage 'Agent 清单必须且只能包含一个程序清单文件。' }
    foreach ($file in $expected) {
        $expectedPath = ([string]$file.Path).Replace('/', '\')
        $entry = @($listed | Where-Object { ([string]$_.Path).Replace('/', '\') -eq $expectedPath -and $_.Architecture -eq $file.Architecture })
        if ($entry.Count -ne 1 -or $entry[0].SHA256 -ne $file.SHA256 -or [long]$entry[0].Bytes -ne [long]$file.Bytes) {
            Stop-WithMessage ('Agent 清单与程序清单不一致：' + $file.Path)
        }
    }

    $seen = @{}
    foreach ($file in $manifest.Files) {
        $canonicalPath = ([string]$file.Path).Replace('/', '\')
        if ($seen.ContainsKey($canonicalPath)) { Stop-WithMessage ('Agent 清单含重复路径：' + $file.Path) }
        $seen[$canonicalPath] = $true
        $path = Resolve-SafeChild $script:PayloadRoot $file.Path
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { Stop-WithMessage ('payload 文件缺失：' + $file.Path) }
        $item = Get-Item -LiteralPath $path
        if ($item.Length -ne [long]$file.Bytes -or (Get-Sha256 $path) -ne $file.SHA256) {
            Stop-WithMessage ('payload 文件校验失败：' + $file.Path)
        }
    }
    if (@(Get-ChildItem -LiteralPath $script:PayloadRoot -Recurse -Force -File).Count -ne $manifest.Files.Count) {
        Stop-WithMessage 'payload 存在清单外文件或缺失文件。'
    }
    return $manifest
}

function Get-TargetRoot {
    $test = [Environment]::GetEnvironmentVariable('FILE_TRANSFER_STATION_TEST_ROOT')
    if ($test) {
        $test = [IO.Path]::GetFullPath($test).TrimEnd('\')
        if (-not [IO.File]::Exists((Join-Path $test '.fts-test-root')) -or [IO.File]::ReadAllText((Join-Path $test '.fts-test-root')) -ne 'FileTransferStation isolated test v1') { throw 'Invalid isolated test context.' }
        return Join-Path $test 'app'
    }
    $registration = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\GushuCreative\DesignPlugins\FileTransferStation')
    if ($registration) {
        try { $saved = [string]$registration.GetValue('CurrentInstallation', '') } finally { $registration.Dispose() }
        if (-not [String]::IsNullOrWhiteSpace($saved)) {
            try { $record = $saved | ConvertFrom-Json } catch { Stop-WithMessage '现有文件中转站安装位置记录损坏，请先修复注册信息。' }
            $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
            if ($record.schemaVersion -ne 1 -or $record.productId -ne 'FileTransferStation' -or $record.ownerSid -ne $sid -or
                [String]::IsNullOrWhiteSpace([string]$record.root) -or [string]$record.root -notmatch '^[A-Za-z]:\\') {
                Stop-WithMessage '现有文件中转站安装位置记录不可信，已停止安装以免生成第二份程序。'
            }
            $registeredRoot = [IO.Path]::GetFullPath([string]$record.root).TrimEnd('\')
            if ($registeredRoot -eq [IO.Path]::GetPathRoot($registeredRoot).TrimEnd('\') -or
                -not [IO.Directory]::Exists($registeredRoot) -or
                ((Get-Item -LiteralPath $registeredRoot -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                Stop-WithMessage '现有文件中转站安装目录不存在或是链接，已停止安装以保护用户文件。'
            }
            $markerPath = Join-Path $registeredRoot '.fts-install.json'
            if (-not [IO.File]::Exists($markerPath)) { Stop-WithMessage '现有安装目录缺少产品标记，已停止安装。' }
            $marker = Get-Content -LiteralPath $markerPath -Raw -Encoding UTF8 | ConvertFrom-Json
            if ($marker.AppId -ne $script:AppId -or $marker.Product -ne '文件中转站') {
                Stop-WithMessage '现有安装目录产品标记不匹配，已停止安装。'
            }
            return $registeredRoot
        }
    }
    $localAppData = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
    if ([String]::IsNullOrWhiteSpace($localAppData) -or $localAppData.StartsWith('\\')) {
        Stop-WithMessage '当前用户本地 AppData 不可用。'
    }
    return [IO.Path]::GetFullPath((Join-Path $localAppData 'Programs\FileTransferStation'))
}

function Verify-Installed([string]$Root, $Manifest) {
    $markerPath = Join-Path $Root '.fts-install.json'
    $manifestPath = Join-Path $Root 'install-manifest.json'
    if (-not (Test-Path -LiteralPath $markerPath -PathType Leaf) -or -not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
        Stop-WithMessage '没有找到完整的文件中转站安装。'
    }
    $marker = Get-Content -LiteralPath $markerPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($marker.AppId -ne $script:AppId -or $marker.Product -ne '文件中转站' -or $marker.Version -ne $script:Version) {
        Stop-WithMessage '已安装产品标记或版本不匹配。'
    }
    foreach ($file in $Manifest.Files) {
        if ($file.Architecture -notin @('common',$script:InstallArchitecture)) { continue }
        $path = Resolve-SafeChild $Root $file.Path
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { Stop-WithMessage ('已安装文件缺失：' + $file.Path) }
        $item = Get-Item -LiteralPath $path
        if ($item.Length -ne [long]$file.Bytes -or (Get-Sha256 $path) -ne $file.SHA256) {
            Stop-WithMessage ('已安装文件校验失败：' + $file.Path)
        }
    }
    $meta = @($Manifest.Files | Where-Object { $_.Architecture -eq 'metadata' -and $_.Path -eq 'install-manifest.json' })[0]
    $item = Get-Item -LiteralPath $manifestPath
    if ($item.Length -ne [long]$meta.Bytes -or (Get-Sha256 $manifestPath) -ne $meta.SHA256) {
        Stop-WithMessage '已安装程序清单校验失败。'
    }
}

function Invoke-Maintenance([string]$ScriptPath, [string]$Mode, [string]$Root, [string]$StateFile, [string]$ResultFile) {
    $arguments = '-NoLogo -NoProfile -ExecutionPolicy Bypass -File "' + $ScriptPath + '" -Mode ' + $Mode +
        ' -Root "' + $Root + '" -ResultFile "' + $ResultFile + '"'
    if ($StateFile) { $arguments += ' -StateFile "' + $StateFile + '"' }
    $process = Start-Process -FilePath (Join-Path $PSHOME 'powershell.exe') -ArgumentList $arguments -WorkingDirectory (Split-Path -Parent $ScriptPath) -PassThru -Wait -WindowStyle Hidden
    $detail = ''
    if (Test-Path -LiteralPath $ResultFile -PathType Leaf) { $detail = [IO.File]::ReadAllText($ResultFile).Trim() }
    if ($process.ExitCode -ne 0) {
        if ([String]::IsNullOrWhiteSpace($detail)) { $detail = '退出代码 ' + $process.ExitCode }
        Stop-WithMessage ('安装维护步骤 ' + $Mode + ' 失败：' + $detail)
    }
}

function Write-AgentTransaction([string]$Path, $State) {
    $temporary = $Path + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    try {
        $bytes = (New-Object Text.UTF8Encoding($true)).GetBytes(($State | ConvertTo-Json -Depth 8))
        $stream = [IO.File]::Open($temporary, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
        try { $stream.Write($bytes,0,$bytes.Length); $stream.Flush($true) } finally { $stream.Dispose() }
        if ([IO.File]::Exists($Path)) { [IO.File]::Replace($temporary,$Path,[NullString]::Value) } else { [IO.File]::Move($temporary,$Path) }
    } finally { if ([IO.File]::Exists($temporary)) { [IO.File]::Delete($temporary) } }
}

function Recover-AgentTransaction([string]$Root) {
    $journal = $Root + '.fts-agent-transaction.json'
    if (-not [IO.File]::Exists($journal)) { return }
    if ((Get-Item -LiteralPath $journal -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Transaction journal is a link.' }
    if ((Get-Item -LiteralPath $journal).Length -gt 65536) { throw 'Transaction journal is too large.' }
    $state = [IO.File]::ReadAllText($journal) | ConvertFrom-Json
    if ($state.Root -ne $Root) { throw 'Transaction root differs.' }
    $parent = [IO.Path]::GetDirectoryName($Root)
    foreach ($entry in @(@{Path=$state.Stage;Prefix='.fts-agent-stage-'},@{Path=$state.Backup;Prefix='.fts-agent-backup-'})) {
        if ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($entry.Path)) -ne $parent -or -not [IO.Path]::GetFileName($entry.Path).StartsWith($entry.Prefix)) { throw 'Transaction path is outside its owned directory.' }
        if ((Test-Path -LiteralPath $entry.Path) -and ((Get-Item -LiteralPath $entry.Path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Transaction directory is a link.' }
    }
    $committed = $false
    $diagnostics = [IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($state.StateFile))
    if ([IO.Path]::GetFullPath($state.StateFile) -ne (Join-Path $diagnostics 'state.json') -or [IO.Path]::GetDirectoryName($diagnostics) -ne $parent -or -not [IO.Path]::GetFileName($diagnostics).StartsWith('.fts-agent-diagnostics-') -or [IO.Path]::GetFullPath($state.ResultFile) -ne (Join-Path $diagnostics 'result.txt')) { throw 'Diagnostic transaction paths differ.' }
    if ([IO.File]::Exists($state.StateFile)) { $detail = [IO.File]::ReadAllText($state.StateFile) | ConvertFrom-Json; $committed = [bool]$detail.Completed }
    if (-not $committed) {
        if ($state.Phase -eq 'Preparing' -and -not [IO.File]::Exists($state.StateFile)) { [IO.File]::Delete($journal); return }
        Invoke-Maintenance (Join-Path $script:PayloadRoot 'InstallerSupport.ps1') 'Quiesce' $Root $state.StateFile $state.ResultFile
        if ([IO.Directory]::Exists($state.Backup)) {
            if ([IO.Directory]::Exists($Root)) { [IO.Directory]::Move($Root, ($Root+'.fts-failed-'+[Guid]::NewGuid().ToString('N'))) }
            [IO.Directory]::Move($state.Backup,$Root)
        } elseif (-not $state.HadRoot -and $state.Phase -eq 'Activated' -and [IO.Directory]::Exists($Root)) {
            [IO.Directory]::Move($Root, ($Root+'.fts-failed-'+[Guid]::NewGuid().ToString('N')))
        }
        if ([IO.File]::Exists($state.StateFile)) { Invoke-Maintenance (Join-Path $script:PayloadRoot 'InstallerSupport.ps1') 'Rollback' $Root $state.StateFile $state.ResultFile }
    }
    # Keep staging/backup/diagnostics available for review; never recursively
    # delete an unexpected path during crash recovery.
    [IO.File]::Delete($journal)
}

function Copy-AgentTree([string]$Source, [string]$Target) {
    [IO.Directory]::CreateDirectory($Target) | Out-Null
    foreach ($entry in (Get-ChildItem -LiteralPath $Source -Force)) {
        if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked installation content is not supported.' }
        $destination = Join-Path $Target $entry.Name
        if ($entry.PSIsContainer) { Copy-AgentTree $entry.FullName $destination }
        else { [IO.File]::Copy($entry.FullName,$destination,$false) }
    }
}

function Register-SetupUninstall([string]$Root) {
    $key=[Microsoft.Win32.Registry]::CurrentUser.CreateSubKey('Software\Microsoft\Windows\CurrentVersion\Uninstall\'+$script:AppId)
    try {
        $powershell=Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
        $arguments='-NoLogo -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File "'+(Join-Path $Root 'Uninstall-Station.ps1')+'"'
        foreach($entry in @{
            ProductId=$script:AppId;DisplayName='文件中转站';DisplayVersion=$script:Version;Publisher='古树创意';
            InstallLocation=$Root;DisplayIcon=((Join-Path $Root ('FileTransferStation\'+$script:InstallArchitecture+'\FileTransferStation.exe'))+',0');
            UninstallString=('"'+$powershell+'" '+$arguments);QuietUninstallString=('"'+$powershell+'" '+$arguments+' -Quiet')
        }.GetEnumerator()) {$key.SetValue($entry.Key,[string]$entry.Value,[Microsoft.Win32.RegistryValueKind]::String)}
        $key.SetValue('NoModify',1,[Microsoft.Win32.RegistryValueKind]::DWord)
        $key.SetValue('NoRepair',1,[Microsoft.Win32.RegistryValueKind]::DWord)
    } finally {$key.Dispose()}
}

function Install-Package([string]$Root, $Manifest) {
    Recover-AgentTransaction $Root
    $parent = [IO.Path]::GetDirectoryName($Root)
    [IO.Directory]::CreateDirectory($parent) | Out-Null
    $token = [Guid]::NewGuid().ToString('N')
    $stage = Join-Path $parent ('.fts-agent-stage-'+$token)
    $backup = Join-Path $parent ('.fts-agent-backup-'+$token)
    $transaction = Join-Path $parent ('.fts-agent-diagnostics-'+$token)
    [IO.Directory]::CreateDirectory($transaction) | Out-Null
    $stateFile = Join-Path $transaction 'state.json'
    $resultFile = Join-Path $transaction 'result.txt'
    $journal = $Root+'.fts-agent-transaction.json'
    $state = [ordered]@{Root=$Root;Stage=$stage;Backup=$backup;HadRoot=[IO.Directory]::Exists($Root);StateFile=$stateFile;ResultFile=$resultFile;Phase='Preparing'}
    Write-AgentTransaction $journal $state
    try {
        if ($state.HadRoot) { Copy-AgentTree $Root $stage } else { [IO.Directory]::CreateDirectory($stage) | Out-Null }
        # Existing D: installations keep one direct data root. The optional
        # config travels with the runtime and survives later package updates.
        $dataRoot = Join-Path $parent '文件中转站-用户数据'
        if ([IO.Path]::GetFileName($Root) -eq '文件中转站-运行版' -and
            [IO.Directory]::Exists($dataRoot) -and
            -not ((Get-Item -LiteralPath $dataRoot -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -and
            [IO.File]::Exists((Join-Path $dataRoot 'Roaming\FileTransferStation\recent-folders.json'))) {
            [IO.File]::WriteAllText((Join-Path $stage 'station-user-data-root.txt'), [IO.Path]::GetFullPath($dataRoot), (New-Object Text.UTF8Encoding($false)))
        }
        foreach ($file in $Manifest.Files) {
            if ($file.Architecture -notin @('common','metadata',$script:InstallArchitecture)) { continue }
            $source = Resolve-SafeChild $script:PayloadRoot $file.Path
            $destination = Resolve-SafeChild $stage $file.Path
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination)) | Out-Null
            [IO.File]::Copy($source,$destination,$true)
        }
        Verify-Installed $stage $Manifest
        Invoke-Maintenance (Join-Path $script:PayloadRoot 'InstallerSupport.ps1') 'Prepare' $Root $stateFile $resultFile
        $state.Phase='Switching'; Write-AgentTransaction $journal $state
        if ($state.HadRoot) { [IO.Directory]::Move($Root,$backup) }
        [IO.Directory]::Move($stage,$Root)
        $state.Phase='Activated'; Write-AgentTransaction $journal $state
        Invoke-Maintenance (Join-Path $Root 'InstallerSupport.ps1') 'Complete' $Root $stateFile $resultFile
        Invoke-Maintenance (Join-Path $Root 'InstallerSupport.ps1') 'Commit' $Root $stateFile $resultFile
        [IO.File]::Delete($journal)
    } catch {
        $problem=$_.Exception.Message
        try { Recover-AgentTransaction $Root } catch { $problem += '；恢复未完成，请保留目录旁诊断和备份：'+$_.Exception.Message }
        throw $problem
    }
}


$originalWhatIfPreference = $WhatIfPreference
$installMutex = $null
$ownsInstallMutex = $false
try {
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $installMutex = New-Object Threading.Mutex($false, ('Local\FileTransferStation.Install-' + $sid))
    try { $ownsInstallMutex = $installMutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $ownsInstallMutex = $true }
    if (-not $ownsInstallMutex) { Stop-WithMessage '另一个文件中转站安装或检查正在运行，请等待完成。' }
    # Keep -WhatIf from suppressing read-only Get-Item operations during package validation.
    $WhatIfPreference = $false
    $manifest = Read-And-Verify-Package
    $target = Get-TargetRoot
    $WhatIfPreference = $originalWhatIfPreference
    if ($Action -eq 'Check') {
        if ([IO.File]::Exists($target+'.fts-agent-transaction.json')) { Stop-WithMessage '上次安装尚未完成，请重新运行新版安装动作恢复。' }
        Verify-Installed $target $manifest
        if (-not $Quiet) { Write-Output ('检查通过：' + $target) }
        exit 0
    }
    if ($PSCmdlet.ShouldProcess($target, '安装或更新文件中转站')) {
        Install-Package $target $manifest
        if (-not [Environment]::GetEnvironmentVariable('FILE_TRANSFER_STATION_TEST_ROOT')) { Write-DesignPluginInstallation 'FileTransferStation' $target ('FileTransferStation\'+$script:InstallArchitecture+'\FileTransferStation.exe'); Register-SetupUninstall $target }
        if (-not $Quiet) {
            Write-Output ('安装完成并验证通过：' + $target)
            Write-Output '桌面中转文件、最近文件夹记录和缩放设置已保留。'
        }
    }
    exit 0
}
catch {
    $WhatIfPreference = $originalWhatIfPreference
    if (-not $Quiet) { [Console]::Error.WriteLine($_.Exception.Message) }
    exit 1
}
finally {
    $WhatIfPreference = $originalWhatIfPreference
    if ($ownsInstallMutex) { $installMutex.ReleaseMutex() }
    if ($installMutex) { $installMutex.Dispose() }
}


