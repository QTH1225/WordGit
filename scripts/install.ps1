[CmdletBinding()]
param(
    [switch]$Uninstall,
    [switch]$CheckOnly,
    [switch]$Plan,
    [switch]$LibraryOnly,
    [string]$SetupExecutable,
    [string]$DataDirectory,
    # A MinGit ZIP downloaded beforehand, for machines without internet access.
    [string]$GitArchive,
    # Initial interface language saved to settings.json: auto, zh-CN, or en. Empty keeps any existing choice.
    [string]$Language,
    # Optional writable temporary folder for corporate PCs where %TEMP% is restricted.
    [string]$TempDirectory,
    # Machine-wide (HKLM) copy of this account's COM classes, for computers where Word ignores the
    # per-user ones (issue #6). Register/Remove need administrator rights; Status reports
    # none, foreign (another account's install), current or stale.
    [ValidateSet('Status', 'Register', 'Remove')]
    [string]$MachineRegistration
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = New-Object Text.UTF8Encoding($false)
# Must match the [Guid]/[ProgId] attributes in addins/word/AddIn.cs and addins/word/HistoryPane.cs;
# tests/Installer.Tests.ps1 compares them with the built assembly.
$WordGitConnectClsid = '{C5707F76-F46F-4A11-800B-18E7D98377D3}'
$WordGitPaneClsid = '{F55EC3C1-B725-4ED8-9CA6-ED51D07C3361}'
$WordGitConnectProgId = 'WordGit.Connect'
$WordGitPaneProgId = 'WordGit.HistoryPane'
$WordGitWorkspaceClsid = '{0A5CA3F1-133A-4E74-9498-50CD373364BE}'
$WordGitWorkspaceProgId = 'WordGit.WorkspacePane'
$WordGitTopTabsClsid = '{7E3B9D42-5C81-4F2A-9B14-6D8E2A41C905}'
$WordGitTopTabsProgId = 'WordGit.TopTabsPane'
$WordGitStartupKey = 'Software\Microsoft\Windows\CurrentVersion\Run'

function Get-WordGitRegistryViews {
    if ([Environment]::Is64BitOperatingSystem) { [Microsoft.Win32.RegistryView]::Registry64 }
    [Microsoft.Win32.RegistryView]::Registry32
}

function Test-WordGitWindows10OrLater {
    if ([Environment]::OSVersion.Version.Major -ge 10) { return $true }
    try {
        $nt = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Default)
        try {
            $verKey = $nt.OpenSubKey('SOFTWARE\Microsoft\Windows NT\CurrentVersion')
            if ($verKey) {
                try {
                    $major = $verKey.GetValue('CurrentMajorVersionNumber')
                    if ($null -ne $major -and [int]$major -ge 10) { return $true }
                } finally { $verKey.Dispose() }
            }
        } finally { $nt.Dispose() }
    } catch { }
    $false
}

function Get-WordGitEnvironment {
    if (-not [Environment]::Is64BitOperatingSystem -or -not (Test-WordGitWindows10OrLater)) {
        throw 'WordGit 需要 64 位 Windows 10 或 Windows 11 系统，不支持 Windows 7 / 8.1 或 32 位 Windows。'
    }
    $wordPath = $null
    foreach ($view in (Get-WordGitRegistryViews)) {
        foreach ($hive in @([Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryHive]::CurrentUser)) {
            $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey($hive, $view)
            try {
                $key = $base.OpenSubKey('SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\WINWORD.EXE')
                if ($key) {
                    try {
                        $candidate = ([string]$key.GetValue('')).Trim('"')
                        if ($candidate -and (Test-Path -LiteralPath $candidate -PathType Leaf)) { $wordPath = $candidate }
                    } finally { $key.Dispose() }
                }
            } finally { $base.Dispose() }
            if ($wordPath) { break }
        }
        if ($wordPath) { break }
    }
    if (-not $wordPath) { throw '未找到 Windows 桌面版 Microsoft Word。请先安装 Word。' }
    $reader = New-Object IO.BinaryReader([IO.File]::OpenRead($wordPath))
    try {
        if ($reader.ReadUInt16() -ne 0x5A4D) { throw 'Word 程序格式无效。' }
        $reader.BaseStream.Position = 0x3C
        $offset = $reader.ReadInt32()
        $reader.BaseStream.Position = $offset
        if ($reader.ReadUInt32() -ne 0x4550) { throw '无法识别 Word 程序架构。' }
        $machine = $reader.ReadUInt16()
    } finally { $reader.Dispose() }
    if ($machine -eq 0x8664) { $wordBits = 64 }
    elseif ($machine -eq 0x14C) { $wordBits = 32 }
    else { throw '当前安装程序支持 x86/x64 Word，尚未验证 ARM 原生 Word。' }

    $release = 0
    foreach ($view in (Get-WordGitRegistryViews)) {
        $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, $view)
        try {
            $key = $base.OpenSubKey('SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full')
            if ($key) {
                try { $release = [Math]::Max($release, [int]$key.GetValue('Release', 0)) }
                finally { $key.Dispose() }
            }
        } finally { $base.Dispose() }
    }
    if ($release -lt 528040) { throw '需要 .NET Framework 4.8 或更新版本。下载：https://dotnet.microsoft.com/download/dotnet-framework/net48' }

    # Git is optional here: without a system Git 2.46+, the kernel downloads a pinned MinGit during
    # installation (see Install-WordGitGit), so a missing or old Git is reported, not fatal.
    $git = $null
    $explicit = [Environment]::GetEnvironmentVariable('WORDGIT_GIT')
    if (-not $explicit) { $explicit = [Environment]::GetEnvironmentVariable('WORDGIT_GIT', 'User') }
    if ($explicit) {
        if (-not [IO.Path]::IsPathRooted($explicit) -or -not (Test-Path -LiteralPath $explicit -PathType Leaf)) {
            throw 'WORDGIT_GIT 必须是有效 git.exe 的绝对路径。'
        }
        $git = $explicit
    } else {
        $command = Get-Command git.exe -ErrorAction SilentlyContinue
        if ($command) { $git = $command.Source }
        foreach ($folder in @($env:ProgramFiles, ${env:ProgramFiles(x86)}, (Join-Path $env:LOCALAPPDATA 'Programs'))) {
            if ($git -or -not $folder) { continue }
            $candidate = Join-Path $folder 'Git\cmd\git.exe'
            if (Test-Path -LiteralPath $candidate -PathType Leaf) { $git = $candidate }
        }
    }
    $gitVersion = $null
    if ($git) {
        $gitVersionText = (& $git --version 2>&1 | Out-String).Trim()
        if ($LASTEXITCODE -eq 0 -and $gitVersionText -match 'git version (\d+\.\d+\.\d+)') { $gitVersion = [version]$Matches[1] }
    }
    if (-not $gitVersion -or $gitVersion -lt [version]'2.46.0') { $git = $null }
    [PSCustomObject]@{ WordPath = $wordPath; WordBits = $wordBits; GitPath = $git; GitVersion = $(if ($git) { $gitVersion.ToString() } else { $null }); FrameworkRelease = $release }
}

