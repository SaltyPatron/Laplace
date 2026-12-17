#!/usr/bin/env python3
"""Verify the deployed application payload against the installed Laplace runtime.

Deployment health is deliberately seed-independent. A freshly recreated database is a
valid lifecycle state when the API can reach the installed substrate, the perfcache is
loaded, the SPA is served, and typed operations execute. Seeded product capability is
reported separately and is owned by Tier=live/smoke/eval.
"""
from __future__ import annotations

import argparse
from contextlib import contextmanager
import datetime as dt
import importlib.util
import json
import os
import re
from contextvars import ContextVar
import urllib.parse
from pathlib import Path
import sys
import time
import urllib.error
import urllib.request
from typing import Any

MAX_BODY = 1024 * 1024
ROOT = Path(__file__).resolve().parents[1]
DEFAULT_STATE = ROOT / "build" / ".application-release-state.json"


def _read_body(response) -> bytes:
    body = response.read(MAX_BODY + 1)
    if len(body) > MAX_BODY:
        raise ValueError("application verification response exceeds 1 MiB")
    return body


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args, **kwargs):
        return None


def request(method: str, url: str, body: bytes | None = None,
            headers: dict[str, str] | None = None, timeout: float = 65.0) -> tuple[int, str, bytes]:
    hdrs = {"User-Agent": "Laplace-Verify/1.0", **(headers or {})}
    req = urllib.request.Request(url, data=body, method=method, headers=hdrs)
    try:
        with urllib.request.build_opener(NoRedirect).open(req, timeout=timeout) as response:
            return response.status, response.headers.get("Content-Type", ""), _read_body(response)
    except urllib.error.HTTPError as error:
        # /health/ready intentionally returns 503 while a structurally healthy DB is
        # empty. Preserve and validate that typed receipt instead of losing it to the
        # transport exception.
        return error.code, error.headers.get("Content-Type", ""), _read_body(error)


def json_object(body: bytes, label: str) -> dict[str, Any]:
    try:
        value = json.loads(body)
    except (UnicodeDecodeError, json.JSONDecodeError) as error:
        raise ValueError(f"{label} did not return JSON") from error
    if not isinstance(value, dict):
        raise ValueError(f"{label} returned a non-object JSON value")
    return value


def _count(value: Any, name: str) -> int:
    if isinstance(value, bool) or not isinstance(value, int) or value < 0:
        raise ValueError(f"readiness {name} must be a non-negative integer")
    return value


def classify_readiness(value: dict[str, Any]) -> tuple[bool, bool]:
    """Return ``(has_data, product_ready)`` after proving runtime health.

    Corpus population is evidence for downstream product QA, not authority over whether
    the current API/SPA payload may be activated. Exact-empty and thin substrates are
    therefore valid deployment states. The named substrate-floor smoke owns the alarm
    for partial or insufficient seed state after the application transaction commits.
    """
    for name in ("ready", "substrate_reachable", "perfcache_ready"):
        if type(value.get(name)) is not bool:
            raise ValueError(f"readiness {name} must be boolean")
    if value["substrate_reachable"] is not True:
        # The API detail may contain arbitrary exception text. Publish only the
        # PostgreSQL error code, never a connection string or credential.
        detail = value.get("detail")
        code = re.search(r"\b([0-9A-Z]{5}):", detail) if isinstance(detail, str) else None
        suffix = f" (SQLSTATE {code[1]})" if code else ""
        raise ValueError("deployed API cannot reach the substrate" + suffix)
    if value["perfcache_ready"] is not True:
        raise ValueError("deployed API has not loaded the installed perfcache")

    entities = _count(value.get("entities"), "entities")
    consensus = _count(value.get("consensus_relations"), "consensus_relations")
    has_entities = value.get("has_entities", entities > 0)
    has_consensus = value.get("has_consensus", consensus > 0)
    if type(has_entities) is not bool or type(has_consensus) is not bool:
        raise ValueError("readiness presence fields must be boolean")
    has_data = has_entities or has_consensus
    product_ready = value["ready"]
    if product_ready and not (has_entities and has_consensus):
        raise ValueError(
            "API reported product ready without both entities and consensus relations"
        )
    if not product_ready and has_entities and has_consensus:
        # The deployed API requires actual row presence and the loaded perfcache.
        # Substrate/perfcache health was already proved above, so a populated but
        # not-ready receipt is internally inconsistent and cannot be classified as
        # an ordinary thin/unseeded state.
        raise ValueError(
            "API reported populated substrate and loaded runtime but remained not ready"
        )
    return has_data, product_ready


