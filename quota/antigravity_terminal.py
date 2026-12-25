"""Read the displayed quota panel in a single, short-lived official CLI session."""
import json
import os
from pathlib import Path
import re
import subprocess
import time

from . import model
from .providers import ReadError


_GROUPS = {
    'GEMINI MODELS': ('gemini', 'Gemini Models'),
    'GEMINI 4 ARGON': ('gemini-argon', 'Gemini 4 Argon'),
    'CLAUDE AND GPT MODELS': ('claude-gpt', 'Claude and GPT models'),
}
_WINDOWS = {
    'Weekly Limit Remaining': ('weekly', 604800),
    'Five Hour Limit Remaining': ('5h', 18000),
    'Gemini 4 Argon Weekly Limit': ('weekly', 604800),
}
_LIMIT = re.compile(r'(?:[\w-]+ )+Limit(?: Remaining)?')
_PROGRESS = re.compile(r'\[[█░▓▒ =#-]+\]\s+(\d+(?:\.\d+)?)%')
_DESCRIPTION = 'Models within this group:'
_EMAIL = re.compile(r"[^\s()<>@]+@[^\s()<>@]+\.[^\s()<>@]+")
_TITLE = 'Models & Quota'
_FOOTER = 'esc close'
_TIMEOUT = 24


def _banner(rows):
    for index, line in enumerate(rows[:8]):
        if re.search(r'\bAntigravity CLI \d+\.\d+\.\d+\s*$', line):
            return index
    return None


def _header(rows):
    index = _banner(rows)
    if index is None or index + 1 >= len(rows):
        return None
    # Only the account row of the official banner can supply the label.
    row = rows[index + 1].strip(' ▄▀█')
    match = re.fullmatch(r'([^ ()]+)(?: \([^()]+\))?', row)
    if match and _EMAIL.fullmatch(match[1]):
        return match[1]
    return None


def _screen_error(rows):
    body = '\n'.join(rows).lower()
    if any(s in body for s in ('trust this folder', 'trust this workspace', 'trust the files',
                               'do you trust', 'trust folder')):
        return 'antigravity_trust_required'
    if any(s in body for s in ('sign in with google', 'sign in to continue', 'sign in to antigravity',
                               'continue with google', 'sign in using', 'open the following url',
                               'waiting for authentication', 'authentication required', 'login required',
                               'sign in to your', 'log in to', 'not signed in')):
        return 'sign_in_required'
    if 'choose your color scheme' in body or 'terms of service & data use' in body:
        return 'antigravity_setup_required'
    return None


def _reset(line, now):
    if line == 'Quota available':
        return None
    parts = re.fullmatch(r'Refreshes in ((?:\d+[dhms] ?)+)', line)
    if not parts:
        raise ReadError('schema_changed')
    components = parts[1].split()
    duration = 0
    previous = -1
    for component in components:
        if not re.fullmatch(r'\d{1,6}[dhms]', component):
            raise ReadError('schema_changed')
        index = 'dhms'.index(component[-1])
        if index <= previous:
            raise ReadError('schema_changed')
        previous = index
        duration += int(component[:-1]) * (86400, 3600, 60, 1)[index]
    return now + duration


