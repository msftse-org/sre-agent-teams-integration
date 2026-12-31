import contextlib
import copy
import importlib.util
import io
import json
import os
import shutil
import subprocess
import tempfile
import unittest
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]


def load(name, file):
    spec = importlib.util.spec_from_file_location(name, ROOT / 'scripts' / file)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


packaging = load('packaging', 'build-teams-package.py')
reviewer = load('reviewer', 'review-poc-plan.py')


class ToolingTests(unittest.TestCase):
    def test_poc_package_is_stable_distinct_and_personal_only(self):
        bot = '44444444-4444-4444-8444-444444444444'
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / 'test.zip'
            first = packaging.build(bot, path, cross_tenant=True)
            second = packaging.build(bot, path, cross_tenant=True)
            self.assertEqual(first['id'], second['id'])
            self.assertNotEqual(first['id'], bot)
            self.assertEqual(first['bots'][0]['botId'], bot)
            self.assertEqual(first['bots'][0]['scopes'], ['personal'])
            self.assertNotIn('permissions', first)
            with zipfile.ZipFile(path) as package:
                self.assertEqual(set(package.namelist()), {'manifest.json', 'color.png', 'outline.png'})

    def test_default_package_retains_existing_scopes_and_identity(self):
        bot = '44444444-4444-4444-8444-444444444444'
        with tempfile.TemporaryDirectory() as tmp:
            manifest = packaging.build(bot, Path(tmp) / 'test.zip')
            self.assertEqual(manifest['id'], bot)
            self.assertEqual(set(manifest['bots'][0]['scopes']), {'personal', 'team', 'groupChat'})

    def test_invalid_or_shared_poc_identity_is_rejected(self):
        with tempfile.TemporaryDirectory() as tmp:
            for bot in ['not-a-guid', '00000000-0000-0000-0000-000000000000']:
                with self.assertRaises(ValueError):
                    packaging.build(bot, Path(tmp) / 'test.zip')
            with self.assertRaises(ValueError):
                packaging.build('44444444-4444-4444-8444-444444444444', Path(tmp) / 'test.zip',
                                cross_tenant=True, app_id='44444444-4444-4444-8444-444444444444')

    def test_plan_reviewer_rejects_modification_deletion_and_sre(self):
        plan = {
            'variables': {k: {'value': v} for k, v in {
                'deployment_mode': 'cross_tenant', 'backend_mode': 'echo',
                'subscription_id': 'test-subscription', 'resource_group_name': 'test-group'
            }.items()},
            'resource_changes': [{
                'mode': 'managed', 'address': 'azurerm_resource_group.this[0]',
                'change': {'actions': ['create'], 'after': {'resource_group_name': 'test-group'}}
            }]
        }
        with contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(len(reviewer.review(plan)), 1)
        for actions in [['update'], ['delete'], ['delete', 'create']]:
            bad = copy.deepcopy(plan)
            bad['resource_changes'][0]['change']['actions'] = actions
            with self.assertRaises(ValueError):
                reviewer.review(bad)
        bad = copy.deepcopy(plan)
        bad['resource_changes'][0]['address'] = 'module.sre_agent.azapi_resource.sre_agent[0]'
        with self.assertRaises(ValueError):
            reviewer.review(bad)

    def test_plan_reviewer_rejects_external_scope_and_security_exception(self):
        plan = {
            'variables': {k: {'value': v} for k, v in {
                'deployment_mode': 'cross_tenant', 'backend_mode': 'echo',
                'subscription_id': 'test-subscription', 'resource_group_name': 'test-group'
            }.items()},
            'resource_changes': [{
                'mode': 'managed', 'address': 'module.bot_bridge[0].azurerm_role_assignment.func_table',
                'change': {'actions': ['create'], 'after': {'scope': '/subscriptions/unapproved'}}
            }]
        }
        with self.assertRaises(ValueError):
            reviewer.review(plan)
        plan['resource_changes'][0]['change']['after'] = {'tags': {'SecurityControl': 'Ignore'}}
        with self.assertRaises(ValueError):
            reviewer.review(plan)


    def run_plan_helper(self, fail):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            (root / 'scripts').mkdir()
            (root / 'bin').mkdir()
            artifacts = root / 'iac/.poc'
            artifacts.mkdir(parents=True)
            for name in ['plan-cross-tenant.sh', 'review-poc-plan.py']:
                shutil.copy2(ROOT / 'scripts' / name, root / 'scripts' / name)
            for name in ['messaging.tfplan', 'messaging-plan.txt', 'messaging-plan.json']:
                (artifacts / name).write_text('previous review')
            (artifacts / 'plan-ready.json').write_text('{}')
            (root / 'bin/az').write_text('#!/bin/sh\nexit 0\n')
            fixture = {
                'variables': {k: {'value': v} for k, v in {
                    'deployment_mode': 'cross_tenant', 'backend_mode': 'echo',
                    'subscription_id': 'test-subscription', 'resource_group_name': 'test-group'
                }.items()},
                'resource_changes': [{'mode': 'managed', 'address': 'azurerm_resource_group.this[0]',
                    'change': {'actions': ['create'], 'after': {}}}]
            }
            fake = """#!/usr/bin/env python3
import json, os, sys
from pathlib import Path
if 'plan' in sys.argv:
    if os.environ.get('FAIL_TEST_PLAN') == '1':
        print('simulated policy challenge', file=sys.stderr)
        sys.exit(1)
    output = next(arg.split('=', 1)[1] for arg in sys.argv if arg.startswith('-out='))
    Path(output).write_text('new reviewed plan')
    print('new plan text')
elif 'show' in sys.argv:
    print(FIXTURE)
""".replace('FIXTURE', repr(json.dumps(fixture)))
            (root / 'bin/terraform').write_text(fake)
            for name in ['az', 'terraform']:
                (root / 'bin' / name).chmod(0o755)
            environment = dict(os.environ, PATH=str(root / 'bin') + os.pathsep + os.environ['PATH'],
                               FAIL_TEST_PLAN='1' if fail else '0')
            result = subprocess.run(['bash', str(root / 'scripts/plan-cross-tenant.sh')],
                                    env=environment, capture_output=True, text=True)
            if fail:
                self.assertNotEqual(result.returncode, 0)
                self.assertFalse((artifacts / 'plan-ready.json').exists())
                self.assertEqual((artifacts / 'messaging.tfplan').read_text(), 'previous review')
                self.assertEqual((artifacts / 'messaging-plan.txt').read_text(), 'previous review')
            else:
                self.assertEqual(result.returncode, 0, result.stderr)
                self.assertEqual((artifacts / 'messaging.tfplan').read_text(), 'new reviewed plan')
                self.assertEqual(len(json.loads((artifacts / 'plan-ready.json').read_text())['plan_sha256']), 64)
            self.assertEqual(list(artifacts.glob('review.*')), [])

    def test_failed_refresh_preserves_artifacts_and_invalidates_ready_marker(self):
        self.run_plan_helper(fail=True)

    def test_successful_review_promotes_artifacts_and_creates_ready_marker(self):
        self.run_plan_helper(fail=False)


if __name__ == '__main__':
    unittest.main()
