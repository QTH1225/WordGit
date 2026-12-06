[CmdletBinding()]
param([switch]$Test, [switch]$KernelTest, [switch]$NoBuild, [string]$PreviousPackageRoot)
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $NoBuild) { & (Join-Path $PSScriptRoot 'build.ps1') -Test:$Test -UiTest:$Test -PaneTest:$Test -KernelTest:$KernelTest }
$sourceDll = Join-Path $repoRoot 'bin\WordGit.dll'
$identity = [Reflection.AssemblyName]::GetAssemblyName($sourceDll)
$version = [Diagnostics.FileVersionInfo]::GetVersionInfo($sourceDll).ProductVersion
if ($version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+(-beta\.[1-9][0-9]*)?$' -or $version.Split('-')[0] -ne $identity.Version.ToString(3)) {
    throw '插件的完整版本号与程序集版本不一致。'
}
# addins/word/AddIn.cs is the single source of the version; published documents must agree with it.
$readme = [IO.File]::ReadAllText((Join-Path $repoRoot 'README.md'))
$readmeEn = [IO.File]::ReadAllText((Join-Path $repoRoot 'README.en.md'))
$releasing = [IO.File]::ReadAllText((Join-Path $repoRoot 'docs\RELEASING.md'))
$stale = @()
if ($readme -notmatch [regex]::Escape('WordGit-' + $version + '-Setup.exe')) { $stale += 'README.md 安装包名' }
if ($readmeEn -notmatch [regex]::Escape('WordGit-' + $version + '-Setup.exe')) { $stale += 'README.en.md 安装包名' }
if ($releasing -notmatch [regex]::Escape('WordGit ' + $version)) { $stale += 'docs/RELEASING.md 当前版本' }
$otherVersions = [regex]::Matches($readme, 'WordGit[ -](\d+\.\d+\.\d+(?:-beta\.\d+)?)') | ForEach-Object { $_.Groups[1].Value } | Where-Object { $_ -ne $version } | Select-Object -Unique
if ($otherVersions) { $stale += ('README.md 仍提到 ' + ($otherVersions -join '、')) }
$otherVersionsEn = [regex]::Matches($readmeEn, 'WordGit[ -](\d+\.\d+\.\d+(?:-beta\.\d+)?)') | ForEach-Object { $_.Groups[1].Value } | Where-Object { $_ -ne $version } | Select-Object -Unique
if ($otherVersionsEn) { $stale += ('README.en.md 仍提到 ' + ($otherVersionsEn -join '、')) }
if ($stale.Count -gt 0) { throw ('文档版本与插件版本 ' + $version + ' 不一致：' + ($stale -join '；')) }
$bin = Join-Path $repoRoot 'bin'
$work = Join-Path $bin ('package-' + [Guid]::NewGuid().ToString('N').Substring(0,12))
$package = Join-Path $work ("WordGit-" + $version)
$dist = Join-Path $repoRoot 'dist'
New-Item -ItemType Directory -Path $package,$dist -Force | Out-Null
try {
    # Keep these entry points beside Setup.exe in the distributable ZIP.
    $bundleScripts = @('install.ps1','Install.cmd','Uninstall.cmd','Check.cmd')
    $allowlist = $bundleScripts + @('bin/WordGit.dll','bin/wordgit.exe','bin/wordgit-launcher.exe','README.md','README.en.md',
        'docs/assets/','docs/USAGE.md','docs/DEVELOPMENT.md','docs/RELEASING.md','docs/WPS.md','docs/INSTALL-DISCLAIMER.md','docs/INSTALL-DISCLAIMER.en.md','LICENSE','addins/wps/')
    # 目录项（以 / 结尾）展开成逐个文件，安装包里统一将 addins/wps/ 打包为 addin-wps/ 保持用户安装命令兼容。
    $entries = @()
    foreach ($name in $allowlist) {
        if (-not $name.EndsWith('/')) { $entries += [PSCustomObject]@{ Source=$name; Target=$name }; continue }
        $folder = Join-Path $repoRoot $name.TrimEnd('/')
        if (-not (Test-Path -LiteralPath $folder -PathType Container)) { throw "发布目录缺失：$name" }
        $targetPrefix = if ($name -eq 'addins/wps/') { 'addin-wps/' } else { $name }
        $entries += @(Get-ChildItem -LiteralPath $folder -Recurse -File | ForEach-Object {
            $rel = $_.FullName.Substring($repoRoot.Length + 1).Replace('\', '/')
            $targetRel = $targetPrefix + $rel.Substring($name.Length)
            [PSCustomObject]@{ Source=$rel; Target=$targetRel }
        })
    }
    $files = @()
    $number = 0
    foreach ($entry in $entries) {
        $sourceDirectory = if ($bundleScripts -contains $entry.Source) { $PSScriptRoot } else { $repoRoot }
        $from = Join-Path $sourceDirectory $entry.Source
        $to = Join-Path $package $entry.Target
        if (-not(Test-Path -LiteralPath $from -PathType Leaf)) { throw "发布文件缺失：$($entry.Source)" }
        New-Item -ItemType Directory -Path ([IO.Path]::GetDirectoryName($to)) -Force | Out-Null
        Copy-Item -LiteralPath $from -Destination $to -Force
        if ([IO.Path]::GetExtension($to) -eq '.ps1') { [IO.File]::WriteAllText($to,[IO.File]::ReadAllText($to),[Text.UTF8Encoding]::new($true)) }
        $files += [PSCustomObject]@{ Path=$entry.Target; Sha256=(Get-FileHash -LiteralPath $to -Algorithm SHA256).Hash; Resource=('WordGit.Payload.' + $number.ToString('000')) }
        $number++
    }
    $manifest = [PSCustomObject]@{ Version=$identity.Version.ToString(); Files=$files }
    [IO.File]::WriteAllText((Join-Path $package 'manifest.json'),($manifest | ConvertTo-Json -Depth 5),[Text.UTF8Encoding]::new($true))
    $generated = Join-Path $work 'Version.cs'
    [IO.File]::WriteAllText($generated,('[assembly:System.Reflection.AssemblyVersion("' + $identity.Version.ToString() + '")][assembly:System.Reflection.AssemblyFileVersion("' + $identity.Version.ToString() + '")]'),[Text.UTF8Encoding]::new($true))
    $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    if (-not(Test-Path -LiteralPath $framework)) { $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319' }
    $compiler = Join-Path $framework 'csc.exe'
    if (-not (Test-Path -LiteralPath $compiler)) { throw '需要 Windows .NET Framework 4.8。' }
    $setupManifest = Join-Path $work 'setup.manifest'
    $manifestTemplate = [IO.File]::ReadAllText((Join-Path $repoRoot 'addins\installer\setup.manifest'))
    if ($manifestTemplate -notmatch 'version="1\.0\.0\.0" name="WordGit\.Setup"') { throw 'addins\installer\setup.manifest 的版本占位符已变化。' }
    [IO.File]::WriteAllText($setupManifest, $manifestTemplate.Replace('version="1.0.0.0" name="WordGit.Setup"',
        'version="' + $identity.Version.ToString() + '" name="WordGit.Setup"'), [Text.UTF8Encoding]::new($false))
    $options = @('/nologo','/codepage:65001','/langversion:5','/optimize+','/platform:anycpu',
        '/reference:System.Windows.Forms.dll','/reference:System.Drawing.dll','/reference:System.Web.Extensions.dll')
    $resources = @('/resource:' + (Join-Path $package 'manifest.json') + ',WordGit.Manifest')
    foreach ($file in $files) { $resources += '/resource:' + (Join-Path $package $file.Path) + ',' + $file.Resource }
    $setup = Join-Path $package 'WordGit.Setup.exe'
    $setupSources = @((Join-Path $repoRoot 'addins\installer\Setup.cs'), (Join-Path $repoRoot 'addins\installer\InstallDisclaimer.cs'), $generated)
    $setupIcon = Join-Path $repoRoot 'docs\assets\wordgit-logo.ico'
    if (Test-Path -LiteralPath $setupIcon -PathType Leaf) { $options += ('/win32icon:' + $setupIcon) }
    & $compiler @options @resources /target:winexe ('/win32manifest:' + $setupManifest) ("/out:$setup") @setupSources
    if ($LASTEXITCODE -ne 0) { throw '安装程序构建失败。' }
    if ($Test) {
        $smoke = Join-Path $work 'SetupSmoke.exe'
        & $compiler @options @resources /target:exe /main:WordGitSetup.SetupSmoke ("/out:$smoke") @setupSources (Join-Path $repoRoot 'addins\installer\SetupSmoke.cs')
        if ($LASTEXITCODE -ne 0) { throw '安装界面测试构建失败。' }
        $windowsPowerShell = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
        # The installer targets Windows PowerShell 5.1; give it its own module path, not pwsh's.
        $modulePath = $env:PSModulePath
        $testArguments = @('-PackageRoot', $package, '-SetupSmoke', $smoke, '-ScreenshotDirectory', $bin)
        if ($PreviousPackageRoot) { $testArguments += @('-PreviousPackageRoot', [IO.Path]::GetFullPath($PreviousPackageRoot)) }
        Remove-Item Env:PSModulePath -ErrorAction SilentlyContinue
        try {
            & $windowsPowerShell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $repoRoot 'tests\Installer.Tests.ps1') @testArguments
        }
        finally { $env:PSModulePath = $modulePath }
        if ($LASTEXITCODE -ne 0) { throw '安装器集成测试失败。' }
    }
    $exe = Join-Path $dist ("WordGit-" + $version + "-Setup.exe")
    $zip = Join-Path $dist ("WordGit-" + $version + "-windows.zip")
    Copy-Item -LiteralPath $setup -Destination $exe -Force
    Compress-Archive -LiteralPath $package -DestinationPath $zip -CompressionLevel Optimal -Force
    $sums = @($exe,$zip) | ForEach-Object { (Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash.ToLowerInvariant() + '  ' + [IO.Path]::GetFileName($_) }
    [IO.File]::WriteAllLines((Join-Path $dist 'SHA256SUMS.txt'),$sums,[Text.Encoding]::ASCII)
    Write-Output $exe
    Write-Output $zip
    Write-Output (Join-Path $dist 'SHA256SUMS.txt')
} finally {
    $target = [IO.Path]::GetFullPath($work)
    $parent = [IO.Path]::GetFullPath($bin) + [IO.Path]::DirectorySeparatorChar
    if ($target.StartsWith($parent,[StringComparison]::OrdinalIgnoreCase) -and [IO.Path]::GetFileName($target) -match '^package-[a-f0-9]{12}$' -and (Test-Path -LiteralPath $target)) {
        Remove-Item -LiteralPath $target -Recurse -Force
    }
}
