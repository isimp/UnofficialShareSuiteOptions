<#
.SYNOPSIS
    Writes the reference stubs ShareSuiteOptions compiles against into lib/, cut down to what it uses.

.DESCRIPTION
    A build server has no Risk of Rain 2 install, and the game's assemblies are not ours to
    publish. What a compiler needs is the shape of the types a plugin uses (names, signatures,
    inheritance) and none of the code inside them. tools/StubPruner writes that: every method body
    is replaced with `throw null`, resources and static data are dropped, and every type and member
    the plugin does not use is left out, so what lib/ holds is a small part of the game's surface and
    none of its implementation. The stubs can be referenced but not run.

    Which part of the game the plugin uses is read from the compiled plugin, so this takes three steps:

      1. Stubs of everything, with the code removed, and the plugin built against them.
      2. The same stubs cut down to what that build refers to, plus what the compiler needs next to it
         (see the remarks in tools/StubPruner/Pruner.cs), the game types the signatures of the project's
         other references mention (a mod library from NuGet, say) and the entries of tools/stub-keep.txt.
      3. The plugin built again against the cut-down stubs. It has to come out byte for byte as it did
         in step 1; if it does not build or does not match, nothing is written to lib/.

    A dependency only the plugin's source has leaves no trace in its compiled code (a constant of a
    game class nothing else names, for one). Step 3 then fails with the compiler's message, and the
    type goes into tools/stub-keep.txt.

    Needs the .NET SDK. Run it again after a game update, after changing which assemblies the project
    references, and after changing which part of the game the plugin uses; commit the result.

.EXAMPLE
    powershell -File tools/strip-references.ps1
    powershell -File tools/strip-references.ps1 -Ror2Dir "D:\Games\Risk of Rain 2" -BepInExDir "D:\Profiles\RoR2\BepInEx"
#>

[CmdletBinding()]
param(
    # ROR2_DIR if it is set, a stock Steam install otherwise. -Ror2Dir beats both.
    [string]$Ror2Dir = $(if ($env:ROR2_DIR) { $env:ROR2_DIR } else { "C:\Program Files (x86)\Steam\steamapps\common\Risk of Rain 2" }),
    [string]$BepInExDir = "$env:APPDATA\com.kesomannen.gale\riskofrain2\profiles\Default\BepInEx",
    [string]$Out
)

$ErrorActionPreference = "Stop"

$tools = Split-Path -Parent $MyInvocation.MyCommand.Path
$repo = Split-Path -Parent $tools
if (-not $Out) { $Out = Join-Path $repo "lib" }

$managed = Join-Path $Ror2Dir "Risk of Rain 2_Data\Managed"
$core = Join-Path $BepInExDir "core"

foreach ($path in @($managed, $core)) {
    if (-not (Test-Path $path)) { throw "Not found: $path" }
}

# Every assembly GameReferences.props takes from the game or the profile (Risk of Options comes
# from NuGet and is not written here), plus the game assemblies the compiler needs to read the
# signatures ShareSuiteOptions uses. Keep the lists in step.
$sources = @(
    (Join-Path $core "BepInEx.dll"),
    (Join-Path $managed "RoR2.dll"),
    (Join-Path $managed "UnityEngine.dll"),
    (Join-Path $managed "UnityEngine.CoreModule.dll"),
    (Join-Path $managed "com.unity.multiplayer-hlapi.Runtime.dll"),
    (Join-Path $managed "UnityEngine.ImageConversionModule.dll")
)
foreach ($source in $sources) {
    if (-not (Test-Path $source)) { throw "Not found: $source" }
}

$project = Get-ChildItem -Path $repo -Filter "*.csproj" | Select-Object -First 1
$keepFile = Join-Path $tools "stub-keep.txt"

function Invoke-Dotnet {
    param([string[]]$Arguments)
    & dotnet @Arguments | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Arguments[0]) failed with exit code $LASTEXITCODE" }
}