def readiness(base: str) -> tuple[bool, bool]:
    status, content_type, body = request("GET", base + "/health/ready")
    if status not in (200, 503):
        raise ValueError(f"readiness returned HTTP {status}")
    if "json" not in content_type.lower():
        raise ValueError("readiness did not return JSON content type")
    return classify_readiness(json_object(body, "readiness"))


def verify_spa(base: str) -> None:
    status, content_type, body = request("GET", base + "/")
    if status != 200:
        raise ValueError(f"SPA root returned HTTP {status}")
    if "text/html" not in content_type.lower():
        raise ValueError("SPA root did not return HTML")
    text = body.decode("utf-8", "strict").lower()
    if "<div id=\"root\"" not in text and "<div id='root'" not in text:
        raise ValueError("SPA root is not the Laplace application document")


def verify_typed_operation(base: str) -> None:
    body = json.dumps({"name": "ops.substrate_counts", "max_rows": 20, "timeout_seconds": 60}).encode()
    api_key = verification_bearer()
    status, content_type, response = request("POST", base + "/v1/op", body, {
        "Content-Type": "application/json",
        "Authorization": f"Bearer {api_key}",
    })
    if status != 200:
        raise ValueError(f"typed substrate operation returned HTTP {status}")
    if "json" not in content_type.lower():
        raise ValueError("typed substrate operation did not return JSON")
    value = json_object(response, "typed substrate operation")
    if value.get("object") != "op.result" or value.get("name") != "ops.substrate_counts":
        raise ValueError("typed substrate operation returned the wrong contract")


_verification = ContextVar("verification", default=None)


def supplied_bearer() -> str:
    explicit = os.environ.get("LAPLACE_VERIFICATION_TOKEN", "").strip()
    key = os.environ.get("LAPLACE_API_KEY", "").strip()
    if explicit and key:
        raise ValueError("conflicting verification credentials")
    return explicit or key


def verification_bearer() -> str:
    bearer = _verification.get() or supplied_bearer()
    if not bearer:
        raise ValueError("verification requires an enrolled workload credential")
    return bearer


def private_enrollment(path: Path) -> bool:
    return path.is_absolute() and not path.is_symlink() and path.is_file() and not (path.stat().st_mode & 0o077)


def delivery_login(environment: str, audience: str) -> dict[str, str]:
    if environment not in ("staging", "production") or audience != f"urn:laplace:{environment}:verification":
        raise ValueError("Invalid delivery audience")
    url = os.environ.get("ACTIONS_ID_TOKEN_REQUEST_URL", "")
    token = os.environ.get("ACTIONS_ID_TOKEN_REQUEST_TOKEN", "")
    parsed = urllib.parse.urlsplit(url)
    if (not token or parsed.scheme != "https" or parsed.username is not None or parsed.fragment or
            not (parsed.hostname or "").endswith(".actions.githubusercontent.com") or
            parsed.port not in (None, 443) or "audience" in urllib.parse.parse_qs(parsed.query)):
        raise ValueError("GitHub delivery requires the Actions OIDC endpoint and id-token permission")
    url += ("&" if parsed.query else "?") + urllib.parse.urlencode({"audience": audience})
    status, _, data = request("GET", url, headers={"Authorization": "Bearer " + token})
    if status != 200:
        raise ValueError(f"GitHub delivery assertion returned HTTP {status}")
    return {"role": environment, "jwt": json_object(data, "GitHub OIDC")["value"]}


