#!/usr/bin/env python3
"""Verify and apply host-local runtime database credentials and native Tier-0 alignment."""
import argparse
from contextlib import contextmanager
from datetime import datetime, timezone
import fcntl
import json
import os
from pathlib import Path
import pwd
import re
import shlex
import shutil
import stat
import subprocess
import sys
import tempfile


def atomic(path, text, mode, uid, gid):
    if path.is_symlink():
        raise ValueError("Refusing to replace a symbolic-link configuration file")
    if path.is_file():
        current = path.stat()
        if ((current.st_uid, current.st_gid, current.st_mode & 0o7777) == (uid, gid, mode)
                and path.read_bytes() == text.encode()):
            return False
    fd, temporary = tempfile.mkstemp(prefix=".substrate-", dir=path.parent)
    try:
        with os.fdopen(fd, "w") as output:
            output.write(text)
            output.flush()
            os.fsync(output.fileno())
        os.chmod(temporary, mode)
        os.chown(temporary, uid, gid)
        os.replace(temporary, path)
        return True
    finally:
        if os.path.exists(temporary):
            os.unlink(temporary)


def assignments(path, values):
    st = path.stat()
    lines = [line for line in path.read_text().splitlines() if line.partition("=")[0] not in values]
    lines.extend(key + "=" + shlex.quote(str(value)) for key, value in values.items())
    return atomic(path, "\n".join(lines) + "\n", st.st_mode & 0o777, st.st_uid, st.st_gid)


@contextmanager
def configuration_transaction(paths, recover):
    snapshots = []
    for path in paths:
        if path.is_symlink():
            raise ValueError("Refusing to replace a symbolic-link configuration file")
        snapshots.append((path, path.read_text(), path.stat()) if path.exists() else (path, None, None))
    try:
        yield
    except Exception:
        for path, content, st in snapshots:
            if st is None:
                path.unlink(missing_ok=True)
            else:
                atomic(path, content, st.st_mode & 0o777, st.st_uid, st.st_gid)
        recover()
        raise


def verification_log_dir(user, prefix):
    try:
        account = pwd.getpwnam(user)
    except KeyError:
        return prefix / 'app/logs'
    account_logs = Path(account.pw_dir) / 'logs'
    if account_logs.is_dir() and not account_logs.is_symlink():
        try:
            if account_logs.stat().st_uid == account.pw_uid:
                return account_logs
        except OSError:
            pass
    return prefix / 'app/logs'


def activate(user, prefix, base):
    started = datetime.now(timezone.utc).strftime('%Y-%m-%d %H:%M:%S UTC')
    subprocess.run(["systemctl", "restart", "laplace-api"], check=True, timeout=30)
    verifier = prefix / "app/operations/scripts/verify-application-release.py"
    env = dict(os.environ)
    logs = verification_log_dir(user, prefix)
    api_env = prefix / 'app/laplace-api.env'
    if api_env.is_file():
        for line in api_env.read_text().splitlines():
            key, sep, value = line.partition('=')
            if sep and key == 'LAPLACE_WORKLOAD_POLICY_FILE' and key not in env:
                parsed = shlex.split(value)
                if parsed:
                    env[key] = parsed[0]
    cmd = ["runuser", "-u", user, "--", "python3", str(verifier),
        "--base", base, "--timeout-seconds", "30", "--state-file",
        str(logs / "substrate-selection-verification.json")]
    key_file = Path(env.get("LAPLACE_VERIFICATION_KEY_FILE", "/etc/laplace/verification-key.pem"))
    if not env.get("LAPLACE_VERIFICATION_TOKEN") and not env.get("LAPLACE_API_KEY") and not key_file.is_file():
        cmd.append("--readiness-only")
    result = subprocess.run(cmd, capture_output=True, text=True, timeout=120, env=env)
    if result.returncode:
        detail = (result.stderr or result.stdout or "").strip().splitlines()
        summary = f" ({detail[-1]})" if detail else ""
        if os.environ.get('LAPLACE_INSTALL_CAPTURE_DIAGNOSTICS') == '1':
            print(result.stdout + result.stderr, file=sys.stderr)
            journal = subprocess.run(['journalctl', '-u', 'laplace-api', '--since', started,
                '--no-pager', '-o', 'cat', '-n', '100'], text=True, capture_output=True, timeout=10)
            print(journal.stdout, file=sys.stderr)
        raise ValueError(f"Selected substrate failed installed application verification{summary}; configuration will be restored")


