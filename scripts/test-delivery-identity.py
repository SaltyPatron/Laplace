"""Exercise the release credential exchange without a live job or administrative access."""
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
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
                                          issuer="https://openbao.hartonomous.com/v1/identity/oidc")))
        env = patch.dict(os.environ, dict(LAPLACE_WORKLOAD_POLICY_FILE=str(policy),
                                         LAPLACE_DELIVERY_ENVIRONMENT="staging",
                                         ACTIONS_ID_TOKEN_REQUEST_URL="https://test.actions.githubusercontent.com/id?x=1",
                                         ACTIONS_ID_TOKEN_REQUEST_TOKEN="job"), clear=True)
        env.start()
        self.addCleanup(env.stop)

    @patch.object(release, "request")
    def test_limited_exchange(self, request):
        request.side_effect = [(200, "", b'{"value":"job.assertion.signature"}'),
                               (200, "", b'{"auth":{"client_token":"session"}}'),
                               (200, "", b'{"data":{"token":"api.assertion.signature"}}'),
                               (204, "", b'')]
        with release.verification_credential("https://staging.hartonomous.com"):
            self.assertEqual("api.assertion.signature", release.verification_bearer())
        oidc, login, sign, close = request.call_args_list
        self.assertIn("&audience=urn%3Alaplace%3Astaging%3Averification", oidc.args[1])
        self.assertTrue(login.args[1].endswith("/auth/laplace-delivery/login"))
        self.assertEqual(json.loads(login.args[2]), dict(role="staging", jwt="job.assertion.signature"))
        self.assertTrue(sign.args[1].endswith("/identity/oidc/token/laplace-staging-verify"))
        self.assertTrue(close.args[1].endswith("/auth/token/revoke-self"))
        with self.assertRaises(ValueError):
            release.verification_bearer()

    @patch.object(release, "request")
    def test_reject_before_network(self, request):
        for key, value in (("LAPLACE_DELIVERY_ENVIRONMENT", "production"),
                           ("ACTIONS_ID_TOKEN_REQUEST_URL", "https://untrusted.example/"),
                           ("ACTIONS_ID_TOKEN_REQUEST_TOKEN", ""),
                           ("LAPLACE_API_KEY", "unrelated"), ("BAO_ADDR", "https://untrusted.example")):
            with self.subTest(key=key), patch.dict(os.environ, {key: value}), self.assertRaises(ValueError):
                with release.verification_credential("http://127.0.0.1"):
                    self.fail("Unexpected verifier fallback")
        request.assert_not_called()

    def test_verification_child_receives_only_scoped_credential(self):
        child = ("import os; assert os.environ['LAPLACE_API_KEY']=='scoped'; "
                 "assert not {'LAPLACE_VERIFICATION_TOKEN','BAO_TOKEN','GH_TOKEN',"
                 "'ACTIONS_ID_TOKEN_REQUEST_TOKEN'}.intersection(os.environ)")
        subprocess.run([sys.executable, "-B", str(Path(__file__).with_name("run-authenticated-verification.py")),
                        "--base", "http://127.0.0.1", "--", sys.executable, "-c", child],
                       env=dict(os.environ, LAPLACE_DELIVERY_ENVIRONMENT="", LAPLACE_VERIFICATION_TOKEN="scoped",
                                BAO_TOKEN="parent", GH_TOKEN="parent"), check=True)


if __name__ == "__main__":
    unittest.main()
