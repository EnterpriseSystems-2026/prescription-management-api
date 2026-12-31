#!/usr/bin/env bash
set -euo pipefail

# KAN-92: Ephemeral MySQL 8.4 runner for the 22 ordered disposable integration checks.
# Provisions fresh schemas pmsit<run>a and pmsit<run>b with least-privilege temporary
# accounts, masks all generated passwords in CI logs, and verifies full cleanup on exit.

PORT=13306
CONTAINER_NAME="pms-ci-mysql-$(openssl rand -hex 4)"
TMP_DIR="$(mktemp -d)"
ADMIN_CNF="${TMP_DIR}/admin.cnf"
CA_FILE="${TMP_DIR}/ca.pem"
ROOT_PASS="$(openssl rand -hex 24)"
RUN_ID="$(openssl rand -hex 8)"
OWNER_MARKER="$(openssl rand -hex 16)"
SERVER_UUID=""

echo "::add-mask::${ROOT_PASS}"
echo "::add-mask::${OWNER_MARKER}"

PROVISIONED_DBS=()

admin_sql() {
  mysql --defaults-extra-file="${ADMIN_CNF}" --batch --skip-column-names -e "$1"
}

cleanup() {
  local exit_code=$?
  set +e

  if [[ -f "${ADMIN_CNF}" && -n "${SERVER_UUID}" && ${#PROVISIONED_DBS[@]} -gt 0 ]]; then
    local live_uuid
    live_uuid="$(admin_sql "SELECT @@server_uuid;" 2>/dev/null || true)"
    if [[ "${live_uuid}" == "${SERVER_UUID}" ]]; then
      for db in "${PROVISIONED_DBS[@]}"; do
        for suffix in m r r_audit; do
          local u="${db}${suffix}"
          local marker
          marker="$(admin_sql "SELECT JSON_UNQUOTE(JSON_EXTRACT(user_attributes, '$.metadata.marker')) FROM mysql.user WHERE user='${u}' AND host='127.0.0.1';" 2>/dev/null || true)"
          if [[ "${marker}" == "${OWNER_MARKER}" ]]; then
            admin_sql "DROP USER IF EXISTS '${u}'@'127.0.0.1';" 2>/dev/null || true
          fi
        done
        admin_sql "DROP DATABASE IF EXISTS \`${db}\`;" 2>/dev/null || true
      done

      local remaining_dbs remaining_users
      remaining_dbs="$(admin_sql "SELECT COUNT(*) FROM information_schema.schemata WHERE schema_name LIKE 'pmsit${RUN_ID}%';" 2>/dev/null || echo "err")"
      remaining_users="$(admin_sql "SELECT COUNT(*) FROM mysql.user WHERE user LIKE 'pmsit${RUN_ID}%';" 2>/dev/null || echo "err")"
      echo "Cleanup verification: remaining_dbs=${remaining_dbs}, remaining_users=${remaining_users}"
      [[ "$remaining_dbs" == 0 && "$remaining_users" == 0 ]] || exit_code=1
    else
      exit_code=1
    fi
  fi

  unset PMS_TEST_DB PMS_TEST_PORT PMS_TEST_UUID PMS_TEST_CA PMS_TEST_MIGRATOR PMS_TEST_RUNTIME PMS_TEST_READER
  docker rm -f "${CONTAINER_NAME}" >/dev/null 2>&1 || exit_code=1
  rm -rf "${TMP_DIR}"
  exit "${exit_code}"
}
trap cleanup EXIT

echo "Starting ephemeral MySQL 8.4 container (${CONTAINER_NAME}) on 127.0.0.1:${PORT}..."
docker run -d --rm \
  --name "${CONTAINER_NAME}" \
  --network host \
  -e MYSQL_ROOT_PASSWORD="${ROOT_PASS}" \
  mysql:8.4 \
  --port="${PORT}" \
  --bind-address=127.0.0.1 \
  --tls-version=TLSv1.3 \
  --log-bin-trust-function-creators=1 >/dev/null

# Wait for MySQL to initialise and generate ca.pem
for i in $(seq 1 60); do
  if docker exec "${CONTAINER_NAME}" test -f /var/lib/mysql/ca.pem 2>/dev/null; then
    docker cp "${CONTAINER_NAME}:/var/lib/mysql/ca.pem" "${CA_FILE}"
    chmod 644 "${CA_FILE}"
    break
  fi
  sleep 1
done

if [[ ! -f "${CA_FILE}" ]]; then
  echo "ERROR: Timed out waiting for MySQL ca.pem." >&2
  exit 1
fi

cat > "${ADMIN_CNF}" <<EOF
[client]
host=127.0.0.1
port=${PORT}
user=root
password=${ROOT_PASS}
ssl-mode=VERIFY_CA
ssl-ca=${CA_FILE}
EOF
chmod 600 "${ADMIN_CNF}"

for i in $(seq 1 60); do
  if SERVER_UUID="$(admin_sql "SELECT @@server_uuid;" 2>/dev/null)" && [[ -n "${SERVER_UUID}" ]]; then
    break
  fi
  sleep 1
done

if [[ -z "${SERVER_UUID}" ]]; then
  echo "ERROR: Timed out waiting for MySQL TLS connection." >&2
  exit 1
fi

echo "MySQL 8.4 ready (version: $(admin_sql "SELECT VERSION();"))."

run_filter() {
  local filter="$1"
  echo "  -> Running ${filter}"
  dotnet test -c Release --no-build --filter "FullyQualifiedName~${filter}" --logger "console;verbosity=minimal" \
    --results-directory "$TMP_DIR" --logger "trx;LogFileName=$SUFFIX-$filter.trx"
  # VSTest can exit successfully for skipped or unmatched filters.
  python3 - "$TMP_DIR/$SUFFIX-$filter.trx" <<'PY'
import sys
import xml.etree.ElementTree as ET

counts = ET.parse(sys.argv[1]).find(".//{*}Counters")
if counts is None or counts.get("total") != "1" or counts.get("passed") != "1":
    sys.exit("Expected exactly one passing disposable test")
PY
}

for SUFFIX in a b; do
  DB="pmsit${RUN_ID}${SUFFIX}"
  MIG_USER="${DB}m"
  RUN_USER="${DB}r"
  AUD_USER="${DB}r_audit"
  MIG_PASS="$(openssl rand -hex 20)"
  RUN_PASS="$(openssl rand -hex 20)"
  AUD_PASS="$(openssl rand -hex 20)"

  echo "::add-mask::${MIG_PASS}"
  echo "::add-mask::${RUN_PASS}"
  echo "::add-mask::${AUD_PASS}"

  echo "=== Provisioning disposable schema ${SUFFIX} (${DB}) ==="
  PROVISIONED_DBS+=("${DB}")

  # Verify server UUID before provisioning
  [[ "$(admin_sql "SELECT @@server_uuid;")" == "${SERVER_UUID}" ]]

  admin_sql "CREATE DATABASE \`${DB}\` CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci;"
  admin_sql "CREATE USER '${MIG_USER}'@'127.0.0.1' IDENTIFIED BY '${MIG_PASS}' REQUIRE SSL ATTRIBUTE '{\"marker\":\"${OWNER_MARKER}\"}';"
  admin_sql "CREATE USER '${RUN_USER}'@'127.0.0.1' IDENTIFIED BY '${RUN_PASS}' REQUIRE SSL ATTRIBUTE '{\"marker\":\"${OWNER_MARKER}\"}';"

  # Step 2: Migration account grants (only schema a gets temporary DROP)
  admin_sql "GRANT SELECT, INSERT, UPDATE, DELETE, CREATE, ALTER, INDEX, REFERENCES, TRIGGER ON \`${DB}\`.* TO '${MIG_USER}'@'127.0.0.1';"
  if [[ "${SUFFIX}" == "a" ]]; then
    admin_sql "GRANT DROP ON \`${DB}\`.* TO '${MIG_USER}'@'127.0.0.1';"
  fi

  export PMS_TEST_DB="${DB}"
  export PMS_TEST_PORT="${PORT}"
  export PMS_TEST_UUID="${SERVER_UUID}"
  export PMS_TEST_CA="${CA_FILE}"
  export PMS_TEST_MIGRATOR="${MIG_PASS}"
  export PMS_TEST_RUNTIME="${RUN_PASS}"
  unset PMS_TEST_READER

  run_filter "ApplyToEmptySchemaTwice"
  if [[ "${SUFFIX}" == "a" ]]; then
    admin_sql "REVOKE DROP ON \`${DB}\`.* FROM '${MIG_USER}'@'127.0.0.1';"
  fi

  # Step 3: VerifyRuntimeMappings
  admin_sql "GRANT SELECT, INSERT, UPDATE, DELETE ON \`${DB}\`.staff TO '${RUN_USER}'@'127.0.0.1';"
  admin_sql "GRANT SELECT, INSERT, UPDATE, DELETE ON \`${DB}\`.stores TO '${RUN_USER}'@'127.0.0.1';"
  admin_sql "GRANT SELECT, INSERT, UPDATE, DELETE ON \`${DB}\`.staff_assignments TO '${RUN_USER}'@'127.0.0.1';"
  admin_sql "GRANT SELECT, INSERT, UPDATE, DELETE ON \`${DB}\`.organisation_grants TO '${RUN_USER}'@'127.0.0.1';"
  admin_sql "GRANT SELECT, INSERT, UPDATE, DELETE ON \`${DB}\`.staff_sessions TO '${RUN_USER}'@'127.0.0.1';"
  admin_sql "GRANT SELECT, INSERT, UPDATE, DELETE ON \`${DB}\`.session_assignments TO '${RUN_USER}'@'127.0.0.1';"
  admin_sql "GRANT INSERT ON \`${DB}\`.audit_events TO '${RUN_USER}'@'127.0.0.1';"
  run_filter "VerifyRuntimeMappings"

  # Step 4: SessionHttpRoundTrip
  admin_sql "REVOKE INSERT, UPDATE, DELETE ON \`${DB}\`.staff FROM '${RUN_USER}'@'127.0.0.1';"
  admin_sql "REVOKE INSERT, UPDATE, DELETE ON \`${DB}\`.stores FROM '${RUN_USER}'@'127.0.0.1';"
  admin_sql "REVOKE INSERT, UPDATE, DELETE ON \`${DB}\`.staff_assignments FROM '${RUN_USER}'@'127.0.0.1';"
  admin_sql "REVOKE INSERT, UPDATE, DELETE ON \`${DB}\`.organisation_grants FROM '${RUN_USER}'@'127.0.0.1';"
  admin_sql "REVOKE UPDATE ON \`${DB}\`.session_assignments FROM '${RUN_USER}'@'127.0.0.1';"
  admin_sql "GRANT SELECT ON \`${DB}\`.staff_accounts TO '${RUN_USER}'@'127.0.0.1';"
  admin_sql "GRANT SELECT, INSERT, UPDATE ON \`${DB}\`.session_encounters TO '${RUN_USER}'@'127.0.0.1';"
  run_filter "SessionHttpRoundTrip"

  # Step 5 & 6: GrantIntegrityRoundTrip, WorkspaceHttpRoundTrip
  run_filter "GrantIntegrityRoundTrip"
  run_filter "WorkspaceHttpRoundTrip"

  # Step 7 & 8: CustomerPersistenceRoundTrip, OneLineUpgrade
  admin_sql "GRANT SELECT ON \`${DB}\`.customers TO '${RUN_USER}'@'127.0.0.1';"
  admin_sql "GRANT SELECT ON \`${DB}\`.allergies TO '${RUN_USER}'@'127.0.0.1';"
  admin_sql "GRANT SELECT ON \`${DB}\`.customer_conditions TO '${RUN_USER}'@'127.0.0.1';"
  admin_sql "GRANT SELECT, INSERT ON \`${DB}\`.prescription_requests TO '${RUN_USER}'@'127.0.0.1';"
  admin_sql "GRANT SELECT, INSERT ON \`${DB}\`.verifications TO '${RUN_USER}'@'127.0.0.1';"
  run_filter "CustomerPersistenceRoundTrip"
  run_filter "OneLineUpgrade"

  # Step 9: CustomerHttpRoundTrip
  admin_sql "GRANT UPDATE (operation_generation, operation_id, operation_status) ON \`${DB}\`.prescription_requests TO '${RUN_USER}'@'127.0.0.1';"
  run_filter "CustomerHttpRoundTrip"

  # Step 10 & 11: ReportHttpRoundTrip, MedicationPersistenceRoundTrip, HistoryHttpRoundTrip
  admin_sql "GRANT SELECT ON \`${DB}\`.prior_medications TO '${RUN_USER}'@'127.0.0.1';"
  admin_sql "GRANT SELECT ON \`${DB}\`.medicines TO '${RUN_USER}'@'127.0.0.1';"
  admin_sql "GRANT SELECT ON \`${DB}\`.request_items TO '${RUN_USER}'@'127.0.0.1';"
  admin_sql "GRANT SELECT ON \`${DB}\`.completions TO '${RUN_USER}'@'127.0.0.1';"
  run_filter "ReportHttpRoundTrip"
  run_filter "MedicationPersistenceRoundTrip"
  run_filter "HistoryHttpRoundTrip"

  # Step 12 & 13: StockBatchRoundTrip, StockHttpRoundTrip
  admin_sql "GRANT SELECT ON \`${DB}\`.stock_batches TO '${RUN_USER}'@'127.0.0.1';"
  run_filter "StockBatchRoundTrip"
  run_filter "StockHttpRoundTrip"

  # Step 14: KAN-65 column grants and verification checks
  admin_sql "GRANT INSERT (item_id, request_id, medicine_id, units), UPDATE (medicine_id, units) ON \`${DB}\`.request_items TO '${RUN_USER}'@'127.0.0.1';"
  admin_sql "GRANT UPDATE (state, revision, updated_at, operation_generation, operation_id, operation_status) ON \`${DB}\`.prescription_requests TO '${RUN_USER}'@'127.0.0.1';"
  run_filter "VerificationIntegrity"
  run_filter "VerificationConcurrency"
  run_filter "RequestOperationSlotRoundTrip"
  run_filter "VerificationHttpRoundTrip"

  # Step 15: SupplyUpgrade
  run_filter "SupplyUpgrade"

  # Step 16 & 17: AtomicSupplyRoundTrip, ConfirmationHttpRoundTrip
  admin_sql "GRANT SELECT, INSERT ON \`${DB}\`.stock_movements TO '${RUN_USER}'@'127.0.0.1';"
  admin_sql "GRANT INSERT ON \`${DB}\`.completions TO '${RUN_USER}'@'127.0.0.1';"
  admin_sql "GRANT UPDATE (on_hand) ON \`${DB}\`.stock_batches TO '${RUN_USER}'@'127.0.0.1';"
  admin_sql "GRANT UPDATE (usable_after, medicine_name_snapshot) ON \`${DB}\`.request_items TO '${RUN_USER}'@'127.0.0.1';"
  run_filter "AtomicSupplyRoundTrip"
  run_filter "ConfirmationHttpRoundTrip"

  # Step 18: AuditOrderingRoundTrip
  run_filter "AuditOrderingRoundTrip"

  # Step 19: AuditReviewHttpRoundTrip (separate _audit reader with column SELECT only)
  admin_sql "CREATE USER '${AUD_USER}'@'127.0.0.1' IDENTIFIED BY '${AUD_PASS}' REQUIRE SSL ATTRIBUTE '{\"marker\":\"${OWNER_MARKER}\"}';"
  admin_sql "GRANT SELECT (event_id, at_utc, actor_staff_id, effective_role, scope_snapshot, action, outcome, reason, correlation_id) ON \`${DB}\`.audit_events TO '${AUD_USER}'@'127.0.0.1';"
  export PMS_TEST_READER="${AUD_PASS}"
  run_filter "AuditReviewHttpRoundTrip"
  unset PMS_TEST_READER

  echo "=== All 22 ordered checks passed on schema ${SUFFIX} ==="
done
