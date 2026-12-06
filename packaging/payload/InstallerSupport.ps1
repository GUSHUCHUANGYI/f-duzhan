[CmdletBinding()]
param(
    [ValidateSet('Prepare','Complete','Quiesce','Commit','Rollback','Uninstall','Check','Summary')][string]$Mode,
    [Parameter(Mandatory=$true)][string]$Root,
    [string]$StateFile,
    [string]$ResultFile,
    [long]$OwnerHandle=0,
    [switch]$Unattended
)
$ErrorActionPreference='Stop'
$productId='A55866EF-1B38-430F-975E-BA0D7093CE99'
$version='1.3.9'
$maintenanceMode=$Mode
. (Join-Path $PSScriptRoot 'Start-Station.ps1')
$Mode=$maintenanceMode
$script:MaintenanceOperation=$maintenanceMode
$script:StationPermissionRoot=$Root
$script:StationPermissionInteractive=(-not $Unattended)
$script:InstallerWindow=$OwnerHandle
$script:StationPermissions=@{}
. (Join-Path $PSScriptRoot 'StationFont.ps1')
$script:MaintenanceStep='初始化'
$script:StationNotices=@()
function Set-MaintenanceStep([string]$Step) {
    $script:MaintenanceStep=$Step
    Write-StationLog ('Installer '+$script:MaintenanceOperation+' / '+$Step)
}
function File-SHA256([string]$Path) {
    $stream=[IO.File]::OpenRead($Path);$sha=[Security.Cryptography.SHA256]::Create()
    try{return [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','')}
    finally{$stream.Dispose();$sha.Dispose()}
}

function Get-Context {
    $test=[Environment]::GetEnvironmentVariable('FILE_TRANSFER_STATION_TEST_ROOT')
    if($test) {
        if(-not [IO.Path]::IsPathRooted($test) -or -not (Test-Path -LiteralPath (Join-Path $test '.fts-test-root')) -or [IO.File]::ReadAllText((Join-Path $test '.fts-test-root')) -ne 'FileTransferStation isolated test v1'){throw 'Invalid isolated installation test context.'}
        $startup=Join-Path $test 'Startup'
    }else {$startup=[Environment]::GetFolderPath('Startup')}
    $identity=[Security.Principal.WindowsIdentity]::GetCurrent()
    try {$sid=$identity.User.Value}finally{$identity.Dispose()}
    $eventSID=$sid
    if($test){
        $test=[IO.Path]::GetFullPath($test).TrimEnd('\')
        $sha=[Security.Cryptography.SHA256]::Create()
        try{$eventSID+='-Test-'+[BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($test.ToUpperInvariant()))).Replace('-','').Substring(0,16)}finally{$sha.Dispose()}
    }
    return [pscustomobject]@{Startup=$startup;Shortcut=(Join-Path $startup '文件中转站.lnk');SID=$sid;EventSID=$eventSID;Session=[Diagnostics.Process]::GetCurrentProcess().SessionId;Test=$test}
}
function Full-Path([string]$Path) {
    if(-not [IO.Path]::IsPathRooted($Path)){throw 'An absolute installation path is required.'}
    return [IO.Path]::GetFullPath($Path).TrimEnd('\')
}
function Assert-SafeRoot([string]$Path) {
    $full=Full-Path $Path
    if($full -eq [IO.Path]::GetPathRoot($full).TrimEnd('\')){throw 'Installing at a drive root is not allowed.'}
    $probe=$full
    while($probe -and -not (Test-Path -LiteralPath $probe)){$probe=[IO.Path]::GetDirectoryName($probe)}
    if($probe){
        $item=Get-Item -LiteralPath $probe -Force
        if(-not $item.PSIsContainer){throw 'Installation path is not a directory.'}
        while($item){
            if($item.Attributes -band [IO.FileAttributes]::ReparsePoint){throw '请选择实际文件夹路径，安装位置不能经过符号链接或联接。'}
            $item=$item.Parent
        }
    }
    if(Test-Path -LiteralPath $full){
        if(@(Get-ChildItem -LiteralPath $full -Recurse -Force|Where-Object {$_.Attributes -band [IO.FileAttributes]::ReparsePoint}).Count){throw 'Installation folder contains links.'}
    }
}
function Read-Marker([string]$Path) {
    $file=Join-Path $Path '.fts-install.json'
    if(-not (Test-Path -LiteralPath $file -PathType Leaf)){return $null}
    $marker=Get-Content -LiteralPath $file -Raw -Encoding UTF8|ConvertFrom-Json
    if($marker.AppId -ne $productId){throw 'Installation folder belongs to a different application.'}
    return $marker
}
function Read-ShortcutRoot([string]$Shortcut) {
    if(-not (Test-Path -LiteralPath $Shortcut -PathType Leaf)){return $null}
    $shell=New-Object -ComObject WScript.Shell;$link=$null
    try {
        $link=$shell.CreateShortcut($Shortcut)
        $match=[regex]::Match($link.Arguments,'(?i)-File\s+"([^"]+\\Start-Station\.ps1)"')
        if(-not $match.Success){throw '已有同名启动入口无法识别，请先修复该入口。'}
        return Full-Path ([IO.Path]::GetDirectoryName($match.Groups[1].Value))
    }finally{if($link){[Runtime.InteropServices.Marshal]::FinalReleaseComObject($link)|Out-Null};[Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell)|Out-Null}
}
function Read-OptionalShortcutRoot([string]$Shortcut) {
    try{return Read-ShortcutRoot $Shortcut}catch{
        if(-not (Test-StationCapabilityError $_)){throw}
        Add-StationNotice '旧快捷方式访问受限' $_.Exception.Message
        return $null
    }
}
function Station-Processes($Context,[string[]]$AllowedRoots) {
    $matches=@()
    foreach($entry in @(Get-CimInstance Win32_Process -Filter "Name='FileTransferStation.exe'")) {
        if($entry.SessionId -ne $Context.Session){continue}
        if($Context.Test -and $entry.ExecutablePath -and -not $entry.ExecutablePath.StartsWith((Full-Path $Context.Test)+'\',[StringComparison]::OrdinalIgnoreCase)){continue}
        $owner=Invoke-CimMethod -InputObject $entry -MethodName GetOwnerSid
        if($owner.ReturnValue -ne 0 -or $owner.Sid -ne $Context.SID){continue}
        $exe=Full-Path $entry.ExecutablePath
        $allowed=$false
        foreach($path in $AllowedRoots){if($path -and $exe.StartsWith((Full-Path $path)+'\',[StringComparison]::OrdinalIgnoreCase)){$allowed=$true;break}}
        if(-not $allowed){throw ('其他位置的文件中转站仍在运行，请关闭后再安装：'+$exe)}
        if((Get-Item -LiteralPath $exe).VersionInfo.ProductName -ne '文件中转站'){throw 'Unexpected process at the application path.'}
        $matches+=$entry
    }
    return $matches
}
function Signal-Event([string]$Name,[string]$SID) {
    $event=$null
    try {$event=[Threading.EventWaitHandle]::OpenExisting('Local\FileTransferStation_'+$Name+'_'+$SID);$event.Set()|Out-Null;return $true}
    catch [Threading.WaitHandleCannotBeOpenedException]{return $false}
    finally{if($event){$event.Dispose()}}
}
function Stop-Station($Context,[string[]]$AllowedRoots) {
    $processes=@(Station-Processes $Context $AllowedRoots)
    $watchers=@($processes|Where-Object {$_.CommandLine -like '*--watch-space*'})
    $main=@($processes|Where-Object {$_.CommandLine -notlike '*--watch-space*'})
    if($main.Count -and -not (Signal-Event 'Exit' $Context.EventSID)) {
        if(-not ('StationInstallerClose' -as [type])) {
            Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class StationInstallerClose {
 private delegate bool EnumProc(IntPtr h,IntPtr arg);
 [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb,IntPtr arg);
 [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h,out uint pid);
 [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h,int index);
 [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h,uint msg,IntPtr wp,IntPtr lp);
 public static void Close(int pid) {EnumWindows((h,arg)=>{uint owner;GetWindowThreadProcessId(h,out owner);if(owner==pid && (GetWindowLong(h,-20)&0x20)==0)PostMessage(h,0x10,IntPtr.Zero,IntPtr.Zero);return true;},IntPtr.Zero);}
}
'@
        }
        foreach($entry in $main){[StationInstallerClose]::Close($entry.ProcessId)}
    }
    foreach($entry in $main) {
        $proc=Get-Process -Id $entry.ProcessId -ErrorAction SilentlyContinue
        if($proc){try{$null=$proc.Handle;if(-not $proc.WaitForExit(12000)){throw '文件操作尚未完成，安装已停止。请完成操作后重试。'}}finally{$proc.Dispose()}}
    }
    # A scheduled listener can own a cold-started UI. Finish UI file operations
    # before ending its task action; do not let task cleanup interrupt the UI.
    if($watchers.Count) {
        if(-not (Signal-Event 'LauncherStop' $Context.EventSID)){throw '后台监听器没有停止接口；未强制结束它。'}
        foreach($entry in $watchers){$proc=Get-Process -Id $entry.ProcessId -ErrorAction SilentlyContinue;if($proc){try{$null=$proc.Handle;if(-not $proc.WaitForExit(8000)){throw '后台监听器未能正常退出。'}}finally{$proc.Dispose()}}}
    }
    if(@(Station-Processes $Context $AllowedRoots).Count){throw '应用仍在使用安装文件。'}
}
function Validate-Installed([string]$Path) {
    Assert-SafeRoot $Path
    $marker=Read-Marker $Path
    if(-not $marker -or $marker.Version -ne $version){throw 'Application installation marker differs.'}
    . (Join-Path $Path 'Start-Station.ps1')
    $exe=Resolve-StationExecutable -Root $Path
    $arch=Split-Path -Leaf (Split-Path -LiteralPath $exe)
    $manifest=Get-Content -LiteralPath (Join-Path $Path 'install-manifest.json') -Raw -Encoding UTF8|ConvertFrom-Json
    $expected=@($manifest.Files|Where-Object {$_.Architecture -eq 'common' -or $_.Architecture -eq $arch})
    if(-not $expected.Count){throw 'Installed manifest has no files.'}
    foreach($file in $expected) {
        $actual=Full-Path (Join-Path $Path $file.Path)
        if(-not $actual.StartsWith((Full-Path $Path)+'\',[StringComparison]::OrdinalIgnoreCase) -or -not (Test-Path -LiteralPath $actual -PathType Leaf) -or (File-SHA256 $actual) -ne $file.SHA256){throw ('安装文件缺失或校验失败：'+$file.Path)}
    }
    return $exe
}
function Save-State($State) {
    if(-not $StateFile){throw 'Installer transaction state path is required.'}
    $temporary=$StateFile+'.'+[Guid]::NewGuid().ToString('N')+'.tmp'
    try {
        $bytes=(New-Object Text.UTF8Encoding($true)).GetBytes(($State|ConvertTo-Json -Depth 5))
        $stream=[IO.File]::Open($temporary,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
        try{$stream.Write($bytes,0,$bytes.Length);$stream.Flush($true)}finally{$stream.Dispose()}
        if([IO.File]::Exists($StateFile)){[IO.File]::Replace($temporary,$StateFile,[NullString]::Value)}else{[IO.File]::Move($temporary,$StateFile)}
    }finally{if([IO.File]::Exists($temporary)){[IO.File]::Delete($temporary)}}
}
function Backup-PreviousFiles($State) {
    $manifestPath=Join-Path $Root 'install-manifest.json'
    if(-not (Read-Marker $Root) -or -not [IO.File]::Exists($manifestPath)){return}
    if((Get-Item -LiteralPath $manifestPath).Length -gt 4194304){throw '已有安装清单过大，未覆盖。'}
    $manifest=[IO.File]::ReadAllText($manifestPath)|ConvertFrom-Json
    $files=@($manifest.Files|ForEach-Object {$_.Path})+@('install-manifest.json','install-status.json','unins000.exe','unins000.dat')
    $backup=Join-Path ([IO.Path]::GetDirectoryName($StateFile)) 'station-previous-files'
    $saved=@()
    foreach($relative in @($files|Select-Object -Unique)){
        $path=Full-Path (Join-Path $Root $relative)
        if(-not $path.StartsWith((Full-Path $Root)+'\',[StringComparison]::OrdinalIgnoreCase)){throw '已有安装清单越界，未覆盖。'}
        if(-not [IO.File]::Exists($path)){continue}
        $destination=Full-Path (Join-Path $backup $relative)
        if(-not $destination.StartsWith((Full-Path $backup)+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Invalid rollback file path.'}
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination))|Out-Null
        [IO.File]::Copy($path,$destination,$false)
        $saved+=$relative
    }
    $State|Add-Member -MemberType NoteProperty -Name PreviousFiles -Value $saved -Force
    $State|Add-Member -MemberType NoteProperty -Name BackupFolder -Value $backup -Force
    Save-State $State
}
function Restore-PreviousFiles($State) {
    if(-not $State.PreviousFiles){return}
    $expected=Join-Path ([IO.Path]::GetDirectoryName($StateFile)) 'station-previous-files'
    if((Full-Path $State.BackupFolder) -ne (Full-Path $expected)){throw 'Rollback backup path differs.'}
    foreach($relative in $State.PreviousFiles){
        $source=Full-Path (Join-Path $expected $relative)
        $target=Full-Path (Join-Path $Root $relative)
        if(-not $source.StartsWith((Full-Path $expected)+'\',[StringComparison]::OrdinalIgnoreCase) -or -not $target.StartsWith((Full-Path $Root)+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Rollback file path is outside its owned root.'}
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))|Out-Null
        [IO.File]::Copy($source,$target,$true)
    }
}
function Prepare-Installation {
    $context=Get-Context
    Set-MaintenanceStep '检查安装位置及已有版本'
    Assert-SafeRoot $Root
    if($context.Test -and -not (Full-Path $Root).StartsWith((Full-Path $context.Test)+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Test installation must stay inside its isolated root.'}
    if(Test-Path -LiteralPath $Root) {
        $contents=@(Get-ChildItem -LiteralPath $Root -Force)
        $marker=Read-Marker $Root
        if($contents.Count -and -not $marker){throw '该文件夹已有其他内容，请选择空文件夹。'}
        if($marker -and [version]$marker.Version -gt [version]$version){throw '已安装更高版本，不能用旧包覆盖。'}
    }
    Set-MaintenanceStep '读取现有开机监听'
    $previous=Read-OptionalShortcutRoot $context.Shortcut
    $resident=Get-StationOptionalTask
    if($script:StationSchedulerUnavailable -and (Read-Marker $Root)){
        $oldStatusPath=Join-Path $Root 'install-status.json'
        $oldStatus=$null
        if([IO.File]::Exists($oldStatusPath)){$oldStatus=[IO.File]::ReadAllText($oldStatusPath)|ConvertFrom-Json}
        # Without control of an existing scheduled listener, it could restart
        # while its files are being replaced. Never update through that race.
        if(-not $oldStatus -or $oldStatus.Autostart.Backend -eq 'ScheduledTask'){
            $choice=Request-StationPermission -Feature ExistingTask -Question '系统未允许管理此前安装的后台任务。为避免更新时它重新启动，请先由你或电脑管理员允许管理本插件的计划任务，再选择“是”重试。' -AllowDescription '重新检查权限，确认能暂停旧任务后继续更新。' -DeclineDescription '停止本次更新，保留现有程序和设置。' -Force
            if($choice -eq 'Allow'){$resident=Get-StationResidentTask}
            else{throw [OperationCanceledException]::new('旧后台任务权限尚未允许，更新已停止，原文件未修改。')}
        }
    }
    $previousRun=$null
    $canReadRun=$true
    try{$previousRun=Get-StationRunValue}catch{if(-not (Test-StationCapabilityError $_)){throw};$canReadRun=$false;Add-StationNotice '备用开机项访问受限' $_.Exception.Message}
    $previousTask=$null
    if($resident){
        $previousTask=$resident.Xml
        $taskMetadata=$resident.Definition.RegistrationInfo.Documentation|ConvertFrom-Json
        if($previous -and (Full-Path $taskMetadata.Root) -ne $previous){throw 'Login shortcut and resident task use different installations.'}
        if(-not $previous){$previous=Full-Path $taskMetadata.Root}
    }
    $roots=@($Root);if($previous){$roots+=$previous}
    $running=@(Station-Processes $context $roots)
    if($previousRun -and -not (Test-StationOwnedRunValue $previousRun (@($Root)+@($previous)))){throw '同名的开机启动项属于其他内容，已保留，安装未继续。'}
    $state=[pscustomobject]@{Root=(Full-Path $Root);Shortcut=$context.Shortcut;PreviousRoot=$previous;PreviousShortcut=$null;PreviousTaskXML=$previousTask;PreviousRun=$previousRun;CanReadRun=$canReadRun;HadListener=@($running|Where-Object {$_.CommandLine -like '*--watch-space*'}).Count -gt 0;HadUI=@($running|Where-Object {$_.CommandLine -notlike '*--watch-space*'}).Count -gt 0;Completed=$false}
    $state|Add-Member -MemberType NoteProperty -Name PreviousMenus -Value @(Get-StationMenuSnapshot)
    if(Test-Path -LiteralPath $context.Shortcut){$state.PreviousShortcut=[Convert]::ToBase64String([IO.File]::ReadAllBytes($context.Shortcut))}
    Save-State $state
    $wasEnabled=$false
    if($resident){$wasEnabled=$resident.Enabled;$resident.Enabled=$false}
    Set-MaintenanceStep '正常关闭文件中转站'
    try{Stop-Station $context $roots;Backup-PreviousFiles $state}
    catch{
        if($resident){$resident.Enabled=$wasEnabled}
        # Prepare failed before application files were changed. Leave the old
        # live application and task in place instead of closing them again.
        $state.Completed=$true;Save-State $state
        throw
    }
}
function Complete-Installation {
    $context=Get-Context
    Set-MaintenanceStep '校验安装文件'
    $null=Validate-Installed $Root
    . (Join-Path $Root 'Start-Station.ps1')
    $state=Get-Content -LiteralPath $StateFile -Raw -Encoding UTF8|ConvertFrom-Json
    Set-MaintenanceStep '注册并启动空格监听'
    $autostart=Install-StationAutostart -Root $Root -StartupFolder $context.Startup -PreviousRoots @($state.PreviousRoot)
    $running=@(Station-Processes $context @($Root))
    if($autostart.Backend -ne 'Manual' -and (@($running|Where-Object {$_.CommandLine -like '*--watch-space*'}).Count -ne 1 -or -not (Test-StationReady -Watch))){throw '安装后的空格监听未就绪。'}
    Set-MaintenanceStep '安装当前用户字体'
    $font=Install-StationUserFont -Root $Root
    Set-MaintenanceStep '创建开始菜单入口'
    Install-StationMenu -Root $Root
    # Retire only an identified legacy link after the replacement is ready.
    try{if((Read-OptionalShortcutRoot $context.Shortcut) -in @((Full-Path $Root),$state.PreviousRoot)){if(Test-Path -LiteralPath $context.Shortcut){Remove-Item -LiteralPath $context.Shortcut}}}catch{Add-StationNotice '旧启动入口保留' $_.Exception.Message}
    $status=[pscustomobject]@{Version=$version;InstalledAt=[DateTimeOffset]::Now.ToString('o');Root=$Root;Autostart=$autostart;Font=$font;Permissions=$script:StationPermissions;Notices=@($script:StationNotices)}
    [IO.File]::WriteAllText((Join-Path $Root 'install-status.json'),($status|ConvertTo-Json -Depth 6),(New-Object Text.UTF8Encoding($true)))
    Set-MaintenanceStep '安装验证完成，等待提交'
}
function Rollback-Installation {
    if(-not $StateFile -or -not (Test-Path -LiteralPath $StateFile)){return}
    $state=Get-Content -LiteralPath $StateFile -Raw -Encoding UTF8|ConvertFrom-Json
    if($state.Completed){return}
    $context=Get-Context
    if($state.Shortcut -ne $context.Shortcut -or $state.Root -ne (Full-Path $Root)){throw 'Installation rollback context differs.'}
    $roots=@($Root);if($state.PreviousRoot){$roots+=$state.PreviousRoot}
    $resident=Get-StationOptionalTask
    if($resident){$resident.Enabled=$false}
    Stop-Station $context $roots
    Remove-StationMenu -Root $Root
    Restore-StationMenuSnapshot $state.PreviousMenus
    $report=Join-Path $Root 'install-status.json'
    if([IO.File]::Exists($report)){
        try{$info=[IO.File]::ReadAllText($report)|ConvertFrom-Json;if($info.Root -eq (Full-Path $Root) -and $info.Version -eq $version){[IO.File]::Delete($report)}}catch{Write-StationLog ('Rollback kept unrecognized report: '+$_.Exception.Message)}
    }
    Restore-PreviousFiles $state
    if($state.PreviousTaskXML){Restore-StationResidentTask -Xml $state.PreviousTaskXML}
    elseif($resident){Remove-StationResidentTask}
    if($state.CanReadRun){try{if(Test-StationOwnedRunValue (Get-StationRunValue) $roots){Set-StationRunValue $state.PreviousRun}}catch{if(-not(Test-StationCapabilityError $_)){throw};Add-StationNotice '备用启动项恢复失败' $_.Exception.Message}}
    if($state.PreviousShortcut){[IO.Directory]::CreateDirectory($context.Startup)|Out-Null;[IO.File]::WriteAllBytes($context.Shortcut,[Convert]::FromBase64String($state.PreviousShortcut))}
    elseif(Test-Path -LiteralPath $context.Shortcut){if((Read-ShortcutRoot $context.Shortcut) -eq (Full-Path $Root)){Remove-Item -LiteralPath $context.Shortcut}}
    if($state.PreviousRoot -and (Test-Path -LiteralPath (Join-Path $state.PreviousRoot 'Start-Station.ps1'))) {
        . (Join-Path $state.PreviousRoot 'Start-Station.ps1')
        if($state.HadListener -and -not (Test-StationReady -Watch)){Start-StationApplication -Root $state.PreviousRoot -Watch}
        if($state.HadUI){Start-StationApplication -Root $state.PreviousRoot}
        if($state.PreviousFiles -and [IO.File]::Exists((Join-Path $state.PreviousRoot 'StationCompatibility.ps1'))){Install-StationMenu -Root $state.PreviousRoot}
    }
}
function Uninstall-Application {
    $context=Get-Context
    Assert-SafeRoot $Root
    if(-not (Read-Marker $Root)){throw 'Application ownership marker missing; uninstall stopped.'}
    Set-MaintenanceStep '关闭界面与监听并移除当前用户入口'
    $resident=Get-StationOptionalTask -Root $Root
    $wasEnabled=$false
    if($resident){$wasEnabled=$resident.Enabled;$resident.Enabled=$false}
    try{Stop-Station $context @($Root)}catch{if($resident){$resident.Enabled=$wasEnabled};throw}
    if($resident){Remove-StationResidentTask}
    $run=Get-StationRunValue
    if($run -and (Test-StationOwnedRunValue $run @($Root))){Set-StationRunValue $null}
    if((Read-OptionalShortcutRoot $context.Shortcut) -eq (Full-Path $Root)){Remove-Item -LiteralPath $context.Shortcut}
    Remove-StationMenu -Root $Root
    # Inno removes only its own recorded application files and shortcuts.
    # Never delete Desktop\文件中转站, .fts-recovery, or AppData user records.
}
if($MyInvocation.InvocationName -eq '.'){return}
try {
    $Root=Full-Path $Root
    switch($Mode) {
        'Prepare' {Prepare-Installation}
        'Complete' {Complete-Installation}
        'Quiesce' {
            $context=Get-Context
            $task=Get-StationOptionalTask
            if($task){$task.Enabled=$false}
            Stop-Station $context @($Root)
        }
        'Commit' {
            $state=Get-Content -LiteralPath $StateFile -Raw -Encoding UTF8|ConvertFrom-Json
            $state.Completed=$true;Save-State $state
        }
        'Rollback' {Rollback-Installation}
        'Uninstall' {Uninstall-Application}
        'Check' {$null=Validate-Installed $Root}
        'Summary' {
            $status=Get-Content -LiteralPath (Join-Path $Root 'install-status.json') -Raw -Encoding UTF8|ConvertFrom-Json
            $summary=(@($status.Notices|ForEach-Object {$_.Step+'：'+$_.Message}) -join "`r`n")
            if($ResultFile){[IO.File]::WriteAllText($ResultFile,$summary,(New-Object Text.UTF8Encoding($false)))}
            exit 0
        }
    }
    if($ResultFile){[IO.File]::WriteAllText($ResultFile,'',(New-Object Text.UTF8Encoding($false)))}
    exit 0
}catch {
    $message='安装维护步骤【'+$script:MaintenanceStep+'】未完成：'+$_.Exception.Message
    Write-StationLog ($message+"`r`n"+$_.Exception.ToString()+"`r`n"+$_.ScriptStackTrace)
    if($ResultFile){[IO.File]::WriteAllText($ResultFile,$message,(New-Object Text.UTF8Encoding($false)))}
    [Console]::Error.WriteLine($message)
    exit 1
}
