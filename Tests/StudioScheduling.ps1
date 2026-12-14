param([Parameter(Mandatory)][string]$AssemblyPath,[switch]$Baseline)
$ErrorActionPreference='Stop'
$asm=[Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $AssemblyPath).Path)
$flags=[Reflection.BindingFlags]'Static,NonPublic,Public'
$coord=$asm.GetType('AIWorkspace.StudioCoordination')
$handoff=$asm.GetType('AIWorkspace.StudioHandoff')
$seat=$asm.GetType('AIWorkspace.PlanSeat')
$budget=$asm.GetType('AIWorkspace.StudioBudget').GetField('Unknown',$flags).GetValue($null)
$team=$asm.GetType('AIWorkspace.CollaborationEngine').GetField('Team',$flags).GetValue($null)
$models=$asm.GetType('AIWorkspace.StudioModels').GetField('All',$flags).GetValue($null)
function New-TestSeats([int[]]$Indices){
    $result=[Array]::CreateInstance($seat,$Indices.Length)
    for($i=0;$i -lt $Indices.Length;$i++){
        $member=$team[$Indices[$i]]
        $model=$models | Where-Object Alias -eq $member.Model
        $candidate=$model.Apply($member,'high')
        $options=[Array]::CreateInstance($member.GetType(),1)
        $options[0]=$candidate
        $result[$i]=$seat.GetConstructors()[0].Invoke(@($candidate,$options,$budget))
    }
    return ,$result
}
function Read-TestPlan($Seats,[string]$Raw,[bool]$Select=$false){
    return ,$coord.GetMethod('ReadPlan',$flags).Invoke($null,@($Seats,$Raw,$Select))
}
function Get-Arrangement($Jobs,[string]$Task='这里的ui也帮我美化一下',[bool]$Edit=$true,[bool]$Relay=$false){
    return ,$handoff.GetMethod('Arrange',$flags).Invoke($null,@($Jobs,$Task,$PSScriptRoot,$Edit,$false,$Relay))
}
function Get-Waves($Jobs){
    $waves=$handoff.GetMethod('Layers',$flags).Invoke($null,(,$Jobs))
    return ($waves | ForEach-Object {$_ -join ','}) -join '|'
}
$script:passed=0
function Assert-Schedule([bool]$Ok,[string]$Label){
    if(!$Ok){throw "未通过 $Label"}
    $script:passed++
    Write-Output "通过 $Label"
}
# 19:55 的双槽分工，保留原始顺序、阶段、档位、权限及依赖，缩短任务描述。
$pair=New-TestSeats @(0,2)
$historical='{"mode":"work","assignments":[{"slot":2,"model":"Gemini-Neon","effort":"medium","stage":"localization","job":"只读提校中文文案","after":[],"checkOnly":true},{"slot":1,"model":"GPT-6.3 Astra","effort":"high","stage":"frontend","job":"待 2 号交付文案建议后优化设置界面","after":[2],"checkOnly":false}]}'
$original=Read-TestPlan $pair $historical
Assert-Schedule ((Get-Waves $original) -eq '1|0') '指挥原始分工先审文案再改界面'
if($Baseline){
    $problem=''
    try{$null=Get-Arrangement $original}catch{$problem=$_.Exception.GetBaseException().Message}
    Assert-Schedule ($problem -like '分工出现循环依赖*') "复现旧版 $problem"
    return
}
$fixed=Get-Arrangement $original
Assert-Schedule ((Get-Waves $fixed) -eq '1|0' -and $fixed[1].CheckOnly -and !$fixed[0].CheckOnly) '保留显式顺序和只读限制'
function Resolve-TestPlan($Seats,[string]$Raw,[string]$Response='{}',[bool]$Select=$false){
    $script:calls=0
    $script:retryPrompt=''
    $script:reply=$Response
    $retry=[Func[string,string,Threading.Tasks.Task[string]]]{
        param($reason,$prompt)
        $script:calls++
        $script:retryPrompt=$prompt
        return [Threading.Tasks.Task]::FromResult([string]$script:reply)
    }
    $task=$coord.GetMethod('ResolvePlanAsync',$flags).Invoke($null,@($Seats,$Raw,$Select,'设置布局',$retry))
    return ,$task.GetAwaiter().GetResult()
}
function Assert-Rejected([scriptblock]$Run,[int]$Retries,[string]$Label,[string]$Match='*'){
    $failure=$null
    $script:calls=0
    try{$null=& $Run}catch{$failure=$_.Exception.GetBaseException()}
    Assert-Schedule ($failure -is [InvalidOperationException] -and $failure.Message -like $Match -and $script:calls -eq $Retries) $Label
}
$trio=New-TestSeats @(0,1,2)
$stages='{"mode":"work","assignments":[{"slot":1,"stage":"backend","effort":"high","job":"实现服务","after":[]},{"slot":2,"stage":"frontend","effort":"medium","job":"对接接口","after":[]},{"slot":3,"stage":"localization","effort":"high","job":"核对文案","after":[],"checkOnly":true}]}'
foreach($s in $trio){
    $leader=$s.Requested
    $prompt=$coord.GetMethod('PlanPrompt',$flags).Invoke($null,@($trio,'优化界面',$true,$false,$true,$true,'',$true,$false,$true,$leader))
    $payload=($prompt -split "\n")[-1] | ConvertFrom-Json
    $name=$coord.GetMethod('Name',$flags).Invoke($null,(,$leader))
    $parallel=Get-Arrangement (Resolve-TestPlan $trio $stages) '前后端联调与本地化'
    Assert-Schedule ((Get-Waves $parallel) -eq '0,1,2') "$name 并行模式不按专长或关键词强制串行"
    $handoffs=$stages.Replace('"对接接口","after":[]','"对接接口","after":[1]').Replace('"核对文案","after":[]','"核对文案","after":[2]')
    $assigned=Get-Arrangement (Resolve-TestPlan $trio $handoffs) '前后端联调与本地化'
    Assert-Schedule ($payload.leader -eq $name -and ($payload.workers.slot -join ',') -eq '1,2,3' -and
        ($assigned.Member.Alias | Where-Object {$_ -eq $leader.Alias}).Count -eq 1 -and
        (Get-Waves $assigned) -eq '0|1|2' -and $script:calls -eq 0) "$name 指挥兼任执行，无额外槽位，正常三阶段交接"
}
$independent=$stages.Replace('"work"','"independent"')
Assert-Schedule ((Get-Waves (Get-Arrangement (Resolve-TestPlan $trio $independent))) -eq '0,1,2') '独立工作不按专长添加依赖'
Assert-Schedule ((Get-Waves (Get-Arrangement (Resolve-TestPlan $trio $independent) '独立任务' $true $true)) -eq '0|1|2') '接力按原编号每人一次'
$reverse=$stages.Replace('"实现服务","after":[]','"实现服务","after":[2]').Replace('"对接接口","after":[]','"对接接口","after":[3]')
Assert-Schedule ((Get-Waves (Get-Arrangement (Resolve-TestPlan $trio $reverse))) -eq '2|1|0') '阶段推断不反转间接依赖'
$single=$historical.Replace('[2]','[1,2,2]').Replace('after":[]','after":[2]')
$clean=Resolve-TestPlan $pair $single
Assert-Schedule ((Get-Waves $clean) -eq '1|0' -and $clean[0].After.Length -eq 1 -and $script:calls -eq 0) '去重和去自引用不再调用指挥'
$subset=$historical.Replace('"slot":2','"slot":3').Replace('[2]','[3]')
$partial=Resolve-TestPlan $trio $subset '{}' $true
Assert-Schedule ((Get-Waves $partial) -eq '1|0' -and $partial[1].Member.Alias -eq 'Gemini-Neon') '部分入选、返回乱序仍按原编号映射'
Assert-Rejected {Resolve-TestPlan $trio $subset} 0 '附图要求全员时不接受缺失槽位'
$cycle=$historical.Replace('after":[]','after":[1]')
$correction='{"dependencies":[{"slot":2,"after":[]},{"slot":1,"after":[2]}]}'
$repaired=Get-Arrangement (Resolve-TestPlan $pair $cycle $correction)
Assert-Schedule ($script:calls -eq 1 -and (Get-Waves $repaired) -eq '1|0' -and $repaired[1].CheckOnly -and
    $repaired[0].Job -eq $original[0].Job -and $repaired[1].Member.Effort -eq 'medium') '显式双向环只重排一次，任务、档位和权限不变'