def github_delivery(policy: dict, binding: dict, assertion: str) -> str:
    """Verify the job before changing the site. The installed API verifies it independently."""
    import jwt
    issuer = "https://token.actions.githubusercontent.com"
    site = policy["environment"]
    grant = [g for g in policy["grants"] if g["principalId"] == binding["principalId"]]
    if (binding["environment"] != site or len(grant) != 1 or grant[0]["enabled"] is not True or
            grant[0]["workspace"] != "deployment-verification" or grant[0]["scopes"] != ["runtime.read"] or
            grant[0]["owner"] != "Laplace-Operations" or grant[0]["purpose"] != "deployment verification" or
            dt.datetime.fromisoformat(grant[0]["expiresAt"]) <= dt.datetime.now(dt.timezone.utc)):
        raise ValueError("Inactive or mismatched GitHub delivery grant")
    status, _, data = request("GET", issuer + "/.well-known/jwks")
    if status != 200:
        raise ValueError(f"GitHub signing keys returned HTTP {status}")
    try:
        kid = jwt.get_unverified_header(assertion)["kid"]
        keys = [k for k in json_object(data, "GitHub signing keys")["keys"]
                if k["kid"] == kid and k["kty"] == "RSA" and k.get("use", "sig") == "sig"]
        if len(keys) != 1:
            raise ValueError("Unknown GitHub signing key")
        key = jwt.algorithms.RSAAlgorithm.from_jwk(json.dumps(keys[0]))
        claims = jwt.decode(assertion, key, algorithms=["RS256"], issuer=issuer, audience=policy["audience"],
                            options={"require": ["iat", "nbf", "exp", "sub"]})
    except jwt.PyJWTError as exc:
        raise ValueError("Invalid GitHub delivery signature, audience or lifetime") from exc
    repo = binding["repository"]
    owner, name = repo.split("/")
    immutable = f"{owner}@{binding['repositoryOwnerId']}/{name}@{binding['repositoryId']}"
    expected = dict(iss=issuer, aud=policy["audience"], repository=repo, repository_id=binding["repositoryId"],
                    repository_owner_id=binding["repositoryOwnerId"], environment=site,
                    runner_environment="self-hosted", ref="refs/heads/main")
    if (any(claims.get(k) != v for k, v in expected.items()) or
            claims["sub"] not in (f"repo:{repo}:environment:{site}", f"repo:{immutable}:environment:{site}") or
            claims.get("event_name") not in ("push", "workflow_dispatch") or
            claims.get("workflow_ref") not in [f"{repo}/.github/workflows/{w}.yml@refs/heads/main"
                                                for w in ("laplace", "product-operator")] or
            claims["iat"] > time.time() or not 0 < claims["exp"] - claims["iat"] <= 600):
        raise ValueError("GitHub job does not match the enrolled delivery workflow")
    print(f"Verified GitHub Actions {site} delivery identity for {repo} on main (runtime.read)", file=sys.stderr)
    return assertion


def workload_assertion() -> str:
    policy_path = Path(os.environ.get("LAPLACE_WORKLOAD_POLICY_FILE", "/etc/laplace/workloads.json"))
    if not policy_path.is_file():
        raise ValueError("missing workload policy, enroll the verifier with secrets/workload-identity.py")
    policy = json.loads(policy_path.read_text(encoding="utf-8"))
    role = policy["role"]
    if not re.fullmatch(r"laplace-[a-zA-Z0-9._-]+-verify", role):
        raise ValueError("invalid workload role")
    environment = os.environ.get("LAPLACE_DELIVERY_ENVIRONMENT")
    if environment:
        if policy["environment"] != environment or role != f"laplace-{environment}-verify":
            raise ValueError("Delivery identity does not match the installation")
        binding = policy_path.with_suffix(".github.json")
        if binding.exists():
            job = delivery_login(environment, policy["audience"])
            return github_delivery(policy, json.loads(binding.read_text(encoding="utf-8")), job["jwt"])

    address = os.environ.get("BAO_ADDR", "https://openbao.hartonomous.com").rstrip("/")
    origin = urllib.parse.urlsplit(address)
    if (origin.scheme != "https" or origin.username is not None or origin.path or origin.query or origin.fragment or
            policy["issuer"] != address + "/v1/identity/oidc"):
        raise ValueError("enrolled workload issuer mismatch")
    def bao(method, suffix, body=None, session=None):
        headers = {"Content-Type": "application/json"}
        if session:
            headers["X-Vault-Token"] = session
        status, _, data = request(method, address + "/v1/" + suffix,
                                  json.dumps(body).encode() if body is not None else None, headers)
        if status not in (200, 204):
            raise ValueError(f"OpenBao {suffix} returned HTTP {status}")
        return json_object(data, "OpenBao response") if data else {}

    if environment:
        if address != "https://openbao.hartonomous.com":
            raise ValueError("Delivery identity does not match the installation")
        login = bao("POST", "auth/laplace-delivery/login", delivery_login(environment, policy["audience"]))
    else:
        path = Path(os.environ.get("LAPLACE_VERIFICATION_APPROLE", "/etc/laplace/verification-approle.json"))
        if not private_enrollment(path):
            raise ValueError("verification requires a private AppRole enrollment file")
        credentials = json.loads(path.read_text(encoding="utf-8"))
        login = bao("POST", "auth/approle/login", {k: credentials[k] for k in ("role_id", "secret_id")})
    session = login["auth"]["client_token"]
    try:
        token = bao("GET", "identity/oidc/token/" + role, session=session)["data"]["token"]
        if not re.fullmatch(r"[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+", token):
            raise ValueError("missing signed workload assertion")
        return token
    finally:
        bao("POST", "auth/token/revoke-self", {}, session)


