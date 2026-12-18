$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root
$outDir = Join-Path $root '打包'

Write-Host '==================================================' -ForegroundColor Cyan
Write-Host '  WallpaperAutoer 一键发布单文件打包 (Release x64)' -ForegroundColor Cyan
Write-Host '==================================================' -ForegroundColor Cyan
Write-Host ''

if (Test-Path $outDir) {
    Write-Host '[1/3] 清理旧的打包目录...' -ForegroundColor Yellow
    Remove-Item -Recurse -Force $outDir
}
New-Item -ItemType Directory -Path $outDir | Out-Null

Write-Host '[2/3] 正在编译并打包为单个 EXE 文件...' -ForegroundColor Yellow
& dotnet publish 'src\WallpaperAutoer.App\WallpaperAutoer.App.csproj' -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o $outDir

if ($LASTEXITCODE -ne 0) {
    Write-Host ''
    Write-Host '[失败] 打包过程中出现错误，请检查上方输出信息。' -ForegroundColor Red
    Read-Host '按回车键退出'
    exit 1
}

Write-Host ''
Write-Host "[3/3] 打包完成！输出目录：$outDir" -ForegroundColor Green
Write-Host '主程序：WallpaperAutoer.App.exe' -ForegroundColor Green
Start-Process explorer.exe $outDir