$retry3='{"dependencies":[{"slot":1,"after":[]},{"slot":2,"after":[1]},{"slot":3,"after":[2]}]}'
$ring=$reverse.Replace('"核对文案","after":[]','"核对文案","after":[1]')
$chain=Resolve-TestPlan $trio $ring $retry3
Assert-Schedule ($script:calls -eq 1 -and (Get-Waves $chain) -eq '0|1|2') '三人显式成环'
$external=$stages.Replace('"实现服务","after":[]','"实现服务","after":[2]').Replace('"对接接口","after":[]','"对接接口","after":[1]').Replace('"核对文案","after":[]','"核对文案","after":[2]')
Assert-Rejected {Resolve-TestPlan $trio $external ($retry3.Replace('[2]','[]'))} 1 '重排不能丢失环外的交接' '*丢失*'
foreach($bad in @('[0]','[8]','[-1]','[1.5]','["2"]','true','{}')){
    $recover=Resolve-TestPlan $pair ($historical.Replace('[2]',$bad)) $correction
    Assert-Schedule ($script:calls -eq 1 -and (Get-Waves $recover) -eq '1|0') "非法前置 $bad 仅重排一次"
}
$gapFix=$correction.Replace('"slot":2','"slot":3').Replace('[2]','[3]')
$gap=Resolve-TestPlan $trio ($subset.Replace('[3]','[2]')) $gapFix $true
Assert-Schedule ($script:calls -eq 1 -and (Get-Waves $gap) -eq '1|0' -and $script:retryPrompt.Contains('"slot":3')) '未入选编号不能混用执行下标'
Assert-Rejected {Resolve-TestPlan $pair $cycle ($correction.Replace('after":[]','after":[1]'))} 1 '重排仍成环则停止' '*循环依赖*'
Assert-Rejected {Resolve-TestPlan $pair $cycle ($correction.Replace('[2]','[]'))} 1 '不能把相互依赖直接清空并行' '*谁先交付*'
Assert-Rejected {Resolve-TestPlan $pair $cycle ($correction.Replace('[2]','[1]'))} 1 '重排自引用则停止'
Assert-Rejected {Resolve-TestPlan $pair $cycle ($correction.Replace('[2]','[9]'))} 1 '重排继续越界则停止'
Assert-Rejected {Resolve-TestPlan $pair $cycle ($correction.Replace('"slot":2','"slot":1'))} 1 '重排不能重复槽位'
Assert-Rejected {Resolve-TestPlan $pair $cycle ($correction.Replace('"slot":2','"slot":2,"checkOnly":false'))} 1 '重排不能扩权'
Assert-Rejected {Resolve-TestPlan $pair $cycle '无效输出'} 1 '重排响应异常不无限重试'
Assert-Rejected {Resolve-TestPlan $pair $historical.Replace('true','"false"')} 0 '只读字段必须是布尔值'
Assert-Rejected {Resolve-TestPlan $pair $historical.Replace('true','true,"CheckOnly":false')} 0 '权限字段不能重复'
Assert-Rejected {Resolve-TestPlan $pair $historical.Replace('[2]','[2],"after":[]')} 0 '依赖字段不能重复'
Assert-Schedule ((Get-Waves (Resolve-TestPlan $pair $historical.Replace('"after"','"After"'))) -eq '1|0') '依赖字段大小写变化不会丢失交接'
Assert-Rejected {Resolve-TestPlan (New-TestSeats @(0,0)) $historical.Replace('Gemini-Neon','GPT-6.3 Astra')} 0 '不同槽位不能重复选同一执行型号' '*重复入选*'
Assert-Rejected {Resolve-TestPlan $pair $historical.Replace('"slot":1','"slot":2')} 0 '禁止重复派发同一槽位'
Assert-Rejected {Resolve-TestPlan $pair $historical.Replace('Gemini-Neon','未启用的型号')} 0 '禁止非候选型号' '*候选*'
Assert-Rejected {Resolve-TestPlan $pair $historical.Replace('medium','非法档位')} 0 '禁止非候选档位'
Assert-Rejected {Resolve-TestPlan $pair '{"assignments":['} 0 '截断的分工不派发'
Assert-Rejected {Resolve-TestPlan $pair $historical.Replace('"mode":','"reply":"伪造完成","mode":')} 0 '分工和直接答复不可混用'
Assert-Rejected {Get-Arrangement (Resolve-TestPlan $pair $historical.Replace('"stage":"frontend"','"stage":"frontend","files":["../other.cs"]'))} 0 '受限项目仍禁止跨界修改' '*项目外*'
$replies=Get-Arrangement (Resolve-TestPlan $pair $historical.Replace('"work"','"replies"')) '各自回复' $false $true
Assert-Schedule ((Get-Waves $replies) -eq '0,1' -and $replies[0].CheckOnly -and $replies[1].CheckOnly) '独立回复无写入权限或交接'
$conflict=$historical.Replace('true','false').Replace('"stage":','"files":["shared.cs"],"stage":')
$owners=Get-Arrangement (Resolve-TestPlan $pair $conflict)
Assert-Schedule ($owners[0].Files.Length -eq 1 -and $owners[1].Files.Length -eq 0 -and $owners[1].CheckOnly) '共享文件只有一个负责人'
$direct=$coord.GetMethod('DirectAnswer',$flags)
Assert-Schedule ($direct.Invoke($null,@('{"reply":"收到"}')) -eq '收到' -and
    $null -eq $direct.Invoke($null,@('{"reply":"收到","assignments":[]}'))) '保留直接回复，拒绝混合返回'
