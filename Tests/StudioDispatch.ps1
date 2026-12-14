param([Parameter(Mandatory)][string]$AssemblyPath,[Parameter(Mandatory)][string]$OutputDirectory,[string]$ReplayPlan='')
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework
$asm=[Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $AssemblyPath).Path)
$flags=[Reflection.BindingFlags]'Instance,Static,Public,NonPublic'
$folder=[IO.Directory]::CreateDirectory((Join-Path $OutputDirectory ('调度-'+[Guid]::NewGuid().ToString('N')))).FullName
Write-Output "测试目录 $folder"
if($asm.GetName().Name -eq 'NineChord'){
    $env:NINECHORD_HOME=[IO.Directory]::CreateDirectory((Join-Path $folder '独立配置')).FullName
    # 入口只接受有效程序。实际调用由下面的隔离进程夹具接管。
    $local=@{path=(Join-Path ([Environment]::SystemDirectory) 'where.exe');models=@{}}
    @{codex=$local;claude=$local;agy=$local}|ConvertTo-Json -Depth 4|Set-Content -LiteralPath (Join-Path $env:NINECHORD_HOME clients.json) -Encoding utf8
    $asm.GetType('AIWorkspace.Clients').GetMethod('Load',$flags).Invoke($null,@())
}
$references=@((Get-ChildItem -LiteralPath "$PSHOME\ref" -Filter '*.dll').FullName)+@($asm.Location)
$compiler=if($asm.GetName().Name -eq 'NineChord'){@{CompilerOptions='/define:NINECHORD'}}else{@{}}
Add-Type @compiler -Path (Join-Path $PSScriptRoot 'StudioDispatchFixture.cs') -ReferencedAssemblies $references -IgnoreWarnings -WarningAction SilentlyContinue
$context=[Windows.Threading.DispatcherSynchronizationContext]::new([Windows.Threading.Dispatcher]::CurrentDispatcher)
[Threading.SynchronizationContext]::SetSynchronizationContext($context)
$script:checks=0
function Assert-Dispatch([bool]$condition,[string]$name){
    if(!$condition){throw "未通过 $name"}
    $script:checks++
    Write-Output "通过 $name"
}
function Get-FieldValue([string]$name){return ,$page.GetType().GetField($name,$flags).GetValue($page)}
function Set-FieldValue([string]$name,$value){$page.GetType().GetField($name,$flags).SetValue($page,$value)}
function Invoke-PageMethod([string]$name,[object[]]$values=@()){
    $page.GetType().GetMethod($name,$flags).Invoke($page,$values)
}
function Wait-Dispatch([scriptblock]$ready,[string]$step){
    $watch=[Diagnostics.Stopwatch]::StartNew()
    while(!(& $ready)){
        if($watch.Elapsed.TotalSeconds -gt 12){
            $desc=($doc.Records|ForEach-Object {"$($_.Key) $($_.Status) $($_.ErrorCode)"}) -join ' / '
            throw "等待超时 $step，$((Get-FieldValue Notice).Text) $desc"
        }
        $frame=[Windows.Threading.DispatcherFrame]::new()
        $timer=[Windows.Threading.DispatcherTimer]::new()
        $timer.Interval=[timespan]::FromMilliseconds(12)
        $timer.add_Tick({$timer.Stop();$frame.Continue=$false})
        $timer.Start()
        [Windows.Threading.Dispatcher]::PushFrame($frame)
    }
}
function Wait-Worker([string]$name){Wait-Dispatch {$fake.Gates.ContainsKey($name)} $name}
function Complete-Worker([string]$name,[string]$message="成功交付 $name"){
    if(!$fake.Gates[$name].TrySetResult($message)){throw "成员未启动或重复完成 $name"}
}
function New-Fixture([string]$plan,[bool]$edit=$false,[object]$restored=$null){
    $script:fake=[StudioDispatchFixture]::new($folder)
    $fake.Plan=$plan
    $hostControl=[Runtime.CompilerServices.RuntimeHelpers]::GetUninitializedObject($asm.GetType('AIWorkspace.StudioWorkspace'))
    $script:doc=if($null -eq $restored){[Activator]::CreateInstance($asm.GetType('AIWorkspace.StudioChat'))}else{$restored}
    $doc.Project=[IO.Directory]::CreateDirectory([IO.Path]::Combine($folder,"协作测试")).FullName
    if($edit){$doc.EditForProject=$doc.Project}
    $script:page=$asm.GetType('AIWorkspace.StudioPage').GetConstructors($flags)[0].Invoke(@($hostControl,$doc))
    $fake.Attach($page)
    if($asm.GetName().Name -eq 'AIWorkspace'){
        $service=$asm.GetType('AIWorkspace.StudioQuotaRefresh').GetConstructors($flags)[0]
        $quota=$fake.Quota
        $source=$service.Invoke(@($quota,[Collections.Generic.Dictionary[string,AIWorkspace.AccountQuotaInfo]]::new(),[IO.Path]::Combine($folder,'模拟额度.log')))
        Set-FieldValue quotaSource $source
    }
    Set-FieldValue leadAlias 'GPT-6.3Astra'
    Set-FieldValue reviewAlias ''
    foreach($k in 'relay','quotaChoice','discuss','delegateSmall'){Set-FieldValue $k $false}
    $enabled=Get-FieldValue enabled
    $enabled.Clear()
    foreach($k in 'codex','claude','agy'){[void]$enabled.Add($k)}
}
function Save-DispatchView{
    (Get-FieldValue Backdrop).Source=$null
    (Get-FieldValue Network).Text='离线测试'
    Invoke-PageMethod RefreshUsage
    $page.Measure([Windows.Size]::new(1220,800))
    $page.Arrange([Windows.Rect]::new(0,0,1220,800))
    $page.UpdateLayout()
    (Get-FieldValue Timeline).ScrollToBottom()
    $page.UpdateLayout()
    $target=[Windows.Media.Imaging.RenderTargetBitmap]::new(1220,800,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $target.Render($page)
    $png=[Windows.Media.Imaging.PngBitmapEncoder]::new()
    $png.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($target))
    $stream=[IO.File]::Create([IO.Path]::Combine($folder,'插话与并行.png'))
    try{$png.Save($stream)}finally{$stream.Dispose()}
}
function Send-Dispatch([string]$message){
    (Get-FieldValue Prompt).Text=$message
    Invoke-PageMethod SubmitAsync @( $false )
}
function Submit-Extra([string]$message){
    $before=@($doc.Queue | ForEach-Object Id)
    $task=Send-Dispatch $message
    if(!$task.IsCompletedSuccessfully){throw '运行中发送阻塞'}
    $added=@($doc.Queue | Where-Object {$_.Id -notin $before})
    if($added.Count -gt 1){throw '单条消息重复入队'}
    if($added.Count -eq 1){
        $transfer=Invoke-PageMethod SendQueuedNowAsync @($added[0].Id)
        if(!$transfer.IsCompletedSuccessfully){throw '直接发送阻塞'}
    }
}
function End-Fixture{
    Wait-Dispatch {$main.IsCompleted} '整轮收尾'
    $null=$main.GetAwaiter().GetResult()
    Assert-Dispatch (!(Get-FieldValue busy) -and $null -eq (Get-FieldValue room) -and (Get-FieldValue memberStops).Count -eq 0 -and (Get-FieldValue executing).Count -eq 0) '退出后无残留任务和团队通道'
    Invoke-PageMethod Shutdown
}
$plan='{"mode":"work","assignments":[{"slot":1,"stage":"backend","effort":"high","job":"第一项","after":[]},{"slot":2,"stage":"frontend","effort":"high","job":"第二项","after":[]},{"slot":3,"stage":"localization","effort":"high","job":"第三项","after":[1]}]}'
New-Fixture $plan $true
$fake.Processes=$true
$main=Send-Dispatch '检查前后端联调和本地化'
Wait-Worker 'codex1'
Wait-Worker 'claude1'
Assert-Dispatch ((Get-FieldValue TeamSummary).Text.Contains('2 人并行') -and !$fake.Calls.ContainsKey('agy')) '两个独立进程同时存活，第三位等待第一位'
$team=Get-FieldValue room
function Invoke-TeamClaim([int]$index){
    $team.GetType().GetMethod('Handle',$flags).Invoke($team,@($index,[string[]]@('claim',$sample)))|ConvertFrom-Json
}
function Test-Channel([string]$key){
    $team.GetType().GetMethod('Current',$flags).Invoke($team,(,$fake.Channels[$key]))
}
$sample=Join-Path $doc.Project '样例.cs'
$claim=Invoke-TeamClaim 0
Assert-Dispatch ($claim.ok -and !(Invoke-TeamClaim 1).ok) '同一文件只允许一位负责人'
Submit-Extra '现在进度如何'
Wait-Dispatch {$doc.Records.Text -contains '正在并行执行'} '指挥直接答复'
Assert-Dispatch (!$fake.Times.ContainsKey('codex1 退出') -and !$fake.Times.ContainsKey('claude1 退出')) '指挥已直接回复，两个执行进程仍在运行'
Submit-Extra '第三项加上边界样例'
Wait-Dispatch {((Get-FieldValue RoutingStatus).Text -like '*等待前置*')} '等待前置'
Submit-Extra '第一项改为绿色'
Assert-Dispatch ((Get-FieldValue Prompt).Text -eq '' -and $doc.Queue.Count -eq 0) '直接发送后输入框可用，待发队列已出队'
Submit-Extra '第一项改为绿色'
Wait-Worker 'codex2'
Assert-Dispatch ($doc.Queue.Count -eq 0 -and $fake.Calls['指挥'] -eq 3 -and $fake.Times['codex1 退出'] -le $fake.Times['codex2 收到']) '重复提交合并，等待目标旧进程退出后才重派'
Assert-Dispatch ($fake.Inputs['codex2'].Contains('第一项改为绿色') -and $fake.Inputs['codex2'].Contains('已查样例文件') -and $fake.Inputs['codex2'].Contains('改用新规则') -and !$fake.Inputs['codex2'].Contains('第三项加上边界样例')) '重派携带上下文和新要求，未错发第三项的任务'
Assert-Dispatch (!(Test-Channel 'codex1') -and (Test-Channel 'codex2') -and (Invoke-TeamClaim 1).ok) '旧团队地址作废，临时文件登记释放'
Assert-Dispatch (!$fake.Times.ContainsKey('claude1 退出') -and $fake.Calls['claude'] -eq 1) '无关成员未取消或重启'
Save-DispatchView
Complete-Worker 'codex2' '绿色已完成'
Wait-Worker 'agy1'
Assert-Dispatch ($fake.Times['agy1 启动'] -gt $fake.Times['codex2 退出'] -and !$fake.Times.ContainsKey('claude1 退出')) '第一位完成即放行第三位，未等待第二位'
Assert-Dispatch ($fake.Inputs['agy1'].Contains('绿色已完成') -and $fake.Inputs['agy1'].Contains('第三项加上边界样例') -and !$fake.Inputs['agy1'].Contains('旧结果禁止进入上下文')) '下游仅取最新交付，未开工补充合并一次'
Complete-Worker 'agy1'
Complete-Worker 'claude1'
End-Fixture
Assert-Dispatch ($fake.Calls['agy'] -eq 1 -and !$fake.Backup.Contains('旧结果禁止进入上下文') -and $fake.Backup.Length -gt 100) '旧响应没有写入会话'

