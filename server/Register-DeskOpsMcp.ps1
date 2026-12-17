# DeskOps (云枢桌面运维)
# Copyright (c) 2026 xrfish. All rights reserved.
# Licensed under the MIT License. The copyright notice and this permission notice must be retained.
param(
    [string]$ServerBase = '__SERVER_BASE__',
    [string]$BrandName = '__BRAND_NAME__',
    [string]$SupportDept = '__SUPPORT_DEPT__',
    [int]$WaitSeconds = 180,
    [switch]$ForceRegister
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Security

if ($ServerBase -like '__*__') { $ServerBase = 'http://127.0.0.1:8095' }
if ($BrandName -like '__*__') { $BrandName = '云枢桌面运维' }
if ($SupportDept -like '__*__') { $SupportDept = '运维中心' }
$ServerBase = $ServerBase.TrimEnd('/')

$credDir = Join-Path $env:LOCALAPPDATA 'DeskOpsMcp'
$credFile = Join-Path $credDir 'device.dat'
$legacyCredFile = Join-Path (Join-Path $env:LOCALAPPDATA 'HkOpsMcp') 'device.dat'
$wbDir = Join-Path $env:USERPROFILE '.workbuddy'
$wbFile = Join-Path $wbDir 'mcp.json'

function Protect-Text([string]$text) {
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($text)
    $enc = [System.Security.Cryptography.ProtectedData]::Protect($bytes, $null, [System.Security.Cryptography.DataProtectionScope]::CurrentUser)
    return [Convert]::ToBase64String($enc)
}

function Unprotect-Text([string]$b64) {
    $bytes = [Convert]::FromBase64String($b64.Trim())
    $dec = [System.Security.Cryptography.ProtectedData]::Unprotect($bytes, $null, [System.Security.Cryptography.DataProtectionScope]::CurrentUser)
    return [System.Text.Encoding]::UTF8.GetString($dec)
}

function Save-Cred($cred) {
    if (-not (Test-Path -LiteralPath $credDir)) {
        New-Item -ItemType Directory -Path $credDir -Force | Out-Null
    }
    $json = @{ client_id = $cred.client_id; secret = $cred.secret; server = $ServerBase } | ConvertTo-Json -Compress
    [System.IO.File]::WriteAllText($credFile, (Protect-Text $json), (New-Object System.Text.UTF8Encoding($false)))
}

function Load-Cred {
    $file = $credFile
    if (-not (Test-Path -LiteralPath $file)) {
        if (Test-Path -LiteralPath $legacyCredFile) { $file = $legacyCredFile } else { return $null }
    }
    try {
        $raw = [System.IO.File]::ReadAllText($file, [System.Text.Encoding]::UTF8)
        $obj = (Unprotect-Text $raw) | ConvertFrom-Json
        if ($obj.client_id -and $obj.secret) { return $obj }
    } catch { }
    return $null
}

function Get-MachineId {
    $guid = $env:COMPUTERNAME
    try {
        $guid = (Get-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Cryptography' -Name MachineGuid -ErrorAction Stop).MachineGuid
    } catch { }
    if ([string]::IsNullOrWhiteSpace($guid)) { $guid = $env:COMPUTERNAME }
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($guid.Trim().ToLowerInvariant() + '|' + $env:COMPUTERNAME.ToLowerInvariant())
    $sha = [System.Security.Cryptography.SHA256]::Create()
    $hash = $sha.ComputeHash($bytes)
    return (($hash | ForEach-Object { $_.ToString('x2') }) -join '').Substring(0, 32)
}

function Register-Device {
    $body = @{
        hostname = $env:COMPUTERNAME
        username = ($env:USERDOMAIN + '\' + $env:USERNAME)
        os = [System.Environment]::OSVersion.VersionString
        label = $env:COMPUTERNAME
        machine_id = (Get-MachineId)
    } | ConvertTo-Json -Compress
    $r = Invoke-RestMethod -Method Post -Uri ($ServerBase + '/api/device/register') -ContentType 'application/json' -Body $body -TimeoutSec 20
    return [pscustomobject]@{ client_id = $r.client_id; secret = $r.secret; server = $ServerBase }
}

function Get-DeviceStatus($cred) {
    $u = $ServerBase + '/api/device/status?client_id=' + [System.Uri]::EscapeDataString($cred.client_id) + '&secret=' + [System.Uri]::EscapeDataString($cred.secret)
    return Invoke-RestMethod -Method Get -Uri $u -TimeoutSec 20
}

function Update-WorkBuddyConfig([string]$mcpUrl) {
    if (-not (Test-Path -LiteralPath $wbDir)) {
        New-Item -ItemType Directory -Path $wbDir -Force | Out-Null
    }
    $obj = $null
    if (Test-Path -LiteralPath $wbFile) {
        $bak = $wbFile + '.bak_deskops'
        if (-not (Test-Path -LiteralPath $bak)) {
            Copy-Item -LiteralPath $wbFile -Destination $bak -Force
        }
        $raw = [System.IO.File]::ReadAllText($wbFile, [System.Text.Encoding]::UTF8)
        if (-not [string]::IsNullOrWhiteSpace($raw)) {
            try {
                $obj = $raw | ConvertFrom-Json
            } catch {
                throw ('WorkBuddy 配置文件不是合法 JSON：' + $wbFile)
            }
        }
    }
    if ($null -eq $obj) { $obj = New-Object PSObject }
    if ($null -eq $obj.PSObject.Properties['mcpServers']) {
        $obj | Add-Member -NotePropertyName 'mcpServers' -NotePropertyValue (New-Object PSObject)
    }
    $servers = $obj.mcpServers
    if ($null -eq $servers) {
        $servers = New-Object PSObject
        $obj.mcpServers = $servers
    }
    # 清理旧品牌 Key，避免同一服务重复出现
    foreach ($oldName in @('云枢桌面运维', $BrandName)) {
        if ($null -ne $servers.PSObject.Properties[$oldName]) {
            $servers.PSObject.Properties.Remove($oldName)
        }
    }
    $servers | Add-Member -NotePropertyName $BrandName -NotePropertyValue ([pscustomobject]@{ url = $mcpUrl })
    $json = $obj | ConvertTo-Json -Depth 20
    [System.IO.File]::WriteAllText($wbFile, $json, (New-Object System.Text.UTF8Encoding($false)))
}

Write-Host ''
Write-Host '=============================================='
Write-Host (' ' + $BrandName + ' MCP · 本机认证接入')
Write-Host '=============================================='

$cred = $null
if (-not $ForceRegister) {
    $cred = Load-Cred
    if ($null -ne $cred -and $cred.server -ne $ServerBase) { $cred = $null }
}

if ($null -eq $cred) {
    try {
        $cred = Register-Device
        Save-Cred $cred
    } catch {
        $detail = $_.Exception.Message
        try {
            if ($_.ErrorDetails -and $_.ErrorDetails.Message) {
                $ej = $_.ErrorDetails.Message | ConvertFrom-Json
                if ($ej.error) { $detail = [string]$ej.error }
            }
        } catch { }
        Write-Host ('提交电脑认证失败：' + $detail)
        Write-Host ('请确认本机可以访问 ' + $ServerBase + ' 后重试。')
        exit 7
    }
    Write-Host ('已提交本机认证申请，认证编号：' + $cred.client_id)
} else {
    Write-Host ('检测到本机已有认证记录：' + $cred.client_id)
}

Write-Host ''
Write-Host ('管理员后台：' + $ServerBase + '/admin')
Write-Host ('请管理员打开后台，在「电脑 MCP 授权」里找到本机并点击「授权通过」...')
Write-Host ''

$deadline = (Get-Date).AddSeconds($WaitSeconds)
$mcpUrl = ''
$lastStatus = ''
while ($true) {
    try {
        $st = Get-DeviceStatus $cred
    } catch {
        Write-Host ('查询认证状态失败：' + $_.Exception.Message)
        Start-Sleep -Seconds 3
        if ((Get-Date) -gt $deadline) { exit 4 }
        continue
    }
    $status = [string]$st.status
    if ($status -ne $lastStatus) {
        $lastStatus = $status
        if ($status -eq 'pending') {
            Write-Host '状态：等待管理员授权（后台会自动刷新，授权后本机自动完成配置）...'
        }
    }
    if ($status -eq 'authorized') {
        $mcpUrl = [string]$st.mcp_url
        break
    }
    if ($status -eq 'rejected') {
        Write-Host '本次电脑认证申请已被管理员拒绝。如需重新申请，请联系管理员或重新运行本脚本。'
        exit 2
    }
    if ($status -eq 'revoked') {
        Write-Host '本机授权已被管理员吊销。请联系管理员在后台重新授权或重新运行本脚本提交认证。'
        exit 3
    }
    if ($status -eq 'blacklisted') {
        Write-Host '本机已被管理员列入黑名单，禁止接入。请联系管理员解除后再试。'
        exit 7
    }
    if ((Get-Date) -gt $deadline) {
        Write-Host '等待管理员授权超时。请管理员在后台授权后，重新运行本脚本即可完成配置。'
        exit 4
    }
    Start-Sleep -Seconds 3
}

if ([string]::IsNullOrWhiteSpace($mcpUrl)) {
    Write-Host '服务端未返回 MCP 地址，请联系管理员检查后台配置。'
    exit 5
}

try {
    Update-WorkBuddyConfig $mcpUrl
} catch {
    Write-Host ('写入 WorkBuddy 配置失败：' + $_.Exception.Message)
    exit 6
}

Write-Host ''
Write-Host '本机已通过电脑认证，WorkBuddy MCP 配置已自动写入：'
Write-Host ('  ' + $wbFile)
Write-Host ('请完全退出并重新打开 WorkBuddy，使「' + $BrandName + '」MCP 生效。')
Write-Host ''
exit 0