def validate_fingerprint(candidate_receipt):
    if not re.fullmatch(r"[0-9a-f]{64}", candidate_receipt) or candidate_receipt == "0" * 64:
        raise ValueError("Selected substrate returned an invalid Tier-0 fingerprint")


def validate_substrate_receipt(prefix, candidate_receipt, *, user=None):
    """Match the installed application's ROM before publishing any credentials."""
    validate_fingerprint(candidate_receipt)
    artifacts = {}
    for line in (prefix / "app/laplace-api.env").read_text().splitlines():
        key, sep, value = line.partition("=")
        if sep and key in ("LAPLACE_TIER0", "LAPLACE_PERFCACHE_BIN"):
            value = value.strip()
            if key in artifacts:
                raise ValueError("Duplicate Tier-0 artifact declaration")
            if value.startswith(('"', "'")):
                value, = shlex.split(value)
            artifacts[key] = value
    selected = artifacts.get("LAPLACE_TIER0")
    if not selected or not Path(selected).is_absolute() or not Path(selected).is_file():
        raise ValueError("The installed API must declare its Tier-0 artifact before substrate selection")
    if any(not Path(path).is_absolute() or not Path(path).samefile(selected) for path in artifacts.values()):
        raise ValueError("Conflicting Tier-0 artifact declarations")
    if not prefix.is_absolute():
        raise ValueError("Expected an absolute runtime prefix")
    cli = prefix / "app/cli"
    engine = next((p for p in (cli / "laplace", cli / "native/recipe-engine/bin/laplace",
                                prefix / "bin/laplace") if p.is_file() and os.access(p, os.X_OK)), None)
    if engine is None:
        raise ValueError("Missing installed Engine for Tier-0 verification")
    command = [str(engine), "text", "a"]
    environment = {"PATH": os.defpath, "LAPLACE_TIER0": selected,
                   "LD_LIBRARY_PATH": str(cli if cli in engine.parents else prefix / "lib")}
    if os.geteuid() == 0:
        if not user or pwd.getpwnam(user).pw_uid == 0:
            raise ValueError("Tier-0 verification needs an unprivileged runtime user")
        command = ["runuser", "-u", user, "--", "env", "-i",
                   *(f"{k}={v}" for k, v in environment.items()), *command]
        environment = {"PATH": "/usr/sbin:/usr/bin:/sbin:/bin"}
    probe = subprocess.run(command, env=environment, capture_output=True, text=True, timeout=30)
    measured = re.findall(r"^tier 0 +([0-9a-f]{64})$", probe.stdout, re.MULTILINE)
    if probe.returncode or len(measured) != 1:
        raise ValueError("Installed Engine failed to fingerprint the selected Tier-0 artifact")
    if measured[0] != candidate_receipt:
        raise ValueError("Selected substrate is incompatible with the installed Tier-0 fingerprint")
    return candidate_receipt


def parse_env_file(path):
    values = {}
    for raw in path.read_text(encoding="utf-8").splitlines():
        line = raw.strip()
        if not line or line.startswith("#") or "=" not in line:
            continue
        if line.startswith("export "):
            line = line[7:].lstrip()
        key, _, value = line.partition("=")
        key = key.strip()
        value = value.strip()
        if not key:
            continue
        if value.startswith(('"', "'")):
            parsed = shlex.split(value)
            value = parsed[0] if parsed else ""
        values[key] = value
    return values


def parse_npgsql_connection(text):
    fields = {}
    for part in text.split(";"):
        part = part.strip()
        if not part or "=" not in part:
            continue
        key, _, value = part.partition("=")
        k = key.strip().lower()
        v = value.strip().strip('"').replace('""', '"')
        fields[k] = v
    host = fields.get("host") or fields.get("server")
    port = fields.get("port", "5432")
    database = fields.get("database") or fields.get("db")
    role = fields.get("username") or fields.get("user id") or fields.get("uid")
    if not all((host, port, database, role)):
        raise ValueError("Incomplete database connection declaration")
    return {"database_host": host, "port": int(port), "database": database, "role": role}