New-Fixture $plan $true
$fake.Processes=$true
$fake.HoldDecision=$true
$main=Send-Dispatch '并行修改两项，第三项只取第一项的交付'
Wait-Worker codex1
Wait-Worker claude1
Submit-Extra '@gpt 第一项改用新版字段'
Wait-Worker 指挥1
Complete-Worker codex1 '过期交付甲'
Wait-Dispatch {$fake.Times.ContainsKey('codex1 退出')} '上游先于指挥返回'
# 保持界面调度，给旧实现足够时间完成检查并提前启动下游。
$delay=[Diagnostics.Stopwatch]::StartNew()
Wait-Dispatch {$delay.ElapsedMilliseconds -ge 550} '延迟指挥决定'
Assert-Dispatch (!$fake.Calls.ContainsKey('检查') -and !$fake.Calls.ContainsKey('agy') -and !$fake.Times.ContainsKey('claude1 退出')) '点名上游的决定尚未返回，旧交付不能进入检查或下游，无关进程继续'
Complete-Worker 指挥1 '{"action":"restart","targets":[1],"detail":"重新交付接口"}'
Wait-Worker codex2
Assert-Dispatch ($fake.Times['codex1 退出'] -lt $fake.Times['指挥1 退出'] -and $fake.Inputs['codex2'].Contains('第一项改用新版字段') -and !$fake.Calls.ContainsKey('agy')) '迟到的修改决定落实到原成员，交接继续等待'
Complete-Worker codex2 '最新交付乙'
Wait-Worker agy1
Assert-Dispatch ($fake.Inputs['检查1'].Contains('最新交付乙') -and !$fake.Inputs['检查1'].Contains('过期交付甲') -and $fake.Inputs['agy1'].Contains('最新交付乙') -and !$fake.Inputs['agy1'].Contains('过期交付甲') -and !$fake.Inputs['agy1'].Contains('第一项改用新版字段')) '检查和下游只收到最新交付，不转发单独点名原文'
Assert-Dispatch ($fake.Times['agy1 收到'] -gt $fake.Times['codex2 退出'] -and !$fake.Times.ContainsKey('claude1 退出') -and $fake.Calls['claude'] -eq 1) '下游只等最新上游交付，无关成员未重启'
Complete-Worker agy1
Complete-Worker claude1
End-Fixture

