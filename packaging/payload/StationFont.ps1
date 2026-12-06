# Optional Windows font registration. The UI always uses its embedded font.
function Get-StationFontStore {
    $test=Get-StationTestContext
    if($test){
        return [pscustomobject]@{Folder=(Join-Path $test 'UserFonts');Key=('Software\FileTransferStation\InstallerTests\'+(Get-StationResidentTaskContext).Suffix+'\Fonts');Isolated=$true}
    }
    return [pscustomobject]@{Folder=(Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Microsoft\Windows\Fonts');Key='SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts';Isolated=$false}
}

function Get-StationExistingFont($Store) {
    $hives=if($Store.Isolated){@([Microsoft.Win32.Registry]::CurrentUser)}else{@([Microsoft.Win32.Registry]::CurrentUser,[Microsoft.Win32.Registry]::LocalMachine)}
    foreach($hive in $hives){
        $key=$null
        try {
            $key=$hive.OpenSubKey($Store.Key,$false)
            if(-not $key){continue}
            foreach($name in $key.GetValueNames()){
                # Do not mistake Regular/Medium Japanese family names for Bold.
                if($name -notmatch '(?i)^Source Han Sans Bold(?: \(OpenType\))?$|^源ノ角ゴシック.*(?:Bold|ボールド)'){continue}
                $path=[string]$key.GetValue($name)
                if(-not [IO.Path]::IsPathRooted($path)){$path=Join-Path ([Environment]::GetFolderPath('Fonts')) $path}
                if([IO.File]::Exists($path)){
                    $fontStream=[IO.File]::OpenRead($path)
                    try {
                        $header=New-Object byte[] 4
                        if($fontStream.Read($header,0,4) -eq 4 -and [Text.Encoding]::ASCII.GetString($header) -eq 'OTTO'){return $path}
                    }finally{$fontStream.Dispose()}
                }
            }
        }finally{if($key){$key.Dispose()}}
    }
    return $null
}

function Install-StationUserFont([string]$Root,[switch]$Retried) {
    $source=Join-Path $Root 'assets\SourceHanSans-Bold.otf'
    $expected='371A9376A7C4293CFC7DCD9B09EA29084CEB71ABEA494350B6D3D8825BB71700'
    if(-not [IO.File]::Exists($source) -or (File-SHA256 $source) -ne $expected){throw '随包字体损坏，请重新下载安装包。'}
    $store=Get-StationFontStore
    $temporary=$null
    $key=$null
    try {
        $existing=Get-StationExistingFont $store
        if($existing){return [pscustomobject]@{Status='Existing';Path=$existing;EmbeddedFont=$true}}
        if([Environment]::OSVersion.Version.Build -lt 17134 -or (Test-StationFault 'LegacyWindowsFontSupport')){
            Add-StationNotice '当前 Windows 版本的字体支持' '此版本不支持当前用户安装字体。插件继续使用内嵌源ノ角ゴシック，无需切换到系统默认字体。'
            return [pscustomobject]@{Status='EmbeddedOnly';Reason='WindowsVersion';EmbeddedFont=$true}
        }
        Assert-StationCapability 'FontFolder'
        [IO.Directory]::CreateDirectory($store.Folder)|Out-Null
        $target=Join-Path $store.Folder 'FileTransferStation-SourceHanSans-Bold.otf'
        if([IO.File]::Exists($target)){
            if((File-SHA256 $target) -ne $expected){throw '同名字体文件已有其他内容，已保留。'}
        }else {
            $temporary=Join-Path $store.Folder ([Guid]::NewGuid().ToString('N')+'.tmp')
            [IO.File]::Copy($source,$temporary,$false)
            if((File-SHA256 $temporary) -ne $expected){throw '字体复制校验失败。'}
            [IO.File]::Move($temporary,$target)
            $temporary=$null
        }
        Assert-StationCapability 'FontRegistry'
        $key=[Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($store.Key)
        $name='Source Han Sans Bold (OpenType)'
        $previous=$key.GetValue($name)
        if($previous -and -not [string]::Equals([string]$previous,$target,[StringComparison]::OrdinalIgnoreCase)){throw '同名的用户字体注册已有其他路径，已保留。'}
        $key.SetValue($name,$target,[Microsoft.Win32.RegistryValueKind]::String)
        if($key.GetValue($name) -ne $target){throw '字体注册校验失败。'}
        if(-not ('StationFontNative' -as [type])){
            Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class StationFontNative {
 [DllImport("gdi32.dll",CharSet=CharSet.Unicode)] public static extern int AddFontResourceEx(string file,uint flags,IntPtr reserved);
 [DllImport("gdi32.dll",CharSet=CharSet.Unicode)] public static extern bool RemoveFontResourceEx(string file,uint flags,IntPtr reserved);
 [DllImport("user32.dll")] public static extern bool SendNotifyMessage(IntPtr window,uint message,IntPtr wparam,IntPtr lparam);
}
'@
        }
        Assert-StationCapability 'FontActivation'
        $flags=if($store.Isolated){[uint32]16}else{[uint32]0}
        $faces=[StationFontNative]::AddFontResourceEx($target,$flags,[IntPtr]::Zero)
        if($faces -lt 1){throw 'Windows 暂未激活已注册字体；其他软件重新登录后刷新字体。'}
        if($store.Isolated){$null=[StationFontNative]::RemoveFontResourceEx($target,$flags,[IntPtr]::Zero)}
        else{$null=[StationFontNative]::SendNotifyMessage([IntPtr]65535,0x001D,[IntPtr]::Zero,[IntPtr]::Zero)}
        return [pscustomobject]@{Status='Installed';Path=$target;Faces=$faces;EmbeddedFont=$true}
    }catch {
        if(-not $Retried){
            $choice=Request-StationPermission -Feature FontRegistration -Question '系统字体注册没有完成。请先允许当前用户安装字体，再选择“是”重试。插件也可以直接使用内嵌的源ノ角ゴシック。' -AllowDescription '重试字体注册，不覆盖已有其他字体。' -DeclineDescription '暂不注册系统字体，插件继续使用内嵌原字体。'
            if($choice -eq 'Allow'){return Install-StationUserFont -Root $Root -Retried}
        }
        Add-StationNotice 'Windows 字体注册未完成' ($_.Exception.Message+' 插件使用内嵌源ノ角ゴシック，不替换为系统默认字体。')
        return [pscustomobject]@{Status='EmbeddedOnly';Reason=$_.Exception.Message;EmbeddedFont=$true}
    }finally {
        if($key){$key.Dispose()}
        if($temporary -and [IO.File]::Exists($temporary)){[IO.File]::Delete($temporary)}
    }
}
