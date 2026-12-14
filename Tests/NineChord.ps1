# Windows 上对实际发行目录运行。只向测试进程发送虚构消息。
param([Parameter(Mandatory)][string]$AppDirectory,[Parameter(Mandatory)][string]$OutputDirectory)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$base=(Resolve-Path -LiteralPath $AppDirectory).Path
$exe=Join-Path $base NineChord.exe
$folder=[IO.Directory]::CreateDirectory((Join-Path $OutputDirectory ('独立运行 '+[guid]::NewGuid().ToString('N')))).FullName
Write-Output "测试目录 $folder"
$homeDir=Join-Path $folder '首次运行'
$config=Join-Path $homeDir clients.json
$mock=Join-Path $folder '离线 客户端.exe'
$csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /codepage:65001 /target:exe /reference:System.Web.Extensions.dll "/out:$mock" (Join-Path $PSScriptRoot NineChordFixture.cs)
if($LASTEXITCODE){throw '离线进程编译失败'}
$script:checks=0
function Assert-Release([bool]$result,[string]$name){
    if(!$result){throw "未通过 $name"}
    $script:checks++
    Write-Output "通过 $name"
}
function Wait-Release([scriptblock]$condition,[string]$name){
    $clock=[Diagnostics.Stopwatch]::StartNew()
    do{
        if(&$condition){return}
        if($script:app.HasExited){throw "程序已提前退出，退出码 $($script:app.ExitCode)"}
        Start-Sleep -Milliseconds 120
    }while($clock.Elapsed.TotalSeconds -lt 15)
    throw "等待超时 $name"
}
function Find-Control([string]$value,[switch]$ByName){
    $prop=if($ByName){[Windows.Automation.AutomationElement]::NameProperty}else{[Windows.Automation.AutomationElement]::AutomationIdProperty}
    $cond=[Windows.Automation.PropertyCondition]::new($prop,$value)
    $script:main.FindFirst([Windows.Automation.TreeScope]::Descendants,$cond)
}
function Press-Control($element){
    $element.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
}
function Set-Control($element,$value){
    $element.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($value)
}
function Get-PromptText{
    (Find-Control Prompt).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
}
function Start-Release{
    $script:app=Start-Process -FilePath $exe -PassThru -WorkingDirectory $folder -WindowStyle Hidden -Environment @{
        NINECHORD_HOME=$homeDir;NINECHORD_TEST_OUT=$folder;DOTNET_ROOT="$folder\没有共享运行时";DOTNET_MULTILEVEL_LOOKUP='0'
        AIW_STUDIO=$null;AIW_STUDIO_CHANNEL=$null
    }
    Wait-Release {$script:app.Refresh();$script:app.MainWindowHandle -ne 0} '主窗口'
    $script:main=[Windows.Automation.AutomationElement]::FromHandle($script:app.MainWindowHandle)
    Wait-Release {$null -ne (Find-Control Prompt)} '输入框'
    Assert-Release ($script:app.MainWindowTitle -eq 'NineChord · 九弦') '独立主窗口标题'
}
function Close-Release{
    if($script:app -and !$script:app.HasExited){
        if(!$script:app.CloseMainWindow() -or !$script:app.WaitForExit(6500)){throw '未正常关闭独立测试窗口'}
        Assert-Release ($script:app.ExitCode -eq 0) '独立窗口正常退出'
    }
}
function Send-Release([string]$message,[string]$expected){
    Set-Control (Find-Control Prompt) $message
    Press-Control (Find-Control Send)
    try{
        Wait-Release { (Find-Control Notice).Current.Name -like $expected -and (Find-Control Send).Current.Name -eq '发送' } $message
    }catch{
        Write-Output ("工作台提示 "+(Find-Control Notice).Current.Name)
        throw
    }
}
try{
    Start-Release
    $initial=Get-Content -LiteralPath $config -Raw |ConvertFrom-Json
    Assert-Release (@($initial.psobject.Properties).Count -eq 3 -and -not ($initial.codex.path+$initial.claude.path+$initial.agy.path)) '空白配置初始化'
    $loaded=@($script:app.Modules|Where-Object ModuleName -in 'coreclr.dll','hostfxr.dll','NineChord.dll','PresentationFramework.dll')
    Assert-Release ($loaded.Count -ge 3 -and !($loaded|Where-Object {!$_.FileName.StartsWith($base+'\',[StringComparison]::OrdinalIgnoreCase)})) '实际加载包内的桌面运行时'
    Send-Release '@codex 本地测试' '*配置 CLI*'
    Assert-Release ((Get-PromptText) -eq '@codex 本地测试') '无 CLI 时保留原草稿'
    Press-Control (Find-Control Protection)
    Wait-Release {$null -ne (Find-Control 'codex.exe 路径' -ByName)} 'CLI 配置对话框'
    $invalid=Join-Path $folder '模拟.cmd'
    Set-Content -LiteralPath $invalid -Value '只用于校验，不能执行'
    Set-Control (Find-Control 'codex.exe 路径' -ByName) $invalid
    Press-Control (Find-Control '保存' -ByName)
    Wait-Release {$null -ne (Find-Control 'codex 需要有效的本机 .exe 完整路径，请重新选择或留空' -ByName)} '拒绝脚本入口'
    Assert-Release ((Get-Content -LiteralPath $config -Raw|ConvertFrom-Json).codex.path -eq '') '拒绝无效路径且不覆盖配置'
    $invalid=Join-Path $folder '无效.exe'
    Set-Content -LiteralPath $invalid -Value '无效文件头'
    Set-Control (Find-Control 'codex.exe 路径' -ByName) $invalid
    Press-Control (Find-Control '保存' -ByName)
    Start-Sleep -Milliseconds 300
    Assert-Release ($null -ne (Find-Control 'codex.exe 路径' -ByName) -and (Get-Content -LiteralPath $config -Raw|ConvertFrom-Json).codex.path -eq '') '拒绝改名为 exe 的文本'
    foreach($key in 'codex','claude','agy'){Set-Control (Find-Control "$key.exe 路径" -ByName) $mock}
    Press-Control (Find-Control '保存' -ByName)
    Wait-Release {(Find-Control Notice).Current.Name -like '已保存 CLI*'} '保存 CLI'
    $data=Get-Content -LiteralPath $config -Raw|ConvertFrom-Json -AsHashtable
    Assert-Release ($data.codex.path -eq $mock -and $data.claude.path -eq $mock -and $data.agy.path -eq $mock) '界面保存含中文和空格的路径'
    Close-Release
    $data.codex.models['GPT-6.3Astra']='fixture-model'
    $data|ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $config -Encoding utf8
    Start-Release
    Assert-Release ((Get-PromptText) -eq '@codex 本地测试') '首次重启恢复草稿'
    foreach($target in 'codex','claude','gemini'){
        Send-Release "@$target 独立问答" '已直接回复*'
        $expected=@{codex='codex-override';claude='claude';gemini='agy'}[$target]
        Assert-Release (Test-Path -LiteralPath "$folder\$expected.ok") "$target 实际进程收发和只读参数"
    }
    Send-Release '@codex @claude 写两条独立建议' '本轮结束*'
    Assert-Release ((Test-Path -LiteralPath "$folder\planner.ok") -and (Test-Path -LiteralPath "$folder\codex-team.ok") -and (Test-Path -LiteralPath "$folder\claude-team.ok")) '指挥分工、两位成员进程及自带团队命令'
    Send-Release '@claude 模拟故障' '未能继续对话*'
    Assert-Release (!$script:app.HasExited) 'CLI 非零退出后界面可用'
    Set-Control (Find-Control Prompt) '未发送的草稿-12345'
    Close-Release
    $sessions=@(Get-ChildItem -LiteralPath "$homeDir\Sessions" -File -Filter '*.chat')
    Assert-Release ($sessions.Count -eq 1) '会话落盘'
    $bytes=[IO.File]::ReadAllBytes($sessions[0].FullName)
    $plain=[Security.Cryptography.ProtectedData]::Unprotect($bytes,[Text.Encoding]::UTF8.GetBytes('NineChord.Studio.v1'),[Security.Cryptography.DataProtectionScope]::CurrentUser)
    $chat=[Text.Encoding]::UTF8.GetString($plain)|ConvertFrom-Json
    Assert-Release ($chat.Draft -eq '未发送的草稿-12345' -and $chat.Records.Text -contains '离线回声-claude' -and $chat.Records.Text -contains '离线回声-agy' -and $chat.Records.Text -contains '离线回声-codex') 'DPAPI 解密后含对应回复及新草稿'
    Start-Release
    Assert-Release ((Get-PromptText) -eq $chat.Draft) '再次重启恢复会话'
    Close-Release
    $homeDir=[IO.Directory]::CreateDirectory((Join-Path $folder '单成员')).FullName
    $config=Join-Path $homeDir clients.json
    @{claude=@{path=$mock;models=@{}}}|ConvertTo-Json -Depth 4|Set-Content -LiteralPath $config -Encoding utf8
    Start-Release
    Assert-Release ((Find-Control 'Claude 已选择' -ByName) -and (Find-Control 'Codex 未选择' -ByName)) '首次只配置一个 CLI 时选择对应成员'
    Send-Release '@claude 单成员' '已直接回复*'
    Assert-Release ((Find-Control Notice).Current.Name -like '已直接回复*') '只有一个 CLI 时可直接提问'
    Close-Release
    Set-Content -LiteralPath $config -Value '{' -Encoding utf8 -NoNewline
    Start-Release
    Wait-Release {(Find-Control Notice).Current.Name -like '*无法读取 clients.json*'} '提示配置已损坏'
    Assert-Release ((Get-Content -LiteralPath $config -Raw) -eq '{') '损坏的配置保留原样'
    Close-Release
    Write-Output "共通过 $script:checks 项独立运行检查"
}finally{
    if($script:app -and !$script:app.HasExited){
        [void]$script:app.CloseMainWindow()
        if(!$script:app.WaitForExit(2500)){$script:app.Kill($true)}
    }
}
