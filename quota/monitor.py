import copy
import re
import threading
import time
from . import providers, model
from .antigravity_cli import SESSION_ID, LABEL
from .copilot import copilot_account
from .retry import MAX_TIMESTAMP, deadline, delay_seconds, finite_number

INTERVAL = 300
SIGN_IN_DELAYS = (300, 900, 1800)
SUPPORTED_PROVIDERS = ('codex', 'claude', 'antigravity', 'copilot')
# Failures that never reached the provider. They retry at the normal interval.
LOCAL_FAILURES = frozenset(('network_unavailable', 'session_expired', 'copilot_node_update_required'))
# Errors that end when the official client changes its session file.
SESSION_ERRORS = frozenset(('sign_in_required', 'session_expired'))
# Errors that end when a required local runtime is replaced.
RUNTIME_ERRORS = frozenset(('copilot_node_update_required',))
# Connection failures that a resumed network can clear. Provider cooldowns still apply.
WAKE_ERRORS = frozenset(('network_unavailable', 'connection_or_response_error'))
RING_FIELDS = {'accountId', 'groupId', 'bucketId'}


def archived_antigravity(row):
    return row.get('provider') == 'antigravity' and (
        row.get('source', '').startswith('Official Antigravity CLI') or
        row.get('source') == 'Official running Antigravity local service'
    ) and row['id'] != SESSION_ID


def ring_ids(order):
    if not isinstance(order, list) or len(order) > 100:
        raise ValueError('Invalid ring order')
    keys = []
    for item in order:
        if not isinstance(item, dict) or set(item) != RING_FIELDS or any(
                not isinstance(item[field], str) or not item[field] or len(item[field]) > 512 for field in RING_FIELDS):
            raise ValueError('Invalid ring identity')
        keys.append((item['accountId'], item['groupId'], item['bucketId']))
    if len(set(keys)) != len(keys):
        raise ValueError('Duplicate ring identity')
    return keys


def poll_monitor(monitor, stop):
    """Keep the scheduler alive after an unexpected failure without leaking it."""
    while not stop.is_set():
        try:
            monitor.refresh()
            monitor.polling_error = False
        except Exception:
            monitor.polling_error = True
        stop.wait(60)


def repair_retry_state(row, now):
    """Repair only scheduling metadata, leaving saved identity and quotas intact."""
    if row.get('retryState') in ('suspended', 'needs_user_action'):
        row['nextAttempt'] = None
    elif 'nextAttempt' in row:
        value = row['nextAttempt']
        if finite_number(value) and value > MAX_TIMESTAMP:
            row.update(nextAttempt=None, retryState='suspended', retryReason='provider_cooldown_unrepresentable')
        elif not finite_number(value) or value < 0:
            row.update(nextAttempt=deadline(now, INTERVAL), retryReason='invalid_saved_retry')
    failures = row.get('failures', 0)
    row['failures'] = min(failures, 1000000) if type(failures) is int and failures >= 0 else 0
    for key in ('lastAttempt', 'lastSuccess'):
        value = row.get(key)
        if value is not None and (not finite_number(value) or not 0 <= value <= MAX_TIMESTAMP):
            row[key] = None
    if 'providerCooldown' in row:
        row['providerCooldown'] = row['providerCooldown'] is True


def allow_startup_retry(row):
    """Give a saved parse failure one read by the current reader, on load only.

    A parse failure belongs to the reader that recorded it, so an upgraded reader
    should not inherit its backoff. Provider cooldowns and suspended retries stay.
    The next read replaces the row, so a repeated failure resumes normal backoff.
    """
    if row.get('error') != 'schema_changed' or row.get('providerCooldown') or row.get('retryState') == 'suspended':
        return
    # Remove the key. A None deadline is repaired into a five-minute delay.
    row.pop('nextAttempt', None)
    row['retryState'] = 'startup_retry'


def legacy_guard(row, now):
    return row.get('retryState') == 'suspended' or (
        (row.get('providerCooldown') or row.get('error') == 'rate_limited') and
        now < (row.get('nextAttempt') or 0))


