"""Upgrade/restart coverage using production Windows encryption and synthetic CLI replies."""
import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

from quota import model
from quota.activation import Activation, Journal
from quota.activation_windows import targets
from quota.antigravity_cli import SESSION_ID
from quota.monitor import Monitor
from quota.providers import ReadError
from quota.vault import Vault


@unittest.skipUnless(os.name == 'nt', 'Windows DPAPI')
class AntigravityUpgradeTests(unittest.TestCase):
    def test_saved_ring_and_receipt_survive_recovery_and_cli_account_switch(self):
        now = 1800000000

        def groups(percent):
            return [dict(id='gemini', label='Gemini', buckets=[
                model.bucket('weekly', 'Weekly', percent, 604800, now + 604800)])]

        old_id = model.identity('antigravity', 'cli-google-sub\nprior-account')
        old = dict(id=old_id, provider='antigravity', label='one@example.test',
                   source='Official Antigravity CLI /usage (desktop app not required)',
                   status='live', lastSuccess=now, groups=groups(41))
        ring = dict(accountId=old_id, groupId='gemini', bucketId='weekly')
        with tempfile.TemporaryDirectory() as path:
            settings = Vault(Path(path) / 'settings.dpapi')
            cache = Vault(Path(path) / 'snapshot.dpapi')
            journal = Journal(Path(path) / 'activation.dpapi')
            settings.save(dict(enabledProviders=['antigravity'], desktopSelection=ring,
                               desktopFloatingSelections=[ring], ringOrder=[ring], desktopOpacity=73))
            cache.save({old_id: old})
            with journal.transaction() as data:
                key = next(row['activationKey'] for row in targets(old) if row['activationWindow'] == 'weekly')
                data['preferences'].update(enabled=True, accounts=[key])
                data['attempts'][key] = dict(id='prior-attempt', state='uncertain', at=now, window='weekly')
                data['history'].append(dict(accountId=old_id, at=now, id='prior-attempt'))
                journal.save(data)

            def start():
                return Monitor(cache, settings_vault=settings, clock=lambda: now)

            with patch('quota.antigravity_cli.command', return_value=['agy.exe']), \
                    patch('quota.antigravity_cli.check_auth_mode'), \
                    patch('quota.antigravity_terminal.read_usage', side_effect=[
                        ('one@example.test', groups(62)), ReadError('sign_in_required'),
                        ('two@example.test', groups(87))]) as transport:
                monitor = start()
                monitor.refresh()
                self.assertEqual(monitor.rows[SESSION_ID]['groups'], groups(62))
                now += 301
                monitor.refresh()
                self.assertEqual(monitor.rows[SESSION_ID]['retryState'], 'retrying_sign_in')
                monitor = start()
                now += 240
                monitor.refresh()
                self.assertEqual(transport.call_count, 2)
                now += 60
                monitor.refresh()
                self.assertEqual(transport.call_count, 3)
            rows = {row['id']: row for row in monitor.snapshot()['accounts']}
            self.assertNotIn(old_id, rows)
            self.assertNotIn(old_id, cache.load())
            self.assertIn('two@example.test', rows[SESSION_ID]['label'])
            self.assertEqual(rows[SESSION_ID]['groups'][0]['buckets'][0]['remaining'], 87)
            self.assertTrue(monitor.snapshot()['legacyAntigravityPins'])
            self.assertEqual(settings.load()['desktopSelection'], ring)
            self.assertEqual(rows[SESSION_ID]['label'], 'two@example.test')
            monitor.resolve_legacy_pins(True)
            moved = dict(ring, accountId=SESSION_ID)
            self.assertEqual(settings.load()['desktopSelection'], moved)
            self.assertEqual(settings.load()['desktopFloatingSelections'], [moved])
            self.assertEqual(settings.load()['desktopOpacity'], 73)
            self.assertFalse(start().snapshot()['legacyAntigravityPins'])
            Activation(monitor, journal, clock=lambda: now).tick()
            with journal.transaction() as data:
                self.assertEqual(data['preferences']['accounts'], [key])
                self.assertEqual(data['attempts'][key]['state'], 'uncertain')
                self.assertEqual([item['id'] for item in data['history']], ['prior-attempt'])
