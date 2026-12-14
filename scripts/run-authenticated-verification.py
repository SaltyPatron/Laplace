#!/usr/bin/env python3
"""Pass the same scoped assertion to the installed client verification subprocess."""
import argparse
import importlib.util
import os
from pathlib import Path
import subprocess


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--base', required=True)
    parser.add_argument('command', nargs=argparse.REMAINDER)
    args = parser.parse_args()
    command = args.command[1:] if args.command[:1] == ['--'] else args.command
    if not command:
        parser.error('a verification command is required')
    spec = importlib.util.spec_from_file_location(
        'application_verification', Path(__file__).with_name('verify-application-release.py'))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    with module.verification_credential(args.base.rstrip('/')):
        child = {key: value for key, value in os.environ.items()
                 if not key.startswith(("ACTIONS_ID_TOKEN_", "BAO_", "VAULT_")) and
                 key not in ("LAPLACE_OPERATOR_TOKEN", "LAPLACE_VERIFICATION_TOKEN",
                             "GH_TOKEN", "GITHUB_TOKEN", "LAPLACE_VERIFICATION_APPROLE")}
        child["LAPLACE_API_KEY"] = module.verification_bearer()
        return subprocess.run(command, env=child, check=False).returncode


if __name__ == '__main__':
    raise SystemExit(main())
