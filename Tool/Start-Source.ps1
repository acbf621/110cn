# Source checkout startup. Matched server resources are bundled; no runtime or client is examined.
$ErrorActionPreference='Stop'
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1')
$sourceArguments=@($args)
$sourceSnapshotOnly=$sourceArguments -contains '--snapshot-only'
$sourceArguments=@($sourceArguments | Where-Object {$_ -ne '--snapshot-only'})
$sourceRoot=[IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$sourceNext=Join-Path $sourceRoot 'Server'
$sourceHost=Join-Path $sourceNext 'artifacts/bin/Serve100.Host/release/Serve100.Host.dll'
$sourceReadyRoot=$sourceNext
for($sourceIndex=0;$sourceIndex -lt $sourceArguments.Count-1;$sourceIndex++) {
    if($sourceArguments[$sourceIndex] -eq '--root') {
        $sourceReadyRoot=[IO.Path]::GetFullPath([string]$sourceArguments[$sourceIndex+1])
    }
}
function Get-SourceGit([string[]]$GitArguments) {
    # Git writes UTF-8 paths; Windows PowerShell may decode native output
    # using the console code page. Read this pipe explicitly as UTF-8.
    $sourceGitInfo=New-Object Diagnostics.ProcessStartInfo
    $sourceGitInfo.FileName=(Get-Command git -CommandType Application | Select-Object -First 1).Source
    $sourceGitInfo.Arguments='-C "'+$sourceRoot+'" '+(($GitArguments | ForEach-Object {'"'+$_+'"'}) -join ' ')
    $sourceGitInfo.UseShellExecute=$false
    $sourceGitInfo.CreateNoWindow=$true
    $sourceGitInfo.RedirectStandardOutput=$true
    $sourceGitInfo.RedirectStandardError=$true
    $sourceGitInfo.StandardOutputEncoding=New-Object Text.UTF8Encoding($false)
    $sourceGitProcess=[Diagnostics.Process]::Start($sourceGitInfo)
    try {
        $sourceText=$sourceGitProcess.StandardOutput.ReadToEnd()
        [void]$sourceGitProcess.StandardError.ReadToEnd()
        $sourceGitProcess.WaitForExit()
        $sourceOutput=@()
        if($sourceText.Length -gt 0){$sourceOutput=@($sourceText.TrimEnd("`r","`n") -split '\r?\n')}
        return @{Exit=$sourceGitProcess.ExitCode;Output=$sourceOutput}
    } finally {$sourceGitProcess.Dispose()}
}
try {
    $sourceOperation=@($sourceArguments | Where-Object {$_ -in @('--request-stop','--prepare-client','--check-inputs')}).Count -gt 0
    if(!$sourceOperation) {
        $sourceReady=Join-Path $sourceReadyRoot 'runtime/next-ready.json'
        if([IO.File]::Exists($sourceReady)) {
            $sourceRunning=$false
            try {
                $sourceMetadata=[IO.File]::ReadAllText($sourceReady) | ConvertFrom-Json
                $sourceProcess=[Diagnostics.Process]::GetProcessById([int]$sourceMetadata.ProcessId)
                try {
                    $sourceRunning=!$sourceProcess.HasExited -and
                        $sourceProcess.StartTime.ToUniversalTime().Ticks -eq [long]$sourceMetadata.StartedUtcTicks -and
                        [string]::Equals([IO.Path]::GetFullPath([string]$sourceMetadata.HostPath),$sourceHost,[StringComparison]::OrdinalIgnoreCase)
                } finally {$sourceProcess.Dispose()}
            } catch { $sourceRunning=$false }
            if($sourceRunning){throw 'This source server is already running. Use STOP_SERVER.bat before rebuilding or starting it again.'}
        }
    }
    if(!$sourceOperation) {
        & (Join-Path $PSScriptRoot 'Check-Resources.ps1') -Root $sourceRoot -FrameworkRoot $sourceReadyRoot
        if($LASTEXITCODE -ne 0){throw 'Required server resource verification failed. Read the file-specific error above.'}
    }
    if(!(Get-Command dotnet -CommandType Application -ErrorAction SilentlyContinue)) {
        throw 'Missing .NET 10 SDK. Install it, reopen the terminal, and run START_SERVER.bat again.'
    }
    if(!$sourceOperation -or ![IO.File]::Exists($sourceHost)) {
        $sourceSdks=@(& dotnet --list-sdks)
        if($LASTEXITCODE -ne 0 -or !@($sourceSdks | Where-Object {$_ -match '^10\.0\.'}).Count) {
            throw 'Source startup requires the .NET 10 SDK, not only Runtime. See README.md.'
        }
        if(!(Get-Command git -CommandType Application -ErrorAction SilentlyContinue)) {
            throw 'Missing Git. Install Git, reopen the terminal, and run START_SERVER.bat again.'
        }
        $sourceGit=Get-SourceGit -GitArguments @('rev-parse','--show-toplevel')
        if($sourceGit.Exit -eq 0) {
            if(![string]::Equals([IO.Path]::GetFullPath([string]$sourceGit.Output[0]),$sourceRoot,[StringComparison]::OrdinalIgnoreCase)) {
                throw 'This source ZIP is inside another Git repository. Move it to its own directory or import it explicitly; no nested repository was created.'
            }
            if((Get-SourceGit -GitArguments @('rev-parse','--verify','HEAD')).Exit -ne 0) {
                throw 'The existing Git repository has no commit. Commit the source files first; existing repositories are not auto-committed.'
            }
        } else {
            if(Test-Path -LiteralPath (Join-Path $sourceRoot '.git')){throw 'Existing .git could not be read. Repair it before starting; no repository was replaced.'}
            Write-Host 'Source ZIP: creating a local Git snapshot for build identity. No remote is configured or pushed.'
            & git -C $sourceRoot init --quiet
            if($LASTEXITCODE -ne 0){throw 'Local Git initialization failed.'}
            # Stream large resource files instead of relying on one large mapping.
            # This only configures a newly imported ZIP, never an existing checkout.
            & git -C $sourceRoot config core.bigFileThreshold 64m
            if($LASTEXITCODE -ne 0){throw 'Local Git large-file setup failed.'}
            & git -C $sourceRoot config core.compression 1
            if($LASTEXITCODE -ne 0){throw 'Local Git compression setup failed.'}
            & git -C $sourceRoot add -- .
            if($LASTEXITCODE -ne 0){throw 'Adding source files to the local snapshot failed.'}
            & git -C $sourceRoot -c user.name='Source archive import' -c user.email='source-archive@localhost' commit --quiet -m '[项目] 导入下载的源码归档'
            if($LASTEXITCODE -ne 0){throw 'Local source snapshot failed. No server was started.'}
            & git -C $sourceRoot fsck --full --no-dangling
            if($LASTEXITCODE -ne 0){throw 'Local source snapshot integrity check failed. No server was started; preserve this failure and use a fresh complete download.'}
        }
        $sourceLocal=Join-Path $sourceNext 'config/local.json'
        if(![IO.File]::Exists($sourceLocal)) {
            [IO.File]::Copy((Join-Path $sourceNext 'config/local.example.json'),$sourceLocal,$false)
            Write-Host 'Created config/local.json with server Data paths; existing local configuration is preserved.'
        }
        if($sourceSnapshotOnly){exit 0}
        Write-Host 'Building source before startup. The first build may restore NuGet dependencies.'
        & (Join-Path $sourceRoot 'Tool/Commands/BUILD.bat')
        if($LASTEXITCODE -ne 0){throw 'Source build failed. Read the build error above; the server was not started.'}
    }
    Write-Host 'Starting the independent server. Wait for ResourceReady and FoundationReady.'
    & (Join-Path $sourceNext 'START_SERVER.bat') @sourceArguments
    exit $LASTEXITCODE
} catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    exit 1
}
