# Helpers for the curl checks: source scripts/lib.sh
API=${API:-localhost:8081}
token() { curl -s $API/api/auth/token -H 'content-type: application/json' -d "{\"terminal_id\":\"${1:-t1}\"}" | jq -r .token; }
post() { curl -s -o /dev/null -w '%{http_code}\n' $API/api/sales -H "Authorization: Bearer $TOKEN" -H 'content-type: application/json' -d "$1"; }
# Runs SQL against the pos database as sa (the password is in the container's environment).
sql() { docker compose exec -T sqlserver sh -c '/opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -d pos -h -1 -W -b -Q "SET NOCOUNT ON; $1"' sh "$1"; }