def parse_pgpass_entries(path, expected_uid=None):
    if path.is_symlink():
        raise ValueError("Refusing a symbolic-link .pgpass file")
    st = path.stat()
    if not stat.S_ISREG(st.st_mode):
        raise ValueError("Runtime .pgpass must be a regular file")
    if st.st_mode & 0o077:
        raise ValueError("Runtime .pgpass must be private to its owner")
    if expected_uid is not None and st.st_uid != expected_uid:
        raise ValueError("Runtime .pgpass is owned by an unexpected account")
    entries = {}
    for raw in path.read_text(encoding="utf-8").splitlines():
        if not raw or raw.startswith("#"):
            continue
        fields = []
        current = []
        escaped = False
        for ch in raw:
            if escaped:
                current.append(ch)
                escaped = False
            elif ch == "\\":
                escaped = True
            elif ch == ":" and len(fields) < 4:
                fields.append("".join(current))
                current = []
            else:
                current.append(ch)
        if escaped:
            current.append("\\")
        fields.append("".join(current))
        if len(fields) != 5:
            continue
        host, port, database, role, password = fields
        if "*" in (host, port, database, role):
            continue
        key = (host, str(port), database, role)
        if key in entries and entries[key] != password:
            raise ValueError("Conflicting duplicate .pgpass entries for runtime identity")
        entries[key] = password
    return entries


def validate_record(record, label):
    host, database, role = (record[name] for name in ("database_host", "database", "role"))
    if not all(isinstance(v, str) and re.fullmatch(r"[a-zA-Z0-9._-]+", v) for v in (host, database, role)):
        raise ValueError(f"Invalid {label} selection")
    port = int(record["port"])
    if not 1 <= port <= 65535 or not re.fullmatch(r"[0-9a-f]{64}", str(record.get("password", ""))):
        raise ValueError(f"Invalid {label} credential")
    return {"database_host": host, "port": port, "database": database, "role": role, "password": record["password"]}


