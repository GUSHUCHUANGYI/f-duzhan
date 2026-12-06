# Current-user scheduled listener. The scheduler owns its lifetime, so closing
# the installer/launching terminal cannot terminate the resident listener.
function Get-StationResidentTaskContext {
    $suffix=(Get-StationReadyName -Watch).Substring('Local\FileTransferStation_LauncherReady_'.Length)
    $identity=[Security.Principal.WindowsIdentity]::GetCurrent()
    try {$sid=$identity.User.Value}finally{$identity.Dispose()}
    $test=[Environment]::GetEnvironmentVariable('FILE_TRANSFER_STATION_TEST_ROOT')
    if($test){$test=[IO.Path]::GetFullPath($test).TrimEnd('\')}
    return [pscustomobject]@{Name=('FileTransferStation-Listener-'+$suffix);SID=$sid;Suffix=$suffix;Test=$test;Source='A55866EF-1B38-430F-975E-BA0D7093CE99 listener v1'}
}

function Get-StationScheduleService {
    Assert-StationCapability 'Scheduler'
    $service=New-Object -ComObject Schedule.Service
    $service.Connect()
    return $service
}

function Get-StationTaskUserSID([string]$User) {
    if($User -match '^S-1-'){return ([Security.Principal.SecurityIdentifier]$User).Value}
    return ([Security.Principal.NTAccount]$User).Translate([Security.Principal.SecurityIdentifier]).Value
}

function Get-StationResidentTask {
    param([string]$Root)
    $context=Get-StationResidentTaskContext
    $service=Get-StationScheduleService
    $folder=$service.GetFolder('\')
    # Never enumerate unrelated tasks: hardened accounts may not read them.
    try{$found=$folder.GetTask($context.Name)}catch{
        $cause=$_.Exception
        while($cause.InnerException){$cause=$cause.InnerException}
        if($cause.HResult -in @(-2147024894,-2147024893)){return $null}
        throw
    }
    $definition=$found.Definition
    if($definition.RegistrationInfo.Source -ne $context.Source -or (Get-StationTaskUserSID $definition.Principal.UserId) -ne $context.SID -or $definition.Principal.LogonType -ne 3 -or $definition.Principal.RunLevel -ne 0){throw 'Resident task ownership or user identity differs; it was not modified.'}
    $metadata=$definition.RegistrationInfo.Documentation|ConvertFrom-Json
    if($metadata.AppId -ne 'A55866EF-1B38-430F-975E-BA0D7093CE99' -or $metadata.Context -ne $context.Suffix -or -not [IO.Path]::IsPathRooted($metadata.Root)){throw 'Resident task metadata differs.'}
    $taskRoot=[IO.Path]::GetFullPath($metadata.Root).TrimEnd('\')
    if($Root -and $taskRoot -ne [IO.Path]::GetFullPath($Root).TrimEnd('\')){throw 'Resident task points to a different installation.'}
    if($definition.Actions.Count -ne 1){throw 'Resident task has unexpected actions.'}
    $action=$definition.Actions.Item(1)
    if($action.Type -ne 0){throw 'Resident task action type differs.'}
    if($context.Test){
        $expected=Join-Path $context.Test 'ScheduledListener.ps1'
        if($action.Path -ne (Get-StationPowerShellPath) -or $action.Arguments -ne ('-NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File "'+$expected+'"')){throw 'Isolated resident action differs.'}
    }else{
        # Validate the path structure without reading a binary that may be
        # temporarily replaced during a prepared installer transaction.
        $prefix=Join-Path $taskRoot 'FileTransferStation'
        if($action.Path -notin @((Join-Path $prefix 'win-x64\FileTransferStation.exe'),(Join-Path $prefix 'win-x86\FileTransferStation.exe'),(Join-Path $prefix 'win-arm64\FileTransferStation.exe')) -or $action.Arguments -ne '--watch-space'){throw 'Resident task executable differs.'}
    }
    return $found
}

function Install-StationResidentTask {
    param([Parameter(Mandatory=$true)][string]$Root)
    $Root=[IO.Path]::GetFullPath($Root).TrimEnd('\')
    $exe=Resolve-StationExecutable -Root $Root
    $context=Get-StationResidentTaskContext
    $previous=Get-StationResidentTask
    $service=Get-StationScheduleService
    $folder=$service.GetFolder('\')
    $definition=$service.NewTask(0)
    $definition.RegistrationInfo.Source=$context.Source
    $definition.RegistrationInfo.Description='文件中转站：当前用户登录、解锁及监听自动恢复。'
    $definition.RegistrationInfo.Documentation=([pscustomobject]@{AppId='A55866EF-1B38-430F-975E-BA0D7093CE99';Root=$Root;Context=$context.Suffix}|ConvertTo-Json -Compress)
    $definition.Principal.UserId=$context.SID
    $definition.Principal.LogonType=3 # TASK_LOGON_INTERACTIVE_TOKEN; no password/elevation.
    $definition.Principal.RunLevel=0
    $settings=$definition.Settings
    $settings.Enabled=$true
    $settings.Hidden=$true
    $settings.AllowDemandStart=$true
    $settings.StartWhenAvailable=$true
    $settings.DisallowStartIfOnBatteries=$false
    $settings.StopIfGoingOnBatteries=$false
    $settings.RunOnlyIfIdle=$false
    $settings.RunOnlyIfNetworkAvailable=$false
    $settings.ExecutionTimeLimit='PT0S'
    $settings.MultipleInstances=2 # IgnoreNew, additionally protected by the app mutex.
    $settings.RestartInterval='PT1M'
    $settings.RestartCount=3
    $logon=$definition.Triggers.Create(9)
    $logon.UserId=$context.SID
    $logon.Enabled=$true
    $unlock=$definition.Triggers.Create(11)
    $unlock.UserId=$context.SID
    $unlock.StateChange=8 # TASK_SESSION_UNLOCK.
    $unlock.Enabled=$true
    $repeat=$definition.Triggers.Create(1)
    $repeat.StartBoundary=[DateTime]::Now.AddSeconds(5).ToString('yyyy-MM-ddTHH:mm:ss')
    $repeat.Enabled=$true
    $repeat.Repetition.Interval='PT1M'
    $repeat.Repetition.StopAtDurationEnd=$false
    $action=$definition.Actions.Create(0)
    $action.WorkingDirectory=[IO.Path]::GetDirectoryName($exe)
    if($context.Test){
        # The fixture inherits no real-user paths; its wrapper keeps the native
        # process attached to the task until normal exit, just like production.
        $wrapper=Join-Path $context.Test 'ScheduledListener.ps1'
        $literalTest=$context.Test.Replace("'","''")
        $literalExe=$exe.Replace("'","''")
        $text='$ErrorActionPreference=''Stop'''+"`r`n"+'$env:FILE_TRANSFER_STATION_TEST_ROOT='''+$literalTest+"'`r`n"+'$info=New-Object Diagnostics.ProcessStartInfo'+"`r`n"+'$info.FileName='''+$literalExe+"'`r`n"+'$info.Arguments=''--watch-space'''+"`r`n"+'$info.UseShellExecute=$false'+"`r`n"+'$info.CreateNoWindow=$true'+"`r`n"+'$p=[Diagnostics.Process]::Start($info)'+"`r`n"+'try{$p.WaitForExit();exit $p.ExitCode}finally{$p.Dispose()}'+"`r`n"
        [IO.File]::WriteAllText($wrapper,$text,(New-Object Text.UTF8Encoding($true)))
        $action.Path=Get-StationPowerShellPath
        $action.Arguments='-NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File "'+$wrapper+'"'
    }else{
        $action.Path=$exe
        $action.Arguments='--watch-space'
    }
    $task=$folder.RegisterTaskDefinition($context.Name,$definition,6,$context.SID,$null,3,$null)
    $null=$task.Run($null)
    Wait-StationResidentReady
    Write-StationLog ('Scheduled listener registered and ready: '+$context.Name)
    return $context.Name
}

function Wait-StationResidentReady {
    param([int]$TimeoutMilliseconds=90000)
    $timer=[Diagnostics.Stopwatch]::StartNew()
    while(-not (Test-StationReady -Watch) -and $timer.ElapsedMilliseconds -lt $TimeoutMilliseconds){Start-Sleep -Milliseconds 50}
    if(-not (Test-StationReady -Watch)){throw ('空格监听未在 '+($TimeoutMilliseconds/1000)+' 秒内就绪。请查看诊断日志。')}
}

function Start-StationResidentTask {
    param([Parameter(Mandatory=$true)][string]$Root)
    $task=Get-StationResidentTask -Root $Root
    if(-not $task){return $false}
    if(-not $task.Enabled){throw '空格监听正在更新或卸载，未启动新的监听。'}
    if(-not (Test-StationReady -Watch)){$null=$task.Run($null);Wait-StationResidentReady}
    return $true
}

function Remove-StationResidentTask {
    $task=Get-StationResidentTask
    if(-not $task){return}
    $task.Enabled=$false
    # Call only after the normal stop handshake; never force-stop a task that
    # may own a child UI completing a file operation.
    if($task.State -eq 4){
        $timer=[Diagnostics.Stopwatch]::StartNew()
        while($task.State -eq 4 -and $timer.ElapsedMilliseconds -lt 5000){Start-Sleep -Milliseconds 50}
        if($task.State -eq 4){throw 'Resident task is still running; removal stopped.'}
    }
    $service=Get-StationScheduleService
    $service.GetFolder('\').DeleteTask($task.Name,0)
}

function Restore-StationResidentTask {
    param([string]$Xml)
    $context=Get-StationResidentTaskContext
    if(-not $Xml){Remove-StationResidentTask;return}
    $document=[xml]$Xml
    $ns=New-Object Xml.XmlNamespaceManager($document.NameTable)
    $ns.AddNamespace('t','http://schemas.microsoft.com/windows/2004/02/mit/task')
    if($document.SelectSingleNode('/t:Task/t:RegistrationInfo/t:Source',$ns).InnerText -ne $context.Source -or (Get-StationTaskUserSID $document.SelectSingleNode('/t:Task/t:Principals/t:Principal/t:UserId',$ns).InnerText) -ne $context.SID){throw 'Rollback task identity differs.'}
    $service=Get-StationScheduleService
    $enabledNode=$document.SelectSingleNode('/t:Task/t:Settings/t:Enabled',$ns)
    $enabled=(-not $enabledNode -or $enabledNode.InnerText -ne 'false')
    $flags=6
    if(-not $enabled){$flags=$flags -bor 8} # TASK_DISABLE is required on registration.
    $task=$service.GetFolder('\').RegisterTask($context.Name,$Xml,$flags,$context.SID,$null,3,$null)
    $task.Enabled=$enabled
    if($enabled){$null=$task.Run($null);Wait-StationResidentReady}
}
