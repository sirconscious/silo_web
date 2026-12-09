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

-- ---------------------------------------------------------------------------
-- Accounts and groups (multitenancy). A group is a tenant: it owns
-- containers, and only its members see them. Site admins see everything.
-- ---------------------------------------------------------------------------

-- Small key/value store for things the API generates once (the JWT signing key).
CREATE TABLE IF NOT EXISTS app_settings (
    name  VARCHAR(64) PRIMARY KEY,
    value TEXT        NOT NULL
);

CREATE TABLE IF NOT EXISTS users (
    id            BIGSERIAL    PRIMARY KEY,
    -- Stored trimmed and lowercased, so comparisons are plain equality.
    email         VARCHAR(254) NOT NULL UNIQUE,
    name          VARCHAR(100) NOT NULL,
    -- ASP.NET Core's PasswordHasher (PBKDF2, salted), never the password.
    password_hash TEXT         NOT NULL,
    -- Site role. 'admin' manages every user, group and container.
    role          VARCHAR(16)  NOT NULL DEFAULT 'user' CHECK (role IN ('user', 'admin')),
    disabled      BOOLEAN      NOT NULL DEFAULT FALSE,
    -- In every login token. Bumped on password change or disable, which
    -- makes every token issued before it invalid.
    token_version INT          NOT NULL DEFAULT 0,
    created_at    TIMESTAMPTZ  NOT NULL DEFAULT now(),
    last_login_at TIMESTAMPTZ  NULL
);

CREATE TABLE IF NOT EXISTS groups (
    id              BIGSERIAL    PRIMARY KEY,
    name            VARCHAR(64)  NOT NULL,
    description     VARCHAR(500) NOT NULL DEFAULT '',
    -- pending: waiting for a site admin; nothing can be created or started.
    -- active: approved. rejected / suspended: by an admin (status_reason says why).
    status          VARCHAR(16)  NOT NULL DEFAULT 'pending'
                    CHECK (status IN ('pending', 'active', 'rejected', 'suspended')),
    status_reason   VARCHAR(500) NOT NULL DEFAULT '',
    -- Quotas, set by a site admin: how many containers, and the highest
    -- limits one container may get.
    max_containers  INT          NOT NULL DEFAULT 5 CHECK (max_containers >= 0),
    max_memory      VARCHAR(32)  NOT NULL DEFAULT '256M',
    max_cpu_percent INT          NOT NULL DEFAULT 50 CHECK (max_cpu_percent BETWEEN 1 AND 100),
    max_pids        INT          NOT NULL DEFAULT 64 CHECK (max_pids >= 1),
    created_by      BIGINT       NULL REFERENCES users(id) ON DELETE SET NULL,
    created_at      TIMESTAMPTZ  NOT NULL DEFAULT now(),
    reviewed_by     BIGINT       NULL REFERENCES users(id) ON DELETE SET NULL,
    reviewed_at     TIMESTAMPTZ  NULL
);

CREATE UNIQUE INDEX IF NOT EXISTS groups_name_idx ON groups (lower(name));

-- Who is in which group, with which role (see GroupRoles in the code).
CREATE TABLE IF NOT EXISTS group_members (
    group_id  BIGINT      NOT NULL REFERENCES groups(id) ON DELETE CASCADE,
    user_id   BIGINT      NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    role      VARCHAR(16) NOT NULL,
    -- Blocked by the owner: no access, and can't be invited again until unblocked.
    blocked   BOOLEAN     NOT NULL DEFAULT FALSE,
    joined_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    PRIMARY KEY (group_id, user_id)
);

CREATE INDEX IF NOT EXISTS group_members_user_idx ON group_members (user_id);
-- Exactly one owner per group (the database refuses a second one).
CREATE UNIQUE INDEX IF NOT EXISTS group_members_one_owner_idx
    ON group_members (group_id) WHERE role = 'owner';

-- Invitations by email. The link carries a random token; only its SHA-256
-- is stored, so a database leak doesn't give working links.
CREATE TABLE IF NOT EXISTS group_invites (
    id           BIGSERIAL    PRIMARY KEY,
    group_id     BIGINT       NOT NULL REFERENCES groups(id) ON DELETE CASCADE,
    email        VARCHAR(254) NOT NULL,
    role         VARCHAR(16)  NOT NULL,
    token_hash   CHAR(64)     NOT NULL UNIQUE,
    invited_by   BIGINT       NULL REFERENCES users(id) ON DELETE SET NULL,
    status       VARCHAR(16)  NOT NULL DEFAULT 'pending'
                 CHECK (status IN ('pending', 'accepted', 'declined', 'revoked')),
    created_at   TIMESTAMPTZ  NOT NULL DEFAULT now(),
    expires_at   TIMESTAMPTZ  NOT NULL,
    responded_at TIMESTAMPTZ  NULL
);

-- One pending invite per group and email; "my invites" looks up by email.
CREATE UNIQUE INDEX IF NOT EXISTS group_invites_pending_idx
    ON group_invites (group_id, email) WHERE status = 'pending';
CREATE INDEX IF NOT EXISTS group_invites_email_idx
    ON group_invites (email) WHERE status = 'pending';

-- Every container belongs to a group. Containers made before groups existed
-- are moved to a "Default" group at startup (StartupTasks), and then the
-- column becomes NOT NULL.
ALTER TABLE containers ADD COLUMN IF NOT EXISTS group_id BIGINT NULL REFERENCES groups(id);
CREATE INDEX IF NOT EXISTS containers_group_idx ON containers (group_id);

-- Copied from the container when the event is written, so the Logs page of
-- a group walks its own index instead of joining every event.
ALTER TABLE container_events ADD COLUMN IF NOT EXISTS group_id BIGINT NULL;
CREATE INDEX IF NOT EXISTS container_events_group_idx ON container_events (group_id, id);

-- Two-factor login (TOTP, authenticator apps). One row per user who started
-- or finished the setup. The secrets are encrypted with ASP.NET Data
-- Protection (keys in data_protection_keys), never stored in clear.
CREATE TABLE IF NOT EXISTS user_totp (
    user_id        BIGINT      PRIMARY KEY REFERENCES users(id) ON DELETE CASCADE,
    -- The secret in use, once enabled.
    secret         TEXT        NULL,
    -- A secret shown as a QR code but not confirmed with a code yet.
    pending_secret TEXT        NULL,
    enabled        BOOLEAN     NOT NULL DEFAULT FALSE,
    -- The last 30-second time step accepted: a code works only once.
    last_step      BIGINT      NULL,
    enabled_at     TIMESTAMPTZ NULL
);

-- One-time recovery codes, for a lost phone. SHA-256 of the code, never the code.
CREATE TABLE IF NOT EXISTS user_recovery_codes (
    id         BIGSERIAL   PRIMARY KEY,
    user_id    BIGINT      NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    code_hash  CHAR(64)    NOT NULL,
    used_at    TIMESTAMPTZ NULL,
    UNIQUE (user_id, code_hash)
);

-- ASP.NET Data Protection's key ring (it encrypts the TOTP secrets). Kept
-- here so that every start, as root or not, uses the same keys.
CREATE TABLE IF NOT EXISTS data_protection_keys (
    friendly_name TEXT PRIMARY KEY,
    xml           TEXT NOT NULL
);
