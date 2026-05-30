-- Atlas-PARS schema (ADR-0003). Ejecutado por DbUp como rol owner (no la app).
-- La app se conecta con el rol atlas_app (NOSUPERUSER, NOBYPASSRLS) para que RLS se aplique.

-- Rol de aplicación: sin superuser ni bypass de RLS. Append-only (sin UPDATE/DELETE).
DO $$
BEGIN
  IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'atlas_app') THEN
    CREATE ROLE atlas_app LOGIN PASSWORD '$AtlasAppPassword$'
      NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE;
  END IF;
END$$;

-- Audit trail append-only de decisiones.
CREATE TABLE IF NOT EXISTS policy_decisions (
  decision_id            UUID PRIMARY KEY,
  tenant_id              UUID NOT NULL,
  correlation_id         UUID NOT NULL,
  policy_version         TEXT NOT NULL,
  decision               TEXT NOT NULL CHECK (decision IN ('PERMIT', 'DENY', 'CHALLENGE')),
  request_digest         TEXT NOT NULL,
  jws                    TEXT NOT NULL,
  previous_decision_hash TEXT NOT NULL,
  decision_hash          TEXT NOT NULL,
  decided_at             TIMESTAMPTZ NOT NULL DEFAULT now()
);

-- Índices con tenant_id como columna líder (clave para performance bajo RLS, ADR-0003 §4).
CREATE INDEX IF NOT EXISTS idx_decisions_tenant_decided
  ON policy_decisions (tenant_id, decided_at DESC, decision_id DESC);
CREATE INDEX IF NOT EXISTS idx_decisions_tenant_corr
  ON policy_decisions (tenant_id, correlation_id);

-- Inbox de idempotencia namespaced por tenant.
CREATE TABLE IF NOT EXISTS authorization_requests_inbox (
  tenant_id       UUID NOT NULL,
  idempotency_key TEXT NOT NULL,
  request_digest  TEXT NOT NULL,
  decision_id     UUID NOT NULL REFERENCES policy_decisions (decision_id),
  created_at      TIMESTAMPTZ NOT NULL DEFAULT now(),
  PRIMARY KEY (tenant_id, idempotency_key)
);

-- Registro de versiones de políticas (qué bundle está activo por tenant).
CREATE TABLE IF NOT EXISTS policy_bundle_registry (
  tenant_id      UUID NOT NULL,
  policy_version TEXT NOT NULL,
  s3_key         TEXT NOT NULL,
  status         TEXT NOT NULL CHECK (status IN ('active', 'revoked', 'staged')),
  published_at   TIMESTAMPTZ NOT NULL DEFAULT now(),
  published_by   TEXT NOT NULL,
  PRIMARY KEY (tenant_id, policy_version)
);

-- Row Level Security: habilitada Y forzada (FORCE aplica también al owner).
ALTER TABLE policy_decisions ENABLE ROW LEVEL SECURITY;
ALTER TABLE policy_decisions FORCE ROW LEVEL SECURITY;
ALTER TABLE authorization_requests_inbox ENABLE ROW LEVEL SECURITY;
ALTER TABLE authorization_requests_inbox FORCE ROW LEVEL SECURITY;

-- NULLIF(..., '') -> si el GUC no está seteado (o quedó como '' tras un set_config local),
-- la comparación es contra NULL: ninguna fila coincide (fail closed) y NO lanza error de cast.
DROP POLICY IF EXISTS tenant_isolation ON policy_decisions;
CREATE POLICY tenant_isolation ON policy_decisions
  USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
  WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);

DROP POLICY IF EXISTS tenant_isolation ON authorization_requests_inbox;
CREATE POLICY tenant_isolation ON authorization_requests_inbox
  USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
  WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);

-- Permisos de la app: append-only. Sin UPDATE/DELETE -> el audit es inmutable.
GRANT SELECT, INSERT ON policy_decisions TO atlas_app;
GRANT SELECT, INSERT ON authorization_requests_inbox TO atlas_app;
GRANT SELECT ON policy_bundle_registry TO atlas_app;
REVOKE UPDATE, DELETE ON policy_decisions FROM atlas_app;
REVOKE UPDATE, DELETE ON authorization_requests_inbox FROM atlas_app;