def parse_panel(rows, now, email):
    """Require both ends of the panel so a clipped bucket cannot disappear silently."""
    try:
        start = next(i for i, line in enumerate(rows) if line.strip(' └│') == _TITLE) + 1
        end = next(i for i in range(start, len(rows)) if rows[i].lstrip(' │').startswith('Within each group,'))
    except StopIteration:
        raise ReadError('schema_changed') from None
    if not any(_FOOTER in row.lower() for row in rows[end:]):
        raise ReadError('schema_changed')
    lines = [row.strip() for row in rows[start:end] if row.strip()]
    groups = []
    group = None
    window = None
    seen = set()

    def finish():
        """Add the open window, which must have exactly one value and reset."""
        nonlocal window
        if window is None:
            return
        line, values, resets = window
        window = None
        if len(values) != 1:
            raise ReadError('schema_changed')
        key, duration = _WINDOWS[line]
        if values[0] is None:
            bucket = dict(model.bucket(key, line, None, duration), disabled=True)
        else:
            remaining = model.percent(values[0])
            if remaining is None or len(resets) != 1:
                raise ReadError('schema_changed')
            bucket = model.bucket(key, line, remaining, duration, _reset(resets[0], now))
        group['buckets'].append(bucket)

    # Headings, values and resets are strict. Other copy (wrapped model lists,
    # offers, announcements) varies between CLI versions and is ignored.
    for i, line in enumerate(lines):
        following = lines[i + 1] if i + 1 < len(lines) else ''
        if line.startswith('Account:') and email is not None and line[8:].strip() != email:
            raise ReadError('identity_changed')
        if line in _GROUPS:
            finish()
            if line in seen:
                raise ReadError('schema_changed')
            seen.add(line)
            key, name = _GROUPS[line]
            group = dict(id=key, label=name, buckets=[])
            groups.append(group)
            continue
        if group is None:
            continue
        # PLAN starts a separate section without quota windows.
        if re.fullmatch(r'PLAN(?:\s+Google AI .+)?', line):
            finish()
            group = None
            continue
        if line.isupper() and line != 'DISABLED' and (group['buckets'] or window):
            if following.startswith(_DESCRIPTION):
                finish()
                group = None
            elif _LIMIT.fullmatch(following):
                finish()
                # An announcement here looks like a new group. Never guess who
                # owns a window that the current group is still missing.
                if _accepts(group, following):
                    raise ReadError('schema_changed')
                group = None
            continue
        if line.startswith(_DESCRIPTION):
            if group['buckets'] or window:
                raise ReadError('schema_changed')
        elif _LIMIT.fullmatch(line):
            finish()
            if not _accepts(group, line):
                raise ReadError('schema_changed')
            window = (line, [], [])
        elif line.lower() == 'disabled' or line.startswith('['):
            progress = _PROGRESS.fullmatch(line)
            if progress or line.lower() == 'disabled':
                if window is None:
                    raise ReadError('schema_changed')
                window[1].append(float(progress[1]) if progress else None)
        elif line == 'Quota available' or line.startswith('Refreshes in '):
            if window is None:
                raise ReadError('schema_changed')
            window[2].append(line)
    finish()
    if not groups or any(not g['buckets'] for g in groups):
        raise ReadError('schema_changed')
    return groups


def _accepts(group, line):
    if line not in _WINDOWS or (group['id'] == 'gemini-argon') != (line == 'Gemini 4 Argon Weekly Limit'):
        return False
    return all(bucket['id'] != _WINDOWS[line][0] for bucket in group['buckets'])


def _workspace():
    # Only trust a neutral app-owned workspace, with no project customizations.
    path = Path(os.environ['LOCALAPPDATA']) / 'QuotaDashboard' / 'quota-cli-workspace'
    marker = path / '.git'
    for part in (marker, *marker.parents):
        if part.is_symlink() or part.is_junction():
            raise ReadError('antigravity_trust_required')
    marker.mkdir(parents=True, exist_ok=True)
    if set(path.iterdir()) != {marker} or any(marker.iterdir()):
        raise ReadError('antigravity_trust_required')
    return str(path)


