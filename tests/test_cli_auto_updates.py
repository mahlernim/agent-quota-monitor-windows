import os
import shutil
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import Mock, patch

from quota.cli_auto_updates import active, install, supported
from quota.cli_updates import CliUpdates
from test_cli_updates import Monitor, Store


class AutomaticTests(unittest.TestCase):
    def setUp(self):
        self.monitor = Monitor()
        self.vault = Store()
        self.cache = Store()
        self.client = dict(installed='1.0.0', method='npm', channel='latest',
                           identity='initial', state='unchecked', executable='private-path')
        self.launches = []
        self.busy = False
        self.service = self.create()

    def create(self):
        service = CliUpdates(self.monitor, self.cache, lambda _: self.client.copy(), lambda *_: '1.2.0',
                             lambda: 100000, auto_vault=self.vault)
        service.automatic.installer = self.update
        service.automatic.is_active = lambda *_: self.busy
        return service

    def update(self, provider, row):
        self.launches.append((provider, row['latest']))
        self.client.update(installed=row['latest'], identity='updated')
        return True

    def opt_in(self):
        self.service.check()
        self.service.configure_auto('codex', True)

    def row(self):
        return self.service.snapshot()['tools'][0]

    def test_off_by_default_and_successful_update_readback(self):
        self.service.check()
        self.assertTrue(self.row()['autoSupported'])
        self.assertFalse(self.row()['autoEnabled'])
        self.assertNotIn('executable', self.row())
        self.assertFalse(self.launches)
        self.service.configure_auto('codex', True)
        with self.assertRaises(ValueError):
            self.service.prepare('codex')
        self.service.check()
        self.assertEqual(self.launches, [('codex', '1.2.0')])
        self.assertEqual((self.row()['state'], self.row()['autoState'], self.row()['installed']),
                         ('current', 'verified', '1.2.0'))
        self.service = self.create()
        self.service.check()
        self.assertEqual(self.row()['state'], 'current')
        self.assertEqual(len(self.launches), 1)

    def test_active_client_and_failed_inventory_defer_without_reservation(self):
        self.opt_in()
        self.busy = True
        self.service.check()
        self.assertEqual(self.row()['autoState'], 'waiting')
        self.assertNotIn('attempt', self.vault.data['codex'])
        self.service.automatic.is_active = Mock(side_effect=OSError())
        self.service.check()
        self.assertFalse(self.launches)
        self.service = self.create()
        self.busy = False
        self.service.check()
        self.assertEqual(len(self.launches), 1)

    def test_uncertain_attempt_is_durable_and_manual_fallback_works(self):
        self.opt_in()
        def failed(*_):
            self.assertEqual(self.vault.data['codex']['result'], 'unverified')
            raise subprocess.TimeoutExpired('synthetic', 600)
        self.service.automatic.installer = failed
        self.service.check()
        self.assertEqual(self.row()['autoState'], 'unverified')
        self.service = self.create()
        self.service.check()
        self.assertEqual(self.launches, [])
        self.service.configure_auto('codex', False)
        self.assertEqual(self.service.prepare('codex')['method'], 'npm')

    def test_zero_exit_with_unchanged_version_is_unverified(self):
        self.opt_in()
        self.service.automatic.installer = lambda *_: True
        self.service.check()
        self.assertEqual(self.row()['autoState'], 'unverified')
        self.assertEqual(self.row()['installed'], '1.0.0')

    def test_invalid_configuration_and_failed_reservation_never_install(self):
        self.service.check()
        for provider, value in [('bogus', True), ('claude', True), ('codex', 'false')]:
            with self.assertRaises(ValueError):
                self.service.configure_auto(provider, value)
        self.service.configure_auto('codex', True)
        self.vault.save = Mock(side_effect=OSError())
        self.service.check()
        self.assertFalse(self.launches)

    def test_disabled_during_preflight_and_method_changes_cannot_launch(self):
        self.opt_in()
        def disable(*_):
            self.monitor.enabled.clear()
            return False
        self.service.automatic.is_active = disable
        self.service.check()
        self.assertFalse(self.launches)
        self.monitor.enabled.add('codex')
        self.client.update(method='native', identity='replaced')
        self.service = self.create()
        self.service.check()
        self.assertEqual(self.row()['autoState'], 'changed')
        self.assertFalse(self.launches)

    def test_only_allowlisted_installations_can_launch(self):
        cases = [('codex', 'native'), ('claude', 'native'), ('antigravity', 'native'),
                 ('codex', 'npm'), ('claude', 'npm'), ('copilot', 'npm'), ('claude', 'winget'), ('copilot', 'winget')]
        for provider, method in cases:
            self.assertTrue(supported(provider, dict(method=method, channel='latest')))
        self.assertFalse(supported('claude', dict(method='winget', channel='stable')))
        for provider in ('codex', 'claude', 'antigravity', 'copilot', 'unknown'):
            self.assertFalse(supported(provider, dict(method='manual', channel='latest')))

    def test_installer_argv_and_closed_stdin(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            npm = root / 'node_modules/npm/bin/npm-cli.js'
            npm.parent.mkdir(parents=True)
            npm.touch()
            with patch.dict('os.environ', {'APPDATA': directory, 'LOCALAPPDATA': directory}), \
                    patch('shutil.which', return_value=str(root / 'node.exe')), \
                    patch('subprocess.Popen') as popen:
                popen.return_value.wait.return_value = 0
                row = dict(method='npm', latest='1.2.3', channel='stable', executable='sample.exe')
                self.assertTrue(install('claude', row))
                self.assertIn('@anthropic-ai/claude-code@1.2.3', popen.call_args.args[0])
                self.assertIn(str(root / 'npm'), popen.call_args.args[0])
                self.assertEqual(popen.call_args.kwargs['stdin'], subprocess.DEVNULL)
                row.update(method='winget', channel='latest')
                self.assertTrue(install('copilot', row))
                self.assertIn('GitHub.Copilot', popen.call_args.args[0])
                self.assertIn('--disable-interactivity', popen.call_args.args[0])
                row.update(method='native')
                self.assertTrue(install('antigravity', row))
                self.assertEqual(popen.call_args.args[0], ['sample.exe', 'update'])
                with patch('subprocess.run', return_value=Mock(returncode=0, stdout=b'Usage: codex')):
                    with self.assertRaises(ValueError):
                        install('codex', row)
                self.assertEqual(popen.call_count, 3)
                launcher = root / '.local/bin/claude.exe'
                launcher.parent.mkdir(parents=True)
                launcher.touch()
                row['executable'] = str(launcher.resolve())
                with patch('pathlib.Path.home', return_value=root):
                    self.assertTrue(install('claude', row))
                self.assertEqual(popen.call_args.args[0], [str(launcher), 'update'])
                with patch('subprocess.run', return_value=Mock(returncode=0, stdout=b'  update    Update Codex to the latest version')):
                    self.assertTrue(install('codex', row))
                row.update(latest='bogus')
                with self.assertRaises(ValueError):
                    install('antigravity', row)

    @unittest.skipUnless(os.name == 'nt' and shutil.which('node.exe'), 'Windows with Node.js required')
    def test_background_install_with_real_child_and_encrypted_restart(self):
        from quota.vault import Vault
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            # Run a local fixture as npm's entry point. No registry or installed package is involved.
            node = root / 'node.exe'
            shutil.copyfile(shutil.which('node.exe'), node)
            script = root / 'node_modules/npm/bin/npm-cli.js'
            script.parent.mkdir(parents=True)
            script.write_text("const fs = require('node:fs'), path = require('node:path');"
                              "const prefix = process.argv[process.argv.indexOf('--prefix') + 1];"
                              "if (process.argv.at(-1) !== '@openai/codex@1.2.0') process.exit(2);"
                              "fs.mkdirSync(prefix, {recursive:true});"
                              "fs.writeFileSync(path.join(prefix,'fixture-version'), '1.2.0');")
            stamp = root / 'npm/fixture-version'
            def resolve(_):
                installed = stamp.read_text() if stamp.exists() else '1.0.0'
                return {**self.client, 'installed': installed, 'identity': installed}
            def service():
                return CliUpdates(self.monitor, Vault(root / 'cache.dpapi'), resolve, lambda *_: '1.2.0',
                                  lambda: 100000, auto_vault=Vault(root / 'automatic.dpapi'))
            with patch.dict(os.environ, {'APPDATA': directory}), patch('shutil.which', return_value=str(node)):
                original = service()
                original.check()
                self.assertFalse(stamp.exists())
                original.configure_auto('codex', True)
                original.check()
                self.assertEqual(stamp.read_text(), '1.2.0')
                restarted = service()
                restarted.check()
                row = restarted.snapshot()['tools'][0]
                self.assertEqual((row['state'], row['autoState'], row['autoEnabled']), ('current', 'verified', True))

    def test_inventory_checks_executable_and_fails_closed_for_unreadable_paths(self):
        with patch('subprocess.run') as run:
            for paths, result in [(b'[]', False), (b'[""]', True), (b'["different.exe"]', False), (b'["codex.exe"]', True)]:
                run.return_value = Mock(returncode=0, stdout=paths)
                self.assertEqual(active('codex', dict(executable=Path('codex.exe').resolve())), result)