# Uses a system Git 2.46+ when there is one; otherwise downloads the pinned MinGit (domestic mirrors
# first, SHA-256 checked) or installs it from -GitArchive. A failure does not abort the install:
# WordGit offers the same download again when it first needs Git.
function Install-WordGitGit([string]$Kernel, [string]$Archive) {
    if (-not (Test-Path -LiteralPath $Kernel -PathType Leaf)) { return }
    $arguments = @('git', 'install')
    if ($Archive) { $arguments += @('--archive', [IO.Path]::GetFullPath($Archive)) }
    & $Kernel @arguments 2>&1 | ForEach-Object { Write-Output ([string]$_) }
    if ($LASTEXITCODE -ne 0) {
        Write-Output 'Git 暂未安装成功。安装仍会继续；首次使用时 WordGit 会提示再次下载，也可以选择已下载的 MinGit 压缩包。'
    }
}

function Get-WordGitInstallDirectory {
    $parent = [IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'WordGit'))
    $target = [IO.Path]::GetFullPath((Join-Path $parent 'app'))
    if (-not $target.StartsWith($parent + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or
        [IO.Path]::GetFileName($target) -ne 'app') { throw '安装目录校验失败。' }
    $target
}

function Test-WordGitTempWritable([string]$Candidate) {
    if ([string]::IsNullOrWhiteSpace($Candidate)) { return $null }
    try {
        $full = [IO.Path]::GetFullPath($Candidate.Trim())
        [void][IO.Directory]::CreateDirectory($full)
        $probeDir = Join-Path $full ('WordGit-Probe-' + [Guid]::NewGuid().ToString('N'))
        [void][IO.Directory]::CreateDirectory($probeDir)
        try {
            $probeFile = Join-Path $probeDir 'probe.tmp'
            [IO.File]::WriteAllText($probeFile, 'ok', [Text.Encoding]::ASCII)
            Remove-Item -LiteralPath $probeFile -Force -ErrorAction Stop
        } finally {
            Remove-Item -LiteralPath $probeDir -Recurse -Force -ErrorAction SilentlyContinue
        }
        return $full
    } catch {
        return $null
    }
}

function Resolve-WordGitTempDirectory([string]$Requested, [string]$InstallDirectory, [string]$SourceRoot) {
    if (-not [string]::IsNullOrWhiteSpace($Requested)) {
        $verified = Test-WordGitTempWritable $Requested
        if (-not $verified) { throw "指定的临时目录无法写入：$Requested" }
        return $verified
    }
    $candidates = New-Object 'System.Collections.Generic.List[string]'
    foreach ($envName in @('WORDGIT_TEMP', 'TEMP', 'TMP')) {
        $val = [Environment]::GetEnvironmentVariable($envName)
        if (-not $val) { $val = [Environment]::GetEnvironmentVariable($envName, 'User') }
        if ($val) { [void]$candidates.Add($val) }
    }
    try { [void]$candidates.Add([IO.Path]::GetTempPath()) } catch { }
    if ($env:WORDGIT_HOME) { [void]$candidates.Add((Join-Path $env:WORDGIT_HOME 'temp')) }
    if ($InstallDirectory) {
        $dataHome = Split-Path -Parent $InstallDirectory
        if ($dataHome) { [void]$candidates.Add((Join-Path $dataHome 'temp')) }
    }
    if ($env:LOCALAPPDATA) { [void]$candidates.Add((Join-Path $env:LOCALAPPDATA 'WordGit\temp')) }
    if ($SourceRoot) { [void]$candidates.Add((Join-Path $SourceRoot 'WordGit-Temp')) }
    if ($env:USERPROFILE) { [void]$candidates.Add((Join-Path $env:USERPROFILE 'WordGit-Temp')) }
    foreach ($candidate in $candidates) {
        $verified = Test-WordGitTempWritable $candidate
        if ($verified) { return $verified }
    }
    throw '未找到可写入的临时目录。请通过 -TempDirectory 参数或环境变量 WORDGIT_TEMP 指定有写入权限的文件夹。'
}

function Set-WordGitRegistryValue($Base, [string]$Path, [string]$Name, $Value, [Microsoft.Win32.RegistryValueKind]$Kind = 'String') {
    $key = $Base.CreateSubKey($Path)
    try { $key.SetValue($Name, $Value, $Kind) } finally { $key.Dispose() }
}

function Register-WordGitClass($Base, [string]$ClassId, [string]$ProgId, [string]$Assembly, [string]$Version, [string]$CodeBase, [string]$Threading) {
    $class = "Software\Classes\CLSID\$ClassId"
    $server = "$class\InprocServer32"
    Set-WordGitRegistryValue $Base $class '' $ProgId
    Set-WordGitRegistryValue $Base "$class\ProgId" '' $ProgId
    Set-WordGitRegistryValue $Base "Software\Classes\$ProgId" '' $ProgId
    Set-WordGitRegistryValue $Base "Software\Classes\$ProgId\CLSID" '' $ClassId
    Set-WordGitRegistryValue $Base $server '' 'mscoree.dll'
    Set-WordGitRegistryValue $Base $server 'ThreadingModel' $Threading
    foreach ($path in @($server, "$server\$Version")) {
        Set-WordGitRegistryValue $Base $path 'Class' $ProgId
        Set-WordGitRegistryValue $Base $path 'Assembly' $Assembly
        Set-WordGitRegistryValue $Base $path 'RuntimeVersion' 'v4.0.30319'
        Set-WordGitRegistryValue $Base $path 'CodeBase' $CodeBase
    }
}

