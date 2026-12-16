#!/command/with-contenv sh
# s6 service: PostgreSQL
# Initializes data directory if needed, then runs PostgreSQL.

PGDATA="${PGDATA:-/var/lib/postgresql/cove-data}"

# Initialize if fresh
if [ ! -f "$PGDATA/PG_VERSION" ]; then
    echo "[postgres] Initializing data directory..."
    chown -R postgres:postgres "$PGDATA"
    su - postgres -c "/usr/lib/postgresql/18/bin/initdb -D '$PGDATA' --auth=trust --encoding=UTF8 --locale=C"

    # Allow local connections without password (container-internal only)
    echo "host all all 127.0.0.1/32 trust" >> "$PGDATA/pg_hba.conf"
    echo "host all all ::1/128 trust" >> "$PGDATA/pg_hba.conf"
fi

# Ensure correct ownership
chown -R postgres:postgres "$PGDATA"

# Start PostgreSQL in foreground (s6 expects the process to stay running)
#
# max_connections must stay well above Cove's pool: the connection string in docker/Dockerfile caps
# the pool at Maximum Pool Size=100, and Cove also opens unpooled connections outside that pool
# (scans, index reconcilers, backups, pg_dump/psql), while 3 slots are reserved for superusers. With
# PostgreSQL's default of 100 the pool alone overran the server and bursts were refused with
# "remaining connection slots are reserved" (#864). Raise both together if the pool ever grows.
# A command-line -c also wins over postgresql.conf, so existing data directories pick this up.
exec su - postgres -c "/usr/lib/postgresql/18/bin/postgres -D '$PGDATA' -c listen_addresses='127.0.0.1' -c port=5432 -c max_connections=200"
