-- DECLARED GRANTS, application schema. Applied on every create and every deploy
-- (after 30_app.sql). GRANT and ALTER DEFAULT PRIVILEGES are idempotent; roles that do
-- not exist in this cluster are skipped.

DO $$
BEGIN
    IF to_regnamespace('app') IS NULL THEN
        RAISE EXCEPTION 'Schema app is not declared; 30_app.sql must be applied first';
    END IF;
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'laplace_app') THEN
        EXECUTE 'GRANT USAGE ON SCHEMA app TO laplace_app';
        EXECUTE 'GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA app TO laplace_app';
        EXECUTE 'GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA app TO laplace_app';
        EXECUTE 'GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA app TO laplace_app';
        EXECUTE 'ALTER DEFAULT PRIVILEGES IN SCHEMA app
                 GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO laplace_app';
        EXECUTE 'ALTER DEFAULT PRIVILEGES IN SCHEMA app
                 GRANT USAGE, SELECT ON SEQUENCES TO laplace_app';
        EXECUTE 'ALTER DEFAULT PRIVILEGES IN SCHEMA app
                 GRANT EXECUTE ON FUNCTIONS TO laplace_app';
    END IF;
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'laplace_readonly') THEN
        EXECUTE 'GRANT USAGE ON SCHEMA app TO laplace_readonly';
        EXECUTE 'GRANT SELECT ON ALL TABLES IN SCHEMA app TO laplace_readonly';
        EXECUTE 'GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA app TO laplace_readonly';
        EXECUTE 'ALTER DEFAULT PRIVILEGES IN SCHEMA app
                 GRANT SELECT ON TABLES TO laplace_readonly';
        EXECUTE 'ALTER DEFAULT PRIVILEGES IN SCHEMA app
                 GRANT USAGE, SELECT ON SEQUENCES TO laplace_readonly';
    END IF;
END $$;

-- Application runtime logins (provisioned outside this database, surviving its recreation):
-- the serving login of each installation (laplace_staging_app, laplace_desktop_app, ...).
-- Their grants live in this database, so a recreated database must get them back from this
-- declaration, not from the one-time host installer.
DO $$
DECLARE
    candidate text;
BEGIN
    FOR candidate IN
        SELECT rolname FROM pg_roles
        WHERE rolname LIKE 'laplace\_%\_app' ESCAPE '\' AND rolcanlogin
        ORDER BY rolname
    LOOP
        IF EXISTS (SELECT FROM pg_roles WHERE rolname = candidate
                   AND (rolsuper OR rolcreatedb OR rolcreaterole OR rolreplication OR rolbypassrls)) THEN
            RAISE EXCEPTION 'Application runtime must be an unprivileged role: %', candidate;
        END IF;
        IF NOT has_database_privilege(candidate, current_database(), 'CONNECT') THEN
            EXECUTE format('GRANT CONNECT ON DATABASE %I TO %I', current_database(), candidate);
        END IF;
        IF NOT has_schema_privilege(candidate, 'app', 'USAGE') THEN
            EXECUTE format('GRANT USAGE ON SCHEMA app TO %I', candidate);
        END IF;
        EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA app TO %I', candidate);
        EXECUTE format('GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA app TO %I', candidate);
        EXECUTE format('GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA app TO %I', candidate);
        EXECUTE format('ALTER DEFAULT PRIVILEGES IN SCHEMA app GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO %I', candidate);
        EXECUTE format('ALTER DEFAULT PRIVILEGES IN SCHEMA app GRANT USAGE, SELECT ON SEQUENCES TO %I', candidate);
        EXECUTE format('ALTER DEFAULT PRIVILEGES IN SCHEMA app GRANT EXECUTE ON FUNCTIONS TO %I', candidate);
    END LOOP;
END $$;

-- Native operator CLI role (`laplace`) and modular MCP runtime role (`laplace_modular_runtime`):
-- least-privilege access strictly to operational ingest journal tables in schema app.
DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'laplace' AND rolcanlogin AND NOT rolsuper) THEN
        IF NOT has_database_privilege('laplace', current_database(), 'CONNECT') THEN
            EXECUTE format('GRANT CONNECT ON DATABASE %I TO laplace', current_database());
        END IF;
        EXECUTE 'GRANT USAGE ON SCHEMA app TO laplace';
        EXECUTE 'GRANT SELECT, INSERT, UPDATE, DELETE ON app.ingest_journal_meta, app.ingest_runs, app.ingest_run_files, app.ingest_run_events, app.ingest_queue_control, app.ingest_queue TO laplace';
        EXECUTE 'GRANT USAGE, SELECT ON SEQUENCE app.ingest_run_events_event_id_seq, app.ingest_queue_position_seq TO laplace';
    END IF;
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'laplace_modular_runtime' AND rolcanlogin AND NOT rolsuper) THEN
        IF NOT has_database_privilege('laplace_modular_runtime', current_database(), 'CONNECT') THEN
            EXECUTE format('GRANT CONNECT ON DATABASE %I TO laplace_modular_runtime', current_database());
        END IF;
        EXECUTE 'GRANT USAGE ON SCHEMA app TO laplace_modular_runtime';
        EXECUTE 'GRANT SELECT ON app.ingest_journal_meta, app.ingest_runs, app.ingest_run_files, app.ingest_run_events, app.ingest_queue_control, app.ingest_queue TO laplace_modular_runtime';
    END IF;
END $$;
