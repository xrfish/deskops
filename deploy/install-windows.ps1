# DeskOps (云枢桌面运维) | Copyright (c) 2026 xrfish | MIT License
# 云枢桌面运维（DeskOps）· Windows 服务端一键部署 / 升级脚本
# 以管理员身份运行（PowerShell 7 或 Windows PowerShell 5.1）：
#   powershell -ExecutionPolicy Bypass -File deploy\install-windows.ps1 -ServerUrl "http://YOUR_SERVER_IP:8095"
param(
  [string]$ServerUrl = "",
  [int]$Port = 8095,
  [string]$InstallDir = "C:\DeskOpsServer",
  [string]$AdminPassword = "",
  [string]$McpToken = "",
  [string]$DnsServers = "",
  [string]$TestDomains = "",
  [string]$TaskName = "DeskOpsServer"
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
if (-not (Test-Path (Join-Path $root "server\app.py"))) { throw "请在部署包根目录执行本脚本" }
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw "请以管理员身份运行" }
$py = (Get-Command python -ErrorAction SilentlyContinue).Source
if (-not $py) { throw "未检测到 Python 3，请先安装 Python 3.10+" }

New-Item -ItemType Directory -Force -Path $InstallDir, (Join-Path $InstallDir "data"), (Join-Path $InstallDir "logs"), (Join-Path $InstallDir "templates"), (Join-Path $InstallDir "brand"), (Join-Path $InstallDir "builds") | Out-Null

Write-Host "[1/5] 复制服务端文件到 $InstallDir"
Copy-Item (Join-Path $root "server\app.py") $InstallDir -Force
Copy-Item (Join-Path $root "server\admin.html") $InstallDir -Force
Copy-Item (Join-Path $root "server\requirements.txt") $InstallDir -Force
foreach ($f in @("manage.py", "Register-DeskOpsMcp.ps1")) {
  $src = Join-Path $root "server\$f"
  if (Test-Path $src) { Copy-Item $src $InstallDir -Force }
}
if (Test-Path (Join-Path $root "brand\icon.png")) { Copy-Item (Join-Path $root "brand\icon.png") (Join-Path $InstallDir "brand\icon.png") -Force }
foreach ($f in @("DeskOpsAgent.exe", "DeskOpsAdmin.exe")) {
  $src = Join-Path $root "server\templates\$f"
  if (Test-Path $src) { Copy-Item $src (Join-Path $InstallDir "templates\$f") -Force }
}

Write-Host "[2/5] 准备 Python 虚拟环境"
$venvPy = Join-Path $InstallDir ".venv\Scripts\python.exe"
if (-not (Test-Path $venvPy)) { & $py -m venv (Join-Path $InstallDir ".venv") }
& $venvPy -m pip install -q --upgrade pip | Out-Null
& $venvPy -m pip install -q -r (Join-Path $InstallDir "requirements.txt")

Write-Host "[3/5] 写入 / 合并配置"
$cfgPath = Join-Path $InstallDir "config.json"
$cfg = @{}
if (Test-Path $cfgPath) {
  try { $cfg = Get-Content $cfgPath -Raw -Encoding UTF8 | ConvertFrom-Json -AsHashtable } catch { $cfg = @{} }
}
if (-not $cfg.ContainsKey("host")) { $cfg["host"] = "0.0.0.0" }
$cfg["port"] = $Port
if (-not $ServerUrl) { $ServerUrl = [string]$cfg["public_base_url"] }
if (-not $ServerUrl) {
  $ip = "127.0.0.1"
  try {
    $c = New-Object System.Net.Sockets.UdpClient
    $c.Connect("8.8.8.8", 80)
    $ip = $c.Client.LocalEndPoint.Address.ToString()
    $c.Close()
  } catch { }
  $ServerUrl = "http://${ip}:${Port}"
}
$cfg["public_base_url"] = $ServerUrl.TrimEnd("/")
if (-not $cfg["admin_user"]) { $cfg["admin_user"] = "admin" }
if ($AdminPassword) { $cfg["admin_password"] = $AdminPassword }
elseif (-not $cfg["admin_password"]) {
  $rnd = -join ((48..57) + (65..90) + (97..122) | Get-Random -Count 12 | ForEach-Object { [char]$_ })
  $cfg["admin_password"] = "Ops@$rnd"
}
if ($McpToken) { $cfg["mcp_token"] = $McpToken }
elseif (-not $cfg["mcp_token"]) {
  $rnd2 = -join ((48..57) + (65..90) + (97..122) | Get-Random -Count 32 | ForEach-Object { [char]$_ })
  $cfg["mcp_token"] = "deskops_$rnd2"
}
if ($DnsServers) { $cfg["dns_servers"] = @($DnsServers.Split(",") | ForEach-Object { $_.Trim() } | Where-Object { $_ }) }
if ($TestDomains) { $cfg["test_domains"] = @($TestDomains.Split(",") | ForEach-Object { $_.Trim() } | Where-Object { $_ }) }
$cfg | ConvertTo-Json -Depth 6 | Set-Content -Path $cfgPath -Encoding UTF8

Write-Host "[4/5] 注册开机启动任务（计划任务，SYSTEM 随开机运行）"
$action = New-ScheduledTaskAction -Execute $venvPy -Argument "`"$(Join-Path $InstallDir 'app.py')`"" -WorkingDirectory $InstallDir
$trigger = New-ScheduledTaskTrigger -AtStartup
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1) -ExecutionTimeLimit (New-TimeSpan -Days 0)
$taskPrincipal = New-ScheduledTaskPrincipal -UserId "SYSTEM" -LogonType ServiceAccount -RunLevel Highest
Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger -Settings $settings -Principal $taskPrincipal -Force | Out-Null
Start-ScheduledTask -TaskName $TaskName

Write-Host "[5/5] 等待服务就绪并输出信息"
$healthy = $false
for ($i = 0; $i -lt 30; $i++) {
  try {
    $r = Invoke-WebRequest -Uri "http://127.0.0.1:$Port/health" -UseBasicParsing -TimeoutSec 2
    Write-Host "健康检查：$($r.Content)"
    $healthy = $true
    break
  } catch { Start-Sleep -Seconds 1 }
}
if (-not $healthy) { Write-Warning "30 秒内未通过健康检查，请查看 $InstallDir\logs 或计划任务状态" }
Write-Host ""
Write-Host "部署完成："
Write-Host "  管理后台：$($cfg['public_base_url'])/admin"
Write-Host "  管理员账号：$($cfg['admin_user'])"
Write-Host "  管理员密码：$($cfg['admin_password'])"
Write-Host "  主 MCP Token：$($cfg['mcp_token'])"
Write-Host "  防火墙提示：若外部无法访问，请在 Windows 防火墙放行 TCP $Port"
Write-Host "  日志目录：$(Join-Path $InstallDir 'logs')"