@contextmanager
def verification_credential(base: str):
    origin = urllib.parse.urlsplit(base)
    if (origin.username is not None or origin.query or origin.fragment or origin.path not in ("", "/") or
            not origin.hostname or not (origin.scheme == "https" or
            (origin.scheme == "http" and origin.hostname in {"localhost", "127.0.0.1", "::1"}))):
        raise ValueError("verification requires HTTPS or loopback")
    if os.environ.get("LAPLACE_DELIVERY_ENVIRONMENT") and supplied_bearer():
        raise ValueError("Delivery requires its own signed workload identity")
    current = _verification.set(supplied_bearer() or workload_assertion())
    try:
        yield
    finally:
        _verification.reset(current)


def verify_storage_proof(base: str) -> None:
    headers = {"Content-Type": "application/json",
               "Authorization": "Bearer " + verification_bearer()}
    body = json.dumps({"text": "Laplace deployment validation."}).encode()
    status, _, response = request("POST", base + "/v1/explore/storage-proof", body, headers)
    if status != 200:
        raise ValueError(f"native storage proof returned HTTP {status}")
    proof = json_object(response, "native storage proof")
    receipt = proof.get("perfcache_receipt_hex")
    if (proof.get("perfcache_aligned") is not True or not receipt
            or receipt != proof.get("database_perfcache_receipt_hex")
            or proof.get("database_perfcache_error")):
        raise ValueError("API and PostgreSQL are not using compatible T0 artifacts")
    invariants = proof.get("invariants", [])
    required = {"tier0_rom", "merkle_recomposition", "trajectory_roundtrip"}
    if not required.issubset({i.get("key") for i in invariants}):
        raise ValueError("native storage proof omitted required invariants")
    if any(i.get("passed") is not True for i in invariants):
        raise ValueError("native storage proof failed: " + ", ".join(
            str(i.get("key")) for i in invariants if i.get("passed") is not True))
    status, _, response = request("POST", base + "/v1/explore/decompose", body, headers)
    if status != 200:
        raise ValueError(f"native decomposition returned HTTP {status}")
    decomposition = json_object(response, "native decomposition")
    if not proof.get("root_id_hex") or proof["root_id_hex"] != decomposition.get("root_id_hex"):
        raise ValueError("decomposition and storage proof disagree on canonical identity")


def verify_chess_controller(base: str) -> bool:
    status, _, response = request("GET", base + "/chess/lichess/control", headers={
        "Authorization": "Bearer " + verification_bearer(),
    })
    if status != 200:
        raise ValueError(f"Lichess controller verification returned HTTP {status}")
    value = json_object(response, "Lichess controller")
    if type(value.get("available")) is not bool:
        raise ValueError("Lichess controller omitted its availability contract")
    if value["available"] and not isinstance(value.get("control"), dict):
        raise ValueError("Lichess controller omitted its installed status")
    return value["available"]


def stockfish_declared(prefix: Path) -> bool:
    names = {"LAPLACE_STOCKFISH", "LAPLACE_STOCKFISH_SOURCE"}
    if any(os.environ.get(name, "").strip() for name in names):
        return True
    config = prefix / "app/laplace-api.env"
    if config.is_file():
        for line in config.read_text().splitlines():
            key, separator, value = line.partition("=")
            if separator and key in names and value.strip().strip("\"'"):
                return True
    return False


def verify_stockfish() -> bool:
    prefix = Path(os.environ.get("LAPLACE_INSTALL_PREFIX", "/opt/laplace"))
    # Stockfish is an external chess-lab calculator, not Laplace's native chess
    # engine. Every declared installation is checked; an API-only host need not
    # acquire a calculation worker merely to serve the same substrate.
    if not stockfish_declared(prefix):
        print("Stockfish calculation worker: not configured on this host")
        return False
    spec = importlib.util.spec_from_file_location(
        "stockfish_release", ROOT / "scripts/install-stockfish.py"
    )
    installer = importlib.util.module_from_spec(spec)
    assert spec.loader is not None
    spec.loader.exec_module(installer)
    lock = json.loads((ROOT / "deploy/linux/stockfish-release.json").read_text())
    installer.probe(installer.configured_binary(prefix), lock["version"])
    return True


