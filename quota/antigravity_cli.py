"""Read the currently active Antigravity CLI session through its public interface."""
import json
import os
from pathlib import Path
import shutil
from . import model
from .providers import ReadError, account

SESSION_SUBJECT = 'interactive-cli-session'
SESSION_ID = model.identity('antigravity', SESSION_SUBJECT)
SOURCE = 'Official Antigravity CLI interactive /usage'
LABEL = 'Current Antigravity CLI session'


def command():
    executable = shutil.which('agy.exe')
    if not executable and os.environ.get('LOCALAPPDATA'):
        path = Path(os.environ['LOCALAPPDATA']) / 'agy/bin/agy.exe'
        if path.is_file():
            executable = str(path.resolve())
    if not executable:
        raise ReadError('antigravity_cli_unavailable')
    return [executable]


def check_auth_mode():
    path = Path.home() / '.gemini/antigravity-cli/settings.json'
    try:
        settings = json.loads(path.read_text(encoding='utf-8-sig')) if path.exists() else {}
        if (not isinstance(settings, dict) or settings.get('modelProvider') or settings.get('enableAdc')
                or os.environ.get('AGY_ADC_AUTH', '').lower() in ('true', '1')
                or os.environ.get('GEMINI_API_KEY') or os.environ.get('GOOGLE_GEMINI_BASE_URL')):
            raise ReadError('antigravity_cli_auth_unsupported')
    except (OSError, ValueError):
        raise ReadError('antigravity_cli_auth_unsupported') from None


def cli_account():
    # This key represents the current CLI, not a Google account. It never uses an
    # address or adopts a verified account's saved quotas, pins or activation.
    def read():
        from .antigravity_terminal import read_usage
        check_auth_mode()
        email, groups = read_usage(command()[0])
        return groups, email + ' (current CLI session)' if email else LABEL

    return account('antigravity', SESSION_SUBJECT, LABEL, SOURCE, read,
                   'Current CLI session; account ID unavailable')