$longPlan=$stages.Replace('实现服务','甲'*1232).Replace('对接接口','乙'*690).Replace('核对文案','丙'*257)
$full=Read-TestPlan $trio $longPlan
Assert-Schedule ((($full|ForEach-Object {$_.Job.Length}) -join ',') -eq '1232,690,257') 'Claude 真实长度完整保留'
$wrapped="说明 {backend, frontend}。"+[Environment]::NewLine+'```json'+[Environment]::NewLine+$longPlan+[Environment]::NewLine+'```'
Assert-Schedule ((Read-TestPlan $trio $wrapped).Count -eq 3) '允许单一围栏对象及前后说明中的花括号'
$escaped=$stages.Replace('实现服务','a{\"k\":\"}\\\"{\"}尾')
Assert-Schedule ((Read-TestPlan $trio $escaped)[0].Job.EndsWith('尾')) '括号、转义引号和反斜线不改变对象边界'
Assert-Rejected {Read-TestPlan $trio ($stages+$longPlan)} 0 '拒绝多份冲突分工'
Assert-Rejected {Read-TestPlan $trio ('['+$stages+']')} 0 '不从顶层数组截取单个对象'
Assert-Rejected {Read-TestPlan $trio ('{"outer":'+$stages)} 0 '不从损坏对象截取内层分工'
Assert-Rejected {Read-TestPlan $trio $stages.Replace('实现服务','甲'*4097)} 0 '过长任务拒绝派发，不截断'
Assert-Rejected {Read-TestPlan $trio $stages.Replace('"checkOnly"', '"check_only"')} 0 '未知权限字段不能悄悄变成可写'
Assert-Rejected {Read-TestPlan $trio $stages.Replace('"checkOnly":true','"files":[true]')} 0 '非法文件归属不能被丢弃'
Assert-Rejected {Read-TestPlan $trio $stages.Replace('"work"','"未知"')} 0 '拒绝未知分工模式'
Assert-Schedule ($direct.Invoke($null,@('说明 {例子} {"reply":"直接答复"}')) -eq '直接答复' -and
    $null -eq $direct.Invoke($null,@('{"reply":"甲"}{"reply":"乙"}'))) '直接答复也校验唯一对象'
Write-Output "共通过 $script:passed 项离线检查"