New-Fixture $plan
$fake.HoldDecision=$true
$main=Send-Dispatch '检查点名等待的范围'
Wait-Worker codex1
Wait-Worker claude1
Submit-Extra '@claude 进度怎么样'
Wait-Worker 指挥1
Complete-Worker codex1 '第一项已交付'
Wait-Worker agy1
Assert-Dispatch (!$fake.Times.ContainsKey('指挥1 退出') -and $fake.Inputs['agy1'].Contains('第一项已交付')) '点名第二位的待定消息不会阻塞第一位向第三位交接'
Complete-Worker 指挥1 '{"action":"reply","targets":[],"detail":"第二项还在进行"}'
Complete-Worker agy1
Complete-Worker claude1
End-Fixture

New-Fixture $plan $true
$fake.HoldInspection=$true
$fake.HoldDecision=$true
$main=Send-Dispatch '交接检查先于指挥决定结束'
Wait-Worker codex1
Wait-Worker claude1
Complete-Worker codex1 '已交付接口'
Wait-Worker 检查1
Submit-Extra '@gpt 补做一次核对'
Wait-Worker 指挥1
Submit-Extra '@gpt 现在进度如何'
Wait-Worker 指挥2
Complete-Worker 指挥2 '{"action":"reply","targets":[],"detail":"正在检查接口"}'
Wait-Dispatch {$doc.Records.Text -contains '正在检查接口'} '后发的进度询问先答复'
Complete-Worker 检查1 '{"decision":"pass","summary":"首轮检查通过","fixes":[]}'
Wait-Dispatch {$fake.Times.ContainsKey('检查1 退出') -and (Get-FieldValue inspecting).Count -eq 0} '首轮检查返回'
Assert-Dispatch (!$fake.Calls.ContainsKey('agy') -and !$fake.Times.ContainsKey('指挥1 退出')) '较晚的直接答复不能抹掉同一上游仍待判断的点名消息'
Complete-Worker 指挥1 '{"action":"queue","targets":[1],"detail":"再核对一次"}'
Wait-Worker codex2
Assert-Dispatch (!$fake.Calls.ContainsKey('agy') -and !$fake.Calls.ContainsKey('检查2')) '等待决定后还要等该决定追加的工作完成'
Complete-Worker codex2 '单独核对的回复'
Wait-Worker 检查2
$fake.HoldInspection=$false
Complete-Worker 检查2 '{"decision":"pass","summary":"补查通过","fixes":[]}'
Wait-Worker agy1
Assert-Dispatch ($fake.Inputs['agy1'].Contains('补查通过') -and !$fake.Inputs['agy1'].Contains('单独核对的回复') -and !$fake.Inputs['agy1'].Contains('首轮检查通过')) '只采用补查后的交接结论，点名追问仍保持私密'
Complete-Worker agy1
Complete-Worker claude1
End-Fixture

New-Fixture $plan
$fake.HoldDecision=$true
$main=Send-Dispatch '交付暂存时取消'
Wait-Worker codex1
Wait-Worker claude1
Submit-Extra '@gpt 请更换实现方式'
Wait-Worker 指挥1
Complete-Worker codex1
Wait-Dispatch {((Get-FieldValue TeamSummary).ToolTip -like '*等待指挥决定*')} '交付待定'
(Get-FieldValue run).Cancel()
End-Fixture
Assert-Dispatch ($fake.Times.ContainsKey('指挥1 取消') -and !$fake.Calls.ContainsKey('agy') -and $fake.Calls['codex'] -eq 1 -and (Get-FieldValue handoffDecisions).Count -eq 0) '等待决定期间取消整轮，清空等待且不交接或重派'

