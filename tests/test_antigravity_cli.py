import unittest
from unittest.mock import patch

from quota import antigravity_cli as cli, providers
from quota.monitor import Monitor
from test_removal import Store


def groups(remaining):
    return [dict(id='gemini', buckets=[dict(id='weekly', remaining=remaining)])]


class SessionTests(unittest.TestCase):
    def setUp(self):
        self.now = 1000
        self.vault = Store()
        self.settings = Store(dict(enabledProviders=['antigravity']))
        self.monitor = Monitor(self.vault, clock=lambda: self.now, settings_vault=self.settings)
        self.enterContext(patch.object(cli, 'command', return_value=['agy.exe']))
        self.enterContext(patch.object(cli, 'check_auth_mode'))
        self.read = self.enterContext(patch('quota.antigravity_terminal.read_usage',
                                            return_value=('example@example.org', groups(75))))

    def row(self):
        return self.monitor.snapshot()['accounts'][0]

    def test_session_switch_never_claims_a_verified_account(self):
        self.monitor.refresh()
        first = self.row()
        self.assertEqual(first['id'], cli.SESSION_ID)
        self.assertIn('example@example.org', first['label'])
        self.assertNotIn('sessionRevision', first)
        self.assertNotIn('accountEmail', first)
        self.now += 300
        self.read.return_value = 'another@example.org', groups(62)
        self.monitor.refresh()
        current = self.row()
        self.assertEqual(current['id'], first['id'])
        self.assertEqual(current['groups'], groups(62))
        self.assertIn('another@example.org', current['label'])

    def test_header_hidden_remains_live(self):
        self.read.return_value = None, groups(75)
        self.monitor.refresh()
        self.assertEqual((self.row()['label'], self.row()['status']), (cli.LABEL, 'live'))

    def test_failed_read_preserves_previous_label_and_values(self):
        self.monitor.refresh()
        previous = self.row()
        self.now += 301
        self.read.side_effect = providers.ReadError('identity_changed')
        self.monitor.refresh()
        latest = self.row()
        self.assertEqual((latest['label'], latest['groups'], latest['lastSuccess']),
                         (previous['label'], previous['groups'], previous['lastSuccess']))
        self.assertEqual(latest['status'], 'stale')

    def test_sign_in_retries_survive_restart_then_pause_until_manual_recovery(self):
        self.read.side_effect = providers.ReadError('sign_in_required')
        self.monitor.refresh()
        for count, delay in enumerate((300, 900, 1800), 1):
            self.assertEqual(self.row()['nextAttempt'], self.now + delay)
            self.monitor = Monitor(self.vault, clock=lambda: self.now, settings_vault=self.settings)
            self.now += delay - 60
            self.monitor.refresh()
            self.assertEqual(self.read.call_count, count)
            self.now += 60
            self.monitor.refresh()
            self.assertEqual(self.read.call_count, count + 1)
        self.now += 86400
        self.monitor = Monitor(self.vault, clock=lambda: self.now, settings_vault=self.settings)
        self.monitor.refresh()
        self.assertEqual(self.read.call_count, 4)
        self.assertEqual(self.row()['retryState'], 'needs_user_action')
        self.read.side_effect = None
        self.monitor.refresh(manual=True)
        self.assertEqual(self.read.call_count, 5)
        self.assertEqual(self.row()['status'], 'live')
        self.assertEqual(self.row()['lastSignInErrorAt'], self.now - 86400)
        self.assertNotIn('signInFailures', self.row())

    def test_upgrade_resumes_old_sign_in_pause_only(self):
        for error in ('sign_in_required', 'antigravity_setup_required', 'antigravity_trust_required'):
            self.vault.save({cli.SESSION_ID: dict(id=cli.SESSION_ID, provider='antigravity', status='pending',
                error=error, retryState='needs_user_action', lastAttempt=self.now - 500, nextAttempt=None)})
            monitor = Monitor(self.vault, clock=lambda: self.now, settings_vault=self.settings)
            monitor.refresh()
            self.assertEqual(monitor.rows[cli.SESSION_ID]['status'], 'live' if error == 'sign_in_required' else 'pending')
        self.read.assert_called_once()

    def test_manual_refresh_during_sign_in_wait(self):
        self.read.side_effect = providers.ReadError('sign_in_required')
        self.monitor.refresh()
        self.read.side_effect = None
        self.monitor.refresh(manual=True)
        self.assertEqual(self.row()['status'], 'live')

    def test_manual_refresh_recovers_after_cli_install(self):
        with patch.object(cli, 'command', side_effect=providers.ReadError('antigravity_cli_unavailable')):
            self.monitor.refresh()
        self.assertEqual(self.row()['error'], 'antigravity_cli_unavailable')
        self.monitor.refresh(manual=True)
        self.assertEqual(self.row()['status'], 'live')

    def test_manual_refresh_cannot_bypass_provider_cooldown(self):
        self.read.side_effect = providers.ReadError('sign_in_required', 3600)
        self.monitor.refresh()
        self.now += 61
        self.monitor.refresh(manual=True)
        self.read.assert_called_once()

    def legacy_row(self):
        account = providers.account('antigravity', 'old-subject', 'example@example.org',
                                    'Official Antigravity CLI /usage (desktop app not required)',
                                    lambda: (groups(33), 'example@example.org'))
        self.monitor.refresh_one(account)
        return account['id']

    def restart(self):
        self.vault.save(self.monitor.rows)
        self.monitor = Monitor(self.vault, clock=lambda: self.now, settings_vault=self.settings)

    def test_dismissing_an_archived_card_keeps_current_session_available_after_restart(self):
        key = self.legacy_row()
        self.settings.save(dict(enabledProviders=['antigravity'], hiddenAccountIds=[key], dismissedAntigravityArchives=[key]))
        self.restart()
        self.monitor.refresh()
        self.read.assert_called_once()
        self.assertEqual([row['id'] for row in self.monitor.snapshot()['accounts']], [cli.SESSION_ID])

    def test_preexisting_hidden_account_blocks_until_explicit_restore(self):
        key = self.legacy_row()
        self.settings.save(dict(enabledProviders=['antigravity'], hiddenAccountIds=[key]))
        self.restart()
        self.monitor.refresh()
        self.read.assert_not_called()
        self.assertEqual(self.monitor.snapshot()['accounts'], [])
        self.monitor.restore_accounts()
        self.now += 60
        self.monitor.refresh()
        self.read.assert_called_once()
        self.assertNotIn(key, self.vault.load())

    def test_discard_orphaned_pins_without_a_live_read(self):
        old = self.legacy_row()
        self.monitor.rows.clear()
        ring = dict(accountId=old, groupId='gemini', bucketId='weekly')
        other = dict(ring, accountId='codex-account')
        self.settings.save(dict(desktopSelection=ring, desktopFloatingSelections=[other, ring]))
        self.restart()
        self.assertTrue(self.monitor.snapshot()['legacyAntigravityPins'])
        with self.assertRaises(ValueError):
            self.monitor.resolve_legacy_pins(True)
        self.monitor.resolve_legacy_pins(False)
        self.restart()
        self.assertFalse(self.monitor.snapshot()['legacyAntigravityPins'])
        self.assertNotIn('desktopSelection', self.settings.load())
        self.assertEqual(self.settings.load()['desktopFloatingSelections'], [other])

    def test_retained_provider_cooldown_prevents_new_terminal_reads(self):
        key = self.legacy_row()
        self.monitor.rows[key].update(providerCooldown=True, nextAttempt=self.now + 900)
        self.restart()
        self.assertNotIn("groups", self.vault.load()[key])
        self.monitor.refresh()
        self.read.assert_not_called()
        self.now += 900
        self.monitor.refresh()
        self.read.assert_called_once()

    def test_discovery_and_hidden_session_do_not_launch_terminal(self):
        providers.antigravity_accounts()
        self.monitor.hidden.add(cli.SESSION_ID)
        self.monitor.refresh()
        self.read.assert_not_called()


class AuthModeTests(unittest.TestCase):
    def test_custom_provider_and_adc_rejected_before_launch(self):
        for variable, value in [('GEMINI_API_KEY', 'fixture'), ('AGY_ADC_AUTH', 'true')]:
            with self.subTest(variable=variable), patch.dict(cli.os.environ, {variable: value}), patch.object(cli.Path, 'exists', return_value=False):
                with self.assertRaises(providers.ReadError) as caught:
                    cli.check_auth_mode()
                self.assertEqual(caught.exception.code, 'antigravity_cli_auth_unsupported')
