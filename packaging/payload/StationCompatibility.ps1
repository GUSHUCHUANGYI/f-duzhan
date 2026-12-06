# Shared installer/launcher compatibility helpers. All writes stay per-user.
function Get-StationTestContext {
    $test=[Environment]::GetEnvironmentVariable('FILE_TRANSFER_STATION_TEST_ROOT')
    if(-not $test){return $null}
    if(-not [IO.Path]::IsPathRooted($test)){throw 'Invalid isolated installation test context.'}
    $test=[IO.Path]::GetFullPath($test).TrimEnd('\')
    $marker=Join-Path $test '.fts-test-root'
    if(-not [IO.Path]::IsPathRooted($test) -or -not [IO.File]::Exists($marker) -or [IO.File]::ReadAllText($marker) -ne 'FileTransferStation isolated test v1'){throw 'Invalid isolated installation test context.'}
    return $test
}

function Test-StationFault([string]$Name) {
    # Faults are accepted only inside an explicitly marked, isolated fixture.
    $test=Get-StationTestContext
    if(-not $test){return $false}
    $path=Join-Path $test 'faults.json'
    if(-not [IO.File]::Exists($path)){return $false}
    $faults=[IO.File]::ReadAllText($path)|ConvertFrom-Json
    return $faults.$Name -eq $true
}

function Assert-StationCapability([string]$Name) {
    if(Test-StationFault $Name){throw [UnauthorizedAccessException]::new('Isolated permission failure: '+$Name)}
}

function Test-StationCapabilityError($ErrorRecord) {
    $errorObject=$ErrorRecord.Exception
    while($errorObject){
        if($errorObject -is [UnauthorizedAccessException] -or $errorObject -is [Security.SecurityException]){return $true}
        # Access denied, unavailable RPC/service, missing COM class, disabled service.
        if($errorObject.HResult -in @(-2147024891,-2147023174,-2147221164,-2147023834,-2147023838,-2147216628,-2147216619,-2147216606)){return $true}
        $errorObject=$errorObject.InnerException
    }
    return $false
}

function Add-StationNotice([string]$Step,[string]$Message) {
    if(-not (Get-Variable StationNotices -Scope Script -ErrorAction SilentlyContinue)){$script:StationNotices=@()}
    $script:StationNotices+= [pscustomobject]@{Step=$Step;Message=$Message}
    Write-StationLog ($Step+': '+$Message)
}

function Get-StationRunLocation {
    $test=Get-StationTestContext
    if($test){
        $suffix=(Get-StationResidentTaskContext).Suffix
        return 'Software\FileTransferStation\InstallerTests\'+$suffix+'\Run'
    }
    return 'Software\Microsoft\Windows\CurrentVersion\Run'
}

function Get-StationRunValue {
    $key=[Microsoft.Win32.Registry]::CurrentUser.OpenSubKey((Get-StationRunLocation),$false)
    if(-not $key){return $null}
    try {
        $value=$key.GetValue('FileTransferStation',$null,[Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        if($null -ne $value -and $key.GetValueKind('FileTransferStation') -ne [Microsoft.Win32.RegistryValueKind]::String){throw '已有同名开机项类型不符，未修改。'}
        return $value
    }finally{$key.Dispose()}
}

function Get-StationListenerCommand([string]$Root) {
    $exe=Resolve-StationExecutable -Root $Root
    $test=Get-StationTestContext
    if($test){
        $wrapper=Join-Path $test 'FallbackListener.ps1'
        $text='$env:FILE_TRANSFER_STATION_TEST_ROOT='''+$test.Replace("'","''")+"'`r`n"+
          '$info=New-Object Diagnostics.ProcessStartInfo'+"`r`n"+
          '$info.FileName='''+$exe.Replace("'","''")+"'`r`n"+
          '$info.Arguments=''--watch-space'''+"`r`n"+
          '$info.UseShellExecute=$false'+"`r`n"+'$info.CreateNoWindow=$true'+"`r`n"+
          '$p=[Diagnostics.Process]::Start($info)'+"`r`n"+'try{$p.WaitForExit();exit $p.ExitCode}finally{$p.Dispose()}'
        [IO.File]::WriteAllText($wrapper,$text,(New-Object Text.UTF8Encoding($true)))
        return '"'+(Get-StationPowerShellPath)+'" -NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File "'+$wrapper+'"'
    }
    return '"'+$exe+'" --watch-space'
}

function Test-StationOwnedRunValue([string]$Value,[string[]]$Roots) {
    if(-not $Value){return $true}
    $test=Get-StationTestContext
    if($test){return $Value -eq ('"'+(Get-StationPowerShellPath)+'" -NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File "'+(Join-Path $test 'FallbackListener.ps1')+'"')}
    foreach($rootPath in $Roots){
        if(-not $rootPath){continue}
        foreach($arch in @('win-x64','win-x86','win-arm64')){
            $expected='"'+(Join-Path $rootPath ('FileTransferStation\'+$arch+'\FileTransferStation.exe'))+'" --watch-space'
            if([string]::Equals($Value,$expected,[StringComparison]::OrdinalIgnoreCase)){return $true}
        }
    }
    return $false
}

function Set-StationRunValue([AllowNull()][string]$Value) {
    Assert-StationCapability 'RunRegistry'
    $key=[Microsoft.Win32.Registry]::CurrentUser.CreateSubKey((Get-StationRunLocation))
    try {
        if($null -eq $Value -or $Value -eq ''){$key.DeleteValue('FileTransferStation',$false)}
        else{$key.SetValue('FileTransferStation',$Value,[Microsoft.Win32.RegistryValueKind]::String)}
    }finally{$key.Dispose()}
}

function Install-StationRunBackup([string]$Root,[string[]]$PreviousRoots=@()) {
    $previous=Get-StationRunValue
    if(-not (Test-StationOwnedRunValue $previous (@($Root)+$PreviousRoots))){throw '已有其他程序使用同名开机项，未覆盖。'}
    $command=Get-StationListenerCommand $Root
    if(-not (Get-StationTestContext) -and $command.Length -gt 260){throw '安装路径过长，无法创建 Windows 开机启动项。请使用默认安装位置。'}
    Set-StationRunValue $command
    if((Get-StationRunValue) -ne $command){throw '开机启动项写入后校验不一致。'}
    return $command
}

function Start-StationBrokeredListener([string]$Root) {
    if(Test-StationReady -Watch){return}
    Assert-StationCapability 'ProcessBroker'
    $command=Get-StationListenerCommand $Root
    $startup=New-CimInstance -ClassName Win32_ProcessStartup -ClientOnly -Property @{ShowWindow=[uint16]0}
    $created=Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{CommandLine=$command;CurrentDirectory=$Root;ProcessStartupInformation=$startup}
    if($created.ReturnValue -ne 0){throw ('Windows 无法启动独立的空格监听，错误码 '+$created.ReturnValue+'。')}
    Wait-StationResidentReady
    Write-StationLog ('Independent listener ready; process id '+$created.ProcessId)
}

function Get-StationOptionalTask([string]$Root) {
    try{$script:StationSchedulerUnavailable=$false;return Get-StationResidentTask -Root $Root}
    catch{
        if(-not (Test-StationCapabilityError $_)){throw}
        $script:StationSchedulerUnavailable=$true
        Add-StationNotice '计划任务访问受限' $_.Exception.Message
        return $null
    }
}

function Undo-StationListenerRegistration([string]$Root) {
    $task=Get-StationOptionalTask -Root $Root
    if($task){$task.Enabled=$false}
    $event=$null
    try{
        $name=(Get-StationReadyName -Watch).Replace('LauncherReady','LauncherStop')
        try{$event=[Threading.EventWaitHandle]::OpenExisting($name);$null=$event.Set()}catch [Threading.WaitHandleCannotBeOpenedException]{}
        $timer=[Diagnostics.Stopwatch]::StartNew()
        while((Test-StationReady -Watch) -and $timer.ElapsedMilliseconds -lt 10000){Start-Sleep -Milliseconds 50}
        if(Test-StationReady -Watch){throw '监听尚未正常退出，未强制结束。'}
    }finally{if($event){$event.Dispose()}}
    if($task){Remove-StationResidentTask}
    $run=Get-StationRunValue
    if($run -and (Test-StationOwnedRunValue $run @($Root))){Set-StationRunValue $null}
}

function Ensure-StationListener([string]$Root) {
    try {
        if(Start-StationResidentTask -Root $Root){return}
    }catch {
        if(-not (Test-StationCapabilityError $_)){throw}
        Add-StationNotice '计划任务备用启动' $_.Exception.Message
    }
    $status=Install-StationAutostart -Root $Root -StartupFolder ([Environment]::GetFolderPath('Startup'))
    Update-StationStartupStatus -Root $Root -Autostart $status
}

function Get-StationMenuFolder {
    $test=Get-StationTestContext
    if($test){return Join-Path $test 'StartMenu'}
    return Join-Path ([Environment]::GetFolderPath('Programs')) '文件中转站'
}

function Get-StationMenuSnapshot {
    $folder=Get-StationMenuFolder
    $saved=@()
    foreach($name in @('文件中转站','诊断文件中转站','启用空格启动','卸载文件中转站')){
        $path=Join-Path $folder ($name+'.lnk')
        if([IO.File]::Exists($path)){
            if((Get-Item -LiteralPath $path).Length -gt 1048576){throw '已有菜单入口异常过大，未覆盖。'}
            $saved+=[pscustomobject]@{Name=($name+'.lnk');Bytes=[Convert]::ToBase64String([IO.File]::ReadAllBytes($path))}
        }
    }
    return $saved
}

function Restore-StationMenuSnapshot($Entries) {
    $folder=Get-StationMenuFolder
    foreach($entry in @($Entries)){
        if(-not $entry){continue}
        if($entry.Name -notin @('文件中转站.lnk','诊断文件中转站.lnk','启用空格启动.lnk','卸载文件中转站.lnk')){throw 'Rollback menu entry differs.'}
        $path=Join-Path $folder $entry.Name
        $original=[Convert]::FromBase64String($entry.Bytes)
        if([IO.File]::Exists($path)){
            if([Convert]::ToBase64String([IO.File]::ReadAllBytes($path)) -ne $entry.Bytes){Add-StationNotice '菜单回退保留用户改动' $path}
            continue
        }
        [IO.Directory]::CreateDirectory($folder)|Out-Null
        [IO.File]::WriteAllBytes($path,$original)
    }
}

function Install-StationMenu([string]$Root,[switch]$Retried) {
    $folder=Get-StationMenuFolder
    $shell=$null
    try {
        Assert-StationCapability 'Shortcuts'
        [IO.Directory]::CreateDirectory($folder)|Out-Null
        $shell=New-Object -ComObject WScript.Shell
        foreach($entry in @(
            @{Name='文件中转站';Target=(Get-StationPowerShellPath);Args='-NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File "'+(Join-Path $Root 'Start-Station.ps1')+'" -Mode Start'},
            @{Name='诊断文件中转站';Target=(Join-Path $Root 'Diagnose.cmd');Args=''},
            @{Name='启用空格启动';Target=(Join-Path $Root 'Enable-Startup.cmd');Args=''},
            @{Name='卸载文件中转站';Target=(Get-StationPowerShellPath);Args='-NoLogo -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File "'+(Join-Path $Root 'Uninstall-Station.ps1')+'"'})){
            $shortcut=$null
            try {
                $shortcutPath=Join-Path $folder ($entry.Name+'.lnk')
                $shortcut=$shell.CreateShortcut($shortcutPath)
                if([IO.File]::Exists($shortcutPath)){
                    $valid=($shortcut.TargetPath -eq $entry.Target -and $shortcut.Arguments -eq $entry.Args)
                    $ownedLegacyUninstall=($entry.Name -eq '卸载文件中转站' -and $shortcut.TargetPath -eq (Join-Path $Root 'unins000.exe') -and $shortcut.WorkingDirectory -eq $Root)
                    if(-not $valid -and -not $ownedLegacyUninstall){throw ('同名开始菜单入口已有其他内容，已保留：'+$entry.Name)}
                }
                $shortcut.TargetPath=$entry.Target;$shortcut.Arguments=$entry.Args
                $shortcut.WorkingDirectory=$Root
                $shortcut.Description='FileTransferStation (current user)'
                if($entry.Name -eq '文件中转站'){$shortcut.IconLocation=(Resolve-StationExecutable -Root $Root)+',0'}
                $shortcut.Save()
            }finally{if($shortcut){[Runtime.InteropServices.Marshal]::FinalReleaseComObject($shortcut)|Out-Null}}
        }
    }catch {
        if(-not $Retried){
            $choice=Request-StationPermission -Feature StartMenu -Question '系统未允许创建开始菜单入口。请先允许写入当前用户的开始菜单，再选择“是”重试。' -AllowDescription '按当前权限重试一次。' -DeclineDescription '暂不创建入口，使用安装文件夹中的 Start.cmd。'
            if($choice -eq 'Allow'){Install-StationMenu -Root $Root -Retried;return}
        }
        Add-StationNotice '开始菜单未创建' ($_.Exception.Message+'；可从安装文件夹中的 Start.cmd 打开。')
    }finally{if($shell){[Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell)|Out-Null}}
}

function Remove-StationMenu([string]$Root) {
    $folder=Get-StationMenuFolder
    if(-not [IO.Directory]::Exists($folder)){return}
    $shell=$null
    try {
        Assert-StationCapability 'Shortcuts'
        $shell=New-Object -ComObject WScript.Shell
        foreach($name in @('文件中转站','诊断文件中转站','启用空格启动','卸载文件中转站')){
            $path=Join-Path $folder ($name+'.lnk')
            if(-not [IO.File]::Exists($path)){continue}
            $shortcut=$null
            try {
                $shortcut=$shell.CreateShortcut($path)
                $owned=if($name -eq '文件中转站'){$shortcut.TargetPath -eq (Get-StationPowerShellPath) -and $shortcut.Arguments.Contains('"'+(Join-Path $Root 'Start-Station.ps1')+'"')}
                  elseif($name -eq '诊断文件中转站'){$shortcut.TargetPath -eq (Join-Path $Root 'Diagnose.cmd')}
                  elseif($name -eq '启用空格启动'){$shortcut.TargetPath -eq (Join-Path $Root 'Enable-Startup.cmd')}
                  else{$shortcut.TargetPath -eq (Join-Path $Root 'unins000.exe')}
                if($owned){[IO.File]::Delete($path)}
            }finally{if($shortcut){[Runtime.InteropServices.Marshal]::FinalReleaseComObject($shortcut)|Out-Null}}
        }
        if(@([IO.Directory]::EnumerateFileSystemEntries($folder)).Count -eq 0){[IO.Directory]::Delete($folder,$false)}
    }catch{Add-StationNotice '菜单清理受限' $_.Exception.Message}
    finally{if($shell){[Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell)|Out-Null}}
}
