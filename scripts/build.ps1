param([switch]$Test, [switch]$WordTest, [switch]$UiTest, [switch]$KernelTest, [switch]$PaneTest, [switch]$NoRust)
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (-not (Test-Path -LiteralPath $framework)) { $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319' }
$compiler = Join-Path $framework 'csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) { throw '需要 Windows .NET Framework 4.8。' }
$bin = Join-Path $repoRoot 'bin'
New-Item -ItemType Directory -Path $bin -Force | Out-Null
# The ribbons and the interface text are generated from shared/ribbon.json and shared/i18n/*/ui.json
# (scripts/generate-ui.js); the committed files must match. The Linux check (scripts/linux-tasks.sh) runs the same test.
$node = Get-Command node -ErrorAction SilentlyContinue
if ($node) {
    & $node.Source (Join-Path $PSScriptRoot 'generate-ui.js') --check
    if ($LASTEXITCODE -ne 0) { throw '界面生成文件不是最新：请运行 node scripts/generate-ui.js 后重试。' }
} else {
    Write-Warning '未找到 Node.js，跳过界面生成文件检查（Linux 检查仍会执行）。'
}
$sources = @(Get-ChildItem -LiteralPath (Join-Path $repoRoot 'addins\word') -Filter '*.cs' | Select-Object -ExpandProperty FullName)
$support = Join-Path $repoRoot 'tests\TestSupport.cs'
$references = @('System.Windows.Forms.dll','System.Drawing.dll','System.IO.Compression.dll','Microsoft.CSharp.dll','System.Net.Http.dll','System.Web.Extensions.dll')
$iconFile = Join-Path $repoRoot 'docs\assets\wordgit-logo.ico'
$sponsorQrFile = Join-Path $repoRoot 'docs\assets\sponsor-qr.jpg'
$options = @('/nologo','/codepage:65001','/langversion:5','/optimize+') + @($references | ForEach-Object { "/reference:$_" })
if (Test-Path -LiteralPath $iconFile -PathType Leaf) { $options += "/resource:$iconFile,WordGit.AppIcon.ico" }
if (Test-Path -LiteralPath $sponsorQrFile -PathType Leaf) { $options += "/resource:$sponsorQrFile,WordGit.SponsorQr.jpg" }
& $compiler @options /target:library "/out:$bin\WordGit.dll" @sources
if ($LASTEXITCODE -ne 0) { throw '插件构建失败。' }
Write-Output "$bin\WordGit.dll"

# The history, branches and remote work live in the Rust core; the add-in only talks to it.
$kernel = Join-Path $bin 'wordgit.exe'
if (-not $NoRust) {
    $cargoPath = $null
    $cargo = Get-Command cargo -ErrorAction SilentlyContinue
    if ($cargo) { $cargoPath = $cargo.Source }
    if (-not $cargoPath) {
        $candidate = Join-Path $env:USERPROFILE '.cargo\bin\cargo.exe'
        if (Test-Path -LiteralPath $candidate) { $cargoPath = $candidate }
    }
    if (-not $cargoPath) { throw '需要 Rust 工具链（cargo）来构建 wordgit 内核。' }
    Push-Location $repoRoot
    try {
        & $cargoPath build --locked --release --package wordgit
        if ($LASTEXITCODE -ne 0) { throw '内核构建失败。' }
    } finally { Pop-Location }
    Copy-Item -LiteralPath (Join-Path $repoRoot 'target\release\wordgit.exe') -Destination $kernel -Force
    Copy-Item -LiteralPath (Join-Path $repoRoot 'target\release\wordgit-launcher.exe') -Destination $bin -Force
    Write-Output $kernel
}

# Each test program is built from all sources plus the shared test helpers. Every requested
# program runs even if an earlier one fails, and the failures are reported together.
$failures = New-Object System.Collections.Generic.List[string]
function Invoke-TestProgram([string]$Name, [string]$Label, [string[]]$Arguments = @(), [string[]]$Extra = @()) {
    $exe = Join-Path $bin ('WordGit.' + $Name + '.exe')
    & $compiler @options @Extra /target:exe "/out:$exe" @sources $support (Join-Path $repoRoot ('tests\' + $Name + '.cs'))
    if ($LASTEXITCODE -ne 0) { $failures.Add($Label + '（构建）'); return }
    & $exe @Arguments
    if ($LASTEXITCODE -ne 0) { $failures.Add($Label) }
}
# Tests compare Chinese text: pin the add-in and the kernels they start to the base language
# whatever the Windows display language is.
$previousLanguage = $env:WORDGIT_LANGUAGE
$env:WORDGIT_LANGUAGE = 'zh-CN'
try {
if ($Test) { Invoke-TestProgram 'UpdatesSmoke' '更新检查测试' }
if ($KernelTest) {
    if (-not (Test-Path -LiteralPath $kernel)) { throw '缺少 bin\wordgit.exe，请先不带 -NoRust 构建。' }
    $env:WORDGIT_SERVICE_EXE = $kernel
    try { Invoke-TestProgram 'KernelSmoke' '内核与 Word 联调测试' } finally { Remove-Item Env:\WORDGIT_SERVICE_EXE -ErrorAction SilentlyContinue }
}
if ($PaneTest) { Invoke-TestProgram 'PaneProbe' '侧栏首帧测试' }
if ($UiTest) { Invoke-TestProgram 'UiSmoke' '界面布局测试' -Arguments @($bin) }
} finally { $env:WORDGIT_LANGUAGE = $previousLanguage }
if ($failures.Count -gt 0) { throw ('测试失败：' + ($failures -join '、')) }
