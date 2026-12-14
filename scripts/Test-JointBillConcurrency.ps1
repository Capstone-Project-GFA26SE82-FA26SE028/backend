#requires -Version 7.0
[CmdletBinding()]
param([string]$OutputDirectory = 'TestResults/JointBillConcurrency')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$server = 'joint-bill-sql-' + [Guid]::NewGuid().ToString('N').Substring(0, 10)
$previousPassword = $env:MSSQL_SA_PASSWORD
$previousConnection = $env:BILLING_SQL_TEST_CONNECTION
try {
    $env:MSSQL_SA_PASSWORD = 'Test!' + [Guid]::NewGuid().ToString('N')
    docker run -d --name $server --label test.scope=joint-bill-concurrency --memory 2g -p '127.0.0.1::1433' --env ACCEPT_EULA=Y --env MSSQL_MEMORY_LIMIT_MB=1024 --env MSSQL_SA_PASSWORD mcr.microsoft.com/mssql/server:2022-latest | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Cannot start isolated SQL test server.' }
    $ready = $false
    for ($attempt = 0; $attempt -lt 45; $attempt++) {
        docker exec $server bash -c 'SQLCMDPASSWORD="$MSSQL_SA_PASSWORD" /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C -b -Q "SET NOCOUNT ON; SELECT 1"' *> $null
        if ($LASTEXITCODE -eq 0) { $ready = $true; break }
        Start-Sleep -Seconds 2
    }
    if (-not $ready) { throw 'SQL test server did not become ready.' }
    $port = ((docker port $server 1433/tcp) -split ':')[-1].Trim()
    if ($LASTEXITCODE -ne 0 -or $port -notmatch '^\d+$') { throw 'Missing isolated SQL port.' }
    $env:BILLING_SQL_TEST_CONNECTION = "Server=127.0.0.1,$port;User ID=sa;Password=$($env:MSSQL_SA_PASSWORD);Encrypt=True;TrustServerCertificate=True"
    dotnet test (Join-Path $root 'Tests/Billing.Tests/Billing.Tests.csproj') -c Release --filter 'FullyQualifiedName~JointBillConcurrentSameKey|FullyQualifiedName~JointBillOverlappingRequests|FullyQualifiedName~JointBillCashAndCancellation|FullyQualifiedName~SingleBillCashAndCancellation' --logger trx --results-directory $OutputDirectory
    if ($LASTEXITCODE -ne 0) { throw 'Joint bill SQL concurrency tests failed.' }
} finally {
    $env:MSSQL_SA_PASSWORD = $previousPassword
    $env:BILLING_SQL_TEST_CONNECTION = $previousConnection
    $owner = docker inspect --format '{{index .Config.Labels "test.scope"}}' $server 2>$null
    if ($LASTEXITCODE -eq 0 -and $owner -eq 'joint-bill-concurrency') {
        docker rm -f -v $server | Out-Null
    }
}