def wait_for_readiness(base: str, timeout_seconds: float = 60.0,
                       retry_seconds: float = 1.0) -> tuple[bool, bool]:
    if timeout_seconds < 0 or retry_seconds <= 0:
        raise ValueError("readiness retry bounds must be positive")
    deadline = time.monotonic() + timeout_seconds
    while True:
        try:
            return readiness(base)
        except (OSError, ValueError, KeyError, TypeError, urllib.error.URLError) as error:
            if time.monotonic() >= deadline:
                raise RuntimeError(
                    f"application readiness did not pass within {timeout_seconds:g} seconds: {error}"
                ) from error
            time.sleep(retry_seconds)


def verify(base: str, readiness_only: bool = False, timeout_seconds: float = 60.0,
           retry_seconds: float = 1.0, checks: dict | None = None,
           chess_controller: bool = False) -> tuple[bool, bool]:
    checks = checks if checks is not None else {}
    has_data, product_ready = wait_for_readiness(base, timeout_seconds, retry_seconds)
    checks["readiness"] = "verified"
    if not readiness_only:
        verify_spa(base)
        with verification_credential(base):
            verify_typed_operation(base)
            verify_storage_proof(base)
            checks["lichess_controller"] = "not_requested"
            if chess_controller:
                if not verify_chess_controller(base):
                    raise ValueError("The declared Lichess controller is not configured in this application")
                checks["lichess_controller"] = "verified"
        checks.update(spa="verified", authenticated_sql="verified", native_storage="verified")
        checks["stockfish"] = "verified" if verify_stockfish() else "not_configured"
    print(
        "PASS: application deployment health "
        f"has_data={'true' if has_data else 'false'} "
        f"product_ready={'true' if product_ready else 'false'} "
        "substrate_reachable=true perfcache_ready=true"
    )
    return has_data, product_ready


def write_state(path: Path, has_data: bool, product_ready: bool, checks: dict | None = None) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    payload = {
        "has_data": has_data,
        "product_ready": product_ready,
        "substrate_reachable": True,
        "perfcache_ready": True,
    }
    if checks is not None:
        payload["checks"] = checks
    temporary = path.with_name(path.name + f".tmp-{os.getpid()}")
    temporary.write_text(json.dumps(payload, sort_keys=True) + "\n", encoding="utf-8")
    os.replace(temporary, path)


def write_github_output(path: Path, has_data: bool, product_ready: bool) -> None:
    with path.open("a", encoding="utf-8") as output:
        output.write(f"has_data={'true' if has_data else 'false'}\n")
        output.write(f"product_ready={'true' if product_ready else 'false'}\n")


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--base", default="http://127.0.0.1:5187")
    parser.add_argument("--check-identity", action="store_true")
    parser.add_argument("--atom-proof", action="store_true")
    parser.add_argument("--readiness-only", action="store_true")
    parser.add_argument("--chess-controller", action="store_true",
                        help="Require controller readback on its declared owning host after activation")
    parser.add_argument("--github-output", type=Path)
    parser.add_argument("--state-file", type=Path, default=DEFAULT_STATE)
    parser.add_argument("--timeout-seconds", type=float, default=60.0)
    parser.add_argument("--retry-seconds", type=float, default=1.0)
    args = parser.parse_args(argv)
    if args.check_identity or args.atom_proof:
        with verification_credential(args.base):
            if args.atom_proof:
                status, _, data = request("POST", args.base.rstrip("/") + "/v1/explore/storage-proof",
                    b'{"text":"A"}', {"Content-Type": "application/json",
                    "Authorization": "Bearer " + verification_bearer()})
                if status != 200:
                    raise ValueError(f"atom proof returned HTTP {status}")
                print(json.dumps(json_object(data, "atom proof")))
        return 0
    checks: dict[str, str] = {}
    has_data, product_ready = verify(
        args.base.rstrip("/"), args.readiness_only,
        args.timeout_seconds, args.retry_seconds, checks, args.chess_controller,
    )
    write_state(args.state_file, has_data, product_ready, checks)
    if args.github_output is not None:
        write_github_output(args.github_output, has_data, product_ready)
    return 0


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except (OSError, RuntimeError, ValueError, KeyError, TypeError, urllib.error.URLError) as error:
        raise SystemExit(f"application verification failed: {error}")