function Register-WordGitClasses($Base, [string]$Assembly, [string]$Version, [string]$CodeBase) {
    Register-WordGitClass $Base $WordGitConnectClsid $WordGitConnectProgId $Assembly $Version $CodeBase 'Both'
    Register-WordGitClass $Base $WordGitPaneClsid $WordGitPaneProgId $Assembly $Version $CodeBase 'Apartment'
    Register-WordGitClass $Base $WordGitWorkspaceClsid $WordGitWorkspaceProgId $Assembly $Version $CodeBase 'Apartment'
    Register-WordGitClass $Base $WordGitTopTabsClsid $WordGitTopTabsProgId $Assembly $Version $CodeBase 'Apartment'
    foreach ($classId in @($WordGitPaneClsid, $WordGitWorkspaceClsid, $WordGitTopTabsClsid)) {
        $control = $Base.CreateSubKey("Software\Classes\CLSID\$classId\Control")
        $control.Dispose()
    }
}

function Remove-WordGitClasses($Base) {
    foreach ($path in @(
        "Software\Classes\CLSID\$WordGitConnectClsid",
        "Software\Classes\$WordGitConnectProgId",
        "Software\Classes\CLSID\$WordGitPaneClsid",
        "Software\Classes\$WordGitPaneProgId",
        "Software\Classes\CLSID\$WordGitWorkspaceClsid",
        "Software\Classes\$WordGitWorkspaceProgId",
        "Software\Classes\CLSID\$WordGitTopTabsClsid",
        "Software\Classes\$WordGitTopTabsProgId"
    )) { $Base.DeleteSubKeyTree($path, $false) }
}

function Register-WordGitPlugin($Base, [string]$Assembly, [string]$Version, [string]$CodeBase) {
    Register-WordGitClasses $Base $Assembly $Version $CodeBase
    $addin = "Software\Microsoft\Office\Word\Addins\$WordGitConnectProgId"
    Set-WordGitRegistryValue $Base $addin 'FriendlyName' 'WordGit'
    Set-WordGitRegistryValue $Base $addin 'Description' 'Word 本地 Git 版本管理'
    Set-WordGitRegistryValue $Base $addin 'LoadBehavior' 3 'DWord'
    # WPS 文字现在通过 JS 加载项工作；早期版本把同一个 COM 加载项也注册给 WPS，
    # 升级时清掉，否则 WPS 会同时加载两个同名功能区。
    Remove-WordGitLegacyWps $Base
}

function Remove-WordGitLegacyWps($Base) {
    $Base.DeleteSubKeyTree("Software\Kingsoft\Office\WPS\Addins\$WordGitConnectProgId", $false)
    $list = $Base.OpenSubKey('Software\Kingsoft\Office\WPS\AddinsWL', $true)
    if (-not $list) { return }
    try {
        if ($list.GetValueNames() -contains $WordGitConnectProgId) { $list.DeleteValue($WordGitConnectProgId, $false) }
    } finally { $list.Dispose() }
}

function Remove-WordGitRegistration($Base) {
    foreach ($path in @(
        "Software\Microsoft\Office\Word\Addins\$WordGitConnectProgId",
        "Software\Microsoft\Office\Word\AddinsData\$WordGitConnectProgId",
        'Software\Microsoft\Windows\CurrentVersion\Uninstall\WordGit'
    )) { $Base.DeleteSubKeyTree($path, $false) }
    Remove-WordGitClasses $Base
    try {
        $run = $Base.OpenSubKey($WordGitStartupKey, $true)
        if ($run) { try { $run.DeleteValue('WordGit', $false) } finally { $run.Dispose() } }
    } catch [System.Security.SecurityException] { }
    Remove-WordGitLegacyWps $Base
}

# ---- Machine-wide COM classes (issue #6) ----
# On some computers Word ignores COM classes registered under HKCU\Software\Classes (for example
# when Word runs elevated): it unticks the add-in and WordGit code never runs. A copy under
# HKLM\SOFTWARE\Classes is honoured there. Only this account's own classes are mirrored, and a
# copy is recognised as ours when its CodeBase lies in this account's WordGit\app folder.

function Select-WordGitText([string]$Chinese, [string]$English) {
    if ([Globalization.CultureInfo]::CurrentUICulture.Name.StartsWith('zh', [StringComparison]::OrdinalIgnoreCase)) { $Chinese } else { $English }
}

