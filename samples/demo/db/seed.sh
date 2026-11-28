#!/usr/bin/env bash
# Recreates the four demo databases in the state of the RowLock parity test.
# Runs in the "seed" container (docker compose up). Re-running it resets the demo.
set -euo pipefail

sql=(/opt/mssql-tools18/bin/sqlcmd -C -b -S sql -U sa -P "$MSSQL_SA_PASSWORD")

apply() { # database, script...
  local db="$1"; shift
  for script in "$@"; do
    echo "  $db <- $script"
    "${sql[@]}" -d "$db" -i "/db/$script" > /dev/null
  done
}

for db in dev staging uat prod; do
  "${sql[@]}" -Q "IF DB_ID('$db') IS NOT NULL BEGIN ALTER DATABASE [$db] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$db]; END; CREATE DATABASE [$db];" > /dev/null
done

all_up_to_status=(01_InitialCreate.sql 02_AddCustomers.sql 03_AddOrders.sql 04_AddOrderStatus.sql)

echo "dev: all six migrations, plus an uncommitted local experiment"
apply dev "${all_up_to_status[@]}" 05_AddInvoices.sql 06_AddInvoiceDueDate.sql dev_temp_index.sql

echo "staging: one deploy behind (no AddInvoiceDueDate yet)"
apply staging "${all_up_to_status[@]}" 05_AddInvoices.sql

echo "uat: got AddInvoiceDueDate before AddInvoices was merged (a gap)"
apply uat "${all_up_to_status[@]}" 06_AddInvoiceDueDate.sql

echo "prod: two deploys behind, plus a manual hotfix that isn't in code"
apply prod "${all_up_to_status[@]}" prod_hotfix_status_length.sql

echo "Demo databases ready: dev, staging, uat, prod on localhost,14330"