function Build-Plugin {
    param([string]$Libs, [string]$OutDir)
    # Forward slashes: a trailing backslash would escape the closing quote on the command line.
    $outPath = ($OutDir -replace "\\", "/") + "/"
    # No .pdb: it lists the identity (MVID) of every assembly the build referenced, and the DLL's own
    # identity is a hash that takes it in, so two builds against different stubs never match with one.
    Invoke-Dotnet @("build", $project.FullName, "-c", "Release", "--no-incremental", "--nologo", "-v", "q",
        "-p:LibsDir=$($Libs -replace '\\', '/')", "-p:OutDir=$outPath", "-p:DebugType=none", "-p:DebugSymbols=false")
    return Join-Path $OutDir ($project.BaseName + ".dll")
}

function Get-CompanionReferences {
    param([string]$Libs)
    # What the project compiles against besides the game stubs and the framework: packages such as
    # a mod's own library. Their signatures name game types, and the compiler reads those as well.
    $json = & dotnet msbuild $project.FullName -nologo -v:q -t:ResolveAssemblyReferences "-getItem:ReferencePath" `
        -p:Configuration=Release "-p:LibsDir=$($Libs -replace '\\', '/')" | Out-String
    if ($LASTEXITCODE -ne 0) { throw "dotnet msbuild failed with exit code $LASTEXITCODE" }
    $stubFolder = (Resolve-Path $Libs).Path.TrimEnd("\") + "\"
    $items = (ConvertFrom-Json $json).Items.ReferencePath
    return @($items | ForEach-Object { $_.Identity } |
        Where-Object { -not $_.StartsWith($stubFolder, [System.StringComparison]::OrdinalIgnoreCase) -and $_ -notmatch "\\packs\\" })
}

$work = Join-Path ([System.IO.Path]::GetTempPath()) ("stubs-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $work | Out-Null
try {
    $toolDir = Join-Path $work "tool"
    $full = Join-Path $work "full"
    $pruned = Join-Path $work "pruned"
    $built = Join-Path $work "plugin"

    Invoke-Dotnet @("build", (Join-Path $tools "StubPruner\StubPruner.csproj"), "-c", "Release", "--nologo", "-v", "q", "-o", $toolDir)
    $pruner = Join-Path $toolDir "StubPruner.dll"

    "Stubs of everything, built against"
    Invoke-Dotnet (@($pruner, "--out", $full) + $sources)
    $dll = Build-Plugin -Libs $full -OutDir $built
    $reference = Join-Path $work "plugin-full.dll"
    Copy-Item $dll $reference

    $companions = Get-CompanionReferences -Libs $full
    $refArguments = @($companions | ForEach-Object { "--ref"; $_ })

    ""
    "Cut down to what the plugin uses"
    Invoke-Dotnet (@($pruner, "--out", $pruned, "--mod", $reference, "--keep", $keepFile) + $refArguments + $sources)

    ""
    "Plugin built against the cut-down stubs"
    $dll = Build-Plugin -Libs $pruned -OutDir $built
    if ((Get-FileHash $dll).Hash -ne (Get-FileHash $reference).Hash) {
        $kept = Join-Path ([System.IO.Path]::GetTempPath()) "stubs-mismatch"
        Remove-Item -Recurse -Force $kept -ErrorAction SilentlyContinue
        New-Item -ItemType Directory -Force -Path $kept | Out-Null
        Copy-Item $reference (Join-Path $kept "plugin-full.dll")
        Copy-Item $dll (Join-Path $kept "plugin-pruned.dll")
        Copy-Item $pruned (Join-Path $kept "pruned") -Recurse
        throw "The plugin built against the cut-down stubs is not the plugin built against the full ones. lib/ is unchanged; both builds and the cut-down stubs are in $kept."
    }
    "identical to the build against the full stubs"

    New-Item -ItemType Directory -Force -Path $Out | Out-Null
    Copy-Item (Join-Path $pruned "*.dll") $Out -Force
    ""
    "{0} assemblies, {1:N0} KB in {2}" -f $sources.Count, ((Get-ChildItem $Out -Filter "*.dll" | Measure-Object Length -Sum).Sum / 1KB), (Resolve-Path $Out)
}
finally {
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
