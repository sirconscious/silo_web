-- Silo API schema. Applied at every startup, so every statement must be safe
-- to run again (IF NOT EXISTS).

-- One row per container. The engine has no list of its own, so this table is
-- the list. id is the engine's 12-hex-character container ID.
CREATE TABLE IF NOT EXISTS containers (
    id          CHAR(12)    PRIMARY KEY,
    hostname    VARCHAR(63) NOT NULL,
    memory      VARCHAR(32) NOT NULL,
    cpu_percent INT         NOT NULL CHECK (cpu_percent BETWEEN 1 AND 100),
    max_pids    INT         NOT NULL CHECK (max_pids >= 1),
    -- Reserved at creation, so two containers can never get the same one.
    ip          VARCHAR(15) NOT NULL UNIQUE,
    -- created: record only, never started. running / stopped: Start() ran.
    status      VARCHAR(16) NOT NULL DEFAULT 'created'
                CHECK (status IN ('created', 'running', 'stopped')),
    created_at  TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at  TIMESTAMPTZ NOT NULL DEFAULT now(),
    started_at  TIMESTAMPTZ NULL,
    stopped_at  TIMESTAMPTZ NULL
);

-- What happened to each container (created, started, stopped, errors...).
-- Removed with the container.
CREATE TABLE IF NOT EXISTS container_events (
    id           BIGSERIAL   PRIMARY KEY,
    container_id CHAR(12)    NOT NULL REFERENCES containers(id) ON DELETE CASCADE,
    type         VARCHAR(32) NOT NULL,
    message      TEXT        NOT NULL DEFAULT '',
    created_at   TIMESTAMPTZ NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS container_events_container_id_idx
    ON container_events (container_id, id);

-- The Logs page filters by type and pages by id (newest first).
CREATE INDEX IF NOT EXISTS container_events_type_idx
    ON container_events (type, id);

-- Text search in messages (Logs page): a trigram index makes ILIKE '%text%'
-- fast. Needs the pg_trgm extension; without the right to create it, the
-- search still works, only slower.
DO $$
BEGIN
    CREATE EXTENSION IF NOT EXISTS pg_trgm;
    CREATE INDEX IF NOT EXISTS container_events_message_trgm_idx
        ON container_events USING gin (message gin_trgm_ops);
EXCEPTION WHEN insufficient_privilege OR undefined_file THEN
    RAISE NOTICE 'pg_trgm not available: the Logs search will scan the events';
END $$;
