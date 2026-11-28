# Dot-source it:  . ./env.ps1
# Points RowLock at the four demo databases from docker-compose.yml (local throwaway password).
foreach ($db in 'dev', 'staging', 'uat', 'prod') {
    Set-Item "env:ROWLOCK_$($db.ToUpperInvariant())" "Server=localhost,14330;Database=$db;User Id=sa;Password=RowLock-Demo-2026;TrustServerCertificate=True"
}
Write-Host 'ROWLOCK_DEV, ROWLOCK_STAGING, ROWLOCK_UAT and ROWLOCK_PROD are set for this session.'
