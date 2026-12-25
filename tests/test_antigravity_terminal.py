"""Terminal fixtures exercise the same reader used for live and packaged checks."""
import os
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

from quota import antigravity_terminal as terminal
from quota.providers import ReadError


EMAIL = 'one@example.test'
HEADER = ['▄▀▀▄ Antigravity CLI 1.5.20', '▀▀▀  ' + EMAIL + ' (Google AI Pro)']
PROMPT = HEADER + ['> Auto mode', '? for shortcuts']
PICKER = HEADER + ['> /usage', '> /usage  View model quota usage']
PANEL = HEADER + [
    '└ Models & Quota', 'Account: ' + EMAIL,
    'GEMINI MODELS', 'Models within this group: Gemini',
    'Weekly Limit Remaining', '[██░] 47.25%', 'Refreshes in 1d 2h 3m',
    'Five Hour Limit Remaining', '[███] 100.00%', 'Quota available',
    'CLAUDE AND GPT MODELS', 'Weekly Limit Remaining', '[░░░] 0.00%', 'Refreshes in 4m',
    'Five Hour Limit Remaining', 'Disabled',
    'GEMINI 4 ARGON', 'Gemini 4 Argon Weekly Limit', '[███] 100%', 'Quota available',
    '│Within each group, models share a weekly limit and a 5-hour limit.',
    '↑/↓ Scroll · pgup/pgdown Page · esc Close',
]


class TerminalFallbackTests(unittest.TestCase):
    def test_working_session_reads_once(self):
        with patch.object(terminal, '_read_once', return_value=(EMAIL, PANEL)) as read:
            self.assertEqual(terminal.read_usage('agy'), (EMAIL, PANEL))
            read.assert_called_once()
            self.assertEqual(read.call_args.args[1].get('TERM'), os.environ.get('TERM'))

    def test_retry_is_limited_to_one_child(self):
        for outcome in ((EMAIL, PANEL), ReadError('sign_in_required')):
            with self.subTest(outcome=type(outcome)), patch.dict(os.environ, TERM='xterm'):
                with patch.object(terminal, '_read_once', side_effect=[ReadError('sign_in_required'), outcome]) as read:
                    if isinstance(outcome, ReadError):
                        with self.assertRaisesRegex(ReadError, 'sign_in_required'):
                            terminal.read_usage('agy')
                    else:
                        self.assertEqual(terminal.read_usage('agy'), outcome)
                    self.assertEqual([c.args[1]['TERM'] for c in read.call_args_list], ['xterm', 'dumb'])
                    self.assertEqual(os.environ['TERM'], 'xterm')

    def test_other_errors_cooldown_and_existing_dumb_terminal_do_not_retry(self):
        cases = [('xterm', ReadError('schema_changed')), ('xterm', ReadError('sign_in_required', 60)),
                 ('dumb', ReadError('sign_in_required'))]
        for term, error in cases:
            with self.subTest(term=term, error=error), patch.dict(os.environ, TERM=term):
                with patch.object(terminal, '_read_once', side_effect=error) as read:
                    with self.assertRaises(ReadError) as raised:
                        terminal.read_usage('agy')
                    self.assertIs(raised.exception, error)
                    read.assert_called_once()


class ScriptedTerminal:
    def __init__(self, frames):
        self.frames = iter(frames)
        self.commands = []
        self.display = []
        self.alive = True

    def read(self):
        try:
            return next(self.frames)
        except StopIteration:
            self.alive = False
            return ''

    def isalive(self):
        return self.alive

    def write(self, command):
        self.commands.append(command)

    def feed(self, frame):
        self.display = frame


