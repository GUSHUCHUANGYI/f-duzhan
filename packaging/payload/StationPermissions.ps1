# Permission failures are decisions for the installing user, never silent consent.
function Get-StationSavedPermissions {
    if(-not $script:StationPermissionRoot){return $null}
    $path=Join-Path $script:StationPermissionRoot 'install-status.json'
    if(-not [IO.File]::Exists($path) -or (Get-Item -LiteralPath $path).Length -gt 131072){return $null}
    try{return ([IO.File]::ReadAllText($path)|ConvertFrom-Json).Permissions}catch{return $null}
}

function Request-StationPermission {
    param([string]$Feature,[string]$Question,[string]$AllowDescription,[string]$DeclineDescription,[switch]$Force)
    if(-not (Get-Variable StationPermissions -Scope Script -ErrorAction SilentlyContinue)){$script:StationPermissions=@{}}
    $choice=$null
    $test=Get-StationTestContext
    if($test){
        $path=Join-Path $test 'permission-choices.json'
        if([IO.File]::Exists($path)){$choice=([IO.File]::ReadAllText($path)|ConvertFrom-Json).$Feature}
        if(-not $choice -and -not (Test-StationFault 'PermissionUI')){$choice=if($script:StationPermissionInteractive){'Decline'}else{'Pending'}}
    }
    if(-not $choice -and -not $Force -and -not $script:StationIgnoreSavedPermissions){
        $saved=Get-StationSavedPermissions
        if($saved -and $saved.$Feature -in @('Allow','Decline')){$choice=$saved.$Feature}
    }
    if(-not $choice){
        if(-not $script:StationPermissionInteractive){
            $choice='Pending'
            Add-StationNotice '等待用户确认权限' ($Question+' 当前为无人值守安装，未代替用户同意。')
        }else {
            $dialog=Join-Path $PSScriptRoot 'StationPermission.exe'
            $folder=Join-Path ([IO.Path]::GetDirectoryName((Get-StationLogPath))) ('permissions\'+[Guid]::NewGuid().ToString('N'))
            [IO.Directory]::CreateDirectory($folder)|Out-Null
            $request=Join-Path $folder 'request.xml'
            $response=Join-Path $folder ('response-'+[Guid]::NewGuid().ToString('N')+'.txt')
            try {
                $document=New-Object Xml.XmlDocument
                $element=$document.CreateElement('FileTransferStationPermission')
                $element.SetAttribute('Version','1');$null=$document.AppendChild($element)
                foreach($entry in @(@('Question',$Question),@('Allow',$AllowDescription),@('Decline',$DeclineDescription))){
                    $child=$document.CreateElement($entry[0]);$child.InnerText=$entry[1];$null=$element.AppendChild($child)
                }
                $document.Save($request)
                $info=New-Object Diagnostics.ProcessStartInfo
                $info.FileName=$dialog;$info.Arguments='"'+$request+'" "'+$response+'" '+[long]$script:InstallerWindow
                $info.UseShellExecute=$false;$info.WindowStyle=[Diagnostics.ProcessWindowStyle]::Normal
                $process=[Diagnostics.Process]::Start($info)
                try{$process.WaitForExit();if($process.ExitCode -ne 0 -or -not [IO.File]::Exists($response)){throw '权限确认窗口未完成。'}}finally{$process.Dispose()}
                $choice=[IO.File]::ReadAllText($response)
            }finally {
                foreach($path in @($request,$response)){if([IO.File]::Exists($path)){[IO.File]::Delete($path)}}
                if([IO.Directory]::Exists($folder)){[IO.Directory]::Delete($folder,$false)}
            }
        }
    }
    if($choice -notin @('Allow','Decline','Cancel','Pending')){throw 'Invalid permission choice in the isolated fixture.'}
    $script:StationPermissions[$Feature]=$choice
    if($choice -eq 'Pending'){
        Add-StationNotice '等待用户确认权限' ($Question+' 尚未获得同意，未启用该备用方式。')
        return 'Decline'
    }
    $labels=@{StartupFallback='备用开机启动';RunBackup='开机入口重试';FontRegistration='系统字体注册';StartMenu='开始菜单入口';ListenerStart='后台监听启动';ExistingTask='管理旧后台任务'}
    $decision=switch($choice){'Allow'{'允许或重试'}'Decline'{'暂不开启'}'Cancel'{'取消'}}
    Add-StationNotice '用户权限选择' ($labels[$Feature]+'：'+$decision)
    if($choice -eq 'Cancel'){throw [OperationCanceledException]::new('用户已取消权限设置，安装或设置停止。')}
    return $choice
}

function Test-StationManualMode {
    $saved=Get-StationSavedPermissions
    return ($saved -and $saved.StartupEnabled -eq 'Decline' -and -not $script:StationIgnoreSavedPermissions)
}

function New-StationManualStartup([string]$Reason) {
    if(-not (Get-Variable StationPermissions -Scope Script -ErrorAction SilentlyContinue)){$script:StationPermissions=@{}}
    $script:StationPermissions['StartupEnabled']='Decline'
    Add-StationNotice '空格启动暂未启用' ($Reason+' 可用 Start.cmd 打开界面，之后运行 Enable-Startup.cmd 重新设置。')
    return [pscustomobject]@{Backend='Manual';RunBackup=$false;ListenerReady=$false;NeedsUserPermission=$true}
}

function Update-StationStartupStatus([string]$Root,$Autostart) {
    $path=Join-Path $Root 'install-status.json'
    try {
        $status=if([IO.File]::Exists($path)){[IO.File]::ReadAllText($path)|ConvertFrom-Json}else{[pscustomobject]@{Version=([IO.File]::ReadAllText((Join-Path $Root '.fts-install.json'))|ConvertFrom-Json).Version}}
        $status|Add-Member -MemberType NoteProperty -Name Autostart -Value $Autostart -Force
        $status|Add-Member -MemberType NoteProperty -Name Permissions -Value $script:StationPermissions -Force
        [IO.File]::WriteAllText($path,($status|ConvertTo-Json -Depth 7),(New-Object Text.UTF8Encoding($true)))
    }catch{Add-StationNotice '权限选择保存失败' $_.Exception.Message}
}