New-Fixture $plan
$fake.HoldDecision=$true
$main=Send-Dispatch '交接放行前收到点名询问'
Wait-Worker codex1
Wait-Worker claude1
$check=[Threading.Tasks.TaskCompletionSource[bool]]::new([Threading.Tasks.TaskCreationOptions]::RunContinuationsAsynchronously)
Set-FieldValue resumeCheck $check.Task
Complete-Worker codex1 '待放行的交付'
Wait-Dispatch {((Get-FieldValue TeamSummary).ToolTip -like '*已交付*')} '下游等待防护复核'
Submit-Extra '@gpt 需要再调整吗'
$check.SetResult($true)
Wait-Worker 指挥1
Assert-Dispatch (!$fake.Calls.ContainsKey('agy')) '防护复核期间发来的上游点名也要等指挥决定'
Complete-Worker 指挥1 '{"action":"reply","targets":[],"detail":"无需调整"}'
Wait-Worker agy1
Assert-Dispatch ($fake.Calls['codex'] -eq 1 -and $fake.Inputs['agy1'].Contains('待放行的交付') -and !$fake.Times.ContainsKey('claude1 退出')) '直接答复后按原交付放行，不额外派发上游'
Complete-Worker agy1
Complete-Worker claude1
End-Fixture

New-Fixture $plan
$main=Send-Dispatch '并行处理三个任务'
Wait-Worker 'codex1'
Wait-Worker 'claude1'
Submit-Extra '追加表格'
Wait-Dispatch {((Get-FieldValue RoutingStatus).Text -like '*等待执行*')} '默认排队'
Assert-Dispatch ($fake.Calls['codex'] -eq 1 -and !$fake.Times.ContainsKey('codex1 取消')) '默认排队不打断当前工作'
$backup=[Text.Json.JsonSerializer]::Deserialize($fake.Backup,$doc.GetType())
Submit-Extra '只转给第二位'
Wait-Dispatch {((Get-FieldValue RoutingStatus).Text -like '*指挥转交*')} '定向转交'
Complete-Worker 'codex1'
Wait-Worker 'codex2'
Assert-Dispatch (!$fake.Calls.ContainsKey('agy') -and $fake.Inputs['codex2'].Contains('追加表格') -and !$fake.Inputs['codex2'].Contains('只转给第二位')) '串接目标队列，前置补充完成前不交接'
Complete-Worker 'claude1'
Wait-Worker 'claude2'
Assert-Dispatch ($fake.Inputs['claude2'].Contains('只转给第二位') -and !$fake.Inputs['claude2'].Contains('追加表格')) '指挥决定转发给第二位'
Complete-Worker 'codex2' '追加的表格已完成'
Wait-Worker 'agy1'
Assert-Dispatch ($fake.Inputs['agy1'].Contains('追加的表格已完成') -and !$fake.Times.ContainsKey('claude2 退出')) '下游获得前置补充结果，无需等待其他追问'
Complete-Worker 'agy1'
Complete-Worker 'claude2'
End-Fixture
New-Fixture $plan $false $backup
Assert-Dispatch ((Get-FieldValue Prompt).Text -eq '追加表格' -and $fake.Calls.Count -eq 0) '未完成插话重启只恢复到草稿，不重复执行'
$null=Invoke-PageMethod Commit
Assert-Dispatch ($doc.Draft -eq '追加表格' -and @($doc.Records|Where-Object {$null -ne $_.PendingPictures}).Count -eq 0) '恢复后标记已清理，保存不重复追加'
Invoke-PageMethod Shutdown

New-Fixture $plan
$fake.HoldDecision=$true
$main=Send-Dispatch '并行处理'
Wait-Worker 'codex1'
Wait-Worker 'claude1'
Submit-Extra '要调整第一位'
Wait-Worker '指挥1'
Submit-Extra '请按新要求执行'
Wait-Worker '指挥2'
Complete-Worker '指挥2' '{"action":"restart","targets":[1],"detail":"执行第二条"}'
Wait-Dispatch {((Get-FieldValue RoutingStatus).Text -like '*前一条*')} '指挥回复乱序'
Assert-Dispatch (!$fake.Times.ContainsKey('codex1 取消')) '插话并发判断，后到的消息不抢先覆盖前一条'
Complete-Worker '指挥1' '{"action":"restart","targets":[1],"detail":"执行第一条"}'
Wait-Worker 'codex2'
Assert-Dispatch ($fake.Inputs['codex2'].Contains('执行第一条') -and $fake.Inputs['codex2'].Contains('执行第二条') -and $fake.Inputs['codex2'].IndexOf('执行第一条') -lt $fake.Inputs['codex2'].IndexOf('执行第二条')) '取消期间的连发指令按顺序合并'
Submit-Extra '单独停止前来的消息'
Wait-Worker '指挥3'
Submit-Extra '@gpt 停一下'
Complete-Worker '指挥3' '{"action":"restart","targets":[1],"detail":"迟到决定"}'
Complete-Worker 'claude1'
End-Fixture
Assert-Dispatch ($fake.Calls['codex'] -eq 2 -and !$fake.Calls.ContainsKey('agy') -and !$fake.Times.ContainsKey('claude1 取消')) '单独停止优先，迟到决定不能复活成员，受阻下游不执行'

New-Fixture $plan
$fake.HoldPlan=$true
$main=Send-Dispatch '最初分工'
Wait-Worker '分工1'
Submit-Extra '补一项文案检查'
Wait-Worker 'codex1'
Wait-Worker 'claude1'
Assert-Dispatch ($fake.Times.ContainsKey('分工1 取消') -and $fake.Inputs['分工2'].Contains('补一项文案检查') -and $fake.Inputs['codex1'].Contains('补一项文案检查')) '分工中补充立即取消旧分工并重排'
$fake.HoldDecision=$true
Submit-Extra '先核对进度'
Wait-Worker '指挥1'
(Get-FieldValue run).Cancel()
End-Fixture
Assert-Dispatch ($fake.Times.ContainsKey('指挥1 取消') -and $fake.Times.ContainsKey('codex1 取消') -and $fake.Times.ContainsKey('claude1 取消') -and !$fake.Calls.ContainsKey('agy')) '整轮停止同步取消指挥和执行成员'

