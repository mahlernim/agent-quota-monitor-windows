using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AgentQuotaMonitor;

internal static class Program
{
    private static int _checks;
    [STAThread]
    private static int Main(string[] args)
    {
        int exit = 1;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Dispatcher.BeginInvoke(new Action(async () =>
        {
            try
            {
                TestState();
                await TestAppearance();
                await TestActivation();
                await TestCliUpdates();
                await TestSettingsUpdate();
                await TestWindow(args.Length == 1 ? args[0] : null);
                Console.WriteLine($"Passed {_checks} native account checks. Provider requests 0. Settings writes 0.");
                exit = 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); }
            finally { app.Shutdown(); }
        }));
        app.Run();
        return exit;
    }

    private static async Task TestSettingsUpdate()
    {
        using var backend = new SyntheticBackend();
        using var http = new HttpClient(backend) { BaseAddress = new Uri("http://127.0.0.1:1") };
        backend.Status = """[{"tag_name":"v9.0.0","draft":false,"prerelease":false,"assets":[{"name":"app-win-x64.zip","state":"uploaded"},{"name":"agent-quota-monitor-windows-9.0.0-setup-win-x64.exe","state":"uploaded"},{"name":"agent-quota-monitor-windows-9.0.0-setup-win-x64.exe.sha256","state":"uploaded"}]}]""";
        using var updates = new UpdateService(new HttpClient(backend), new UpdatePreferences(), _ => { }, version: "1.0.0");
        var owner = new Window { ShowInTaskbar = false, Width = 1, Height = 1, Opacity = 0 };
        owner.Show();
        int installs = 0;
        Window? confirmationOwner = null;
        var window = new AccountsWindow(owner, http, () => { }, updates, installUpdate: w => { confirmationOwner = w; installs++; });
        var button = Tagged<Button>((DependencyObject)window.Content, "app-update")!;
        Check(button.Visibility == Visibility.Collapsed, "No update action before a release is found");
        await updates.Check(true);
        Check(button.Visibility == Visibility.Visible && (string)button.Content == "Install update", "Settings offers installation after checking");
        Click(button);
        Check(installs == 1 && confirmationOwner == window, "Settings invokes the shared installer with the correct owner");
        window.SetUpdateProgress("Downloading and verifying");
        Check(!button.IsEnabled, "Download disables duplicate update actions");
        window.SetUpdateProgress(null);
        Check(button.IsEnabled, "Failed download can be retried");
        updates.Skip();
        Check(button.Visibility == Visibility.Collapsed, "Dismissed release removes Settings action");
        window.Close();
        string? opened = null;
        var portable = new AccountsWindow(owner, http, () => { }, updates, openLink: url => opened = url);
        await updates.Check(true);
        var download = Tagged<Button>((DependencyObject)portable.Content, "app-update")!;
        Check((string)download.Content == "Download update", "Portable Settings offers release download");
        Click(download);
        Check(opened == updates.Available!.Url, "Portable update opens the validated release page");
        portable.Close(); owner.Close();
    }

    private static async Task TestCliUpdates()
    {
        using var backend = new SyntheticBackend();
        using var http = new HttpClient(backend) { BaseAddress = new Uri("http://127.0.0.1:8765") };
        bool enabled = true, confirm = false;
        int installs = 0;
        var panel = new CliUpdatesPanel(http, _ => confirm, _ => installs++, _ => { }, _ => enabled);
        using var snapshot = JsonDocument.Parse("""
            {"cliUpdates":{"busy":false,"tools":[{"provider":"codex","state":"available","installed":"1.2.3","latest":"1.3.0","method":"npm","channel":"latest","autoSupported":true,"autoEnabled":false}]}}
            """);
        panel.Render(snapshot.RootElement);
        var automatic = Tagged<CheckBox>(panel, "cli-auto:codex")!;
        Check(automatic.IsChecked == false, "Automatic installs start off for supported providers");
        automatic.IsChecked = true;
        backend.NextPost = Task.FromResult(SyntheticBackend.Json("""{"saved":true}"""));
        await Call(panel, "ConfigureAutomatic", "codex", automatic, false);
        Check(backend.LastPath == "/api/cli-updates/automatic" &&
              JsonNode.Parse(backend.LastBody!)!["enabled"]!.GetValue<bool>() && installs == 0,
              "Automatic update selection saves a preference without launching a manual installer");
        var update = Tagged<Button>(panel, "cli-update:codex")!;
        Check(update is not null, "Verified new releases offer a shared update button");
        backend.NextPost = Task.FromResult(SyntheticBackend.Json("""{"provider":"codex","method":"npm","channel":"latest"}"""));
        await Call(panel, "Update", "codex", update!);
        Check(installs == 0, "Declining a CLI update never launches it");
        confirm = true;
        backend.PrepareResult = """{"provider":"codex","method":"npm","channel":"latest"}""";
        await Call(panel, "Update", "codex", update!);
        Check(installs == 1, "A confirmed update revalidates the provider and installation before launching");
        int requests = backend.Requests;
        enabled = false;
        await Call(panel, "Update", "codex", update!);
        panel.Render(snapshot.RootElement);
        Check(installs == 1 && backend.Requests == requests && Tagged<Button>(panel, "cli-update:codex") is null,
            "Disabled providers hide update buttons and cannot launch retained actions");
        enabled = true;
        var cancelled = new CliUpdatesPanel(http, _ => { enabled = false; return true; }, _ => installs++, _ => { }, _ => enabled);
        cancelled.Render(snapshot.RootElement);
        await Call(cancelled, "Update", "codex", Tagged<Button>(cancelled, "cli-update:codex")!);
        Check(installs == 1, "Disabling a provider during confirmation prevents the update launch");
        enabled = true;
        await Call(panel, "Check");
        Check(backend.LastPath == "/api/cli-updates/check", "Manual CLI checks use their own endpoint, never quota refresh");
        using var current = JsonDocument.Parse("""{"cliUpdates":{"busy":false,"tools":[{"provider":"codex","state":"current","installed":"1.3.0"}]}}""");
        panel.Render(current.RootElement);
        Check(Tagged<Button>(panel, "cli-update:codex") is null, "Up-to-date clients have no Update button");
        foreach (string provider in new[] { "codex", "claude", "antigravity", "copilot" })
            Check(OfficialInstall.CliUpdate(provider, "arbitrary", "latest") is null, "Unknown installation methods cannot build commands");
        Check(OfficialInstall.CliUpdate("claude", "npm", "stable")!.Command.Contains("@stable"), "Claude npm updates retain the stable channel");
    }

    private static void Check(bool value, string name)
    {
        if (!value) throw new InvalidOperationException(name);
        ++_checks;
    }
    private static async Task TestAppearance()
    {
        using var backend = new SyntheticBackend();
        using var http = new HttpClient(backend) { BaseAddress = new Uri("http://127.0.0.1:1") };
        int changed = 0;
        string? choice = "#112233";
        var panel = new AppearancePanel(http, () => changed++, () => true, _ => choice);
        await Call(panel, "ChooseAsync", "codex");
        Check(RingAppearance.Copy()["codex"] == choice && changed == 1 && backend.LastBody!.Contains("mainRingColors"),
            "Color picker saves a provider override and refreshes the main monitor");
        backend.PostStatus = HttpStatusCode.ServiceUnavailable;
        choice = "#445566";
        await Call(panel, "ChooseAsync", "codex");
        Check(RingAppearance.Copy()["codex"] == "#112233" && changed == 1, "Failed color saves keep the confirmed appearance");
        Check(Field<TextBlock>(panel, "message").Text.Contains("couldn't"), "Color save errors are visible");
        var pending = new TaskCompletionSource<HttpResponseMessage>();
        backend.NextPost = pending.Task;
        var first = Call(panel, "ChooseAsync", "claude");
        int requests = backend.Requests;
        await Call(panel, "ChooseAsync", "copilot");
        Check(backend.Requests == requests && !Field<Button>(panel, "restore").IsEnabled, "Pending color saves serialize all changes");
        pending.SetResult(SyntheticBackend.Json("{}")); await first;
        choice = null; requests = backend.Requests;
        await Call(panel, "ChooseAsync", "copilot");
        Check(backend.Requests == requests, "Cancelling the picker leaves preferences unchanged");
        backend.PostStatus = HttpStatusCode.OK;
        await Call(panel, "SaveAsync", new Dictionary<string, string>());
        Check(RingAppearance.Copy().Count == 0 && backend.LastBody == "{\"mainRingColors\":{}}", "Restore defaults removes all color overrides");
        using var stored = JsonDocument.Parse("{\"mainRingColors\":{\"codex\":\"#ABCDEF\",\"claude\":\"red\",\"unknown\":\"#123456\"}}");
        RingAppearance.Apply(stored.RootElement);
        Check(RingAppearance.Copy().Count == 1 && RingAppearance.Copy()["codex"] == "#ABCDEF", "Reload validates stored colors without accepting unknown providers");
        using var legacy = JsonDocument.Parse("""{"mainRingColors":{"antigravity":"#112233","antigravity-argon":"#445566"}}""");
        RingAppearance.Apply(legacy.RootElement);
        Check(RingAppearance.Copy().Count == 3 && !RingAppearance.Copy().ContainsKey("antigravity") &&
            RingAppearance.Copy()["antigravity-gemini"] == "#112233" && RingAppearance.Copy()["antigravity-argon"] == "#445566",
            "Legacy shared colors expand to all groups while explicit group colors win");
        choice = "#778899";
        await Call(panel, "ChooseAsync", "antigravity-gemini");
        using var savedGroups = JsonDocument.Parse(backend.LastBody!);
        var overrides = savedGroups.RootElement.GetProperty("mainRingColors");
        Check(overrides.GetProperty("antigravity-gemini").GetString() == "#778899" &&
            overrides.GetProperty("antigravity-argon").GetString() == "#445566" &&
            overrides.GetProperty("antigravity-claude-gpt").GetString() == "#112233" && !overrides.TryGetProperty("antigravity", out _),
            "Editing one group migrates legacy preferences without recoloring its siblings");
        RingAppearance.Apply(savedGroups.RootElement);
        foreach (var (code, expected) in new[] { ("GM", "#778899"), ("AR", "#445566"), ("CG", "#112233") })
        {
            var item = new QuotaItem { Provider = "antigravity", Code = code, Status = "live", Remaining = 10, TimeRemaining = 90 };
            Check(RingAppearance.For(item) == expected && item.Color == RingAppearance.Defaults[item.Type] && item.NumberColor == "#c54444",
                "Each group keeps its override after reload without changing floating colors or pace warnings");
            var stale = new QuotaItem { Provider = "antigravity", Code = code, Status = "stale" };
            Check(RingAppearance.For(stale) == "#89929d", "Group overrides never mask stale quota");
        }
        Check(Field<Dictionary<string, Button>>(panel, "buttons").Count == 6, "Every quota type has a separate color picker");
        await Call(panel, "SaveAsync", new Dictionary<string, string>());
        foreach (var code in new[] { "GM", "AR", "CG" })
        {
            var item = new QuotaItem { Provider = "antigravity", Code = code, Status = "live" };
            Check(RingAppearance.For(item) == item.IdentityColor, "Reset restores each group's original color");
        }
        RingAppearance.Set(new Dictionary<string, string>());
    }
    private static async Task TestActivation()
    {
        using var backend = new SyntheticBackend();
        using var http = new HttpClient(backend) { BaseAddress = new Uri("http://127.0.0.1:1") };
        var panel = new ActivationPanel(http);
        Check(!Field<Expander>(panel, "windowOptions").IsExpanded, "Activation window choices start folded");
        JsonObject sample = JsonNode.Parse("""
            {"activation":{"storageError":false,"preferences":{"enabled":false,"accounts":[],"idleMinutes":30,"suggestions":true},
            "accounts":[{"accountId":"claude-a","label":"Sample Claude","supported":true,"status":"Waiting for the inactivity delay.","reason":"Synthetic runner"},
            {"accountId":"antigravity-b","label":"Sample Antigravity","supported":false,"status":"Unavailable","reason":"Runner unverified"}]}}
            """)!.AsObject();
        void Render() { using var doc = JsonDocument.Parse(sample.ToJsonString()); panel.Render(doc.RootElement); }
        Render();
        Check(backend.Requests == 0 && Field<CheckBox>(panel,"enabled").IsChecked == false,
            "Rendering activation defaults cannot opt in or issue requests");
        Check(Field<StackPanel>(panel,"details").Visibility == Visibility.Collapsed,
            "Disabled activation hides all account and window choices");
        var selections = Field<Dictionary<string, CheckBox>>(panel,"selections");
        Check(selections["claude-a"].IsChecked == false && !selections["antigravity-b"].IsEnabled,
            "New accounts are unselected and unsupported providers cannot be selected");
        foreach (var (key, label) in new[] {
            ("codex-a|codex|weekly", "Codex · weekly"),
            ("claude-a|direct|seven_day", "Claude · weekly"),
            ("antigravity-a|gemini|weekly", "Antigravity Gemini · weekly"),
            ("antigravity-a|claude-gpt|weekly", "Antigravity Claude/GPT · weekly"),
            ("antigravity-a|gemini-argon|weekly", "Antigravity Argon · weekly") })
        {
            sample["activation"]!["accounts"]!.AsArray().Add(new JsonObject {
                ["accountId"] = key, ["label"] = "same@example.test", ["displayLabel"] = label,
                ["supported"] = true, ["status"] = "Waiting", ["reason"] = "Synthetic runner" });
        }
        Render();
        Check(selections.Count == 7 && selections.Values.All(c => c.IsChecked == false),
            "Newly supported windows stay unselected without losing existing controls");
        Check(selections["antigravity-a|gemini|weekly"].Content.ToString()!.Contains("Antigravity Gemini") &&
            selections["antigravity-a|claude-gpt|weekly"].Content.ToString()!.Contains("Claude/GPT") &&
            selections["codex-a|codex|weekly"].Content.ToString()!.Contains("Codex") &&
            selections["antigravity-a|gemini-argon|weekly"].Content.ToString()!.Contains("Argon"),
            "Same-email selections explicitly distinguish provider and quota group");
        Field<CheckBox>(panel,"enabled").IsChecked = true;
        await Call(panel,"Save", false);
        Check(Field<StackPanel>(panel,"details").Visibility == Visibility.Visible &&
            JsonNode.Parse(backend.LastBody!)!["accounts"] is null,
            "Enabling reveals choices and preserves saved selections without opting into new windows");
        selections["claude-a"].IsChecked = true;
        await Call(panel,"Save", true);
        Render();
        Check(Field<CheckBox>(panel,"enabled").IsChecked == true && selections["claude-a"].IsChecked == true,
            "An older status response cannot undo a successful immediate save");
        var saved = JsonNode.Parse(backend.LastBody!)!;
        Check(backend.LastPath == "/api/activation" && saved["enabled"]!.GetValue<bool>() &&
            saved["accounts"]!.AsArray().Count == 1 && saved["accounts"]![0]!.GetValue<string>() == "claude-a" &&
            saved["idleMinutes"]!.GetValue<int>() == 30 && saved["suggestions"] is null && saved["dismiss"] is null,
            "Immediate saves use the fixed delay without changing reminder preferences or dismissals");
        backend.PostStatus = HttpStatusCode.ServiceUnavailable;
        Field<CheckBox>(panel,"enabled").IsChecked = false;
        await Call(panel,"Save", false);
        Check(Field<TextBlock>(panel,"feedback").Text.Contains("previous choices remain active"), "A failed save never claims the old settings changed");
        Check(Field<CheckBox>(panel,"enabled").IsChecked == true && Field<StackPanel>(panel,"details").Visibility == Visibility.Visible,
            "Failed disable restores the confirmed switch and visible choices");
        selections["claude-a"].IsChecked = false;
        await Call(panel,"Save", true);
        Check(selections["claude-a"].IsChecked == true,
            "A failed window deselection restores the saved opt-in instead of implying it stopped");
        backend.PostStatus = HttpStatusCode.OK;
        var pendingSave = new TaskCompletionSource<HttpResponseMessage>();
        backend.NextPost = pendingSave.Task;
        Field<CheckBox>(panel,"enabled").IsChecked = false;
        var pending = Call(panel,"Save", false);
        Check(!Field<CheckBox>(panel,"enabled").IsEnabled && selections.Values.All(c => !c.IsEnabled),
            "Pending saves disable every activation control");
        pendingSave.SetResult(SyntheticBackend.Json("{}")); await pending;
        Check(Field<StackPanel>(panel,"details").Visibility == Visibility.Collapsed &&
            JsonNode.Parse(backend.LastBody!)!["accounts"] is null,
            "Disabling hides choices without clearing saved account selections");
        sample["activation"]!["storageError"] = true;
        Render();
        Check(!Field<CheckBox>(panel,"enabled").IsEnabled && selections.Values.All(c => !c.IsEnabled),
            "Corrupt or unavailable storage disables activation changes");
    }
    private static string Snapshot(params string[] ids) => JsonSerializer.Serialize(new
    {
        enabledProviders = new[] { "codex", "copilot" },
        connections = new { clients = new { codex = true, claude = true, antigravity = true, copilot = true } },
        accounts = ids.Select(id => new
        {
            id, provider = "codex", label = "shared@example.test", status = "stale", source = "Synthetic official client",
            identityStatus = "Verified stable identity", error = "rate_limited", lastSuccess = 1700000000, nextAttempt = 1900000000,
            groups = new[] { new { label = "Premium", plan = "Synthetic plan", models = new[] { "model-a" },
                buckets = new[] { new { label = "Month", amountRemaining = 12.5, entitlement = 100, unit = "credits", available = false } } } }
        })
    });
    private static AccountStatus[] Parse(string text)
    {
        using JsonDocument document = JsonDocument.Parse(text);
        return AccountStatus.Parse(document.RootElement);
    }
    private static void TestState()
    {
        var state = new AccountLayoutState();
        state.Observe(Parse(Snapshot("a", "b", "c")));
        state.Begin();
        Check(state.Move("b", -1) && state.Order.SequenceEqual(new[] { "b", "a", "c" }), "Stable identities determine order even with identical email labels");
        Check(!state.Move("b", -1) && !state.Move("missing", 1), "Moves stay within the current draft");
        state.Observe(Parse(Snapshot("c", "b", "a")));
        Check(!state.HasConflict && state.Displayed.Select(account => account.Id).SequenceEqual(new[] { "b", "a", "c" }), "Polling preserves the draft order");
        state.Observe(Parse(Snapshot("a", "b", "c", "d")));
        Check(state.HasConflict && !state.Move("a", 1) && state.Order.Length == 3, "Membership changes preserve and block the draft");
        state.Cancel();
        Check(!state.Editing && state.Displayed.Count == 4, "Cancel returns to the newest account list");
        try { Parse(Snapshot("a", "a")); throw new InvalidOperationException("Duplicate identities were accepted"); }
        catch (JsonException) { ++_checks; }
        AccountStatus details = Parse(Snapshot("a"))[0];
        Check(details.QuotaDetails.Contains("Synthetic plan") && details.QuotaDetails.Contains("model-a") &&
            details.QuotaDetails.Contains(12.5.ToString("0.##", CultureInfo.CurrentCulture) + " / 100 credits remaining") && details.QuotaDetails.Contains("Currently unavailable"), "Detailed quotas retain plan, models, units and availability");
        Check(AccountStatus.Timestamp(double.MaxValue, "Unknown") == "Unknown" && AccountStatus.Timestamp(null, "Never") == "Never", "Invalid or absent timestamps stay unknown");
        JsonObject suspended = JsonNode.Parse(Snapshot("suspended"))!.AsObject();
        suspended["accounts"]![0]!["retryState"] = "suspended";
        suspended["accounts"]![0]!["nextAttempt"] = null;
        Check(Parse(suspended.ToJsonString())[0].Guidance.Contains("Automatic reads are paused"), "Suspended retry state has explicit native guidance");

        AccountStatus Antigravity(string source, string error)
        {
            JsonObject sample = JsonNode.Parse(Snapshot("antigravity"))!.AsObject();
            JsonObject row = sample["accounts"]![0]!.AsObject();
            row["provider"] = "antigravity";
            row["source"] = source;
            row["error"] = error;
            return Parse(sample.ToJsonString())[0];
        }
        const string cliSource = "Official Antigravity CLI /usage (desktop app not required)";
        const string desktopSource = "Official running Antigravity local service";
        foreach (string error in new[] { "sign_in_required", "local_session_unavailable" })
        {
            string cliGuidance = Antigravity(cliSource, error).Guidance;
            Check(cliGuidance.Contains("run agy -p /usage", StringComparison.Ordinal) &&
                cliGuidance.Contains("press Refresh", StringComparison.Ordinal) &&
                !cliGuidance.Contains("desktop app", StringComparison.Ordinal),
                "Stale Antigravity CLI " + error + " points to interactive CLI recovery");
            string desktopGuidance = Antigravity(desktopSource, error).Guidance;
            Check(desktopGuidance.Contains("Antigravity desktop app", StringComparison.Ordinal) &&
                !desktopGuidance.Contains("agy", StringComparison.Ordinal),
                "Antigravity desktop " + error + " stays with desktop recovery");
        }
        Check(Antigravity(cliSource, "antigravity_cli_failed").Guidance.Contains("run agy -p /usage", StringComparison.Ordinal),
            "Failed CLI reads retain the CLI recovery command");
        Check(Antigravity(cliSource, "antigravity_cli_auth_unsupported").Guidance.Contains("custom provider", StringComparison.Ordinal) &&
            Antigravity(cliSource, "antigravity_cli_auth_unsupported").Guidance.Contains("API key", StringComparison.Ordinal),
            "Unsupported Antigravity auth mode points to configuration recovery");
        JsonObject claudeSample = JsonNode.Parse(Snapshot("claude"))!.AsObject();
        claudeSample["accounts"]![0]!["provider"] = "claude";
        claudeSample["accounts"]![0]!["error"] = "sign_in_required";
        string claudeGuidance = Parse(claudeSample.ToJsonString())[0].Guidance;
        Check(claudeGuidance.Contains("claude auth status", StringComparison.Ordinal) &&
            claudeGuidance.Contains("read still fails after renewal", StringComparison.Ordinal),
            "Rejected Claude quota reads distinguish client renewal from full sign-in");
        JsonObject codexSample = JsonNode.Parse(Snapshot("codex"))!.AsObject();
        codexSample["accounts"]![0]!["error"] = "sign_in_required";
        codexSample["accounts"]![0]!["sessionRenewedAt"] = 1789779319;
        AccountStatus codex = Parse(codexSample.ToJsonString())[0];
        Check(codex.Guidance.Contains("Open the Codex app or CLI to renew", StringComparison.Ordinal) &&
            codex.Guidance.Contains("Sign in again only if", StringComparison.Ordinal) && codex.SessionRenewedAt == 1789779319,
            "A rejected Codex session points to renewal before sign-in and keeps its renewal time");
        claudeSample["accounts"]![0]!["error"] = "session_expired";
        claudeSample["accounts"]![0]!["sessionExpiresAt"] = 1790000000;
        AccountStatus expired = Parse(claudeSample.ToJsonString())[0];
        Check(expired.Guidance.Contains("Choose Sign in", StringComparison.Ordinal) &&
            expired.Guidance.Contains("No message is needed", StringComparison.Ordinal) &&
            expired.Guidance.Contains("does not reset your quota", StringComparison.Ordinal) &&
            expired.Problem!.Action == "sign-in" && expired.Problem.ActionLabel == "Sign in" &&
            expired.SessionExpiresAt == 1790000000,
            "An expired Claude session offers prompt-free sign-in without claiming a quota reset and keeps its expiry");
        string missingCli = Antigravity(desktopSource, "antigravity_cli_unavailable").Guidance;
        Check(missingCli.Contains("Install the official CLI from Settings", StringComparison.Ordinal) &&
            missingCli.Contains("Gemini CLI does not report", StringComparison.Ordinal),
            "A missing Antigravity CLI explains the install option and the Gemini CLI difference");
        Check(Antigravity(cliSource, "network_unavailable").Guidance.Contains("when the network returns", StringComparison.Ordinal) &&
            Antigravity(cliSource, "schema_changed").Guidance.Contains("Check for a monitor update", StringComparison.Ordinal),
            "Offline and format-change failures have specific guidance");
        TestCards();
        TestProblems();
        TestClaudeClientState();
    }

    private static JsonObject ClaudeSnapshot(string state = "outdated", string method = "npm", string error = "session_expired")
    {
        JsonObject sample = JsonNode.Parse(Snapshot("claude-update"))!.AsObject();
        JsonObject row = sample["accounts"]![0]!.AsObject();
        row["provider"] = "claude"; row["source"] = "Official Claude Code session / OAuth usage endpoint";
        row["error"] = error; row["clientState"] = state; row["clientVersion"] = "2.1.280";
        row["clientUpdateMethod"] = method; row["clientMinimumVersion"] = "2.1.281";
        return sample;
    }

    private static void TestClaudeClientState()
    {
        AccountStatus outdated = Parse(ClaudeSnapshot().ToJsonString())[0];
        Check(outdated.ClientVersion == "2.1.280" && outdated.ClientMinimumVersion == "2.1.281" &&
            outdated.ClientState == "outdated" && outdated.ClientUpdateMethod == "npm" && outdated.Problem?.Action == "update-claude" &&
            outdated.Problem.ActionLabel == "Review CLI updates" && outdated.Guidance.Contains("Update Claude Code") &&
            !outdated.Guidance.Contains("Choose Sign in"), "An expired legacy session with a verified old client offers a source-specific update");
        Check((outdated with { Error = "" }).Problem?.Action == "update-claude" &&
            (outdated with { Error = "rate_limited" }).Problem?.Action is null &&
            (outdated with { Error = "sign_in_required" }).Guidance.Contains("sign-in after updating"),
            "A working old client offers an update while genuine provider cooldown keeps its waiting banner");
        Check(outdated.ClientDetails.Contains("2.1.280") && outdated.ClientDetails.Contains("2.1.281 or newer 2.x") &&
            outdated.Diagnostics().Contains("Update method · npm") && !outdated.Diagnostics().Contains(outdated.Label),
            "Client version, support floor and update source enter Details and credential-free diagnostics");
        AccountStatus unverified = outdated with { ClientVersion = "", ClientState = "unverified", Error = "" };
        AccountStatus future = outdated with { ClientVersion = "3.0.0", ClientState = "unsupported", Error = "" };
        Check(!unverified.ClaudeUpdateAvailable && unverified.Problem?.Action is null && unverified.Guidance.Contains("could not be checked") &&
            unverified.Guidance.Contains("five minutes") && !unverified.Guidance.Contains("older than"),
            "Failed version probes are not presented as outdated or as a logout");
        Check(!future.ClaudeUpdateAvailable && future.Problem?.Action is null && future.Guidance.Contains("outside the supported range") &&
            !future.Guidance.Contains("older than"), "An unsupported future major is not told to update an outdated client");
        AccountStatus supported = outdated with { ClientVersion = "2.1.281", ClientState = "supported", Source = "Official Claude Code CLI /usage" };
        Check((supported with { Error = "sign_in_required" }).Problem?.Action == "sign-in" &&
            (supported with { Error = "sign_in_required" }).Guidance.Contains("reports that you are signed out") &&
            !(supported with { Error = "sign_in_required" }).Problem!.Summary.Contains("saved session") &&
            (supported with { Error = "claude_cli_failed" }).Problem?.Action is null &&
            (supported with { Error = "claude_cli_timeout" }).Problem?.Action is null &&
            (supported with { Error = "" }).Problem is null,
            "CLI-managed reads require sign-in only for a reported auth failure, never a failed or timed-out quota read");
        Check((outdated with { ClientUpdateMethod = "manual" }).Problem?.Action == "claude-update-help" &&
            OfficialInstall.ClaudeUpdate("manual") is null && OfficialInstall.ClaudeUpdate("npm; arbitrary-command") is null,
            "Unknown installation methods offer official instructions and cannot become command text");
        foreach (var (method, expected) in new[] {
            ("npm", "npm install -g @anthropic-ai/claude-code@latest"),
            ("native", "& (Join-Path $env:USERPROFILE '.local\\bin\\claude.exe') update"),
            ("winget", "winget upgrade Anthropic.ClaudeCode") })
        {
            var update = OfficialInstall.ClaudeUpdate(method)!;
            var start = update.StartInfo();
            Check(update.Command == expected && update.Confirmation.Contains(expected) && update.Script.Contains(expected) &&
                update.Confirmation.Contains("Finish any active Claude Code work first") &&
                start.ArgumentList.Contains("-NoExit") && !start.CreateNoWindow && !start.UseShellExecute &&
                !update.Script.Contains("auth login") && !update.Script.Contains(" -p "),
                method + " updates show and run the fixed official command in a visible window without sign-in or a prompt");
        }
    }

    private static void TestCards()
    {
        JsonObject Card(string status, string resetsAt, string error = "")
        {
            JsonObject sample = JsonNode.Parse(Snapshot("card"))!.AsObject();
            JsonObject account = sample["accounts"]![0]!.AsObject();
            account["status"] = status;
            account["error"] = error;
            account["groups"] = new JsonArray(new JsonObject { ["id"] = "g", ["label"] = "Codex", ["buckets"] = new JsonArray(
                new JsonObject { ["id"] = "b", ["label"] = "Five-hour window", ["remaining"] = 40, ["windowSeconds"] = 18000, ["resetsAt"] = resetsAt }) });
            return sample;
        }
        QuotaItem Item(JsonObject sample)
        {
            using JsonDocument document = JsonDocument.Parse(sample.ToJsonString());
            return QuotaItem.Parse(document.RootElement, DateTimeOffset.Parse("2026-09-24T12:00:00Z")).Single();
        }
        QuotaItem stale = Item(Card("stale", "2026-09-24T10:00:00Z", "local_session_unavailable"));
        Check(stale.Remaining is null && stale.Tooltip.Contains("Reset since the last read", StringComparison.Ordinal),
            "A stale value from before its reset is shown as unknown");
        Check(stale.Tooltip.Contains("Local session unavailable", StringComparison.Ordinal), "Card tooltips include account guidance");
        QuotaItem pending = Item(Card("stale", "2026-09-24T14:00:00Z"));
        Check(pending.Remaining == 40, "A stale value before its reset keeps the cached percentage");
        QuotaItem live = Item(Card("live", "2026-09-24T10:00:00Z"));
        Check(live.Remaining == 40 && live.Tooltip.Contains("Reset due", StringComparison.Ordinal),
            "A live value past its reset keeps the provider reading while waiting");
        JsonObject disabled = Card("live", "2026-09-24T14:00:00Z");
        disabled["accounts"]![0]!["groups"]![0]!["buckets"]![0]!["disabled"] = true;
        Check(Item(disabled).Disabled && Item(disabled).Remaining is null && Item(disabled).TimeRemaining is null,
            "Disabled windows retain their item without percentage or countdown");
        using JsonDocument disabledDocument = JsonDocument.Parse(disabled.ToJsonString());
        Check(AccountStatus.From(disabledDocument.RootElement.GetProperty("accounts")[0]).QuotaDetails.Contains("Disabled by provider"),
            "Account details and copied diagnostics explain disabled windows");
    }

    private static async Task TestWindow(string? previewPath)
    {
        using var handler = new SyntheticBackend { Status = Snapshot("a", "b", "c") };
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:1") };
        var owner = new Window { Left = -32000, Top = -32000, Width = 1, Height = 1, ShowActivated = false, ShowInTaskbar = false };
        int changed = 0, installs = 0;
        bool backendReady = true, confirmInstall = false;
        var clientInstalls = new List<OfficialInstall>();
        var openedLinks = new List<string>();
        owner.Show();
        var window = new AccountsWindow(owner, http, () => ++changed, backendReady: () => backendReady,
            confirmCliInstall: _ => confirmInstall, startCliInstall: () => ++installs,
            confirmInstall: (_, _) => confirmInstall, startInstall: clientInstalls.Add, openLink: openedLinks.Add)
        { WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = -32000, ShowActivated = false, ShowInTaskbar = false };
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        try
        {
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Field<DispatcherTimer>(window, "_timer").Stop();
            await Call(window, "PollAsync");
            var signInButtons = Field<Dictionary<string, Button>>(window, "_signInButtons");
            Check((string)signInButtons["antigravity"].Content == "Open desktop app", "Antigravity action identifies the desktop client");
            var body = (StackPanel)((ScrollViewer)((DockPanel)window.Content).Children.OfType<ScrollViewer>().Single()).Content;
            static string Inline(TextBlock block) => string.Concat(block.Inlines.OfType<System.Windows.Documents.Run>().Select(run => run.Text));
            Check(body.Children.OfType<TextBlock>().Any(block => Inline(block).Contains("reads quota while the desktop app is closed", StringComparison.Ordinal) &&
                Inline(block).Contains("Open desktop app doesn't sign in the CLI", StringComparison.Ordinal) && block.Inlines.OfType<System.Windows.Documents.Hyperlink>().Any()),
                "Settings keeps a one-line Antigravity hint with a link instead of a long paragraph");
            Check(body.Children.OfType<TextBlock>().Any(block => Inline(block).Contains("Claude desktop app or website alone isn't enough", StringComparison.Ordinal) &&
                block.Inlines.OfType<System.Windows.Documents.Hyperlink>().Any(link => link.NavigateUri?.Fragment == "#anthropic-claude")),
                "Settings explains that Claude needs Claude Code and links to its guide");
            Check(!body.Children.OfType<Button>().Any(button => button.Content is string text && text.Contains("Save monitored providers")),
                "Providers have no separate Save button");
            AccountLayoutState layout = Field<AccountLayoutState>(window, "_layout");
            Check(layout.Loaded && layout.Displayed.Count == 3, "The actual Settings window reads the synthetic backend");
            Button installCli = Field<Button>(window, "_installCli");
            Check(installCli.Visibility == Visibility.Collapsed, "The CLI install offer stays hidden unless agy is reported missing");
            JsonObject missing = JsonNode.Parse(handler.Status)!.AsObject();
            missing["connections"]!["clients"]!["antigravityCli"] = false;
            handler.Status = missing.ToJsonString();
            await Call(window, "PollAsync");
            Check(installCli.Visibility == Visibility.Visible, "A missing agy shows the CLI install offer");
            int requestsBeforeInstall = handler.Requests;
            Click(installCli);
            Check(installs == 0 && handler.Requests == requestsBeforeInstall, "Declining the confirmation runs nothing");
            confirmInstall = true;
            Click(installCli);
            Check(installs == 1 && handler.Requests == requestsBeforeInstall &&
                Field<TextBlock>(window, "_message").Text.Contains("installer opened in PowerShell", StringComparison.Ordinal),
                "A confirmed install opens only the visible official installer");
            Check(AntigravityCliInstall.Confirmation.Contains(AntigravityCliInstall.Command, StringComparison.Ordinal) &&
                AntigravityCliInstall.Script.Contains(AntigravityCliInstall.Command, StringComparison.Ordinal) &&
                AntigravityCliInstall.Command == "irm https://antigravity.google/cli/install.ps1 | iex" &&
                AntigravityCliInstall.StartInfo().ArgumentList.Contains("-NoExit") && !AntigravityCliInstall.StartInfo().UseShellExecute,
                "The confirmation shows the exact official command that the visible window runs");
            missing["connections"]!["clients"]!["antigravityCli"] = true;
            handler.Status = missing.ToJsonString();
            await Call(window, "PollAsync");
            Check(installCli.Visibility == Visibility.Collapsed, "The offer disappears once agy is installed");
            Check(OfficialInstall.AntigravityUpdate.Script.Contains(OfficialInstall.AntigravityUpdateCommand) &&
                OfficialInstall.AntigravityUpdate.Confirmation.Contains("agy update") &&
                !OfficialInstall.AntigravityUpdate.Script.Contains("/usage") && !OfficialInstall.AntigravityUpdate.Script.Contains("USERPROFILE ="),
                "Antigravity update preserves the normal profile and sends no prompts");
            clientInstalls.Clear();
            var installButtons = Field<Dictionary<string, Button>>(window, "_clientInstallButtons");
            Check(installButtons.Values.All(button => button.Visibility == Visibility.Collapsed) && signInButtons["codex"].Visibility == Visibility.Visible,
                "Installed clients keep Sign in and hide install buttons");
            missing["connections"]!["clients"]!["codex"] = false;
            handler.Status = missing.ToJsonString();
            await Call(window, "PollAsync");
            Check(installButtons["codex"].Visibility == Visibility.Visible && signInButtons["codex"].Visibility == Visibility.Collapsed &&
                installButtons["claude"].Visibility == Visibility.Collapsed && (string)installButtons["codex"].Content == "Install Codex",
                "A missing Codex client offers its installer in place of Sign in");
            confirmInstall = false;
            Click(installButtons["codex"]);
            Check(clientInstalls.Count == 0, "Declining a client install runs nothing");
            confirmInstall = true;
            Click(installButtons["codex"]);
            Check(clientInstalls.SequenceEqual(new[] { OfficialInstall.Codex }), "A confirmed client install runs only the matching official installer");
            Check(OfficialInstall.Codex.Command == "irm https://chatgpt.com/codex/install.ps1 | iex" && OfficialInstall.Codex.BypassPolicy &&
                OfficialInstall.Codex.StartInfo().ArgumentList.Contains("Bypass") && OfficialInstall.Codex.Confirmation.Contains(OfficialInstall.Codex.Command) &&
                OfficialInstall.Claude.Command == "irm https://claude.ai/install.ps1 | iex" && !OfficialInstall.Claude.StartInfo().ArgumentList.Contains("Bypass") &&
                OfficialInstall.Claude.Script.Contains(OfficialInstall.Claude.Command) && OfficialInstall.Claude.StartInfo().ArgumentList.Contains("-NoExit"),
                "Client installers show and run only the documented official commands in a visible window");
            missing["connections"]!["clients"]!["codex"] = true;
            handler.Status = missing.ToJsonString();
            await Call(window, "PollAsync");
            Check(installButtons["codex"].Visibility == Visibility.Collapsed && signInButtons["codex"].Visibility == Visibility.Visible,
                "Sign in returns once the client is found");
            JsonObject claudeUpdate = ClaudeSnapshot();
            handler.Status = claudeUpdate.ToJsonString();
            await Call(window, "PollAsync");
            var claudeUpdateButton = Tagged<Button>(Field<StackPanel>(window, "_accounts"), "update-claude:claude-update")!;
            Check(claudeUpdateButton.Content.ToString() == "Review CLI updates", "Old Claude clients lead to the shared CLI update controls");
            int beforeClaudeUpdate = clientInstalls.Count;
            Click(claudeUpdateButton);
            Check(clientInstalls.Count == beforeClaudeUpdate, "Reviewing CLI updates does not launch an updater");
            Click(Tagged<Button>(Field<StackPanel>(window, "_accounts"), "details:claude-update")!);
            string claudeDetails = Tagged<TextBlock>(Field<StackPanel>(window, "_accounts"), "detail-text:claude-update")!.Text;
            Check(claudeDetails.Contains("Claude Code session") && claudeDetails.Contains("2.1.280") && claudeDetails.Contains("2.1.281 or newer 2.x"),
                "Expanded Settings details show the selected version, reading source and support floor");
            claudeUpdate["accounts"]![0]!["clientUpdateMethod"] = "manual";
            handler.Status = claudeUpdate.ToJsonString();
            await Call(window, "PollAsync");
            Click(Tagged<Button>(Field<StackPanel>(window, "_accounts"), "update-claude:claude-update")!);
            Check(clientInstalls.Count == beforeClaudeUpdate, "Unknown installations also lead to shared CLI update controls");
            claudeUpdate["accounts"]![0]!["clientState"] = "supported";
            handler.Status = claudeUpdate.ToJsonString();
            await Call(window, "PollAsync");
            Check(Tagged<Button>(Field<StackPanel>(window, "_accounts"), "update-claude:claude-update") is null,
                "Polling removes the update action once the backend reports a supported replacement");
            JsonObject nodeUpdate = JsonNode.Parse(Snapshot("copilot-node"))!.AsObject();
            nodeUpdate["accounts"]![0]!["provider"] = "copilot"; nodeUpdate["accounts"]![0]!["error"] = "copilot_node_update_required";
            handler.Status = nodeUpdate.ToJsonString();
            await Call(window, "PollAsync");
            var nodeButton = Tagged<Button>(Field<StackPanel>(window, "_accounts"), "update-node:copilot-node")!;
            Check(nodeButton.Content.ToString() == "Update Node.js", "Settings offers Update Node.js for an unsupported Copilot runtime");
            int beforeNodeUpdate = clientInstalls.Count, requestsBeforeNodeUpdate = handler.Requests;
            confirmInstall = false;
            Click(nodeButton);
            Check(clientInstalls.Count == beforeNodeUpdate && handler.Requests == requestsBeforeNodeUpdate,
                "Declining a Node.js update launches nothing and sends no backend request");
            confirmInstall = true;
            Click(nodeButton);
            Check(clientInstalls.Count == beforeNodeUpdate + 1 && clientInstalls.Last() == OfficialInstall.NodeUpdate &&
                handler.Requests == requestsBeforeNodeUpdate && Field<TextBlock>(window, "_message").Text.Contains("within a minute"),
                "A confirmed Node.js update launches only the winget updater without signing in or refreshing quota");
            nodeUpdate["accounts"]![0]!["error"] = "";
            handler.Status = nodeUpdate.ToJsonString();
            await Call(window, "PollAsync");
            Check(Tagged<Button>(Field<StackPanel>(window, "_accounts"), "update-node:copilot-node") is null,
                "Polling removes Update Node.js once Copilot reads again");
            handler.Status = missing.ToJsonString();
            await Call(window, "PollAsync");
            await TestCopilot(window, handler, missing, clientInstalls);
            confirmInstall = false;
            await TestProviders(window, handler);
            await TestNames(window, handler);
            Check(!Move(window, "b", -1), "Rows cannot move outside Edit order");
            Click(Field<Button>(window, "_editOrder"));
            Check(Move(window, "b", -1) && layout.Order.SequenceEqual(new[] { "b", "a", "c" }), "Moving a row acts on the stable account ID");
            Check(Tagged<Border>(Field<StackPanel>(window, "_accounts"), "b") is Border movedRow && movedRow.IsKeyboardFocusWithin,
                "Focus stays on the moved row");
            Check(Move(window, "c", -2) && layout.Order.SequenceEqual(new[] { "c", "b", "a" }) && Move(window, "c", 2) && layout.Order.SequenceEqual(new[] { "b", "a", "c" }),
                "A drop moves a row by several places inside the draft");
            handler.Status = Snapshot("c", "a", "b");
            await Call(window, "PollAsync");
            Check(layout.Order.SequenceEqual(new[] { "b", "a", "c" }), "The actual status poll preserves unsaved moves");
            int changedBeforeSave = changed;
            await Call(window, "SaveOrderAsync");
            using (JsonDocument request = JsonDocument.Parse(handler.LastLayout!))
            {
                Check(request.RootElement.GetProperty("order").EnumerateArray().Select(value => value.GetString()).SequenceEqual(new[] { "b", "a", "c" }) &&
                    request.RootElement.GetProperty("removed").GetArrayLength() == 0, "Save sends exact IDs without hiding accounts");
            }
            Check(!layout.Editing && changed == changedBeforeSave + 1 && Field<TextBlock>(window, "_message").Text == "Account order saved.", "Save applies and preserves its confirmation after polling");
            handler.GetStatus = HttpStatusCode.ServiceUnavailable;
            await Call(window, "PollAsync");
            Check(Field<TextBlock>(window, "_health").Text.Length > 0 && Field<TextBlock>(window, "_message").Text == "Account order saved.", "Poll failures have separate feedback");
            handler.GetStatus = HttpStatusCode.OK;
            handler.PostStatus = HttpStatusCode.BadRequest;
            await Call(window, "RemoveAsync", "b");
            await Call(window, "PollAsync");
            Check(Field<TextBlock>(window, "_health").Text.Length == 0 && Field<TextBlock>(window, "_message").Text == "Synthetic operation failure.", "A healthy poll clears only its own failure and preserves the action error");
            handler.PostStatus = HttpStatusCode.OK;

            Click(Field<Button>(window, "_editOrder"));
            Move(window, "a", -1);
            string[] draft = layout.Order;
            handler.LayoutStatus = HttpStatusCode.Conflict;
            await Call(window, "SaveOrderAsync");
            Check(layout.Editing && layout.HasConflict && layout.Order.SequenceEqual(draft) && !Field<Button>(window, "_saveOrder").IsEnabled, "A server conflict preserves the draft and blocks resubmission");
            Click(Field<Button>(window, "_cancelOrder"));
            Check(!layout.Editing && Field<Button>(window, "_editOrder").IsEnabled, "Cancel releases a server conflict");
            handler.LayoutStatus = HttpStatusCode.OK;

            Click(Field<Button>(window, "_editOrder"));
            Move(window, "a", -1);
            string[] saved = layout.Order;
            var pending = new TaskCompletionSource<HttpResponseMessage>();
            string oldSnapshot = handler.Status;
            handler.NextGet = pending.Task;
            Task poll = Call(window, "PollAsync");
            await Call(window, "SaveOrderAsync");
            pending.SetResult(SyntheticBackend.Json(oldSnapshot));
            await poll;
            Check(!layout.Editing && layout.Displayed.Select(account => account.Id).SequenceEqual(saved), "A status request started before Save cannot overwrite the saved order");

            Click(Field<Button>(window, "_editOrder"));
            string[] prior = layout.Order;
            handler.Status = Snapshot("a", "b", "c", "new-account");
            await Call(window, "PollAsync");
            Check(layout.HasConflict && layout.Order.SequenceEqual(prior) && !Field<Button>(window, "_saveOrder").IsEnabled, "Discovery during editing blocks stale layout writes");
            Click(Field<Button>(window, "_cancelOrder"));
            Check(layout.Displayed.Count == 4, "Cancel displays newly discovered accounts");
            string firstId = layout.Displayed[0].Id;
            Button toggle = Tagged<Button>(Field<StackPanel>(window, "_accounts"), "details:" + firstId)!;
            Check(Tagged<TextBlock>(Field<StackPanel>(window, "_accounts"), "detail-text:" + firstId) is null, "Details start collapsed");
            Click(toggle);
            string details = Tagged<TextBlock>(Field<StackPanel>(window, "_accounts"), "detail-text:" + firstId)!.Text;
            Check(details.Contains("Last read") && details.Contains("Next read") && details.Contains("Synthetic official client") && details.Contains("Synthetic plan") &&
                !details.Contains("Verified stable identity") && !details.Contains("Account ID"), "Details show useful fields and leave internal identity values to Copy details");
            string copied = layout.Displayed[0].Diagnostics();
            Check(copied.Contains("Verified stable identity") && copied.Contains("Account ID · " + firstId) && copied.Contains("Error · rate_limited") &&
                !copied.Contains("shared@example.test") && !copied.Contains("test-only"), "Copy details uses an explicit field list without the account label");
            await Call(window, "StartConnectionAsync", "codex");
            Check(handler.LastPath == "/api/connections/start" && JsonNode.Parse(handler.LastBody!)!["provider"]!.GetValue<string>() == "codex", "Official sign-in retains the selected provider");
            await Call(window, "StartConnectionAsync", "antigravity");
            Check(handler.LastPath == "/api/connections/start" && JsonNode.Parse(handler.LastBody!)!["provider"]!.GetValue<string>() == "antigravity" &&
                Field<TextBlock>(window, "_message").Text.Contains("Opening Antigravity desktop app", StringComparison.Ordinal),
                "Antigravity action requests the desktop client and does not claim CLI sign-in");
            await Call(window, "RemoveAsync", "b");
            Check(handler.LastPath == "/api/accounts/remove" && JsonNode.Parse(handler.LastBody!)!["accountId"]!.GetValue<string>() == "b", "Account removal retains its stable identity");
            await Call(window, "RestoreAsync");
            Check(handler.LastPath == "/api/accounts/restore" && Field<TextBlock>(window, "_message").Text == "Hidden accounts restored.", "Hidden-account restore still works");
            handler.Status = Snapshot("a", "a");
            await Call(window, "PollAsync");
            Check(layout.Displayed.Count == 4 && Field<TextBlock>(window, "_health").Text.Length > 0 && Field<TextBlock>(window, "_message").Text == "Hidden accounts restored.", "Invalid account identities retain the last good account list and operation feedback");
            Click(Field<Button>(window, "_editOrder"));
            backendReady = false;
            int requestsBeforeUnavailable = handler.Requests;
            await Call(window, "PollAsync");
            await Call(window, "RemoveAsync", "b");
            await Call(window, "SaveOrderAsync");
            Check(handler.Requests == requestsBeforeUnavailable && layout.Editing && Field<TextBlock>(window, "_health").Text.Contains("update settings are still available"),
                "Unavailable backend blocks account reads and writes while preserving the Settings window and draft");
            backendReady = true;
            Click(Field<Button>(window, "_cancelOrder"));
            Check(body.Children.OfType<TextBlock>().SelectMany(block => block.Inlines.OfType<System.Windows.Documents.Hyperlink>())
                .Any(link => link.NavigateUri?.AbsoluteUri == "https://github.com/mahlernim/agent-quota-monitor-windows/issues"), "Settings links to the project's issue page");
            if (previewPath is not null)
            {
                JsonObject preview = JsonNode.Parse(Snapshot("sample-codex", "sample-claude", "sample-copilot"))!.AsObject();
                string[] providers = { "codex", "claude", "copilot" };
                string[] labels = { "alex@example.test", "jordan@example.test", "team@example.test" };
                for (int index = 0; index < 3; ++index)
                {
                    JsonObject account = preview["accounts"]![index]!.AsObject();
                    account["provider"] = providers[index];
                    account["label"] = labels[index];
                    account["source"] = "Synthetic preview data";
                    account["status"] = "live";
                    account["error"] = "";
                    account["lastSuccess"] = 1790000000;
                    account["nextAttempt"] = 1790000300;
                    if (index != 2) account["groups"] = new JsonArray();
                }
                JsonObject oldClaude = preview["accounts"]![1]!.AsObject();
                oldClaude["source"] = "Official Claude Code session / OAuth usage endpoint";
                oldClaude["status"] = "stale"; oldClaude["error"] = "session_expired";
                oldClaude["clientVersion"] = "2.1.280"; oldClaude["clientState"] = "outdated";
                oldClaude["clientUpdateMethod"] = "npm"; oldClaude["clientMinimumVersion"] = "2.1.281";
                preview["cliUpdates"] = JsonNode.Parse("""
                    {"busy":false,"tools":[
                      {"provider":"codex","state":"available","installed":"1.2.0","latest":"1.3.0","method":"native","channel":"latest"},
                      {"provider":"claude","state":"current","installed":"2.1.300"},
                      {"provider":"copilot","state":"failed"}]}
                    """);
                handler.Status = preview.ToJsonString();
                await Call(window, "PollAsync");
                using var activationSample = JsonDocument.Parse("""
                    {"activation":{"storageError":false,"preferences":{"enabled":false,"accounts":[],"idleMinutes":30,"suggestions":true},
                    "accounts":[{"accountId":"sample-claude","label":"jordan@example.test","supported":true,"status":"Waiting for the inactivity delay.","reason":"Claude five-hour activation with Haiku."}]}}
                    """);
                Field<ActivationPanel>(window,"_activation").Render(activationSample.RootElement);
                Field<TextBlock>(window, "_message").Text = "Synthetic preview. No provider account is connected.";
                Click(Tagged<Button>(Field<StackPanel>(window, "_accounts"), "details:sample-claude")!);
                window.Height = 1000;
                window.UpdateLayout();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(window);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                string path = Path.GetFullPath(previewPath);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var output = File.Create(path);
                encoder.Save(output);
                Console.WriteLine("Synthetic Settings preview saved to " + path);
            }
            Click(Field<Button>(window, "_editOrder"));
            PressEscape(window);
            Check(!layout.Editing && window.IsVisible, "Esc discards an unsaved order draft before it closes Settings");
            PressEscape(window);
            Check(closed, "Esc closes Settings when nothing is being edited");
        }
        finally { if (!closed) window.Close(); owner.Close(); }
    }

    private static async Task TestCopilot(AccountsWindow window, SyntheticBackend handler, JsonObject status, List<OfficialInstall> installs)
    {
        Button setup = Field<Button>(window, "_copilotSetup"), connect = Field<Button>(window, "_copilotConnect");
        Check(setup.Visibility == Visibility.Collapsed && connect.Visibility == Visibility.Collapsed, "Copilot setup controls stay hidden when not needed");
        status["connections"]!["clients"]!["copilotReady"] = false;
        handler.Status = status.ToJsonString();
        await Call(window, "PollAsync");
        Check(setup.Visibility == Visibility.Visible && connect.Visibility == Visibility.Collapsed, "Missing Copilot components offer Set up Copilot");
        Click(setup);
        Check(installs.Last() == OfficialInstall.Copilot, "A confirmed setup runs only the Copilot setup script");
        string script = OfficialInstall.Copilot.Script;
        // Saved for an optional PowerShell parser check. Nothing here runs the scripts.
        string scripts = Path.Combine(Path.GetTempPath(), "aqm-installer-scripts");
        Directory.CreateDirectory(scripts);
        foreach ((string name, OfficialInstall installer) in new[] { ("antigravity", OfficialInstall.Antigravity), ("claude", OfficialInstall.Claude),
                     ("codex", OfficialInstall.Codex), ("copilot", OfficialInstall.Copilot), ("antigravity-update", OfficialInstall.AntigravityUpdate),
                     ("claude-update-npm", OfficialInstall.ClaudeUpdate("npm")!), ("claude-update-native", OfficialInstall.ClaudeUpdate("native")!),
                     ("claude-update-winget", OfficialInstall.ClaudeUpdate("winget")!) })
            File.WriteAllText(Path.Combine(scripts, name + ".ps1"), installer.Script);
        Check(script.Contains("--id $id --exact --source winget") && !script.Contains("--accept") && script.Contains("'GitHub.cli'") &&
            script.Contains("'OpenJS.NodeJS.LTS'") && script.Contains("'GitHub.Copilot'") && script.Contains(OfficialInstall.CopilotSdk) &&
            script.Contains("gh auth status") && !script.Contains("python") && OfficialInstall.Copilot.Confirmation.Contains("administrator approval"),
            "Copilot setup installs only missing official tools, leaves license prompts to winget, and needs no Python");
        Check(script.IndexOf(OfficialInstall.CopilotNodeCheck, StringComparison.Ordinal) < script.IndexOf("npm install", StringComparison.Ordinal),
            "Copilot setup validates the Node runtime before npm can download or execute the SDK");
        TestCopilotNodeRequirement();
        TestNodeUpdateScript();

        JsonObject unlinked = JsonNode.Parse(status.ToJsonString())!.AsObject();
        unlinked["connections"]!["clients"]!["copilotReady"] = true;
        JsonArray accounts = unlinked["accounts"]!.AsArray();
        JsonObject pending = accounts[0]!.DeepClone().AsObject();
        pending["id"] = "copilot-pending"; pending["provider"] = "copilot"; pending["error"] = "copilot_not_connected"; pending["status"] = "pending";
        accounts.Add(pending);
        handler.Status = unlinked.ToJsonString();
        await Call(window, "PollAsync");
        Check(setup.Visibility == Visibility.Collapsed && connect.Visibility == Visibility.Visible, "A completed setup without a linked account offers Connect");
        await Call(window, "ConnectCopilotAsync");
        JsonNode body = JsonNode.Parse(handler.LastBody!)!;
        Check(handler.LastPath == "/api/connections/start" && body["provider"]!.GetValue<string>() == "copilot" && body["verify"]!.GetValue<bool>() &&
            body["accountId"]!.GetValue<string>() == "copilot-pending", "Connect links the existing GitHub CLI account without a new sign-in");
        status["connections"]!["clients"]!["copilotReady"] = true;
        handler.Status = status.ToJsonString();
        await Call(window, "PollAsync");
    }

    private static void TestCopilotNodeRequirement()
    {
        string script = string.Join("\n",
            "$ErrorActionPreference = 'Stop'",
            "function global:node.exe { $global:LASTEXITCODE = $global:nodeExit; $global:nodeVersionOutput }",
            "$check = {", OfficialInstall.CopilotNodeCheck, "}",
            "$global:nodeExit = 0",
            "foreach ($candidate in @('v22.23.4', 'v22.24.0', 'v24.22.1', 'v24.23.0', 'v26.12.1', 'v26.13.0')) {",
            "  $global:nodeVersionOutput = $candidate; & $check",
            "}",
            "foreach ($candidate in @('v22.23.3', 'v24.22.0', 'v26.12.0', 'v20.99.0', 'v23.99.0', 'v25.99.0', 'v27.0.0', 'v24.22.1-rc.1', 'private diagnostic', '')) {",
            "  $global:nodeVersionOutput = $candidate; $rejected = $false",
            "  try { & $check } catch { $rejected = $_.Exception.Message -eq '" + OfficialInstall.CopilotNodeRequirement + "' }",
            "  if (-not $rejected) { throw 'Unsupported Node version was not rejected with update guidance.' }",
            "}",
            "$global:nodeVersionOutput = 'v24.22.1'; $global:nodeExit = 1; $rejected = $false",
            "try { & $check } catch { $rejected = $_.Exception.Message -eq '" + OfficialInstall.CopilotNodeRequirement + "' }",
            "if (-not $rejected) { throw 'A failed Node version probe was accepted.' }");
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-EncodedCommand");
        start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
        using var process = Process.Start(start)!;
        if (!process.WaitForExit(15000)) { process.Kill(true); throw new Exception("Node prerequisite regression timed out."); }
        Check(process.ExitCode == 0, "Copilot setup accepts patched releases and rejects old, unsupported, malformed, and failed Node probes");
    }

    /// <summary>Runs the shipped Node.js update script against synthetic winget, node, and browser commands.</summary>
    private static void TestNodeUpdateScript()
    {
        Check(OfficialInstall.NodeUpdate.Script.Contains(OfficialInstall.CopilotNodeCheck, StringComparison.Ordinal) &&
            !OfficialInstall.NodeUpdate.StartInfo().ArgumentList.Contains("Bypass") && OfficialInstall.NodeUpdate.StartInfo().ArgumentList.Contains("-NoExit") &&
            OfficialInstall.NodeUpdate.Confirmation.Contains("OpenJS.NodeJS.22", StringComparison.Ordinal) &&
            OfficialInstall.NodeUpdate.Confirmation.Contains("administrator approval", StringComparison.Ordinal),
            "The Node.js update shows its winget packages and verifies the Copilot requirement in a visible window");
        string body = OfficialInstall.NodeUpdate.Script.Replace("\n", "\n  ");
        string script = string.Join("\n",
            "$ErrorActionPreference = 'Stop'",
            "function global:winget.exe { }",
            "function global:winget { $global:wingetCalls += ,($args -join ' '); if ($args[0] -eq 'list') { $global:LASTEXITCODE = $(if ($args[2] -eq $global:installed) { 0 } else { -1978335212 }) } else { $global:LASTEXITCODE = $global:upgradeExit; $global:nodeVersionOutput = $global:afterUpgrade } }",
            "function global:node.exe { $global:LASTEXITCODE = 0; $global:nodeVersionOutput }",
            "function global:Start-Process { $global:opened += ,($args -join ' ') }",
            "function Run([string]$installed, [int]$upgradeExit, [string]$after) {",
            "  $global:installed = $installed; $global:upgradeExit = $upgradeExit; $global:afterUpgrade = $after",
            "  $global:nodeVersionOutput = 'v22.22.2'; $global:wingetCalls = @(); $global:opened = @(); $global:failure = $null",
            "  try { & {", "  " + body, "  } } catch { $global:failure = $_.Exception.Message }",
            "}",
            "Run 'OpenJS.NodeJS.22' 0 'v22.23.4'",
            "if ($failure -or $opened.Count -or ($wingetCalls | Where-Object { $_ -like 'upgrade*' }) -ne 'upgrade --id OpenJS.NodeJS.22 --exact --source winget --accept-source-agreements') { throw 'The installed version line was not upgraded.' }",
            "Run 'OpenJS.NodeJS.LTS' -1978335189 'v26.13.0'",
            "if ($failure) { throw 'A current runtime with no newer package was rejected.' }",
            "Run 'OpenJS.NodeJS.24' 1 'v24.22.0'",
            "if ($failure -notlike '*OpenJS.NodeJS.24 update did not finish*') { throw 'A failed winget upgrade was not reported.' }",
            "Run 'OpenJS.NodeJS.22' -1978335189 'v22.22.2'",
            "if ($failure -ne '" + OfficialInstall.CopilotNodeRequirement + "') { throw 'An unpatched runtime after updating was accepted.' }",
            "Run 'nvm' 0 'v22.23.4'",
            "if ($failure -notlike \"*winget doesn't manage*\" -or $opened -ne '" + OfficialInstall.NodeDownload + "' -or ($wingetCalls | Where-Object { $_ -like 'upgrade*' })) { throw 'An unmanaged runtime was changed.' }");
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-EncodedCommand");
        start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
        using var process = Process.Start(start)!;
        string error = process.StandardError.ReadToEnd();
        if (!process.WaitForExit(30000)) { process.Kill(true); throw new Exception("Node update regression timed out."); }
        Check(process.ExitCode == 0, "Node.js update upgrades only a winget-managed line, accepts a current runtime, and reports failures" +
            (process.ExitCode == 0 ? "" : ": " + error.Split('\n')[0]));
    }

    private static async Task TestProviders(AccountsWindow window, SyntheticBackend handler)
    {
        var checks = Field<Dictionary<string, CheckBox>>(window, "_providerChecks");
        Check(checks["codex"].IsChecked == true && checks["claude"].IsChecked == false && checks.Values.All(check => check.IsEnabled),
            "Provider checkboxes load the saved selection");
        checks["claude"].IsChecked = true;
        await Call(window, "SaveProvidersAsync");
        Check(handler.LastPath == "/api/providers" && JsonNode.Parse(handler.LastBody!)!["enabled"]!.AsArray().Select(value => value!.GetValue<string>())
            .SequenceEqual(new[] { "codex", "claude", "copilot" }), "A provider change saves the full selection right away");

        handler.PostStatus = HttpStatusCode.BadRequest;
        checks["claude"].IsChecked = false;
        await Call(window, "SaveProvidersAsync");
        Check(checks["claude"].IsChecked == true && Field<TextBlock>(window, "_message").Text == "Synthetic operation failure.",
            "A failed save restores the last confirmed selection");
        handler.PostStatus = HttpStatusCode.OK;

        // A slow first write must not overwrite later clicks, and a skipped middle write is never sent.
        int before = handler.PostBodies.Count;
        var slow = new TaskCompletionSource<HttpResponseMessage>();
        handler.NextPost = slow.Task;
        checks["antigravity"].IsChecked = true;
        Task first = Call(window, "SaveProvidersAsync");
        checks["copilot"].IsChecked = false;
        Task second = Call(window, "SaveProvidersAsync");
        checks["claude"].IsChecked = false;
        Task third = Call(window, "SaveProvidersAsync");
        slow.SetResult(SyntheticBackend.Json("{\"error\":\"Synthetic slow failure.\"}", HttpStatusCode.BadRequest));
        await Task.WhenAll(first, second, third);
        Check(handler.PostBodies.Count == before + 2 && JsonNode.Parse(handler.PostBodies[^1])!["enabled"]!.AsArray().Select(value => value!.GetValue<string>())
            .SequenceEqual(new[] { "codex", "antigravity" }) && checks["antigravity"].IsChecked == true && checks["copilot"].IsChecked == false &&
            checks["claude"].IsChecked == false, "Only the newest selection is sent after a slow write, and a stale failure changes nothing");
    }

    private static async Task TestNames(AccountsWindow window, SyntheticBackend handler)
    {
        var initials = Field<Dictionary<string, TextBox>>(window, "_initialsFields");
        var names = Field<Dictionary<string, TextBox>>(window, "_nameFields");
        Check(initials["antigravity-gemini"].Text == "AG" && initials["antigravity-claude-gpt"].Text == "AC" && names["antigravity-claude-gpt"].Text == "Claude and GPT",
            "Name fields start with the AG and AC defaults and a truthful combined name");
        int before = handler.PostBodies.Count;
        initials["antigravity-gemini"].Text = "A-G";
        await Call(window, "SaveNamesAsync");
        Check(handler.PostBodies.Count == before && Field<TextBlock>(window, "_message").Text.Contains("letters or digits"), "Invalid initials are rejected without a request");
        initials["antigravity-gemini"].Text = "GEM";
        names["antigravity-gemini"].Text = "Gemini Pro";
        await Call(window, "SaveNamesAsync");
        JsonNode saved = JsonNode.Parse(handler.LastBody!)!["quotaLabels"]!;
        Check(handler.LastPath == "/api/desktop" && saved["antigravity-gemini"]!["initials"]!.GetValue<string>() == "GEM" &&
            QuotaNames.For("antigravity-gemini") == new QuotaName("GEM", "Gemini Pro"), "Valid names are saved as desktop preferences and applied");
        var item = new QuotaItem { Code = "GM", Window = "5h", Provider = "antigravity" };
        Check(item.Label == "Gemini Pro 5h" && item.ShortLabel == "GEM 5h" && item.IdentityColor == "#287bc1",
            "Renamed labels never change the internal code or ring color");
        QuotaNames.Set(QuotaNames.Defaults);
        foreach (string type in QuotaNames.Types) { initials[type].Text = QuotaNames.Defaults[type].Initials; names[type].Text = QuotaNames.Defaults[type].Name; }
    }

    private static void TestProblems()
    {
        AccountStatus Account(string provider, string error, string source = "Synthetic official client")
        {
            JsonObject sample = JsonNode.Parse(Snapshot("problem"))!.AsObject();
            sample["accounts"]![0]!["provider"] = provider;
            sample["accounts"]![0]!["error"] = error;
            sample["accounts"]![0]!["source"] = source;
            return Parse(sample.ToJsonString())[0];
        }
        AccountProblem? Problem(string provider, string error, string source = "Synthetic official client") => Account(provider, error, source).Problem;
        const string cli = "Official Antigravity CLI /usage (desktop app not required)";
        const string desktop = "Official running Antigravity local service";
        foreach (string error in new[] { "sign_in_required", "local_session_unavailable", "antigravity_cli_failed" })
            Check(Problem("antigravity", error, cli)?.Action == "copy-agy", "Antigravity CLI " + error + " points to agy, never the desktop app or Sign in");
        Check(Problem("antigravity", "local_session_unavailable", desktop)?.Action == "open-desktop" &&
            Problem("antigravity", "sign_in_required", desktop)?.Action == "open-desktop", "Antigravity desktop problems open the desktop app");
        Check(Problem("antigravity", "antigravity_cli_unavailable", desktop)?.Action == "install-cli", "A missing CLI offers the confirmed installer");
        Check(Problem("codex", "sign_in_required")?.Action == "sign-in" && Problem("copilot", "local_session_unavailable")?.Action == "sign-in",
            "Official-client sign-in problems offer Sign in");
        Check(Problem("claude", "session_expired")?.Action == "sign-in", "An expired Claude session offers official sign-in");
        Check(Problem("codex", "client_not_installed")?.Action == "install-codex" && Problem("claude", "client_not_installed")?.Action == "install-claude",
            "A missing client offers its official installer instead of Sign in");
        Check(Problem("claude", "client_not_installed")!.Summary.Contains("desktop app alone isn't enough", StringComparison.Ordinal) &&
            Account("claude", "client_not_installed").Guidance.Contains("desktop app or website alone isn't enough", StringComparison.Ordinal),
            "A missing Claude Code explains that the desktop app doesn't provide the session");
        Check(OfficialInstall.Claude.Confirmation.Contains("Pro, Max, Team, or Enterprise", StringComparison.Ordinal),
            "The Claude Code install confirmation names the plans Claude Code needs");
        Check(Problem("copilot", "copilot_setup_required")?.Action == "setup-copilot" && Problem("copilot", "copilot_not_connected")?.Action == "connect-copilot" &&
            !Problem("copilot", "copilot_setup_required")!.Summary.Contains("Setup-Copilot.ps1"),
            "Copilot banners separate missing setup from an unlinked account and never point to the source script");
        Check(Problem("copilot", "copilot_node_update_required")?.Action == "update-node" &&
            Problem("copilot", "copilot_node_update_required")!.ActionLabel == "Update Node.js" &&
            Problem("copilot", "copilot_node_update_required")!.Summary.Contains("24.22.1", StringComparison.Ordinal) &&
            Account("copilot", "copilot_node_update_required").Guidance.StartsWith(OfficialInstall.CopilotNodeRequirement, StringComparison.Ordinal) &&
            Account("copilot", "copilot_node_update_required").NodeUpdateRequired && !Account("copilot", "sign_in_required").NodeUpdateRequired &&
            !Account("claude", "copilot_node_update_required").NodeUpdateRequired,
            "An unsupported Copilot Node runtime offers Update Node.js without signing in or changing other clients");
        Check(Problem("codex", "network_unavailable")?.Action == "retry" && Problem("claude", "connection_or_response_error")?.Action == "retry" &&
            Problem("codex", "schema_changed")?.Action == "check-updates" && Problem("codex", "rate_limited")?.Action is null,
            "Network, format, and cooldown problems choose matching actions");
        Check(Problem("codex", "") is null, "A healthy account has no banner");
        Check(Problem("codex", "certificate_verification_failed")?.Action is null &&
            Problem("codex", "certificate_verification_failed")!.Summary.Contains("secure connection", StringComparison.Ordinal) &&
            Account("codex", "certificate_verification_failed").Guidance.Contains("PC clock", StringComparison.Ordinal) &&
            Account("codex", "certificate_verification_failed").Guidance.Contains("last successful quota", StringComparison.Ordinal),
            "Certificate failures explain secure connection validation and retained quota without offering sign-in");
        AccountStatus saved = Account("antigravity", "schema_changed", cli);
        AccountStatus retrying = saved with { RetryState = "startup_retry" };
        Check(saved.ReportsFormatChange && !saved.AwaitingStartupRetry, "A parse failure by the current reader suggests an update");
        Check(retrying.AwaitingStartupRetry && !retrying.ReportsFormatChange && retrying.Problem?.Action is null &&
            !retrying.Guidance.Contains("update", StringComparison.OrdinalIgnoreCase) && !retrying.Problem!.Summary.Contains("update", StringComparison.OrdinalIgnoreCase),
            "A saved parse failure awaiting its startup retry neither offers nor triggers an update check");
        Check(!(Account("codex", "rate_limited") with { RetryState = "startup_retry" }).AwaitingStartupRetry,
            "The startup retry marker applies only to saved parse failures");
        Check(QuotaNames.Defaults["antigravity-gemini"] == new QuotaName("AG", "Gemini") && QuotaNames.Defaults["antigravity-claude-gpt"] == new QuotaName("AC", "Claude and GPT") &&
            QuotaNames.Defaults.Values.All(name => QuotaNames.ValidInitials(name.Initials) && QuotaNames.ValidName(name.Name)),
            "Defaults use AG and AC and fit the name limits");
    }

    private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;
    private static Task Call(object target, string name, params object[] args) => (Task)target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, args)!;
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void PressEscape(Window window) => window.RaiseEvent(
        new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, Key.Escape) { RoutedEvent = Keyboard.KeyDownEvent });
    // Drag and drop and Alt+arrow keys both call MoveRow on the unsaved draft.
    private static bool Move(AccountsWindow window, string id, int offset) =>
        (bool)window.GetType().GetMethod("MoveRow", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, new object[] { id, offset })!;
    private static T? Tagged<T>(DependencyObject node, string tag) where T : FrameworkElement
    {
        if (node is T match && Equals(match.Tag, tag)) return match;
        foreach (object child in LogicalTreeHelper.GetChildren(node))
            if (child is DependencyObject next && Tagged<T>(next, tag) is T found) return found;
        return null;
    }
}

