#requires -Version 7.0
param(
    [string]$OutputDirectory=(Join-Path $PSScriptRoot 'artifacts'),
    [string]$BuildDirectory=(Join-Path ([IO.Path]::GetTempPath()) ('NineChord-'+[guid]::NewGuid().ToString('N')))
)
$ErrorActionPreference='Stop'
if(!$IsWindows){throw '请在 Windows 上用 .NET 9 SDK 构建'}
$root=$PSScriptRoot
$project=Join-Path $root 'NineChord\NineChord.csproj'
[xml]$definition=Get-Content -LiteralPath $project -Raw
$version=$definition.Project.PropertyGroup.Version
$build=[IO.Path]::GetFullPath($BuildDirectory)
$dest=[IO.Directory]::CreateDirectory([IO.Path]::GetFullPath($OutputDirectory)).FullName
$publish=Join-Path $build 'app'
if(Test-Path -LiteralPath $publish){throw '请为本轮指定新的构建目录，避免混入旧文件'}
$prefix="NineChord-v$version"
$win=Join-Path $dest "$prefix-win-x64.zip"
$source=Join-Path $dest "$prefix-source.zip"
$manifest=Join-Path $dest 'SHA256SUMS.txt'
foreach($file in $win,$source,$manifest){
    if(Test-Path -LiteralPath $file){throw '输出已存在，请指定新的 -OutputDirectory'}
}

# 仅允许工程明确列出的代码、界面、文档、品牌图与离线测试。直接从原文件创建归档。
$files=[Collections.Generic.Dictionary[string,string]]::new([StringComparer]::OrdinalIgnoreCase)
function Add-ReleaseSource([string]$path){
    $full=[IO.Path]::GetFullPath($path,$root)
    $name=[IO.Path]::GetRelativePath($root,$full).Replace('\','/')
    if($name.StartsWith('../') -or [IO.Path]::IsPathRooted($name) -or
        $name -notmatch '^(?:\.gitignore|README\.md|Build-NineChord\.ps1|(?:NineChord/|Tests/)?[A-Za-z0-9.]+\.(?:cs|csproj|xaml|ps1)|docs/[\w-]+\.md|\.github/assets/[\w-]+\.(?:ico|png|svg))$'){
        throw "源码清单包含未允许的路径 $name"
    }
    $item=Get-Item -LiteralPath $full -Force
    while($item -and $item.FullName -ne $root){
        if($item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)){throw "拒绝通过链接打包 $name"}
        $item=if($item -is [IO.FileInfo]){$item.Directory}else{$item.Parent}
    }
    $files[$name]=$full
}
foreach($item in $definition.Project.ItemGroup.ChildNodes){
    if($item.Name -notin 'Compile','Page','Resource'){continue}
    foreach($path in $item.Include.Split(';',[StringSplitOptions]::TrimEntries)){
        Add-ReleaseSource (Join-Path (Split-Path $project) $path)
    }
}
foreach($path in '.gitignore','README.md','Build-NineChord.ps1','NineChord/NineChord.csproj',
    'docs/user-guide.md','docs/release-notes.md','Tests/StudioDispatch.ps1','Tests/StudioDispatchFixture.cs',
    'Tests/StudioScheduling.ps1','Tests/NineChord.ps1','Tests/NineChordFixture.cs'){
    Add-ReleaseSource $path
}
foreach($name in 'banner-dark','banner-light','logo','preview-studio'){
    foreach($ext in 'svg','png'){Add-ReleaseSource ".github/assets/$name.$ext"}
}
foreach($name in 'logo-mark','logo-small'){Add-ReleaseSource ".github/assets/$name.svg"}
$hashes=@{}
foreach($path in $files.Values){$hashes[$path]=(Get-FileHash -LiteralPath $path).Hash}