New-Fixture $plan
$main=Send-Dispatch '@gpt 处理这条单独消息'
Wait-Worker 'codex1'
Submit-Extra '改为另一种方式'
Wait-Worker 'codex2'
Assert-Dispatch ($fake.Inputs['codex2'].Contains('另一种方式') -and $fake.Inputs['codex2'].Contains('处理这条单独消息')) '直接点名时也能接收指挥的定向调整'
Submit-Extra '非法目标'
Wait-Dispatch {((Get-FieldValue RoutingStatus).Text -like '*按默认排队*')} '非法返回进入队列'
Complete-Worker 'codex2'
Wait-Worker 'codex3'
Assert-Dispatch (!$fake.Times.ContainsKey('codex2 取消') -and $fake.Inputs['codex3'].Contains('非法目标') -and !$fake.Inputs['codex3'].Contains('不可执行')) '越界指挥响应不能中断成员或注入指令'
Complete-Worker 'codex3'
End-Fixture

New-Fixture $plan
Set-FieldValue reviewAlias 'GPT-6.3Astra'
$fake.HoldReview=$true
$main=Send-Dispatch '单独验收测试'
Wait-Worker codex1
Wait-Worker claude1
Complete-Worker codex1
Complete-Worker claude1
Wait-Worker agy1
Complete-Worker agy1
Wait-Worker 验收1
Submit-Extra '追加新的验收样例'
Wait-Worker codex2
Complete-Worker codex2 '补充用例已完成'
Wait-Worker 验收2
Assert-Dispatch ($fake.Times.ContainsKey('验收1 取消') -and $fake.Inputs['验收2'].Contains('补充用例已完成') -and !$fake.Inputs['验收2'].Contains('旧结果禁止进入上下文')) '验收期间插话废弃旧结论，等补充完成后重新验收'
Complete-Worker 验收2
End-Fixture

New-Fixture $plan $true
$fake.HoldInspection=$true
$main=Send-Dispatch '检查交接过程中收到新要求'
Wait-Worker codex1
Wait-Worker claude1
Complete-Worker codex1
Wait-Worker 检查1
Submit-Extra '第一项改为蓝色'
Wait-Worker codex2
Assert-Dispatch ($fake.Times.ContainsKey('检查1 取消') -and !$fake.Calls.ContainsKey('agy')) '交接检查期间收到新要求，旧检查作废，下游暂缓'
Complete-Worker codex2 '已调整为蓝色'
Wait-Worker 检查2
Assert-Dispatch ($fake.Inputs['检查2'].Contains('已调整为蓝色')) '指挥按新的交接结果复核'
Complete-Worker 检查2 '{"decision":"fix","summary":"还缺边界用例","fixes":[{"member":1,"instruction":"修正边界"}]}'
Wait-Worker codex3
Submit-Extra '@gpt 停一下，改为红色'
Wait-Worker codex4
Assert-Dispatch ($fake.Times.ContainsKey('codex3 取消') -and $fake.Inputs['codex4'].Contains('改为红色') -and $fake.Inputs['codex4'].Contains('修正边界')) '返工中定向调整，保留原任务和停止措辞后面的要求'
Complete-Worker codex4 '红色已完成'
Wait-Worker 检查3
$fake.HoldInspection=$false
Complete-Worker 检查3 '{"decision":"pass","summary":"通过","fixes":[]}'
Wait-Worker agy1
Assert-Dispatch ($fake.Inputs['agy1'].Contains('红色已完成') -and !$fake.Times.ContainsKey('claude1 退出')) '重派后的返工交付给下游，无关成员仍在运行'
Complete-Worker agy1
Complete-Worker claude1
End-Fixture

New-Fixture $plan
$main=Send-Dispatch '@gpt 请核对样例'
Wait-Worker codex1
Submit-Extra '追加下一项'
Wait-Dispatch {((Get-FieldValue RoutingStatus).Text -like '*等待执行*')} '排队追加'
$fake.HoldDecision=$true
Submit-Extra '改为只看第一项'
Wait-Worker 指挥2
Complete-Worker codex1
Wait-Worker codex2
Complete-Worker 指挥2 '{"action":"restart","targets":[1],"detail":"旧步骤已经结束"}'
Wait-Dispatch {$fake.Times.ContainsKey('指挥2 退出') -and (Get-FieldValue routingTail).IsCompleted} '等待调整结果'
Assert-Dispatch (!$fake.Times.ContainsKey('codex2 取消')) '迟到的中断只对应原步骤，不中断已经开始的下一项'
Complete-Worker codex2
Wait-Worker codex3
Complete-Worker codex3
End-Fixture


# 只把正确格式的历史响应交给内存内的假执行器，工作目录、团队通道与本轮用户原件完全分离。
$parallel=$plan.Replace('[1]','[]')
$claudeReplay=if($ReplayPlan){$ReplayPlan}else{$parallel.Replace('第一项','甲'*1232).Replace('第二项','乙'*690).Replace('第三项','丙'*257)}
New-Fixture $claudeReplay
Set-FieldValue leadAlias 'Claude-Opus5.5'
$fake.Processes=$true
$fake.ClaudeFrames=$true
$main=Send-Dispatch '并行核对独立样例'
foreach($key in 'codex1','claude1','agy1'){Wait-Worker $key}
$started=@('codex1','claude1','agy1'|ForEach-Object {$fake.Times["$_ 启动"]}|Sort-Object)
Assert-Dispatch ($fake.Calls['分工'] -eq 1 -and $fake.Inputs['分工1'].Contains('Claude-Opus 5.5') -and
    $fake.Times.Keys.Where({$_ -like '* 退出'}).Count -eq 0 -and (Get-FieldValue TeamSummary).Text.Contains('3 人并行')) "Claude 指挥一次派发，三个真实进程已同时就绪，首末就绪相差 $(($started[-1]-$started[0]).TotalMilliseconds.ToString('F1')) 毫秒"