internal sealed class SyntheticBackend : HttpMessageHandler
{
    internal string? PrepareResult { get; set; }
    internal int Requests { get; private set; }
    internal string Status { get; set; } = "{}";
    internal HttpStatusCode GetStatus { get; set; } = HttpStatusCode.OK;
    internal HttpStatusCode PostStatus { get; set; } = HttpStatusCode.OK;
    internal HttpStatusCode LayoutStatus { get; set; } = HttpStatusCode.OK;
    internal string? LastLayout { get; private set; }
    internal string? LastPath { get; private set; }
    internal string? LastBody { get; private set; }
    internal Task<HttpResponseMessage>? NextGet { get; set; }
    internal Task<HttpResponseMessage>? NextPost { get; set; }
    internal List<string> PostBodies { get; } = [];
    internal static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) => new(status)
        { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ++Requests;
        if (request.Method == HttpMethod.Get)
        {
            if (NextGet is not null) { Task<HttpResponseMessage> pending = NextGet; NextGet = null; return await pending; }
            return Json(Status, GetStatus);
        }
        LastPath = request.RequestUri!.AbsolutePath;
        LastBody = await request.Content!.ReadAsStringAsync(cancellationToken);
        PostBodies.Add(LastBody);
        if (NextPost is not null) { Task<HttpResponseMessage> pending = NextPost; NextPost = null; return await pending; }
        if (LastPath == "/api/cli-updates/prepare" && PrepareResult is not null) return Json(PrepareResult);
        if (LastPath == "/api/accounts/layout")
        {
            LastLayout = LastBody;
            if (LayoutStatus == HttpStatusCode.OK)
            {
                JsonObject snapshot = JsonNode.Parse(Status)!.AsObject();
                var accounts = snapshot["accounts"]!.AsArray().ToDictionary(account => account!["id"]!.GetValue<string>(), account => account!.DeepClone());
                string[] order = JsonNode.Parse(LastLayout)!["order"]!.AsArray().Select(id => id!.GetValue<string>()).ToArray();
                snapshot["accounts"] = new JsonArray(order.Select(id => accounts[id]).ToArray());
                Status = snapshot.ToJsonString();
            }
            return Json("{\"error\":\"Account list changed. Cancel editing and try again.\"}", LayoutStatus);
        }
        return Json("{\"error\":\"Synthetic operation failure.\"}", PostStatus);
    }
}
