CREATE TABLE process_definition (
    tenant_id   text        NOT NULL,
    id          uuid        NOT NULL,
    key         text        NOT NULL,
    version     integer     NOT NULL,
    name        text,
    xml         text        NOT NULL,
    hash        bytea       NOT NULL,
    deployed_at timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, id),
    CONSTRAINT process_definition_key_version UNIQUE (tenant_id, key, version)
);

CREATE TABLE process_instance (
    tenant_id     text        NOT NULL,
    id            uuid        NOT NULL,
    definition_id uuid        NOT NULL,
    business_key  text,
    state         jsonb       NOT NULL,
    version       bigint      NOT NULL,
    started_at    timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, id)
);

CREATE TABLE instance_summary (
    tenant_id     text        NOT NULL,
    id            uuid        NOT NULL,
    definition_id uuid        NOT NULL,
    business_key  text,
    status        text        NOT NULL,
    started_at    timestamptz NOT NULL,
    ended_at      timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, id, ended_at)
) PARTITION BY RANGE (ended_at);
CREATE TABLE instance_summary_default PARTITION OF instance_summary DEFAULT;

CREATE TABLE user_task (
    tenant_id        text        NOT NULL,
    id               uuid        NOT NULL,
    instance_id      uuid        NOT NULL,
    element_id       text        NOT NULL,
    assignee         text,
    candidate_groups text[]      NOT NULL,
    form_key         text,
    due_at           timestamptz,
    created_at       timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, id)
);
CREATE INDEX user_task_assignee ON user_task (tenant_id, assignee, created_at, id) WHERE assignee IS NOT NULL;
CREATE INDEX user_task_candidate_groups ON user_task USING gin (candidate_groups);

CREATE TABLE job (
    tenant_id     text        NOT NULL,
    id            uuid        NOT NULL,
    kind          text        NOT NULL,
    instance_id   uuid,
    definition_id uuid,
    element_id    text        NOT NULL,
    handler_type  text,
    due_at        timestamptz NOT NULL,
    retries       integer     NOT NULL,
    attempts      integer     NOT NULL DEFAULT 0,
    locked_by     text,
    locked_until  timestamptz,
    payload       jsonb,
    PRIMARY KEY (tenant_id, id),
    CONSTRAINT job_kind CHECK (kind IN ('Service', 'Timer', 'TimerStart')),
    CONSTRAINT job_owner CHECK (
        (kind = 'TimerStart' AND instance_id IS NULL AND definition_id IS NOT NULL)
        OR (kind <> 'TimerStart' AND instance_id IS NOT NULL AND definition_id IS NULL))
);
CREATE INDEX job_due ON job (due_at);
CREATE INDEX job_timer_start ON job (tenant_id, definition_id) WHERE kind = 'TimerStart';

CREATE TABLE incident (
    tenant_id   text        NOT NULL,
    id          uuid        NOT NULL,
    instance_id uuid        NOT NULL,
    element_id  text        NOT NULL,
    job_id      uuid,
    code        text        NOT NULL,
    message     text        NOT NULL,
    created_at  timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, id)
);
CREATE INDEX incident_created ON incident (tenant_id, created_at, id);

CREATE TABLE outbox (
    id         bigint      GENERATED ALWAYS AS IDENTITY,
    tenant_id  text        NOT NULL,
    kind       text        NOT NULL,
    payload    jsonb       NOT NULL,
    created_at timestamptz NOT NULL
);
CREATE INDEX outbox_id ON outbox (id);

CREATE TABLE history_event (
    tenant_id        text        NOT NULL,
    instance_id      uuid        NOT NULL,
    instance_version bigint      NOT NULL,
    ordinal          integer     NOT NULL,
    kind             text        NOT NULL,
    element_id       text,
    token_id         uuid,
    at               timestamptz NOT NULL,
    data             jsonb
) PARTITION BY RANGE (at);
CREATE INDEX history_event_instance ON history_event (tenant_id, instance_id, instance_version, ordinal);
CREATE TABLE history_event_default PARTITION OF history_event DEFAULT;

CREATE TABLE idempotency_key (
    tenant_id   text        NOT NULL,
    key         text        NOT NULL,
    instance_id uuid        NOT NULL,
    created_at  timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, key)
);
CREATE INDEX idempotency_key_created ON idempotency_key USING brin (created_at);