class QuotaPanelTests(unittest.TestCase):
    def test_known_groups_and_reported_relative_resets(self):
        gemini, claude, argon = terminal.parse_panel(PANEL, 0, EMAIL)
        self.assertEqual(gemini['buckets'][0]['remaining'], 47.25)
        self.assertEqual(gemini['buckets'][0]['resetsAt'], '1970-01-02T02:03:00+00:00')
        self.assertIsNone(gemini['buckets'][1]['resetsAt'])
        self.assertEqual(claude['buckets'][0]['remaining'], 0)
        self.assertTrue(claude['buckets'][1]['disabled'])
        self.assertIsNone(claude['buckets'][1]['remaining'])
        self.assertEqual(argon['id'], 'gemini-argon')
        self.assertEqual([b['id'] for b in argon['buckets']], ['weekly'])

    def test_optional_upgrade_offer_after_last_group(self):
        quotas = PANEL[:PANEL.index('GEMINI 4 ARGON')]
        offer = ['You can upgrade to a Google AI Ultra plan to receive higher rate limits.',
                 'https://antigravity.google/g1-upgrade?utm_campaign=argon_cli_usage']
        footer = PANEL[-2:]
        expected = terminal.parse_panel(quotas + footer, 0, EMAIL)
        self.assertEqual(terminal.parse_panel(quotas + offer + footer, 0, EMAIL), expected)
        plan = ['PLAN  Google AI Pro', offer[0], 'Upgrade to AI Ultra:', offer[1]]
        self.assertEqual(terminal.parse_panel(quotas + plan + footer, 0, EMAIL), expected)
        with self.assertRaisesRegex(ReadError, 'identity_changed'):
            terminal.parse_panel(quotas + plan + ['Account: other@example.test'] + footer, 0, EMAIL)
        for invalid in [quotas[:-1] + plan, quotas[:-1] + offer, quotas + ['Daily Limit Remaining'] + offer,
                        quotas + offer + ['Weekly Limit Remaining']]:
            with self.subTest(invalid=invalid), self.assertRaisesRegex(ReadError, 'schema_changed'):
                terminal.parse_panel(invalid + footer, 0, EMAIL)

    def test_rejects_clipping_and_changed_known_shapes(self):
        for panel in [PANEL[:9], PANEL[9:], PANEL[:-1],
                      [r.replace('47.25%', '147%') for r in PANEL],
                      [r.replace('Five Hour Limit Remaining', 'Five Minute Limit Remaining') for r in PANEL],
                      [r.replace('Refreshes in 4m', 'Changed 4m') for r in PANEL],
                      [r.replace('1d 2h 3m', '1d 2d') for r in PANEL],
                      PANEL[:8] + ['GEMINI MODELS'] + PANEL[8:]]:
            with self.subTest(panel=panel), self.assertRaisesRegex(ReadError, 'schema_changed'):
                terminal.parse_panel(panel, 0, EMAIL)

    def test_wrapped_model_list_from_cli_1_6_4(self):
        wrapped = ['Models within this group: Gemini Neon, Gemini Carbon, Gemini Helium, Gemini',
                   'Hydrogen, Orchestrator (Neon), Orchestrator (Carbon)']
        expected = terminal.parse_panel(PANEL, 0, EMAIL)
        for extra in ([], ['GPT-6'], ['Weekly models may vary']):
            i = PANEL.index('Models within this group: Gemini')
            panel = PANEL[:i] + wrapped + extra + PANEL[i + 1:]
            with self.subTest(extra=extra):
                self.assertEqual(terminal.parse_panel(panel, 0, EMAIL), expected)

    def test_announcements_never_change_or_hide_quotas(self):
        expected = terminal.parse_panel(PANEL, 0, EMAIL)
        start, end = PANEL.index('Account: ' + EMAIL) + 1, len(PANEL) - 2
        for notice in ('Happy holidays! Enjoy 2x usage until Jan 1.', 'HAPPY HOLIDAYS!'):
            for i in range(start, end + 1):
                panel = PANEL[:i] + [notice] + PANEL[i:]
                with self.subTest(notice=notice, i=i):
                    try:
                        self.assertEqual(terminal.parse_panel(panel, 0, EMAIL), expected)
                    except ReadError as error:
                        # Only an uppercase line directly above a missing window is ambiguous.
                        self.assertEqual(error.code, 'schema_changed')
                        self.assertTrue(notice.isupper() and PANEL[i] == 'Five Hour Limit Remaining')

    def test_unlabelled_or_repeated_values_are_rejected(self):
        i = PANEL.index('Weekly Limit Remaining')
        for panel in [PANEL[:i] + PANEL[i + 1:], PANEL[:i + 1] + ['[██░] 10%'] + PANEL[i + 1:],
                      PANEL[:i + 1] + ['Disabled'] + PANEL[i + 1:],
                      PANEL[:i + 2] + ['Quota available'] + PANEL[i + 2:]]:
            with self.subTest(panel=panel), self.assertRaisesRegex(ReadError, 'schema_changed'):
                terminal.parse_panel(panel, 0, EMAIL)

    def test_partial_redraw_is_read_again(self):
        partial = [r for r in PANEL if r != '[██░] 47.25%']
        child = ScriptedTerminal([PROMPT, PICKER, partial, PANEL, PROMPT])
        self.assertEqual(len(terminal._inspect(child, child, child, False)[1]), 3)
        child = ScriptedTerminal([PROMPT, PICKER, partial])
        with self.assertRaisesRegex(ReadError, 'schema_changed'):
            terminal._inspect(child, child, child, False)

    def test_unknown_group_is_not_relabelled(self):
        panel = PANEL[:-2] + ['NEW MODELS', 'Five Hour Limit Remaining', '[█] 100%', 'Quota available'] + PANEL[-2:]
        self.assertEqual(terminal.parse_panel(PANEL, 0, EMAIL), terminal.parse_panel(panel, 0, EMAIL))

    def test_header_lookup_ignores_other_screen_addresses(self):
        self.assertIsNone(terminal._header([HEADER[0], 'Model (High)', EMAIL, 'Account: ' + EMAIL]))
        self.assertEqual(terminal._header(PROMPT), EMAIL)

    def test_session_checks_header_and_panel_and_submits_only_builtin(self):
        loading = HEADER + ['└ Models & Quota', 'Loading quota summary...', 'esc Close']
        child = ScriptedTerminal([['You are currently not signed in.'], PROMPT, PICKER, loading, PANEL, PROMPT])
        email, groups = terminal._inspect(child, child, child, False)
        self.assertEqual(email, EMAIL)
        self.assertEqual(len(groups), 3)
        self.assertEqual(child.commands, ['/usage', '\r', '\x1b', '\x04'])

    def test_unknown_command_description_never_submits(self):
        child = ScriptedTerminal([PROMPT, HEADER + ['> /usage', '> /usage A custom prompt']])
        with self.assertRaises(ReadError):
            terminal._inspect(child, child, child, False)
        self.assertEqual(child.commands, ['/usage'])

    def test_rejects_changed_account_at_panel_or_after_close(self):
        for panel, after in [(PANEL, [r.replace(EMAIL, 'two@example.test') for r in PROMPT]),
                             ([r.replace('Account: ' + EMAIL, 'Account: two@example.test') for r in PANEL], PROMPT)]:
            child = ScriptedTerminal([PROMPT, PICKER, panel, after])
            with self.assertRaisesRegex(ReadError, 'identity_changed'):
                terminal._inspect(child, child, child, False)

    def test_hidden_account_is_never_exposed_even_when_panel_displays_it(self):
        child = ScriptedTerminal([PROMPT, PICKER, PANEL, PROMPT])
        email, groups = terminal._inspect(child, child, child, True)
        self.assertIsNone(email)
        self.assertNotIn(EMAIL, str(groups))

    def test_login_trust_and_first_run_return_without_any_input(self):
        for row, error in [('You are currently not signed in.', 'sign_in_required'),
                           ('Do you trust this folder?', 'antigravity_trust_required'),
                           ('Terms of Service & Data Use', 'antigravity_setup_required')]:
            child = ScriptedTerminal([[row]])
            with self.assertRaisesRegex(ReadError, error):
                terminal._inspect(child, child, child, False)
            self.assertFalse(child.commands)

    def test_neutral_workspace_refuses_project_contents(self):
        with TemporaryDirectory() as root, patch.dict(os.environ, LOCALAPPDATA=root):
            workspace = Path(terminal._workspace())
            (workspace / 'AGENTS.md').touch()
            with self.assertRaisesRegex(ReadError, 'antigravity_trust_required'):
                terminal._workspace()
