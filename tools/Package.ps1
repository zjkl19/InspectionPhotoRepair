$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$project=Join-Path $root 'InspectionPhotoRepair.csproj'
& dotnet build $project -c Release --nologo -v:q
if($LASTEXITCODE){throw 'Build failed'}
$version=([xml](Get-Content -LiteralPath $project -Raw -Encoding utf8)).Project.PropertyGroup.Version
$out=Join-Path $root "artifacts\release\$version"
$target=Join-Path $root "artifacts\InspectionPhotoRepair-$version-win-x64.zip"
if((Test-Path -LiteralPath $out) -or (Test-Path -LiteralPath $target)){throw 'Output exists. Use a new version.'}
$null=New-Item -ItemType Directory -Path $out
$bin=Join-Path $root 'bin\Release\net472'
foreach($name in 'InspectionPhotoRepair.exe','InspectionPhotoRepair.exe.config'){
    Copy-Item -LiteralPath (Join-Path $bin $name) -Destination $out
}
Copy-Item -LiteralPath (Join-Path $root 'Assets\Lucide-LICENSE.txt') -Destination $out
Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination $out
$guide=Join-Path $root '使用说明.txt'
[IO.File]::WriteAllText((Join-Path $out '使用说明.txt'),[IO.File]::ReadAllText($guide),[Text.UTF8Encoding]::new($true))
$null=Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($out,$target,[IO.Compression.CompressionLevel]::Optimal,$false,[Text.Encoding]::UTF8)
$archive=[IO.Compression.ZipFile]::OpenRead($target)
try{
    if($archive.Entries.Count -ne 5 -or !$archive.GetEntry('LICENSE')){throw 'Unexpected package contents'}
    foreach($entry in $archive.Entries){
        $stream=$entry.Open()
        try {
            $expected=(Get-FileHash -LiteralPath (Join-Path $out $entry.Name)).Hash
            if((Get-FileHash -InputStream $stream).Hash -ne $expected){throw "Hash mismatch: $($entry.Name)"}
        }finally{$stream.Dispose()}
    }
}finally{$archive.Dispose()}
Get-Item -LiteralPath (Join-Path $out 'InspectionPhotoRepair.exe'),$target | Select-Object FullName,Length