def resolve_local_records(machine_file, api_env_file, pgpass_path, expected_uid, need_application):
    if machine_file.is_symlink() or not machine_file.is_file():
        raise ValueError("Machine declaration must be an existing regular file")
    if os.geteuid() == 0:
        mst = machine_file.stat()
        if mst.st_uid != 0 or mst.st_mode & 0o022:
            raise ValueError("Machine declaration must be root-owned and not writable by other users")
    machine = parse_env_file(machine_file)
    from_conn = parse_npgsql_connection(machine["LAPLACE_DATABASE_RUNTIME_DB"]) if machine.get("LAPLACE_DATABASE_RUNTIME_DB") else None
    from_parts = None
    if all(machine.get(k) for k in ("LAPLACE_PGHOST", "LAPLACE_PGPORT", "LAPLACE_DBNAME", "LAPLACE_DATABASE_ROLE")):
        from_parts = {
            "database_host": machine["LAPLACE_PGHOST"],
            "port": int(machine["LAPLACE_PGPORT"]),
            "database": machine["LAPLACE_DBNAME"],
            "role": machine["LAPLACE_DATABASE_ROLE"],
        }
    if from_conn and from_parts and from_conn != from_parts:
        raise ValueError("Conflicting substrate declarations in machine file")
    substrate_sel = from_conn or from_parts
    if substrate_sel is None:
        raise ValueError("Machine declaration does not select the enrolled substrate connection")
    app_sel = None
    if need_application:
        if not machine.get("LAPLACE_APP_RUNTIME_DB"):
            raise ValueError("Machine declaration does not select the enrolled application connection")
        app_sel = parse_npgsql_connection(machine["LAPLACE_APP_RUNTIME_DB"])
    if api_env_file.is_file():
        api_env = parse_env_file(api_env_file)
        if api_env.get("LAPLACE_DB") and parse_npgsql_connection(api_env["LAPLACE_DB"]) != substrate_sel:
            raise ValueError("Installed API substrate declaration differs from machine declaration")
        if app_sel and api_env.get("LAPLACE_APP_DB") and parse_npgsql_connection(api_env["LAPLACE_APP_DB"]) != app_sel:
            raise ValueError("Installed API application declaration differs from machine declaration")
    entries = parse_pgpass_entries(pgpass_path, expected_uid=expected_uid)
    sub_key = (substrate_sel["database_host"], str(substrate_sel["port"]), substrate_sel["database"], substrate_sel["role"])
    if sub_key not in entries:
        raise ValueError("Enrolled substrate credential is missing from runtime .pgpass")
    substrate = validate_record({**substrate_sel, "password": entries[sub_key]}, "substrate")
    application = None
    if app_sel:
        app_key = (app_sel["database_host"], str(app_sel["port"]), app_sel["database"], app_sel["role"])
        if app_key not in entries:
            raise ValueError("Enrolled application credential is missing from runtime .pgpass")
        application = validate_record({**app_sel, "password": entries[app_key]}, "application runtime")
    return substrate, application


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", required=True)
    parser.add_argument("--user", required=True)
    parser.add_argument("--prefix", type=Path, required=True)
    parser.add_argument("--machine-file", type=Path, required=True)
    parser.add_argument("--lock", type=Path, default=Path("/run/lock/laplace/host-resource.lock"))
    parser.add_argument("--root-certificate", type=Path, help="Verify declared database endpoints against this installation's CA")
    parser.add_argument("--select", action="store_true", help="Select the supplied substrate target and restart the API")
    parser.add_argument("--verify-application", action="store_true", help="Also verify the declared application runtime login")
    parser.add_argument("--credential-stdin", action="store_true", help="Read candidate JSON credentials from stdin instead of existing .pgpass")
    parser.add_argument("--restart-on-change", action="store_true", help="Reload pools after verified credentials change")
    parser.add_argument("--verification-base", help="Required with --select or --restart-on-change: the installed API URL to verify after activation")
    args = parser.parse_args()
    if (args.select or args.restart_on_change) and (not args.verification_base or not args.verification_base.startswith(("https://", "http://127.0.0.1:", "http://localhost:"))):
        parser.error("Selection/restart requires --verification-base (HTTPS or local HTTP)")
    if args.select and not args.credential_stdin:
        parser.error("--select requires --credential-stdin")
    if not re.fullmatch(r"[a-zA-Z0-9._-]+", args.host):
        raise ValueError("Expected a declared host name")
    inherited = os.environ.get('LAPLACE_HOST_LOCK_FD')
    lock = os.fdopen(os.dup(int(inherited)), 'a') if inherited else args.lock.open('a')
    if not os.path.samestat(os.fstat(lock.fileno()), args.lock.stat()):
        raise ValueError('Inherited operation lock belongs to a different installation')
    fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
    try:
        account = pwd.getpwnam(args.user)
        pgpass = Path(account.pw_dir) / ".pgpass"
        if args.credential_stdin:
            supplied = json.load(sys.stdin)
            if not isinstance(supplied, dict) or not isinstance(supplied.get("substrate"), dict):
                raise ValueError("Expected a JSON object with substrate credentials on stdin")
            record = validate_record(supplied["substrate"], "substrate")
            application = None
            if args.verify_application or supplied.get("application") is not None:
                if not isinstance(supplied.get("application"), dict):
                    raise ValueError("Application runtime credentials are required")
                application = validate_record(supplied["application"], "application runtime")
            credential_source = "stdin"
        else:
            record, application = resolve_local_records(
                args.machine_file,
                args.prefix / "app/laplace-api.env",
                pgpass,
                account.pw_uid if os.geteuid() == 0 else None,
                args.verify_application,
            )
            credential_source = "host-local"
        host, port, database, role = record["database_host"], record["port"], record["database"], record["role"]
        env = dict(os.environ, PGPASSWORD=record["password"], PGSSLMODE="require", PGCONNECT_TIMEOUT="10")
        env.pop("PGPASSFILE", None)
        if args.root_certificate:
            if not args.root_certificate.is_absolute() or not args.root_certificate.is_file():
                raise ValueError('Database verification requires an installed absolute trust file')
            env.update(PGSSLMODE='verify-full', PGSSLROOTCERT=str(args.root_certificate))
        psql_bin = shutil.which("psql") or "/usr/local/pgsql/bin/psql"
        check = subprocess.run([psql_bin, "-X", "-w", "-h", host, "-p", str(port), "-U", role, "-d", database,
            "-Atqc", "SELECT current_user, public.laplace_fingerprint()"], env=env,
            text=True, capture_output=True, timeout=20)
        if check.returncode or not check.stdout.startswith(role + "|"):
            raise ValueError("Substrate database authentication/native receipt check failed: " + check.stderr.strip())
        fingerprint = check.stdout.strip().split("|", 1)[1]
        validate_fingerprint(fingerprint)
        if args.select and (not args.machine_file.is_file() or not (args.prefix / "app/laplace-api.env").is_file()):
            raise ValueError("Existing machine declaration and application environment are required")
        if args.select or (args.prefix / "app/laplace-api.env").is_file():
            validate_substrate_receipt(args.prefix, fingerprint, user=args.user)
        if application is not None:
            ahost, aport, adb, arole = application["database_host"], application["port"], application["database"], application["role"]
            appcheck = subprocess.run([psql_bin, '-X', '-w', '-h', ahost, '-p', str(aport), '-U', arole, '-d', adb,
                '-Atqc', 'SELECT current_user'], env=dict(env, PGPASSWORD=application['password']), capture_output=True, text=True, timeout=20)
            if appcheck.returncode or appcheck.stdout.strip() != arole:
                raise ValueError('Application runtime authentication failed; credentials were not published')
        changed = False
        updated = False
        if args.credential_stdin:
            prefix = f"{host}:{port}:{database}:{role}:"
            previous = pgpass.read_text().splitlines() if pgpass.exists() else []
            lines = [line for line in previous if not line.startswith(prefix)]
            lines.append(prefix + record["password"])
            if application is not None:
                appprefix = f"{application['database_host']}:{application['port']}:{application['database']}:{application['role']}:"
                lines = [line for line in lines if not line.startswith(appprefix)]
                lines.append(appprefix + application["password"])
            changed = previous != lines
            paths = [pgpass]
            if args.select:
                paths += [args.machine_file, args.prefix / "app/laplace-api.env"]
            activated = False

            def recover():
                if activated:
                    activate(args.user, args.prefix, args.verification_base)

            with configuration_transaction(paths, recover):
                atomic(pgpass, "\n".join(lines) + "\n", 0o600, account.pw_uid, account.pw_gid)
                if args.select:
                    mode = "VerifyFull" if args.root_certificate else "Require"
                    tls = f"SSL Mode={mode}"
                    native = f"sslmode={env['PGSSLMODE']}"
                    if args.root_certificate:
                        if not re.fullmatch(r"/[A-Za-z0-9_./-]+", str(args.root_certificate)):
                            raise ValueError("Invalid runtime root certificate path")
                        tls += f";Root Certificate={args.root_certificate}"
                        native += f" sslrootcert={args.root_certificate}"
                    connection = f"Host={host};Port={port};Username={role};Database={database};{tls}"
                    api = args.prefix / "app/laplace-api.env"
                    for line in api.read_text().splitlines():
                        if line.startswith("LAPLACE_DB="):
                            pool = re.search(r";Maximum Pool Size=([0-9]+)\b", line, re.I)
                            if pool:
                                connection += f";Maximum Pool Size={pool[1]}"
                    updated = assignments(args.machine_file, {"LAPLACE_PGHOST": host, "LAPLACE_PGPORT": port,
                        "LAPLACE_DBNAME": database, "LAPLACE_DATABASE_ROLE": role, "LAPLACE_DB_SSLMODE": mode,
                        "LAPLACE_DATABASE_RUNTIME_DB": connection,
                        "LAPLACE_CONNINFO": f"host={host} port={port} user={role} dbname={database} {native}"})
                    updated |= assignments(api, {"LAPLACE_DB": connection})
                if updated or (changed and (args.select or args.restart_on_change)):
                    activated = True
                    activate(args.user, args.prefix, args.verification_base)
        print(json.dumps({"host": args.host, "substrate_host": host, "database": database, "role": role,
            "authenticated": True, "native_receipt": fingerprint,
            "selection_updated": updated, "credentials_changed": changed,
            "application_credential": application is not None,
            "credential_source": credential_source}))
    finally:
        lock.close()


if __name__ == "__main__":
    main()