def _inspect(terminal, display, stream, hide):
    deadline = time.monotonic() + _TIMEOUT
    stage = 'banner'
    email = None
    groups = None
    total = 0
    rows = []
    previous_error = None
    error_since = 0
    panel_error = None
    panel_since = 0
    while time.monotonic() < deadline:
        output = terminal.read()
        if output:
            total += len(output)
            if total > 2_000_000:
                raise ReadError('response_too_large')
            stream.feed(output)
            rows = [line.strip() for line in display.display]
        elif not terminal.isalive():
            raise ReadError(previous_error or panel_error or 'antigravity_cli_failed')
        else:
            time.sleep(.04)
        error = _screen_error(rows)
        if error != previous_error:
            previous_error, error_since = error, time.monotonic()
        if error:
            # A valid saved session can show sign-in briefly during startup.
            if time.monotonic() - error_since >= 5:
                raise ReadError(error)
            continue
        if not output:
            if panel_error and time.monotonic() - panel_since >= 1:
                raise ReadError(panel_error)
            continue
        address = None if hide else _header(rows)
        prompt = any(line.startswith('? for shortcuts') for line in rows)
        if stage == 'banner' and _banner(rows) is not None and prompt:
            email = address
            terminal.write('/usage')
            stage = 'command'
        elif stage == 'command' and '> /usage' in rows and any(
                re.fullmatch(r'>\s*/usage\s+View model quota usage', row, re.I) for row in rows):
            # Never submit text unless the built-in command picker recognizes it.
            terminal.write('\r')
            stage = 'quota'
        elif (stage == 'quota' and any(_FOOTER in row.lower() for row in rows)
              and not any('loading quota' in row.lower() for row in rows)):
            if address != email:
                raise ReadError('identity_changed')
            try:
                groups = parse_panel(rows, time.time(), email)
            except ReadError as changed:
                if changed.code != 'schema_changed':
                    raise
                # Output can arrive mid-redraw. Reject only a panel that settles.
                panel_error, panel_since = changed.code, time.monotonic()
                continue
            panel_error = None
            terminal.write('\x1b')
            stage = 'closed'
        elif stage == 'closed' and prompt and not any(_FOOTER in row.lower() for row in rows):
            if email != address or _banner(rows) is None:
                raise ReadError('identity_changed')
            terminal.write('\x04')
            return email, groups
    raise ReadError(previous_error or panel_error or 'antigravity_cli_timeout')


def read_usage(executable):
    """Return the displayed email (if visible) and quotas. No credential access."""
    env = dict(os.environ, AGY_CLI_DISABLE_AUTO_UPDATE='true')
    try:
        return _read_once(executable, env)
    except ReadError as error:
        if error.code != 'sign_in_required' or error.retry_after or env.get('TERM') == 'dumb':
            raise
    return _read_once(executable, dict(env, TERM='dumb'))


def _read_once(executable, env):
    try:
        import _winapi
        from pyte import Screen, Stream
        from winpty import Backend, PTY, WinptyError
    except ImportError:
        raise ReadError('antigravity_cli_failed') from None
    try:
        cwd = _workspace()
        settings = json.dumps({'trustedWorkspaces': [cwd]})
        terminal = PTY(160, 120, backend=Backend.ConPTY)
        terminal.spawn(executable, cmdline=' ' + subprocess.list2cmdline(['--settings', settings]),
                       cwd=cwd, env='\0'.join(k + '=' + v for k, v in env.items()) + '\0')
        # Keep a handle to our exact child throughout its lifetime.
        synchronize_and_terminate = 0x00100000 | 0x0001
        handle = _winapi.OpenProcess(synchronize_and_terminate, False, terminal.pid)
        try:
            screen = Screen(160, 120)
            return _inspect(terminal, screen, Stream(screen),
                            env.get('AGY_CLI_HIDE_ACCOUNT_INFO', '').lower() in ('1', 'true', 'yes', 'on'))
        finally:
            try:
                if _winapi.WaitForSingleObject(handle, 500) == _winapi.WAIT_TIMEOUT:
                    _winapi.TerminateProcess(handle, 0)
                    _winapi.WaitForSingleObject(handle, 3000)
            finally:
                _winapi.CloseHandle(handle)
    except (OSError, WinptyError, EOFError):
        raise ReadError('antigravity_cli_failed') from None