foreach($key in 'codex1','claude1','agy1'){Complete-Worker $key}
End-Fixture
Assert-Dispatch ($fake.Calls['codex'] -eq 1 -and $fake.Calls['claude'] -eq 1 -and $fake.Calls['agy'] -eq 1) 'Claude 结构化终稿覆盖分块，每个成员只收到一次任务'

$one='{"assignments":[{"slot":1,"effort":"high","job":"只派发一人","after":[]}]}'
New-Fixture $one
Set-FieldValue leadAlias 'Claude-Opus5.5'
$fake.FirstPlan='不能带回下次请求的损坏内容 {"assignments":['
$main=Send-Dispatch '核对格式纠错'
Wait-Worker codex1
Assert-Dispatch ($fake.Calls['分工'] -eq 2 -and $fake.Inputs['分工2'].Contains('只读格式纠错') -and !$fake.Inputs['分工2'].Contains('不能带回') -and $fake.Calls['codex'] -eq 1) '损坏的 Claude 分工只纠错一次，原回包不回传'
Complete-Worker codex1
End-Fixture

New-Fixture '原始回包不得写入详情 {"assignments":['
Set-FieldValue leadAlias 'Claude-Opus5.5'
$main=Send-Dispatch '指挥纠错仍不成功'
Wait-Dispatch {$main.IsCompleted} '纠错失败'
$problem=$doc.Records[-1]
Assert-Dispatch ($fake.Calls['分工'] -eq 2 -and $fake.Calls.Count -eq 1 -and $problem.ErrorCode -eq 'PLAN_JSON' -and
    $problem.ErrorDetail.Contains('1 次') -and !$fake.Backup.Contains('原始回包不得') -and (Get-FieldValue Prompt).Text -eq '指挥纠错仍不成功') '纠错失败不执行，保留草稿与脱敏详情'
(Get-FieldValue Prompt).Text='别的新内容'
$skip=Invoke-PageMethod RetryPlanAsync @($problem)
Assert-Dispatch ($skip.IsCompleted -and $fake.Calls['分工'] -eq 2) '旧失败卡不能发送新草稿'
(Get-FieldValue Prompt).Text='指挥纠错仍不成功'
$fake.Plan=$one
$main=Invoke-PageMethod RetryPlanAsync @($problem)
$skip=Invoke-PageMethod RetryPlanAsync @($problem)
Wait-Worker codex1
Complete-Worker codex1
Wait-Dispatch {$main.IsCompleted} '手动重试完成'
$skip=Invoke-PageMethod RetryPlanAsync @($problem)
Assert-Dispatch ($fake.Calls['分工'] -eq 3 -and $fake.Calls['codex'] -eq 1 -and $skip.IsCompleted) '重复点击和过期重试只执行一次'
End-Fixture

New-Fixture $one
$fake.FirstPlan='不是分工'
$fake.HoldCorrection=$true
$main=Send-Dispatch '取消纠错中的分工'
Wait-Worker 分工2
(Get-FieldValue run).Cancel()
End-Fixture
Assert-Dispatch ($fake.Calls.Count -eq 1 -and $fake.Times.ContainsKey('分工2 取消') -and $doc.Draft -eq '取消纠错中的分工') '纠错期间整轮取消不留迟到任务'

New-Fixture $one
$fake.FailPlan=$true
$main=Send-Dispatch '网络中断样例'
End-Fixture
Assert-Dispatch ($fake.Calls['分工'] -eq 1 -and $doc.Records[-1].ErrorCode -eq 'PLAN_RUNTIME' -and !$fake.Backup.Contains('原始回包不得')) '通道错误不伪装成格式问题，不自动重连'

New-Fixture $one
$main=Send-Dispatch '@gpt 首轮未结束'
Wait-Worker codex1
$null=Send-Dispatch '@gpt 首轮未结束'
$null=Send-Dispatch '@gpt 下一条'
$null=Send-Dispatch '@gpt 下一条'
$null=Send-Dispatch '@gpt 最后一条'
$null=Send-Dispatch '@gpt 要撤回的任务'
Assert-Dispatch ($doc.Queue.Count -eq 3 -and $fake.Calls.Count -eq 1 -and (Get-FieldValue Prompt).Text -eq '') '工作中默认排队，排队和运行中同文不重复执行'
Assert-Dispatch ((Get-FieldValue QueueHint).Text.Contains('按顺序发出')) '正常排队提示任务结束后按顺序发出'
$id=$doc.Queue[0].Id
Assert-Dispatch ((Invoke-PageMethod EditQueued @($id,'@gpt 编辑后的第二条')) -and (Invoke-PageMethod WithdrawQueued @($doc.Queue[2].Id))) '排队项可编辑和撤回'
(Get-FieldValue Prompt).Text='仍在输入的独立草稿'
Complete-Worker codex1
Wait-Worker codex2
Assert-Dispatch ($fake.Inputs['codex2'].Contains('编辑后的第二条') -and $doc.Queue.Count -eq 1 -and !$fake.Calls.ContainsKey('指挥')) '原任务结束才发队首，采用最新内容'
Complete-Worker codex2
Wait-Worker codex3
Assert-Dispatch ($fake.Inputs['codex3'].Contains('最后一条') -and $doc.Queue.Count -eq 0 -and $fake.Times['codex2 退出'] -le $fake.Times['codex3 收到']) '第二条结束才发第三条，顺序无误'
Complete-Worker codex3
End-Fixture
Assert-Dispatch ($doc.Draft -eq '仍在输入的独立草稿' -and $fake.Calls['codex'] -eq 3) '自动发送不清空新草稿，不执行已撤回消息'

