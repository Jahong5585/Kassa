[CmdletBinding()]
param(
    [ValidateSet('start','stop','restart','status','logs','pull','backup')]
    [string]$Action = 'status',
    [string]$SecretsFile = 'D:\KassaSecrets\.env'
)

$ErrorActionPreference = 'Stop'
$deploymentDirectory = Split-Path -Parent $PSCommandPath
$projectDirectory = Split-Path -Parent $deploymentDirectory
$composeFile = Join-Path $deploymentDirectory 'compose.production.yaml'
$arguments = @('compose', '--env-file', $SecretsFile, '--file', $composeFile, '--project-name', 'kasa-production')
$ensureDocker = {
    & docker info *> $null
    if ($LASTEXITCODE -eq 0) { return }

    $dockerDesktop = 'D:\Docker\Desktop\Docker Desktop.exe'
    if (-not (Test-Path -LiteralPath $dockerDesktop)) {
        throw "Docker daemon is unavailable and Docker Desktop was not found at $dockerDesktop."
    }

    Start-Process -FilePath $dockerDesktop -WindowStyle Hidden
    $deadline = (Get-Date).AddMinutes(5)
    do {
        Start-Sleep -Seconds 5
        & docker info *> $null
        if ($LASTEXITCODE -eq 0) { return }
    } while ((Get-Date) -lt $deadline)
    throw 'Docker Desktop did not become ready within five minutes.'
}
$publish = {
    $dotnet = 'D:\CodexTools\dotnet\dotnet.exe'
    $output = Join-Path $projectDirectory '.deploy\publish'
    & $dotnet publish (Join-Path $projectDirectory 'src\Kasa.Api\Kasa.Api.csproj') -c Release --nologo `
        --no-restore -o $output /p:UseAppHost=false
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE." }
}
switch ($Action) {
    'start' { & $ensureDocker; & $publish; & docker @arguments up -d --build }
    'stop' { & $ensureDocker; & docker @arguments down }
    'restart' { & $ensureDocker; & $publish; & docker @arguments up -d --build --force-recreate }
    'status' { & $ensureDocker; & docker @arguments ps }
    'logs' { & $ensureDocker; & docker @arguments logs --tail 200 }
    'pull' { & $ensureDocker; & docker @arguments pull }
    'backup' {
        & $ensureDocker
        $runId = [guid]::NewGuid().ToString('N')
        $remoteDump = "/tmp/kasa-$runId.dump"
        $checksum = '0' * 64
        try {
            $backupDirectory = 'D:\KassaBackups'
            New-Item -ItemType Directory -Force -Path $backupDirectory | Out-Null
            $target = Join-Path $backupDirectory ((Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + $runId)
            New-Item -ItemType Directory -Path $target | Out-Null
            & docker @arguments exec -T db pg_dump -U kasa_owner -d kasa --format=custom "--file=$remoteDump"
            if ($LASTEXITCODE -ne 0) { throw 'Backup dump failed.' }
            $localDump = Join-Path $target 'kasa.dump'
            & docker cp "kasa-production-db-1:$remoteDump" $localDump
            if ($LASTEXITCODE -ne 0) { throw 'Backup file copy failed.' }
            $checksum = (Get-FileHash -LiteralPath $localDump -Algorithm SHA256).Hash.ToLowerInvariant()
        } catch {
            # Fixed code only: neither stderr nor connection strings enter platform audit.
            $sql = "SELECT record_platform_backup('backup',false,'kasa','$checksum','backup_failed');"
            & docker @arguments exec -T db psql -X -v ON_ERROR_STOP=1 -U kasa_owner -d kasa -c $sql *> $null
            if ($LASTEXITCODE -ne 0) { Write-Warning 'Backup failure could not be recorded in the platform database.' }
            throw 'Backup failed; check the backup job on the server.'
        } finally {
            & docker @arguments exec -T db rm -f $remoteDump *> $null
        }
        $sql = "SELECT record_platform_backup('backup',true,'kasa','$checksum',NULL);"
        & docker @arguments exec -T db psql -X -v ON_ERROR_STOP=1 -U kasa_owner -d kasa -c $sql *> $null
        if ($LASTEXITCODE -ne 0) { throw 'Backup file exists but the platform result could not be recorded. Apply migration 049 first.' }
        Write-Output "Backup created: $localDump ($checksum)"
    }
}
if ($LASTEXITCODE -ne 0) { throw "Docker Compose action '$Action' failed with exit code $LASTEXITCODE." }