class Monitor:
    def __init__(self, vault, clock=time.time, desired_google=(), settings_vault=None):
        self.vault, self.clock = vault, clock
        self.settings_vault = settings_vault
        self.hidden = set()
        self.dismissed_archives = set()
        self.order = []
        self.ring_order = []
        self.enabled = None
        if settings_vault:
            preferences = settings_vault.load()
            self.hidden = set(preferences.get('hiddenAccountIds', []))
            self.dismissed_archives = set(preferences.get('dismissedAntigravityArchives', []))
            self.order = preferences.get('accountOrder', [])
            try:
                ring_ids(preferences.get('ringOrder', []))
                self.ring_order = preferences.get('ringOrder', [])
            except ValueError:
                self.ring_order = []
            configured = preferences.get('enabledProviders')
            if isinstance(configured, list):
                self.enabled = set(configured) & set(SUPPORTED_PROVIDERS)
        self.desired_google = tuple(desired_google)
        self.lock = threading.RLock()
        self.refresh_lock = threading.Lock()
        self.storage_error = False
        self.polling_error = False
        try:
            self.rows = vault.load()
            # Early preview snapshots included product attribution as a quota.
            for key, row in self.rows.items():
                repair_retry_state(row, self.clock())
                # Older versions paused indefinitely after the first sign-in screen.
                if (key == SESSION_ID and row.get('error') == 'sign_in_required'
                        and row.get('retryState') == 'needs_user_action'
                        and not row.get('providerCooldown') and 'signInFailures' not in row):
                    row.update(retryState='retrying_sign_in', signInFailures=1,
                               nextAttempt=(row.get('lastAttempt') or 0) + SIGN_IN_DELAYS[0])
                # After repair, so an oversized saved deadline is already suspended.
                allow_startup_retry(row)
                if row.get('provider') == 'claude':
                    for group in row.get('groups', []):
                        group['buckets'] = [b for b in group.get('buckets', []) if not b.get('id', '').endswith('_breakdown')]
        except Exception:
            self.rows = {}
            self.storage_error = True
        self.legacy_pins = set()
        if not self.storage_error and self.settings_vault:
            self._upgrade_antigravity()
        self.next_discovery = 0
        self.next_wake = 0

    def _upgrade_antigravity(self):
        prefs = self.settings_vault.load()
        self.legacy_pins = set(prefs.get('legacyAntigravityPinIds', []))
        retired = {key for key, row in self.rows.items() if archived_antigravity(row)}
        session = self.rows.get(SESSION_ID, {})
        label = session.get('label', '')
        if label.endswith(' (current CLI session)') or label == 'Current Antigravity CLI session':
            session['label'] = label.removesuffix(' (current CLI session)') if '@' in label else LABEL
        selections = list(prefs.get('desktopFloatingSelections') or []) + [prefs.get('desktopSelection')]
        referenced = {s['accountId'] for s in selections if isinstance(s, dict) and isinstance(s.get('accountId'), str)}
        references = referenced | self.hidden | self.dismissed_archives | set(self.order) | {r['accountId'] for r in self.ring_order}
        retired.update(key for key in references if key != SESSION_ID and key not in self.rows
                       and re.fullmatch(r'antigravity-[0-9a-f]{24}', key))
        if not retired:
            return
        # Commit preferences before pruning the cache. Replaying either step is safe.
        self.legacy_pins.update(referenced & retired)
        if self.legacy_pins:
            prefs['legacyAntigravityPinIds'] = sorted(self.legacy_pins)
        if retired & (self.hidden - self.dismissed_archives):
            self.hidden.add(SESSION_ID)
        for key in retired & self.hidden & self.rows.keys():
            label = self.rows[key].get('label', '')
            if label not in self.desired_google:
                self.hidden.discard(model.identity('requested-google', label))
        self.hidden -= retired
        self.dismissed_archives -= retired
        self.order = [key for key in self.order if key not in retired]
        self.ring_order = [ring for ring in self.ring_order if ring['accountId'] not in retired]
        prefs.update(hiddenAccountIds=sorted(self.hidden), dismissedAntigravityArchives=sorted(self.dismissed_archives),
                     accountOrder=self.order, ringOrder=self.ring_order)
        self.settings_vault.save(prefs)
        for key in retired & self.rows.keys():
            row = self.rows[key]
            if legacy_guard(row, self.clock()):
                self.rows[key] = {k: row[k] for k in ('id', 'provider', 'source', 'providerCooldown', 'error',
                                  'retryState', 'nextAttempt') if k in row}
            else:
                del self.rows[key]
        self.vault.save(self.rows)

    def resolve_legacy_pins(self, move):
        with self.lock:
            if type(move) is not bool or not self.settings_vault:
                raise ValueError('Invalid pin choice')
            if not self.legacy_pins:
                return
            session = next((r for r in self.snapshot()['accounts'] if r['id'] == SESSION_ID), {})
            if move and session.get('status') != 'live':
                raise ValueError('Refresh Antigravity first')
            available = {(g['id'], b['id']) for g in session.get('groups', []) for b in g['buckets']}

            def resolve(pin):
                if not pin or pin['accountId'] not in self.legacy_pins:
                    return pin
                if move and (pin['groupId'], pin['bucketId']) in available:
                    return dict(pin, accountId=SESSION_ID)
                return None

            prefs = self.settings_vault.load()
            tray = prefs.get('desktopSelection')
            pins = []
            for pin in prefs.get('desktopFloatingSelections', [tray] if tray else []):
                resolved = resolve(pin)
                if resolved and resolved not in pins:
                    pins.append(resolved)
            prefs['desktopFloatingSelections'] = pins
            if tray:
                resolved = resolve(tray)
                if resolved:
                    prefs['desktopSelection'] = resolved
                else:
                    prefs.pop('desktopSelection')
            prefs.pop('legacyAntigravityPinIds', None)
            self.settings_vault.save(prefs)
            self.legacy_pins.clear()

    def set_providers(self, enabled):
        if not isinstance(enabled, list) or any(not isinstance(p, str) or p not in SUPPORTED_PROVIDERS for p in enabled):
            raise ValueError('Invalid provider selection')
        with self.lock:
            if self.settings_vault:
                settings = self.settings_vault.load()
                settings['enabledProviders'] = sorted(set(enabled))
                self.settings_vault.save(settings)
            self.enabled = set(enabled)
            self.next_discovery = 0

    def _save_hidden(self, hidden, dismissed_archives):
        if self.settings_vault:
            settings = self.settings_vault.load()
            settings.update(hiddenAccountIds=sorted(hidden), dismissedAntigravityArchives=sorted(dismissed_archives))
            self.settings_vault.save(settings)
        self.hidden, self.dismissed_archives = hidden, dismissed_archives

    def remove_account(self, account_id):
        with self.lock:
            row = next((a for a in self.snapshot()['accounts'] if a['id'] == account_id), None)
            if row is None:
                return False
            hidden = self.hidden | {account_id}
            if row['provider'] == 'antigravity':
                # A requested-connection placeholder must not replace the removed card.
                hidden.add(model.identity('requested-google', row['label']))
            dismissed = self.dismissed_archives | ({account_id} if archived_antigravity(row) else set())
            self._save_hidden(hidden, dismissed)
            return True

    def restore_accounts(self):
        with self.lock:
            self._save_hidden(set(), set())
            self.next_discovery = 0

    def save_layout(self, order, removed):
        if not isinstance(order, list) or not isinstance(removed, list):
            raise ValueError('Invalid layout')
        if any(not isinstance(key, str) for key in order + removed):
            raise ValueError('Invalid account ID')
        if len(set(order)) != len(order) or len(set(removed)) != len(removed):
            raise ValueError('Duplicate account ID')
        with self.lock:
            visible = {a['id']: a for a in self.snapshot()['accounts']}
            if set(order) & set(removed) or set(order) | set(removed) != set(visible):
                return False
            hidden = self.hidden | set(removed)
            for key in removed:
                row = visible[key]
                if row['provider'] == 'antigravity':
                    hidden.add(model.identity('requested-google', row['label']))
            dismissed = self.dismissed_archives | {key for key in removed if archived_antigravity(visible[key])}
            if self.settings_vault:
                settings = self.settings_vault.load()
                settings.update(hiddenAccountIds=sorted(hidden), accountOrder=order, dismissedAntigravityArchives=sorted(dismissed))
                self.settings_vault.save(settings)
            self.hidden, self.order, self.dismissed_archives = hidden, list(order), dismissed
            return True

    def save_ring_order(self, order):
        keys = ring_ids(order)
        with self.lock:
            visible = {(account['id'], group['id'], bucket['id'])
                       for account in self.snapshot()['accounts']
                       for group in account.get('groups', [])
                       for bucket in group.get('buckets', [])}
            if set(keys) != visible:
                return False
            if self.settings_vault:
                settings = self.settings_vault.load()
                settings['ringOrder'] = order
                self.settings_vault.save(settings)
            self.ring_order = copy.deepcopy(order)
            return True

    def _legacy_hide_blocks_session(self):
        # Keep pre-upgrade hide choices even if their cached row is missing.
        # Dismissing an archived card in this version affects only that card.
        return any(key != SESSION_ID and (key.startswith('antigravity-') or
                   archived_antigravity(self.rows.get(key, {})))
                   for key in self.hidden - self.dismissed_archives)

    def _session_blocked(self, now):
        return self._legacy_hide_blocks_session() or any(
            archived_antigravity(row) and legacy_guard(row, now)
            for row in self.rows.values())

    def refresh_one(self, account):
        now = self.clock()
        key = account['id']
        with self.lock:
            if key in self.hidden or (self.enabled is not None and account['provider'] not in self.enabled):
                return
            if key == SESSION_ID and self._session_blocked(now):
                return
            old = copy.deepcopy(self.rows.get(key, {}))
        repair_retry_state(old, now)
        # Client diagnostics may change during a cooldown without making a provider call.
        if account.get('provider') == 'claude':
            from .claude_cli import CLIENT_FIELDS, SOURCE
            migrated = (old.get('source') == 'Official Claude Code session / OAuth usage endpoint'
                        and account.get('source') == SOURCE and account.get('clientState') == 'supported'
                        and old.get('error') == 'session_expired' and not old.get('providerCooldown'))
            old.update({field: account[field] for field in CLIENT_FIELDS if field in account})
        else:
            migrated = False
        if old.get('retryState') in ('suspended', 'needs_user_action'):
            with self.lock:
                self.rows[key] = old
            return
        renewed = old.get('error') in SESSION_ERRORS and not old.get('providerCooldown') and account.get('sessionRevision') != old.get('sessionRevision')
        updated = old.get('error') in RUNTIME_ERRORS and account.get('runtimeRevision') != old.get('runtimeRevision')
        if not renewed and not updated and not migrated and now < old.get('nextAttempt', 0):
            with self.lock:
                self.rows[key] = old
            return
        row = {k: v for k, v in account.items() if k != 'read'}
        row.update(groups=old.get('groups', []), lastSuccess=old.get('lastSuccess'), lastAttempt=now)
        if key == SESSION_ID and finite_number(old.get('lastSignInErrorAt')):
            row['lastSignInErrorAt'] = old['lastSignInErrorAt']
        try:
            groups, label = account['read']()
            if not groups or not any(b.get('remaining') is not None or b.get('disabled') is True or b.get('unlimited') is True or b.get('amountRemaining') is not None or b.get('entitlement') is not None for g in groups for b in g['buckets']):
                raise providers.ReadError('quota_not_reported')
            row.update(groups=groups, label=label, lastSuccess=now, status='live', error=None,
                       failures=0, nextAttempt=deadline(now, INTERVAL))
        except Exception as err:
            code = err.code if isinstance(err, providers.ReadError) else 'reader_failed'
            failures = old.get('failures', 0)+1
            provider_delay = delay_seconds(getattr(err, 'retry_after', 0))
            backoff = INTERVAL if code in LOCAL_FAILURES else min(3600, INTERVAL * 2 ** min(failures-1, 4))
            delay = max(backoff, provider_delay)
            next_attempt = deadline(now, delay)
            row.update(status='stale' if row['lastSuccess'] else 'pending', error=code, failures=failures,
                       nextAttempt=next_attempt, providerCooldown=provider_delay > 0)
            if key == SESSION_ID:
                # A failed read belongs to no newly observed account. Keep the
                # label that accompanied the retained last successful reading.
                row['label'] = old.get('label', row['label'])
                if code == 'sign_in_required':
                    prior = old.get('signInFailures', 0)
                    if type(prior) is not int or prior < 0 or old.get('error') != code:
                        prior = 0
                    row.update(lastSignInErrorAt=now, signInFailures=min(prior + 1, len(SIGN_IN_DELAYS) + 1))
                    if prior < len(SIGN_IN_DELAYS):
                        next_attempt = deadline(now, max(SIGN_IN_DELAYS[prior], provider_delay))
                        row.update(retryState='retrying_sign_in', nextAttempt=next_attempt)
                    elif not provider_delay:
                        row.update(retryState='needs_user_action', nextAttempt=None)
                elif code in ('antigravity_trust_required', 'antigravity_setup_required') and not provider_delay:
                    row.update(retryState='needs_user_action', nextAttempt=None)
            if next_attempt is None:
                row.update(retryState='suspended', retryReason='provider_cooldown_unrepresentable')
        with self.lock:
            self.rows[key] = row

    def _refresh_accounts(self, accounts):
        for account in {a['id']: a for a in accounts}.values():
            try:
                self.refresh_one(account)
            except Exception:
                # One broken source must not prevent unrelated readers progressing.
                with self.lock:
                    old = self.rows.get(account['id'])
                    if old:
                        old.update(status='stale' if old.get('lastSuccess') else 'pending', error='reader_failed')

    def wake(self):
        """Retry reads that failed only because the network was unavailable, as after sleep."""
        now = self.clock()
        with self.lock:
            if now < self.next_wake:
                return False
            self.next_wake = now + 60
            for row in self.rows.values():
                if row.get('error') in WAKE_ERRORS and not row.get('providerCooldown') and row.get('retryState') != 'suspended':
                    row.pop('nextAttempt', None)
            self.next_discovery = 0
        return self.refresh()

    def refresh(self, *, manual=False):
        # Manual requests already run off the UI thread. Let a concurrent poll
        # finish so it cannot swallow the one explicit authorization to retry.
        if not self.refresh_lock.acquire(blocking=manual):
            return False
        try:
            now = self.clock()
            with self.lock:
                session = self.rows.get(SESSION_ID, {})
                local_setup = session.get('error') in ('antigravity_cli_unavailable', 'antigravity_cli_auth_unsupported')
                if (manual and (session.get('retryState') in ('needs_user_action', 'retrying_sign_in') or local_setup)
                        and not session.get('providerCooldown') and session.get('retryState') != 'suspended'):
                    session.pop('retryState', None)
                    session.pop('nextAttempt', None)
                    self.next_discovery = 0
            if now < self.next_discovery:
                return False
            self.next_discovery = now + 60
            found = []
            discovery_errors = {}
            discovery_clients = {}
            for provider, fn in [('codex', providers.codex_account), ('claude', providers.claude_account), ('antigravity', providers.antigravity_accounts), ('copilot', copilot_account)]:
                if self.enabled is not None and provider not in self.enabled:
                    continue
                try:
                    result = fn()
                    found.extend(result if isinstance(result, list) else [result])
                except Exception as err:
                    discovery_errors[provider] = err.code if isinstance(err, providers.ReadError) else 'local_discovery_failed'
                    if provider == 'claude' and isinstance(err, providers.ReadError):
                        discovery_clients[provider] = getattr(err, 'client_fields', {})
            self._refresh_accounts(found)
            ids = {a['id'] for a in found}
            with self.lock:
                for key, row in list(self.rows.items()):
                    if archived_antigravity(row):
                        if not legacy_guard(row, now):
                            del self.rows[key]
                        continue
                    if key not in ids:
                        # A recent reading ages out on the normal schedule. The error explains why.
                        success = row.get('lastSuccess')
                        recent = row.get('status') == 'live' and finite_number(success) and now - success <= INTERVAL*2
                        row.update(status='live' if recent else 'stale' if success else 'pending',
                                   error=discovery_errors.get(row['provider'], 'local_session_unavailable'))
                        row.update(discovery_clients.get(row['provider'], {}))
                        if row.get('retryState') == 'startup_retry':
                            row.pop('retryState')
                        if not row.get('providerCooldown') and row.get('retryState') != 'suspended':
                            # An old read timer must not delay a source that returns.
                            row.pop('nextAttempt', None)
                for provider in ('codex', 'claude', 'antigravity', 'copilot'):
                    placeholder = provider + '-pending'
                    if any(a['provider'] == provider for a in found):
                        self.rows.pop(placeholder, None)
                    elif self.enabled is not None and provider in self.enabled and not any(r['provider'] == provider for r in self.rows.values()):
                        self.rows[placeholder] = dict(id=placeholder, provider=provider, label='Sign-in needed', source='No readable official session', identityStatus='Unverified', groups=[], status='pending', error=discovery_errors.get(provider, 'local_session_unavailable'), lastSuccess=None)
                        self.rows[placeholder].update(discovery_clients.get(provider, {}))
            with self.lock:
                try:
                    self.vault.save(self.rows)
                    self.storage_error = False
                except Exception:
                    self.storage_error = True
            return True
        finally:
            self.refresh_lock.release()

    def snapshot(self):
        with self.lock:
            rows = copy.deepcopy(list(self.rows.values()))
            hidden = self.hidden.copy()
            hide_session = self._legacy_hide_blocks_session()
            order = {key: i for i, key in enumerate(self.order)}
            enabled = self.enabled.copy() if self.enabled is not None else None
        now = self.clock()
        rows = [row for row in rows if not archived_antigravity(row)]
        if hide_session:
            rows = [row for row in rows if row['id'] != SESSION_ID]
        for label in self.desired_google:
            # This is a requested connection, not a verified or merged account.
            if not any(r['provider'] == 'antigravity' and (r['label'] == label or r.get('accountEmail') == label) for r in rows):
                rows.append(dict(id=model.identity('requested-google', label), provider='antigravity', label=label,
                                 source='Requested Google account', identityStatus='Not connected; identity unverified',
                                 groups=[], status='pending', error='independent_sign_in_needed', lastSuccess=None))
        rows = [row for row in rows if row['id'] not in hidden and
                (row['provider'] in enabled if enabled is not None else not row['id'].endswith('-pending'))]
        for row in rows:
            age = now-row['lastSuccess'] if row.get('lastSuccess') else None
            row['ageSeconds'] = age
            if row['status'] == 'live' and (self.polling_error or age is None or age > INTERVAL*2):
                row['status'] = 'stale'
        return dict(legacyAntigravityPins=bool(self.legacy_pins), accounts=sorted(rows, key=lambda r: (order.get(r['id'], len(order)), r['provider'], r['id'])), ringOrder=copy.deepcopy(self.ring_order), now=now,
                    hasRemovedAccounts=bool(hidden),
                    supportedProviders=list(SUPPORTED_PROVIDERS),
                    enabledProviders=sorted(enabled if enabled is not None else {r['provider'] for r in rows}),
                    refreshing=self.refresh_lock.locked(), pollSeconds=INTERVAL, storageError=self.storage_error, pollingError=self.polling_error,
                    googleVerifiedCount=0, googleRequestedCount=len(self.desired_google), googleSessionCount=sum(r['provider']=='antigravity' and r['status']=='live' for r in rows))
