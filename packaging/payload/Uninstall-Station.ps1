#requires -Version 5.1
[CmdletBinding()]
param([switch]$Quiet)
$ErrorActionPreference='Stop'
$script:Root=[IO.Path]::GetFullPath($PSScriptRoot).TrimEnd('\')
$script:ProductId='A55866EF-1B38-430F-975E-BA0D7093CE99'
$installMutex=$null
$ownsInstallMutex=$false
$dataConfig=Join-Path $script:Root 'station-user-data-root.txt'
if([IO.File]::Exists($dataConfig)){
    $dataRoot=[IO.File]::ReadAllText($dataConfig).Trim()
    if($dataRoot -notmatch '^[A-Za-z]:[\\/]' -or -not [IO.Directory]::Exists($dataRoot)){throw '用户数据目录配置无效，已停止卸载。'}
    $script:LogPath=Join-Path $dataRoot 'Local\FileTransferStation\uninstall.log'
}else{$script:LogPath=Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'FileTransferStation\uninstall.log'}
function Write-UninstallLog([string]$Message){try{[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($script:LogPath))|Out-Null;[IO.File]::AppendAllText($script:LogPath,('[{0}] {1}{2}' -f [DateTimeOffset]::Now.ToString('o'),$Message,[Environment]::NewLine),(New-Object Text.UTF8Encoding($false)))}catch{}}
function Get-SafeProductFile([string]$Relative){
    if([string]::IsNullOrWhiteSpace($Relative) -or [IO.Path]::IsPathRooted($Relative) -or $Relative -match '(^|[\\/])\.\.([\\/]|$)' -or $Relative.Contains(':')){throw '卸载清单包含不安全路径，已停止。'}
    $base=$script:Root.TrimEnd('\')+'\';$full=[IO.Path]::GetFullPath((Join-Path $script:Root $Relative))
    if(-not $full.StartsWith($base,[StringComparison]::OrdinalIgnoreCase)){throw '卸载路径越界，已停止。'}
    $cursor=$script:Root
    foreach($part in $Relative.Replace('/','\').Split('\')){
        if([string]::IsNullOrWhiteSpace($part)){continue};$cursor=Join-Path $cursor $part
        if(Test-Path -LiteralPath $cursor){$item=Get-Item -LiteralPath $cursor -Force;if(($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0){throw '安装目录中发现联接或符号链接，已停止卸载以保护外部数据。'}}
    }
    return $full
}
function Remove-ProductRegistration {
    $keyPath='HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\'+$script:ProductId
    if(Test-Path -LiteralPath $keyPath){
        $key=Get-ItemProperty -LiteralPath $keyPath
        if($key.ProductId -eq $script:ProductId -and $key.DisplayName -eq '文件中转站' -and [string]::Equals([IO.Path]::GetFullPath([string]$key.InstallLocation).TrimEnd('\'),$script:Root,[StringComparison]::OrdinalIgnoreCase)){
            Remove-Item -LiteralPath $keyPath -Recurse -Force
        }
    }
    $pluginKey=[Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\GushuCreative\DesignPlugins\FileTransferStation',$true)
    if($pluginKey){
        try{
            $value=[string]$pluginKey.GetValue('CurrentInstallation','')
            if($value){$record=$value|ConvertFrom-Json;if([string]::Equals([IO.Path]::GetFullPath([string]$record.root).TrimEnd('\'),$script:Root,[StringComparison]::OrdinalIgnoreCase)){$pluginKey.DeleteValue('CurrentInstallation',$false)}}
        }finally{$pluginKey.Dispose()}
    }
}
try{
    $expectedRoot=[IO.Path]::GetFullPath((Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Programs\FileTransferStation')).TrimEnd('\')
    if($script:Root -ine $expectedRoot){throw '此卸载程序必须从当前用户的正式安装目录运行。'}
    $sid=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $installMutex=New-Object Threading.Mutex($false,('Local\FileTransferStation.Install-'+$sid))
    try{$ownsInstallMutex=$installMutex.WaitOne(0)}catch [Threading.AbandonedMutexException]{$ownsInstallMutex=$true}
    if(-not $ownsInstallMutex){throw '另一个安装、检查或卸载程序正在运行，请等待完成。'}
    if(-not (Test-Path -LiteralPath $script:Root -PathType Container)){throw '安装目录不存在。'}
    $rootItem=Get-Item -LiteralPath $script:Root -Force
    if(($rootItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0){throw '安装目录是联接或符号链接，已停止卸载。'}
    $markerPath=Join-Path $script:Root '.fts-install.json'
    if(-not (Test-Path -LiteralPath $markerPath -PathType Leaf)){throw '未找到文件中转站所有权标记，未删除安装目录。'}
    $marker=Get-Content -LiteralPath $markerPath -Raw|ConvertFrom-Json
    if($marker.AppId -ne $script:ProductId -or $marker.Product -ne '文件中转站'){throw '产品标记不匹配，未删除安装目录。'}
    if(-not $Quiet){Add-Type -AssemblyName System.Windows.Forms; $choice=[Windows.Forms.MessageBox]::Show('将卸载文件中转站程序与启动入口。桌面中转文件、最近文件夹记录、缩放设置和字体会保留。是否继续？','卸载文件中转站',[Windows.Forms.MessageBoxButtons]::YesNo,[Windows.Forms.MessageBoxIcon]::Question);if($choice -ne [Windows.Forms.DialogResult]::Yes){exit 0}}
    Write-UninstallLog '开始卸载'
    $support=Join-Path $script:Root 'InstallerSupport.ps1'
    if(-not (Test-Path -LiteralPath $support -PathType Leaf)){throw '卸载维护文件缺失；程序文件未删除。'}
    $powershell=Join-Path ([Environment]::GetFolderPath('Windows')) 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $proc=Start-Process -FilePath $powershell -ArgumentList @('-NoLogo','-NoProfile','-ExecutionPolicy','Bypass','-File',('"'+$support+'"'),'-Mode','Uninstall','-Root',('"'+$script:Root+'"')) -WorkingDirectory $script:Root -WindowStyle Hidden -PassThru -Wait
    if($proc.ExitCode -ne 0){throw ('卸载启动入口或后台监听失败（'+$proc.ExitCode+'）；程序文件未删除。')}
    $manifest=Get-Content -LiteralPath (Join-Path $script:Root 'install-manifest.json') -Raw|ConvertFrom-Json
    if($manifest.Version -ne '1.3.9' -or -not $manifest.Files){throw '安装清单不匹配，未删除程序文件。'}
    $relativeFiles=@($manifest.Files|ForEach-Object {[string]$_.Path})+@('install-manifest.json','install-status.json','Uninstall-Station.ps1','Uninstall-Station.cmd','unins000.exe','unins000.dat')
    $directoryCandidates=New-Object 'System.Collections.Generic.List[string]'
    foreach($relative in @($relativeFiles|Select-Object -Unique)){
        $file=Get-SafeProductFile $relative
        if(Test-Path -LiteralPath $file -PathType Leaf){Remove-Item -LiteralPath $file -Force -ErrorAction Stop}
        $parent=[IO.Path]::GetDirectoryName($file)
        while($parent -and $parent.StartsWith($script:Root,[StringComparison]::OrdinalIgnoreCase) -and $parent.Length -gt $script:Root.Length){$directoryCandidates.Add($parent);$parent=[IO.Path]::GetDirectoryName($parent)}
    }
    Remove-ProductRegistration
    foreach($dir in @($directoryCandidates|Sort-Object Length -Descending -Unique)){
        if(Test-Path -LiteralPath $dir -PathType Container){$di=Get-Item -LiteralPath $dir -Force;if(($di.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0 -and @(Get-ChildItem -LiteralPath $dir -Force -ErrorAction SilentlyContinue).Count -eq 0){[IO.Directory]::Delete($dir,$false)}}
    }
    if(Test-Path -LiteralPath $script:Root -PathType Container){if(@(Get-ChildItem -LiteralPath $script:Root -Force).Count -eq 0){[IO.Directory]::Delete($script:Root,$false)}}
    Write-UninstallLog '卸载完成；用户文件、记录、缩放设置和字体保留'
    if(-not $Quiet){[Windows.Forms.MessageBox]::Show('卸载完成。桌面文件、最近文件夹记录、缩放设置和字体已保留。','文件中转站',[Windows.Forms.MessageBoxButtons]::OK,[Windows.Forms.MessageBoxIcon]::Information)|Out-Null}
    exit 0
}catch{
    Write-UninstallLog ('失败：'+$_.Exception.ToString())
    if(-not $Quiet){try{Add-Type -AssemblyName System.Windows.Forms;[Windows.Forms.MessageBox]::Show($_.Exception.Message+"`r`n`r`n日志："+$script:LogPath,'卸载未完成',[Windows.Forms.MessageBoxButtons]::OK,[Windows.Forms.MessageBoxIcon]::Error)|Out-Null}catch{}}
    exit 1
}finally{
    if($ownsInstallMutex){$installMutex.ReleaseMutex()}
    if($installMutex){$installMutex.Dispose()}
}