New-Fixture $one
$main=Send-Dispatch '@gpt 先开始'
Wait-Worker codex1
$null=Send-Dispatch '下一条需要分工'
$queueId=$doc.Queue[0].Id
(Get-FieldValue Prompt).Text='未发草稿'
$fake.Plan=$one.Replace('"high"','"bad"')
Complete-Worker codex1
Wait-Dispatch {$main.IsCompleted} '队首分工失败'
$problem=$doc.Records[-1]
Assert-Dispatch ($problem.ErrorCode -eq 'PLAN_EFFORT' -and $problem.QueueId -eq $queueId -and $doc.Queue[0].Id -eq $queueId -and $doc.Draft -eq '未发草稿' -and $fake.Calls['分工'] -eq 1) '不支持的档位暂停派发，保留队列标识与独立草稿'
$fake.Plan=$one
$main=Invoke-PageMethod RetryPlanAsync @($problem)
Wait-Worker codex2
Assert-Dispatch ($fake.Inputs['分工2'].Contains('下一条需要分工') -and !$fake.Inputs['分工2'].Contains('未发草稿') -and $doc.Queue.Count -eq 0) '失败卡只重试对应的队列项'
Assert-Dispatch (@($doc.Records|Where-Object {$_.Key -eq 'user' -and $_.QueueId -eq $queueId}).Count -eq 1) '队首重试时间线只记录一次用户消息，旧失败卡保留'
Complete-Worker codex2
End-Fixture

New-Fixture $plan
$fake.HoldDecision=$true
$main=Send-Dispatch '两条不同目标的调整'
Wait-Worker codex1
Wait-Worker claude1
Submit-Extra '@claude 处理第二项变更'
Wait-Worker 指挥1
Submit-Extra '@gpt 改第一项'
Wait-Worker 指挥2
Complete-Worker 指挥2 '{"action":"restart","targets":[1],"detail":"只改第一项"}'
Wait-Worker codex2
Complete-Worker codex2 '新接口已实现'
Wait-Worker agy1
Assert-Dispatch (!$fake.Times.ContainsKey('指挥1 退出') -and !$fake.Times.ContainsKey('claude1 取消') -and $fake.Inputs['agy1'].Contains('新接口已实现')) '不同目标的决定无需互等，第一位可以独立调整和交接'
Complete-Worker 指挥1 '{"action":"reply","targets":[],"detail":"第二项保持原状"}'
Complete-Worker claude1
Complete-Worker agy1
End-Fixture

New-Fixture $plan
$fake.HoldDecision=$true
$main=Send-Dispatch '指挥判断未点名的改动'
Wait-Worker codex1
Wait-Worker claude1
Submit-Extra '需要更换接口'
Wait-Worker 指挥1
Complete-Worker codex1 '已失效接口'
Wait-Dispatch {((Get-FieldValue TeamSummary).ToolTip -like '*等待指挥决定*')} '未点名的变更等待判断'
Complete-Worker 指挥1 '{"action":"restart","targets":[1],"detail":"替换原接口"}'
Wait-Worker codex2
Complete-Worker codex2 '新版统一接口'
Wait-Worker agy1
Assert-Dispatch ($fake.Inputs['agy1'].Contains('新版统一接口') -and !$fake.Inputs['agy1'].Contains('已失效接口') -and !$fake.Times.ContainsKey('claude1 退出')) '未点名的直接修改也不能提前交接旧结果'
Complete-Worker agy1
Complete-Worker claude1
End-Fixture


New-Fixture $one
$main=Send-Dispatch '@gpt 启动第一项'
Wait-Worker codex1
$null=Send-Dispatch '分工时中断的队列消息'
$null=Send-Dispatch '@gpt 接下来的消息'
$ids=@($doc.Queue.Id)
(Get-FieldValue Prompt).Text='仍在输入，不能和队列合并'
$fake.HoldPlan=$true
Complete-Worker codex1
Wait-Worker 分工1
$null=Invoke-PageMethod Commit
$prepared=[Text.Json.JsonSerializer]::Deserialize($fake.Backup,$doc.GetType())
Assert-Dispatch ($prepared.Queue.Count -eq 2 -and ($prepared.Queue.Id -join ',') -eq ($ids -join ',') -and $prepared.Draft -eq '仍在输入，不能和队列合并' -and !$prepared.Preparing) '分工期间异常退出，待发项与独立草稿分别恢复且顺序不变'
Assert-Dispatch (@($prepared.Records|Where-Object {$_.Key -eq 'user' -and $_.QueueId -eq $ids[0]}).Count -eq 0) '重启恢复准备中的队首时不重复显示预发送记录'
(Get-FieldValue run).Cancel()
End-Fixture
Assert-Dispatch ($doc.Queue.Count -eq 2 -and $doc.Queue[0].Id -eq $ids[0] -and $fake.Calls['codex'] -eq 1) '分工时整轮取消，恢复原消息并暂停后续任务'
New-Fixture $one $false $prepared
Assert-Dispatch ($doc.Queue.Count -eq 2 -and $fake.Calls.Count -eq 0 -and (Get-FieldValue Prompt).Text -eq '仍在输入，不能和队列合并') '重新打开带队列的会话不自动重放'
Assert-Dispatch ((Get-FieldValue QueuePanel).Visibility -eq 'Visible' -and (Get-FieldValue QueueHint).Text -like '*已暂停*直接发送*继续*') '重开会话提示队列暂停并给出继续入口'
$main=Send-Dispatch '@gpt 另发独立消息'
Wait-Worker codex1
$hint=(Get-FieldValue QueueHint).Text
Assert-Dispatch ($hint -like '*已暂停*不会自动发出*直接发送*' -and $hint -notlike '*按顺序发出*') "独立任务忙碌期间仍提示暂停，实际显示「$hint」"
Complete-Worker codex1
Wait-Dispatch {$main.IsCompleted} '独立消息完成'
Assert-Dispatch ($doc.Queue.Count -eq 2 -and $fake.Calls.Count -eq 1) '独立新消息不会唤醒之前暂停的队列'
Assert-Dispatch ((Get-FieldValue QueueHint).Text -like '*已暂停*直接发送*继续*') '独立任务结束后仍提示手动继续'
$priorProject=Get-FieldValue project
Set-FieldValue project $folder
$skip=Invoke-PageMethod SendQueuedNowAsync @($ids[0])
Assert-Dispatch ($skip.IsCompleted -and $doc.Queue.Count -eq 2 -and $fake.Calls.Count -eq 1) '项目变更时禁止借用旧队列派发'
Set-FieldValue project $priorProject
$main=Invoke-PageMethod SendQueuedNowAsync @($ids[0])
Wait-Worker codex2
Assert-Dispatch ($doc.Queue.Count -eq 1 -and (Get-FieldValue QueueHint).Text.Contains('按顺序发出')) '手动继续后恢复剩余队列的顺序发送提示'
Complete-Worker codex2
Wait-Worker codex3
Assert-Dispatch ((Get-FieldValue QueuePanel).Visibility -eq 'Collapsed') '最后一条发出后隐藏队列提示'
Complete-Worker codex3
End-Fixture
Assert-Dispatch ($doc.Queue.Count -eq 0 -and $fake.Calls['codex'] -eq 3 -and $fake.Calls['分工'] -eq 1) '手动继续恢复队列后按顺序每条只执行一次'

