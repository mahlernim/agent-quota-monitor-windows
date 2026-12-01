"""Background CLI upgrades. Consent and attempted releases survive reader restarts."""
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
import threading

from .cli_updates import PACKAGES, version

IMAGES = {'codex': 'codex.exe', 'claude': 'claude.exe', 'copilot': 'copilot.exe', 'antigravity': 'agy.exe'}


def supported(provider, row):
    method = row.get('method')
    channel = row.get('channel')
    if channel not in ('latest', 'stable') or channel == 'stable' and provider != 'claude':
        return False
    if method == 'npm':
        return provider in PACKAGES
    if method == 'winget':
        return provider in ('copilot', 'claude') and channel == 'latest'
    return method == 'native' and provider in ('codex', 'claude', 'antigravity')


def active(provider, row):
    """Check the matching executable without accessing command lines or session data."""
    shell = Path(os.environ['SystemRoot']) / 'System32/WindowsPowerShell/v1.0/powershell.exe'
    executable = Path(row['executable']).resolve()
    env = {**os.environ, 'AQM_CLI_LAUNCHER_NAME': Path(IMAGES[provider]).stem,
           'AQM_CLI_RESOLVED_NAME': executable.stem}
    script = ("$ErrorActionPreference='Stop'\n"
              "[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)\n"
              "$names = @($env:AQM_CLI_LAUNCHER_NAME, $env:AQM_CLI_RESOLVED_NAME)\n"
              "$paths = @(Get-Process | Where-Object { $_.ProcessName -in $names } | "
              "ForEach-Object { [string]$_.Path })\n"
              "ConvertTo-Json -InputObject $paths -Compress")
    result = subprocess.run([str(shell), '-NoProfile', '-NonInteractive', '-Command', script],
                            stdin=subprocess.DEVNULL, capture_output=True, env=env, timeout=10,
                            creationflags=subprocess.CREATE_NO_WINDOW)
    if result.returncode:
        return True
    paths = json.loads(result.stdout)
    if not isinstance(paths, list):
        return True
    return any(not path or Path(path).resolve() == executable for path in paths)


def install(provider, row):
    if not supported(provider, row):
        raise ValueError('Unsupported installation')
    target = row['latest']
    version(target)
    method = row['method']
    options = dict(stdin=subprocess.DEVNULL, stderr=subprocess.DEVNULL, cwd=tempfile.gettempdir(),
                   creationflags=subprocess.CREATE_NO_WINDOW)
    if method == 'npm':
        node = shutil.which('node.exe')
        if not node:
            raise OSError('Node.js unavailable')
        npm = Path(node).parent / 'node_modules/npm/bin/npm-cli.js'
        if not npm.is_file():
            raise OSError('npm unavailable')
        args = [node, str(npm), 'install', '--global', '--prefix', str(Path(os.environ['APPDATA']) / 'npm'),
                '--no-audit', '--no-fund', PACKAGES[provider] + '@' + target]
    elif method == 'winget':
        package = 'GitHub.Copilot' if provider == 'copilot' else 'Anthropic.ClaudeCode'
        winget = Path(os.environ['LOCALAPPDATA']) / 'Microsoft/WindowsApps/winget.exe'
        args = [str(winget), 'upgrade', '--id', package, '--exact', '--source', 'winget', '--scope', 'user',
                '--version', target, '--silent', '--disable-interactivity']
    else:
        path = row['executable']
        if provider == 'claude':
            launcher = Path.home() / '.local/bin/claude.exe'
            if launcher.resolve() != Path(path):
                raise ValueError('Native Claude installation changed')
            path = str(launcher)
        if provider == 'codex':
            # Older CLIs may parse unknown words as prompts. Require an advertised subcommand.
            help_text = subprocess.run([path, '--help'], stdout=subprocess.PIPE, timeout=10, **options)
            if help_text.returncode or not re.search(rb'(?m)^\s*update\s+Update Codex\b', help_text.stdout):
                raise ValueError('Installed CLI lacks the update subcommand')
        args = [path, 'update']
    process = subprocess.Popen(args, stdout=subprocess.DEVNULL, **options)
    # The vendor owns an in-flight upgrade, even if the monitor times out or exits.
    return process.wait(timeout=600) == 0


class AutomaticUpdates:
    def __init__(self, vault, resolver, enabled, is_active=active, installer=install):
        self.vault, self.resolver, self.enabled = vault, resolver, enabled
        self.is_active, self.installer = is_active, installer
        self.lock = threading.RLock()
        self.waiting = set()
        self.running = set()
        try:
            self.store = self.load()
        except Exception:
            # A damaged consent store must not interrupt normal monitoring or authorize installation.
            self.store = {}

    def load(self):
        data = self.vault.load()
        if not isinstance(data, dict) or any(not isinstance(record, dict) for record in data.values()):
            raise ValueError('Invalid automatic update preferences')
        return data

    def status(self, provider, row):
        with self.lock:
            record = self.store.get(provider, {})
            selection = record.get('selection')
            opted = bool(selection)
            matches = selection == [row.get('method'), row.get('channel')]
            state = record.get('result', '') if matches else 'changed' if opted else ''
            if provider in self.running:
                state = 'installing'
            elif provider in self.waiting and matches and row.get('state') == 'available':
                state = 'waiting'
            return dict(autoSupported=supported(provider, row), autoEnabled=opted, autoState=state)

    def write(self, provider, record):
        changed = {**self.store, provider: record}
        self.vault.save(changed)
        self.store = changed

    def configure(self, provider, value, row):
        if provider not in IMAGES or type(value) is not bool:
            raise ValueError('Invalid preference')
        with self.lock:
            if value and (provider not in self.enabled() or not supported(provider, row)):
                raise ValueError('Installation unavailable')
            self.store = self.load()
            record = self.store.get(provider, {})
            selection = [row['method'], row['channel']] if value else None
            self.write(provider, {**record, 'selection': selection})
            self.waiting.discard(provider)

    def consider(self, provider, row):
        if row['state'] != 'available':
            return
        with self.lock:
            record = self.store.get(provider, {})
            selection = [row['method'], row['channel']]
            attempt = [*selection, row['latest']]
            if record.get('selection') != selection or record.get('attempt') == attempt or not supported(provider, row):
                return
        current = self.resolver(provider)
        if current.get('identity') != row['identity']:
            return
        try:
            busy = self.is_active(provider, current)
        except (OSError, ValueError, subprocess.SubprocessError):
            busy = True
        with self.lock:
            record = self.store.get(provider, {})
            if record.get('selection') != selection or record.get('attempt') == attempt or provider not in self.enabled():
                return
            if busy:
                self.waiting.add(provider)
                return
            self.waiting.discard(provider)
            self.write(provider, {**record, 'attempt': attempt, 'result': 'unverified'})
            self.running.add(provider)
        try:
            ok = self.installer(provider, row)
            detected = self.resolver(provider)
            verified = (ok and detected.get('method') == row['method'] and detected.get('channel') == row['channel']
                        and version(detected['installed']) >= version(row['latest']))
        except Exception:
            verified = False
        with self.lock:
            self.running.discard(provider)
            self.write(provider, {**self.store[provider], 'result': 'verified' if verified else 'unverified'})
        return detected if verified else None