dotnet publish $project -c Release -r win-x64 --self-contained true --artifacts-path "$build\work" -o $publish
if($LASTEXITCODE){throw '发行编译失败'}
$runtime=(Get-Content -LiteralPath "$publish\NineChord.runtimeconfig.json" -Raw|ConvertFrom-Json).runtimeOptions
$packages=(Get-Content -LiteralPath "$build\work\obj\NineChord\project.assets.json" -Raw|ConvertFrom-Json -AsHashtable).packageFolders.Keys
$licenses=[IO.Directory]::CreateDirectory("$publish\licenses").FullName
foreach($framework in $runtime.includedFrameworks){
    $id=$framework.name.ToLowerInvariant()+'.runtime.win-x64'
    $pack=$packages|ForEach-Object {Join-Path $_ "$id\$($framework.version)"}|Where-Object {Test-Path -LiteralPath $_}|Select-Object -First 1
    if(!$pack){throw "找不到运行时授权文件 $id"}
    $notices=Get-ChildItem -LiteralPath $pack -File |Where-Object Name -in 'LICENSE','LICENSE.TXT','THIRD-PARTY-NOTICES.TXT'
    if(!$notices){throw "运行时包缺少授权文件 $id"}
    foreach($item in $notices){Copy-Item -LiteralPath $item.FullName -Destination "$licenses\$id-$($item.Name)"}
}
foreach($file in 'README.md','docs/user-guide.md','docs/release-notes.md'){
    [void][IO.Directory]::CreateDirectory((Split-Path "$publish\$file"))
    Copy-Item -LiteralPath $files[$file] -Destination "$publish\$file"
}
foreach($name in 'banner-dark.png','banner-light.png','logo.svg','preview-studio.png'){
    [void][IO.Directory]::CreateDirectory("$publish\.github\assets")
    Copy-Item -LiteralPath $files[".github/assets/$name"] -Destination "$publish\.github\assets\$name"
}
foreach($entry in Get-ChildItem -LiteralPath $publish -File -Recurse -Force){
    if($entry.Extension -notin '.dll','.exe','.json','.md','.txt','.svg','.png' -and $entry.DirectoryName -ne $licenses){
        throw "发行目录有非预期文件 $($entry.Name)"
    }
    if($entry.Extension -eq '.json' -and $entry.Name -notin 'NineChord.deps.json','NineChord.runtimeconfig.json'){throw '拒绝打包本机配置'}
}
foreach($path in $files.Values){
    if($hashes[$path] -ne (Get-FileHash -LiteralPath $path).Hash){throw '构建过程中原件发生变化，请重新构建'}
}
function Write-NineChordArchive($entries,[string]$archive){
    $zip=[IO.Compression.ZipFile]::Open($archive,[IO.Compression.ZipArchiveMode]::Create)
    try{
        foreach($name in $entries.Keys|Sort-Object){
            $entry=$zip.CreateEntry($name,[IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime=[DateTimeOffset]::UnixEpoch.AddYears(30)
            $inputStream=[IO.File]::OpenRead($entries[$name])
            try{
                $outputStream=$entry.Open()
                try{$inputStream.CopyTo($outputStream)}finally{$outputStream.Dispose()}
            }finally{$inputStream.Dispose()}
        }
    }finally{$zip.Dispose()}
}
$runtimeFiles=@{}
foreach($entry in Get-ChildItem -LiteralPath $publish -File -Recurse -Force){
    $runtimeFiles[[IO.Path]::GetRelativePath($publish,$entry.FullName).Replace('\','/')]=$entry.FullName
}
Write-NineChordArchive $files "$build\source.zip"
Write-NineChordArchive $runtimeFiles "$build\win-x64.zip"
[IO.File]::Copy("$build\source.zip",$source)
[IO.File]::Copy("$build\win-x64.zip",$win)
$lines=foreach($file in $win,$source){
    (Get-FileHash -LiteralPath $file).Hash.ToLowerInvariant()+'  '+[IO.Path]::GetFileName($file)
}
$lines|Set-Content -LiteralPath $manifest -Encoding utf8NoBOM
$lines
Write-Output "发行目录 $dest"