New-Fixture $one
$main=Send-Dispatch '@gpt 停止按钮测试'
Wait-Worker codex1
$null=Send-Dispatch '@gpt 未发送的任务'
(Get-FieldValue Stop).RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
Assert-Dispatch ((Get-FieldValue QueueHint).Text -like '*已暂停*不会自动发出*') '点击停止后立即更新暂停提示，无需等待清理完成'
End-Fixture
Assert-Dispatch ($doc.Queue.Count -eq 1 -and $fake.Calls['codex'] -eq 1) '停止后保留待发送消息且不续发'

New-Fixture $one
$main=Send-Dispatch '@gpt 持久化核查'
Wait-Worker codex1
$null=Send-Dispatch '改为不应发出的消息'
$id=$doc.Queue[0].Id
$fake.FailSave=$true
$null=Invoke-PageMethod SendQueuedNowAsync @($id)
Assert-Dispatch ($doc.Queue.Count -eq 1 -and $doc.Queue[0].Id -eq $id -and !$fake.Calls.ContainsKey('指挥') -and (Get-FieldValue queuePaused)) '直接发送无法保存时回队，禁止启动指挥或重复写入'
Assert-Dispatch ((Get-FieldValue QueueHint).Text -like '*已暂停*不会自动发出*') '保存失败回队时同步提示暂停'
$fake.FailSave=$false
Complete-Worker codex1
End-Fixture
Assert-Dispatch ($doc.Queue.Count -eq 1 -and $fake.Calls.Count -eq 1) '恢复可写后仍需手动继续'

New-Fixture $one
$main=Send-Dispatch '@gpt 核对点名范围'
Wait-Worker codex1
Submit-Extra '@claude 当前不在这轮'
Complete-Worker codex1
End-Fixture
Assert-Dispatch ($doc.Queue.Count -eq 1 -and !$fake.Calls.ContainsKey('claude') -and !$fake.Calls.ContainsKey('指挥')) '直接发送时点名不匹配保留队列，不意外转为新任务'

New-Fixture $one
$fake.HoldDecision=$true
$main=Send-Dispatch '@gpt 等待防护复核时接收调整'
Submit-Extra '改为核对新版'
Wait-Worker codex1
Wait-Worker 指挥1
Complete-Worker 指挥1 '{"action":"restart","targets":[1],"detail":"重新核对"}'
Wait-Worker codex2
Assert-Dispatch ($fake.Calls['指挥'] -eq 1 -and $fake.Times.ContainsKey('codex1 取消') -and $fake.Inputs['codex2'].Contains('改为核对新版')) '启动检查期间直接发送的补充能调整单人任务'
Complete-Worker codex2
End-Fixture

New-Fixture $plan
$main=Send-Dispatch '不得把指挥失效变成多人同时调整'
Wait-Worker codex1
Wait-Worker claude1
Submit-Extra '非法目标'
Wait-Dispatch {$doc.Queue.Count -eq 1 -and (Get-FieldValue queuePaused)} '未知接收人回队'
Assert-Dispatch ((Get-FieldValue QueueHint).Text -like '*已暂停*不会自动发出*') '接收人未确认时提示暂停'
Complete-Worker codex1
Complete-Worker claude1
Wait-Worker agy1
Complete-Worker agy1
End-Fixture
Assert-Dispatch ($doc.Queue[0].Text -eq '非法目标' -and $fake.Calls['分工'] -eq 1 -and $fake.Calls['codex'] -eq 1 -and $fake.Calls['claude'] -eq 1 -and $fake.Calls['agy'] -eq 1) '无法判断对象的插话回队暂停，不把错误变成多人广播'

if($asm.GetName().Name -eq 'AIWorkspace'){
$proxyType=$asm.GetType('AIWorkspace.ProxySettings')
$snapshot=$asm.GetType('AIWorkspace.WindowsHostLauncher').GetMethod('LiveSnapshot',$flags)
$options=[Text.Json.JsonSerializerOptions]::new([Text.Json.JsonSerializerDefaults]::Web)
function Read-Live([string]$json){
    $synthetic=[Text.Json.JsonSerializer]::Deserialize($json,$proxyType,$options)
    $snapshot.Invoke($null,@('本地模拟',$synthetic))
}
$state='{"mode":"chain","activeEntry":"入口甲","exit":"bound","connected":true,"enabled":true,"boundExit":{"id":"bound","label":"出口乙"}}'
$chain=Read-Live $state
$direct=Read-Live ($state.Replace('chain','direct'))
Assert-Dispatch ($chain.ProxyName -eq '入口甲 → 出口乙' -and $direct.ProxyName -eq '单跳 · 出口乙') '主窗口按实际绑定显示链式和单跳'
Assert-Dispatch (!(Read-Live $state.Replace('"exit":"bound"','"exit":"other"')).ProxyAlive -and !(Read-Live $state.Replace('"enabled":true','"blocked":true')).ProxyAlive) '缺失匹配或已阻断的出口不能通过工作台状态检查'
}
Write-Output "共通过 $script:checks 项调度检查"