function Test-WordGitElevated {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    try { (New-Object Security.Principal.WindowsPrincipal($identity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) }
    finally { $identity.Dispose() }
}

# Formats a local or UNC assembly path the same way .NET AssemblyName.CodeBase / regasm /codebase
# does: forward slashes without percent-encoding spaces, '#' or '%'. Windows mscoree.dll looks up
# InprocServer32\CodeBase without URL-unescaping '%20', so ([Uri]$path).AbsoluteUri fails with
# 0x80070002 whenever the Windows account name or path contains spaces or URI-reserved characters.
function ConvertTo-WordGitCodeBase([string]$Path) {
    $full = [IO.Path]::GetFullPath($Path)
    if ($full.StartsWith('\\', [StringComparison]::Ordinal)) {
        'file://' + $full.Substring(2).Replace('\', '/')
    } else {
        'file:///' + $full.Replace('\', '/')
    }
}

function ConvertFrom-WordGitCodeBase([string]$CodeBase, [string]$InstallDirectory = '') {
    if ([string]::IsNullOrWhiteSpace($CodeBase)) { return $null }
    $trimmed = $CodeBase.Trim()
    try {
        if ($trimmed.StartsWith('file:///', [StringComparison]::OrdinalIgnoreCase)) {
            $raw = $trimmed.Substring(8).Replace('/', '\')
        } elseif ($trimmed.StartsWith('file://', [StringComparison]::OrdinalIgnoreCase)) {
            $raw = '\\' + $trimmed.Substring(7).Replace('/', '\')
        } elseif ([IO.Path]::IsPathRooted($trimmed)) {
            return [IO.Path]::GetFullPath($trimmed)
        } else {
            return $null
        }
        $literal = [IO.Path]::GetFullPath($raw)
        if ($InstallDirectory) {
            $root = [IO.Path]::GetFullPath($InstallDirectory).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
            if ($literal.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) { return $literal }
        }
        if ([IO.File]::Exists($literal)) { return $literal }
        $parent = [IO.Path]::GetDirectoryName($literal)
        if ($parent -and [IO.Directory]::Exists($parent)) { return $literal }
        # Legacy v0.15.2 and older wrote ([Uri]$installed).AbsoluteUri (e.g. Binshuai%20Liu).
        if ($raw -match '%[0-9A-Fa-f]{2}') {
            return [IO.Path]::GetFullPath([Uri]::UnescapeDataString($raw))
        }
        return $literal
    } catch {
        return $null
    }
}

function Get-WordGitClassCodeBase($Base) {
    $key = $Base.OpenSubKey("Software\Classes\CLSID\$WordGitConnectClsid\InprocServer32")
    if (-not $key) { return $null }
    try { [string]$key.GetValue('CodeBase') } finally { $key.Dispose() }
}

function Test-WordGitOwnedCodeBase([string]$CodeBase, [string]$InstallDirectory) {
    $file = ConvertFrom-WordGitCodeBase $CodeBase $InstallDirectory
    if (-not $file) { return $false }
    $root = [IO.Path]::GetFullPath($InstallDirectory).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    $file.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)
}

# none: no machine copy; foreign: another account's install; current: matches this account's
# registration; stale: ours, but this account now registers another DLL or none at all.
function Get-WordGitMachineState($Machine, $User, [string]$InstallDirectory) {
    $machineCodeBase = Get-WordGitClassCodeBase $Machine
    if (-not $machineCodeBase) { return 'none' }
    if (-not (Test-WordGitOwnedCodeBase $machineCodeBase $InstallDirectory)) { return 'foreign' }
    if ($machineCodeBase -eq (Get-WordGitClassCodeBase $User)) { 'current' } else { 'stale' }
}

function Get-WordGitMachineStatus([string]$InstallDirectory) {
    $states = foreach ($view in (Get-WordGitRegistryViews)) {
        $machine = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, $view)
        $user = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::CurrentUser, $view)
        try { Get-WordGitMachineState $machine $user $InstallDirectory } finally { $machine.Dispose(); $user.Dispose() }
    }
    foreach ($state in @('stale', 'current', 'foreign')) { if ($states -contains $state) { return $state } }
    'none'
}

function Assert-WordGitElevated {
    if (-not (Test-WordGitElevated)) {
        throw (Select-WordGitText '需要管理员权限。请在安装程序中点击“Word 无法加载 WordGit？修复（需管理员）”，或以管理员身份运行本脚本。' `
            'Administrator rights are required. In Setup, click "Word can''t load WordGit? Repair (admin)", or run this script as administrator.')
    }
}

function Register-WordGitMachineClasses([string]$InstallDirectory) {
    Assert-WordGitElevated
    $registered = 0
    foreach ($view in (Get-WordGitRegistryViews)) {
        $machine = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, $view)
        $user = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::CurrentUser, $view)
        try {
            $key = $user.OpenSubKey("Software\Classes\CLSID\$WordGitConnectClsid\InprocServer32")
            if (-not $key) { continue }
            try { $assembly = [string]$key.GetValue('Assembly'); $codeBase = [string]$key.GetValue('CodeBase') } finally { $key.Dispose() }
            $dllFile = ConvertFrom-WordGitCodeBase $codeBase $InstallDirectory
            if (-not $assembly -or -not (Test-WordGitOwnedCodeBase $codeBase $InstallDirectory) -or
                -not $dllFile -or -not (Test-Path -LiteralPath $dllFile -PathType Leaf)) { continue }
            $version = (New-Object Reflection.AssemblyName($assembly)).Version.ToString()
            $canonicalCodeBase = ConvertTo-WordGitCodeBase $dllFile
            if ($codeBase -ne $canonicalCodeBase) {
                Register-WordGitPlugin $user $assembly $version $canonicalCodeBase
                $codeBase = $canonicalCodeBase
            }
            Register-WordGitClasses $machine $assembly $version $codeBase
            # After a failed load Word lowers LoadBehavior to 2; tick the add-in again.
            $addin = $user.OpenSubKey("Software\Microsoft\Office\Word\Addins\$WordGitConnectProgId", $true)
            if ($addin) { try { $addin.SetValue('LoadBehavior', 3, [Microsoft.Win32.RegistryValueKind]::DWord) } finally { $addin.Dispose() } }
            $registered++
        } finally { $machine.Dispose(); $user.Dispose() }
    }
    if ($registered -eq 0) {
        throw (Select-WordGitText '当前账户下没有找到已安装的 WordGit。请先点击“安装 / 更新”；如果授权时使用的是另一个管理员账户，请登录安装 WordGit 的账户后再修复。' `
            'No WordGit installation was found for this account. Click "Install / Update" first; if you approved with a different administrator account, sign in to the account that installed WordGit and repair from there.')
    }
    Write-Output (Select-WordGitText '已为本机所有账户注册 WordGit 组件，并重新启用了 WordGit 加载项。请重新打开 Word。' `
        'WordGit components are now registered for all accounts on this computer and the add-in is enabled again. Reopen Word.')
}

function Remove-WordGitMachineClasses([string]$InstallDirectory) {
    Assert-WordGitElevated
    foreach ($view in (Get-WordGitRegistryViews)) {
        $machine = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, $view)
        try {
            if (Test-WordGitOwnedCodeBase (Get-WordGitClassCodeBase $machine) $InstallDirectory) { Remove-WordGitClasses $machine }
        } finally { $machine.Dispose() }
    }
    Write-Output (Select-WordGitText '已移除为本机所有账户注册的 WordGit 组件。' 'Removed the machine-wide WordGit components.')
}

# Keeps the machine copy in step with a new install. Without administrator rights an outdated copy
# cannot be rewritten; its DLL path is returned so the cleanup keeps that file and Word can still load it.
function Update-WordGitMachineClasses($View, [string]$InstallDirectory, [string]$Assembly, [string]$Version, [string]$CodeBase) {
    $machine = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, $View)
    try {
        $existing = Get-WordGitClassCodeBase $machine
        if ($existing -and -not (Test-WordGitOwnedCodeBase $existing $InstallDirectory)) { return }
        if (Test-WordGitElevated) { Register-WordGitClasses $machine $Assembly $Version $CodeBase; return }
        if ($existing -and $existing -ne $CodeBase) { ConvertFrom-WordGitCodeBase $existing $InstallDirectory }
    } finally { $machine.Dispose() }
}

function Stop-WordGitKernel([string]$InstallDirectory) {
    $destination = Assert-WordGitAppDirectory $InstallDirectory
    $root = [IO.Path]::GetFullPath($destination) + [IO.Path]::DirectorySeparatorChar
    $dataHome = Split-Path -Parent $destination
    $targetIds = New-Object 'System.Collections.Generic.HashSet[int]'

    $serviceFile = Join-Path $dataHome 'service.json'
    if (Test-Path -LiteralPath $serviceFile -PathType Leaf) {
        try {
            $record = Get-Content -LiteralPath $serviceFile -Encoding UTF8 -Raw | ConvertFrom-Json
            if ($record -and $record.pid -is [int] -and $record.pid -gt 0) { [void]$targetIds.Add([int]$record.pid) }
        } catch { }
    }

    if (-not $env:WORDGIT_HOME) {
        try {
            foreach ($conn in @(Get-NetTCPConnection -LocalAddress '127.0.0.1' -LocalPort 47821 -State Listen -ErrorAction SilentlyContinue)) {
                if ($conn.OwningProcess -gt 0) { [void]$targetIds.Add([int]$conn.OwningProcess) }
            }
        } catch { }
    }

    foreach ($running in @(Get-Process -Name 'wordgit' -ErrorAction SilentlyContinue)) {
        $shouldStop = $targetIds.Contains($running.Id)
        if (-not $shouldStop) {
            $path = $null
            try { $path = $running.Path } catch [System.ComponentModel.Win32Exception] { } catch [System.InvalidOperationException] { }
            if ($path -and [IO.Path]::GetFullPath($path).StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) {
                $shouldStop = $true
            }
        }
        if ($shouldStop) {
            try { Stop-Process -Id $running.Id -Force -ErrorAction Stop } catch { }
            try { [void]$running.WaitForExit(5000) } catch { }
        }
    }
}

function Register-WordGitKernel($Base, [string]$InstallDirectory) {
    $destination = Assert-WordGitAppDirectory $InstallDirectory
    $kernel = Join-Path $destination 'wordgit.exe'
    $run = $Base.CreateSubKey($WordGitStartupKey)
    $launcher = Join-Path $destination 'wordgit-launcher.exe'
    try { $run.SetValue('WordGit', '"' + $launcher + '"', [Microsoft.Win32.RegistryValueKind]::String) }
    finally { $run.Dispose() }
    $kernel
}

# Starts the core now so the first ribbon click does not wait for it. A kernel left behind by an
# older build (for example a development copy) cannot serve the new endpoints, so it is replaced.
function Start-WordGitKernel([string]$Kernel) {
    if (-not (Test-Path -LiteralPath $Kernel -PathType Leaf)) { return }
    foreach ($running in @(Get-Process -Name 'wordgit' -ErrorAction SilentlyContinue)) {
        $path = $null
        try { $path = $running.Path } catch [System.ComponentModel.Win32Exception] { continue } catch [System.InvalidOperationException] { continue }
        if ($path -and [IO.Path]::GetFullPath($path) -eq [IO.Path]::GetFullPath($Kernel)) { return }
    }
    try {
        $launcher = Join-Path (Split-Path -Parent $Kernel) 'wordgit-launcher.exe'
        if (Test-Path -LiteralPath $launcher -PathType Leaf) {
            Start-Process -FilePath $launcher -WindowStyle Hidden -ErrorAction Stop | Out-Null
        } else {
            Start-Process -FilePath $Kernel -ArgumentList 'serve' -WindowStyle Hidden -ErrorAction Stop | Out-Null
        }
    } catch {
        Write-Output '内核未能自动启动，首次使用功能区按钮时会再次尝试。'
    }
}

function Install-WordGitWpsAddin([string]$InstallDirectory) {
    $destination = Assert-WordGitAppDirectory $InstallDirectory
    $addin = Join-Path $destination 'addin'
    $kernel = Join-Path $destination 'wordgit.exe'
    if (-not (Test-Path -LiteralPath (Join-Path $addin 'ribbon.xml') -PathType Leaf)) { return }
    if (-not (Test-Path -LiteralPath $kernel -PathType Leaf)) { return }
    # The kernel knows where WPS keeps its add-ins; it also records the service file there, which is
    # what makes the add-in find the running service token.
    & $kernel install --addin $addin --no-autostart
    if ($LASTEXITCODE -ne 0) { Write-Output 'WPS 文字加载项未能自动更新，重新打开 WPS 后可再次运行安装程序。' }
}

function Test-WordGitPayload([string]$SourceDirectory) {
    $source = Join-Path $SourceDirectory 'bin\WordGit.dll'
    if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { throw '缺少 bin\WordGit.dll。请完整解压安装包；从源码安装时先运行 scripts\build.ps1。' }
    $identity = [Reflection.AssemblyName]::GetAssemblyName($source)
    if ($identity.Name -ne 'WordGit') { throw '插件程序集名称不正确。' }
    $kernel = Join-Path $SourceDirectory 'bin\wordgit.exe'
    if (-not (Test-Path -LiteralPath $kernel -PathType Leaf)) { throw '缺少 bin\wordgit.exe（Rust 内核）。请完整解压安装包；从源码安装时先运行 scripts\build.ps1。' }
    if (-not (Test-Path -LiteralPath (Join-Path $SourceDirectory 'bin\wordgit-launcher.exe') -PathType Leaf)) { throw '缺少无窗口启动程序 wordgit-launcher.exe。' }
    $manifestFile = Join-Path $SourceDirectory 'manifest.json'
    if (Test-Path -LiteralPath $manifestFile) {
        $manifest = Get-Content -Raw -LiteralPath $manifestFile -Encoding UTF8 | ConvertFrom-Json
        if ($manifest.Version -ne $identity.Version.ToString()) { throw '安装包版本与插件版本不一致。' }
        $root = [IO.Path]::GetFullPath($SourceDirectory) + [IO.Path]::DirectorySeparatorChar
        foreach ($entry in $manifest.Files) {
            $target = [IO.Path]::GetFullPath((Join-Path $SourceDirectory $entry.Path))
            if (-not $target.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) { throw '安装包包含无效文件路径。' }
            if (-not (Test-Path -LiteralPath $target -PathType Leaf) -or (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $entry.Sha256) {
                throw "安装文件校验失败：$($entry.Path)"
            }
        }
    }
    $identity
}

function Assert-WordGitAppDirectory([string]$Path) {
    $full = [IO.Path]::GetFullPath($Path).TrimEnd([IO.Path]::DirectorySeparatorChar)
    if ([IO.Path]::GetFileName($full) -ne 'app' -or [IO.Path]::GetFileName([IO.Path]::GetDirectoryName($full)) -ne 'WordGit') {
        throw '操作目录必须是 WordGit\\app；不会处理仓库或审阅稿目录。'
    }
    $full
}

function Unblock-WordGitFiles([string]$Directory) {
    $unblock = Get-Command Unblock-File -ErrorAction SilentlyContinue
    if (-not $unblock -or -not (Test-Path -LiteralPath $Directory)) { return }
    try {
        Get-ChildItem -LiteralPath $Directory -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object {
            try { & $unblock.Source -LiteralPath $_.FullName -ErrorAction SilentlyContinue } catch { }
        }
    } catch { }
}

function Install-WordGitFiles([string]$InstallDirectory, [string]$SourceDirectory, $Identity, [string]$SetupPath) {
    $destination = Assert-WordGitAppDirectory $InstallDirectory
    $source = Join-Path $SourceDirectory 'bin\WordGit.dll'
    $hash = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
    $installed = Join-Path $destination ("WordGit." + $Identity.Version.ToString() + "." + $hash.Substring(0,12) + ".dll")
    [void][IO.Directory]::CreateDirectory($destination)
    Copy-Item -LiteralPath $source -Destination $installed -Force
    if ((Get-FileHash -LiteralPath $installed -Algorithm SHA256).Hash -ne $hash) { throw '安装后的插件校验失败。' }
    foreach ($name in @('wordgit.exe','wordgit-launcher.exe')) {
        $kernelSource = Join-Path $SourceDirectory "bin\$name"
        $kernelTarget = Join-Path $destination $name
        $kernelHash = (Get-FileHash -LiteralPath $kernelSource -Algorithm SHA256).Hash
        Copy-Item -LiteralPath $kernelSource -Destination $kernelTarget -Force
        if ((Get-FileHash -LiteralPath $kernelTarget -Algorithm SHA256).Hash -ne $kernelHash) { throw "安装后的文件校验失败：$name" }
    }
    foreach ($name in @('install.ps1','Uninstall.cmd')) {
        $from = Join-Path $SourceDirectory $name
        if (-not (Test-Path -LiteralPath $from -PathType Leaf)) {
            $from = Join-Path $SourceDirectory "scripts\$name"
        }
        $to = Join-Path $destination $name
        if ((Test-Path -LiteralPath $from -PathType Leaf) -and [IO.Path]::GetFullPath($from) -ne [IO.Path]::GetFullPath($to)) {
            Copy-Item -LiteralPath $from -Destination $to -Force
        }
    }
    # The WPS Writer add-in ships next to the kernel so `wordgit install` can register it.
    $addinSource = Join-Path $SourceDirectory 'addin-wps'
    if (-not (Test-Path -LiteralPath (Join-Path $addinSource 'ribbon.xml') -PathType Leaf)) {
        $addinSource = Join-Path $SourceDirectory 'addins\wps'
    }
    $addinTarget = Join-Path $destination 'addin'
    if (Test-Path -LiteralPath (Join-Path $addinSource 'ribbon.xml') -PathType Leaf) {
        if (Test-Path -LiteralPath $addinTarget) { Remove-Item -LiteralPath $addinTarget -Recurse -Force }
        Copy-Item -LiteralPath $addinSource -Destination $addinTarget -Recurse -Force
    }
    if ($SetupPath -and (Test-Path -LiteralPath $SetupPath -PathType Leaf)) {
        $targetSetup = Join-Path $destination 'WordGit.Setup.exe'
        if ([IO.Path]::GetFullPath($SetupPath) -ne [IO.Path]::GetFullPath($targetSetup)) {
            Copy-Item -LiteralPath $SetupPath -Destination $targetSetup -Force
        }
    }
    Unblock-WordGitFiles $destination
    $installed
}

function Remove-WordGitFiles([string]$InstallDirectory) {
    $destination = Assert-WordGitAppDirectory $InstallDirectory
    if (-not (Test-Path -LiteralPath $destination)) { return }
    Get-ChildItem -LiteralPath $destination -File | Where-Object {
        $_.Name -match '^WordGit\.\d+\.\d+\.\d+\.\d+\.[A-Fa-f0-9]{12}\.dll$' -or
        $_.Name -in @('WordGit.dll','wordgit.exe','wordgit-launcher.exe','install.ps1','Uninstall.cmd','WordGit.Setup.exe')
    } | ForEach-Object {
        try { Remove-Item -LiteralPath $_.FullName -Force -ErrorAction Stop }
        catch [IO.IOException] { Write-Output '运行中的维护程序将在退出后清理。' }
        catch [UnauthorizedAccessException] { Write-Output '运行中的维护程序将在退出后清理。' }
    }
    $addin = Join-Path $destination 'addin'
    if (Test-Path -LiteralPath $addin) { try { Remove-Item -LiteralPath $addin -Recurse -Force -ErrorAction Stop } catch { Write-Output '保留仍在使用的加载项文件：addin' } }
    if (-not (Get-ChildItem -LiteralPath $destination -Force | Select-Object -First 1)) {
        Remove-Item -LiteralPath $destination -Force
    }
}

function Set-WordGitLanguage([string]$InstallDirectory, [string]$Language) {
    if (-not $Language) { return }
    $normalized = $Language.Trim()
    if ($normalized -notin @('auto', 'zh-CN', 'en')) { throw "不支持的界面语言：$Language" }
    $root = Split-Path -Parent (Assert-WordGitAppDirectory $InstallDirectory)
    [void][IO.Directory]::CreateDirectory($root)
    $settingsPath = Join-Path $root 'settings.json'
    $settings = [ordered]@{}
    if (Test-Path -LiteralPath $settingsPath -PathType Leaf) {
        try {
            $parsed = Get-Content -LiteralPath $settingsPath -Encoding UTF8 -Raw | ConvertFrom-Json
            if ($parsed -is [PSCustomObject]) {
                foreach ($prop in $parsed.PSObject.Properties) { $settings[$prop.Name] = $prop.Value }
            }
        } catch { }
    }
    $settings['language'] = $normalized
    $json = $settings | ConvertTo-Json -Depth 10
    [IO.File]::WriteAllText($settingsPath, $json + "`n", [Text.UTF8Encoding]::new($false))
}

function Register-WordGitProgram($Base, [string]$InstallDirectory, [string]$Version) {
    $destination = Assert-WordGitAppDirectory $InstallDirectory
    $program = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\WordGit'
    $installedSetup = Join-Path $destination 'WordGit.Setup.exe'
    $powerShell = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $command = if (Test-Path -LiteralPath $installedSetup -PathType Leaf) { '"' + $installedSetup + '" /uninstall' }
        else { '"' + $powerShell + '" -NoProfile -ExecutionPolicy Bypass -File "' + (Join-Path $destination 'install.ps1') + '" -Uninstall' }
    Set-WordGitRegistryValue $Base $program 'DisplayName' 'WordGit'
    Set-WordGitRegistryValue $Base $program 'DisplayVersion' $Version
    Set-WordGitRegistryValue $Base $program 'Publisher' 'WordGit'
    Set-WordGitRegistryValue $Base $program 'InstallLocation' $destination
    Set-WordGitRegistryValue $Base $program 'UninstallString' $command
    if (Test-Path -LiteralPath $installedSetup -PathType Leaf) { Set-WordGitRegistryValue $Base $program 'DisplayIcon' $installedSetup }
    Set-WordGitRegistryValue $Base $program 'NoModify' 1 'DWord'
    Set-WordGitRegistryValue $Base $program 'NoRepair' 1 'DWord'
}

if ($LibraryOnly) { return }
if ($Uninstall -and ($CheckOnly -or $Plan)) { throw '卸载和检查参数不能同时使用。' }
$installDir = Get-WordGitInstallDirectory
$resolvedTemp = Resolve-WordGitTempDirectory $TempDirectory $installDir $PSScriptRoot
$env:TEMP = $resolvedTemp
$env:TMP = $resolvedTemp
$env:WORDGIT_TEMP = $resolvedTemp
if ($MachineRegistration) {
    if ($Uninstall -or $CheckOnly -or $Plan) { throw '-MachineRegistration 不能与其他操作参数同时使用。' }
    switch ($MachineRegistration) {
        'Status' { Get-WordGitMachineStatus $installDir }
        'Register' { Register-WordGitMachineClasses $installDir }
        'Remove' { Remove-WordGitMachineClasses $installDir }
    }
    return
}
if ($Uninstall) {
    if (Get-Process -Name WINWORD -ErrorAction SilentlyContinue) { throw '请先保存并关闭所有 Word 窗口，再卸载 WordGit。' }
    foreach ($view in (Get-WordGitRegistryViews)) {
        $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::CurrentUser, $view)
        try { Remove-WordGitRegistration $base } finally { $base.Dispose() }
    }
    if ((Get-WordGitMachineStatus $installDir) -eq 'stale') {
        if (Test-WordGitElevated) { Remove-WordGitMachineClasses $installDir }
        else { Write-Output '为本机所有账户注册的 WordGit 组件需要管理员权限才能移除，安装程序会请求授权。' }
    }
    Stop-WordGitKernel $installDir
    $kernel = Join-Path $installDir 'wordgit.exe'
    if (Test-Path -LiteralPath $kernel -PathType Leaf) { try { & $kernel uninstall | Out-Null } catch { } }
    Remove-WordGitFiles $installDir
    # The MinGit WordGit downloaded is a tool, not data.
    $downloadedGit = Join-Path (Split-Path -Parent $installDir) 'git'
    if (Test-Path -LiteralPath $downloadedGit) {
        try { Remove-Item -LiteralPath $downloadedGit -Recurse -Force -ErrorAction Stop } catch { Write-Output '下载的 Git 仍在使用，稍后可手动删除：git' }
    }
    Write-Output '已卸载 WordGit（含 WPS 文字加载项）。文档、repositories 历史仓库、sessions 审阅稿和 logs 日志均保留。'
    return
}
$environmentInfo = Get-WordGitEnvironment
$sourceRoot = $PSScriptRoot
$parent = Split-Path -Parent $PSScriptRoot
if ((Split-Path -Leaf $PSScriptRoot) -eq 'scripts' -and $parent -and
    (Test-Path -LiteralPath (Join-Path $parent 'Cargo.toml') -PathType Leaf) -and
    -not (Test-Path -LiteralPath (Join-Path $sourceRoot 'manifest.json') -PathType Leaf)) {
    $sourceRoot = $parent
}
$identity = Test-WordGitPayload $sourceRoot
$version = $identity.Version.ToString()
$source = Join-Path $sourceRoot 'bin\WordGit.dll'
$hash = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
$installed = Join-Path $installDir "WordGit.$version.$($hash.Substring(0,12)).dll"
$view = if ($environmentInfo.WordBits -eq 64) { [Microsoft.Win32.RegistryView]::Registry64 } else { [Microsoft.Win32.RegistryView]::Registry32 }
if ($Plan) {
    [PSCustomObject]@{ Version = $version; WordBits = $environmentInfo.WordBits; WordPath = $environmentInfo.WordPath;
        GitPath = $environmentInfo.GitPath; GitVersion = $environmentInfo.GitVersion; FrameworkRelease = $environmentInfo.FrameworkRelease;
        RegistryView = $view.ToString(); InstallDirectory = $installDir; InstalledDll = $installed; Sha256 = $hash;
        WordRunning = [bool](Get-Process -Name WINWORD -ErrorAction SilentlyContinue); Scope = 'CurrentUser' } | ConvertTo-Json
    return
}
$useEnglish = $false
if ($Language -eq 'en') { $useEnglish = $true }
elseif ($Language -eq 'zh-CN') { $useEnglish = $false }
elseif ($Language -eq 'auto') { $useEnglish = -not [Globalization.CultureInfo]::CurrentUICulture.Name.StartsWith('zh', [StringComparison]::OrdinalIgnoreCase) }
if ($useEnglish) {
    Write-Output "Microsoft Word: $($environmentInfo.WordBits)-bit"
    if ($environmentInfo.GitPath) { Write-Output "Git: $($environmentInfo.GitVersion) (system installed)" }
    elseif ($GitArchive) { Write-Output 'Git: will install MinGit from the selected archive' }
    else { Write-Output 'Git: no Git 2.46+ found; MinGit (~50 MB) will be downloaded during installation' }
    if ($GitArchive -and -not (Test-Path -LiteralPath $GitArchive -PathType Leaf)) { throw "Git archive not found: $GitArchive" }
    Write-Output '.NET Framework: 4.8 or later'
    Write-Output "WordGit: $version"
    if ($CheckOnly) { Write-Output 'Environment and package check passed.'; return }
    if (Get-Process -Name WINWORD -ErrorAction SilentlyContinue) { throw 'Please save and close all Microsoft Word windows before installing or updating WordGit.' }
    if (Get-Process -Name wps -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne [IntPtr]::Zero }) {
        throw 'Please save and close all WPS Writer windows before installing or updating WordGit.'
    }
} else {
    Write-Output "Microsoft Word：$($environmentInfo.WordBits) 位"
    if ($environmentInfo.GitPath) { Write-Output "Git：$($environmentInfo.GitVersion)（系统已安装）" }
    elseif ($GitArchive) { Write-Output 'Git：将从所选压缩包安装 MinGit' }
    else { Write-Output 'Git：未找到 2.46 以上版本，安装时将自动下载 MinGit（约 50 MB）' }
    if ($GitArchive -and -not (Test-Path -LiteralPath $GitArchive -PathType Leaf)) { throw "找不到 Git 压缩包：$GitArchive" }
    Write-Output '.NET Framework：4.8 或更新版本'
    Write-Output "WordGit：$version"
    if ($CheckOnly) { Write-Output '环境和安装文件检查通过。'; return }
    if (Get-Process -Name WINWORD -ErrorAction SilentlyContinue) { throw '请先保存并关闭所有 Word 窗口，再安装或更新 WordGit。' }
    if (Get-Process -Name wps -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne [IntPtr]::Zero }) {
        throw '请先保存并关闭所有 WPS 文字窗口，再安装或更新 WordGit。'
    }
}
if (-not $SetupExecutable) { $SetupExecutable = Join-Path $sourceRoot 'WordGit.Setup.exe' }
Stop-WordGitKernel $installDir
if ($Language) { Set-WordGitLanguage $installDir $Language }
if ($DataDirectory) {
    try {
        & (Join-Path $sourceRoot 'bin\wordgit.exe') data-directory $DataDirectory
        if ($LASTEXITCODE -ne 0) { throw $(if ($useEnglish) { 'Data directory migration did not complete.' } else { '数据目录迁移未完成。' }) }
    } catch {
        Start-WordGitKernel (Join-Path $installDir 'wordgit.exe')
        throw
    }
}
$installed = Install-WordGitFiles $installDir $sourceRoot $identity $SetupExecutable
$codeBase = ConvertTo-WordGitCodeBase $installed
$base = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::CurrentUser, $view)
try {
    Register-WordGitPlugin $base $identity.FullName $version $codeBase
    Register-WordGitProgram $base $installDir $version
    $kernel = Register-WordGitKernel $base $installDir
} finally { $base.Dispose() }
$machineDll = Update-WordGitMachineClasses $view $installDir $identity.FullName $version $codeBase
if ($machineDll) {
    Write-Output $(if ($useEnglish) { 'The WordGit components registered for all accounts on this computer still point to the previous version; updating them needs administrator rights.' }
        else { '为本机所有账户注册的 WordGit 组件仍指向旧版本，更新需要管理员权限。' })
}
Install-WordGitGit $kernel $GitArchive
Start-WordGitKernel $kernel
Install-WordGitWpsAddin $installDir
# Remove only obsolete versioned plugin binaries after registration succeeds; keep the one an
# outdated machine-wide registration still loads.
Get-ChildItem -LiteralPath $installDir -File | Where-Object {
    $_.Name -match '^WordGit\.\d+\.\d+\.\d+\.\d+\.[A-Fa-f0-9]{12}\.dll$' -and $_.FullName -ne $installed -and $_.FullName -ne $machineDll
} | ForEach-Object {
    $obsolete = $_.Name
    try { Remove-Item -LiteralPath $_.FullName -Force -ErrorAction Stop } catch { Write-Output $(if ($useEnglish) { "Kept previous component still in use: $obsolete" } else { "保留仍在使用的旧组件：$obsolete" }) }
}
if ($useEnglish) {
    Write-Output 'Installation complete. Reopen Word to see the WordGit tab at the top.'
    Write-Output 'Existing version history is preserved on upgrade. You can uninstall from Windows Settings > Apps.'
} else {
    Write-Output '安装完成。重新打开 Word，即可在顶部看到 WordGit 选项卡。'
    Write-Output '升级保留原有版本历史。卸载入口位于 Windows 设置的应用列表中。'
}
