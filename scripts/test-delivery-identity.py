"""Exercise the release credential verification without a live job or administrative access."""
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time
import unittest
from unittest.mock import patch


spec = importlib.util.spec_from_file_location("release", Path(__file__).with_name("verify-application-release.py"))
release = importlib.util.module_from_spec(spec)
spec.loader.exec_module(release)


class Identity(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        policy = Path(scratch.name) / "workloads.json"
        policy.write_text(json.dumps(dict(environment="staging", role="laplace-staging-verify",
                                          audience="urn:laplace:staging:verification",
                                          issuer="https://token.actions.githubusercontent.com")))
        env = patch.dict(os.environ, dict(LAPLACE_WORKLOAD_POLICY_FILE=str(policy),
                                         LAPLACE_DELIVERY_ENVIRONMENT="staging",
                                         ACTIONS_ID_TOKEN_REQUEST_URL="https://test.actions.githubusercontent.com/id?x=1",
                                         ACTIONS_ID_TOKEN_REQUEST_TOKEN="job"), clear=True)
        env.start()
        self.addCleanup(env.stop)

    @patch.object(release, "request")
    def test_missing_github_binding_fails_without_network(self, request):
        with self.assertRaisesRegex(ValueError, "Missing GitHub delivery binding"):
            release.workload_assertion()
        request.assert_not_called()

    @patch.object(release, "request")
    @unittest.skipUnless(importlib.util.find_spec("jwt"), "Requires the delivery runner's python3-jwt")
    def test_bound_github_job(self, request):
        import jwt
        from cryptography.hazmat.primitives.asymmetric import rsa
        path = Path(os.environ["LAPLACE_WORKLOAD_POLICY_FILE"])
        policy = json.loads(path.read_text())
        grant = dict(principalId="principal", workspace="deployment-verification", scopes=["runtime.read"],
                     owner="Laplace-Operations", purpose="deployment verification", enabled=True,
                     expiresAt="2099-01-01T00:00:00+00:00")
        path.write_text(json.dumps(dict(policy, grants=[grant])))
        path.with_suffix(".github.json").write_text(json.dumps(dict(environment="staging", principalId="principal",
            repository="org/product", repositoryId="123", repositoryOwnerId="42")))
        key = rsa.generate_private_key(public_exponent=65537, key_size=2048)
        jwk = json.loads(jwt.algorithms.RSAAlgorithm.to_jwk(key.public_key()))
        now = int(time.time())
        claims = dict(iss="https://token.actions.githubusercontent.com", aud=policy["audience"],
            sub="repo:org/product:environment:staging", iat=now, nbf=now, exp=now + 300,
            repository="org/product", repository_id="123", repository_owner_id="42", environment="staging",
            runner_environment="self-hosted", ref="refs/heads/main", event_name="push",
            workflow_ref="org/product/.github/workflows/laplace.yml@refs/heads/main")
        def respond(**kwargs):
            token = jwt.encode(dict(claims, **kwargs), key, algorithm="RS256", headers={"kid": "current"})
            request.side_effect = [(200, "", json.dumps(dict(value=token)).encode()),
                                   (200, "", json.dumps(dict(keys=[dict(jwk, kid="current")])).encode())]
            return token
        for changes in [dict(repository_id="0"), dict(environment="production"), dict(exp=now-1),
                        dict(aud="other"), dict(event_name="pull_request"), dict(workflow_ref="other")]:
            respond(**changes)
            with self.assertRaises(ValueError):
                release.workload_assertion()
        valid = respond()
        self.assertEqual(valid, release.workload_assertion())
        path.write_text(json.dumps(dict(policy, grants=[dict(grant, enabled=False)])))
        respond()
        with self.assertRaisesRegex(ValueError, "Inactive"):
            release.workload_assertion()

    @patch.object(release, "request")
    def test_reject_before_network(self, request):
        path = Path(os.environ["LAPLACE_WORKLOAD_POLICY_FILE"])
        path.with_suffix(".github.json").write_text(json.dumps(dict(environment="staging", principalId="principal",
            repository="org/product", repositoryId="123", repositoryOwnerId="42")))
        for key, value in (("LAPLACE_DELIVERY_ENVIRONMENT", "production"),
                           ("ACTIONS_ID_TOKEN_REQUEST_URL", "https://untrusted.example/"),
                           ("ACTIONS_ID_TOKEN_REQUEST_TOKEN", ""),
                           ("LAPLACE_API_KEY", "unrelated")):
            with self.subTest(key=key), patch.dict(os.environ, {key: value}), self.assertRaises(ValueError):
                with release.verification_credential("http://127.0.0.1"):
                    self.fail("Unexpected verifier fallback")
        request.assert_not_called()

    def test_verification_child_receives_only_scoped_credential(self):
        child = ("import os; assert os.environ['LAPLACE_API_KEY']=='scoped'; "
                 "assert not {'LAPLACE_VERIFICATION_TOKEN','LAPLACE_VERIFICATION_KEY_FILE','GH_TOKEN',"
                 "'ACTIONS_ID_TOKEN_REQUEST_TOKEN'}.intersection(os.environ)")
        subprocess.run([sys.executable, "-B", str(Path(__file__).with_name("run-authenticated-verification.py")),
                        "--base", "http://127.0.0.1", "--", sys.executable, "-c", child],
                       env=dict(os.environ, LAPLACE_DELIVERY_ENVIRONMENT="", LAPLACE_VERIFICATION_TOKEN="scoped",
                                LAPLACE_VERIFICATION_KEY_FILE="/private/key.pem", GH_TOKEN="parent"), check=True)


if __name__ == "__main__":
    unittest.main()
