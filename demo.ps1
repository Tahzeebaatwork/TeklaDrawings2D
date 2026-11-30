param(
    [Parameter(Mandatory = $true, Position = 0, ValueFromRemainingArguments = $true)]
    [string[]]$Marks,
    [string]$Repo = 'D:\Github\TeklaDrawings2D',
    [switch]$NoBuild
)
$ErrorActionPreference = 'Stop'

if (-not (Get-Process -Name TeklaStructures -ErrorAction SilentlyContinue)) {
    Write-Host 'Tekla Structures is not running. Open the model first.' -ForegroundColor Red
    exit 1
}

$proj = @(Get-ChildItem -Path $Repo -Recurse -Filter Sheet1Runner.csproj)
if ($proj.Count -ne 1) {
    Write-Host "Expected one Sheet1Runner.csproj under $Repo, found $($proj.Count)." -ForegroundColor Red
    $proj | ForEach-Object { Write-Host $_.FullName }
    exit 1
}

if (-not $NoBuild) {
    dotnet build $proj[0].FullName -c Release -p:Platform=x64
    if ($LASTEXITCODE -ne 0) { Write-Host 'Build failed.' -ForegroundColor Red; exit 1 }
}

$exe = Get-ChildItem -Path $proj[0].DirectoryName -Recurse -Filter Sheet1Runner.exe |
    Where-Object { $_.FullName -match '\\bin\\.*Release' } |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $exe) { Write-Host 'Sheet1Runner.exe not found. Run without -NoBuild.' -ForegroundColor Red; exit 1 }

$failed = @()
foreach ($m in $Marks) {
    Write-Host "== $m ==" -ForegroundColor Cyan
    & $exe.FullName $m
    if ($LASTEXITCODE -ne 0) { $failed += $m }
}

if ($failed.Count -gt 0) {
    Write-Host "FAILED: $($failed -join ', ')" -ForegroundColor Red
    exit 1
}
Write-Host 'All walls finished. Open the drawings in Tekla and check them.' -ForegroundColor Green
