# Source it:  source ./env.sh
# Points RowLock at the four demo databases from docker-compose.yml (local throwaway password).
for db in dev staging uat prod; do
  export "ROWLOCK_$(echo "$db" | tr '[:lower:]' '[:upper:]')=Server=localhost,14330;Database=$db;User Id=sa;Password=RowLock-Demo-2026;TrustServerCertificate=True"
done
echo "ROWLOCK_DEV, ROWLOCK_STAGING, ROWLOCK_UAT and ROWLOCK_PROD are set for this shell."
