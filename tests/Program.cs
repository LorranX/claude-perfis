using ClaudePerfis;
using System.Text.Json;
using System.Text.Json.Nodes;

var roaming = Path.Combine(Path.GetTempPath(), $"ClaudePerfisTest-{Guid.NewGuid():N}");
Directory.CreateDirectory(roaming);
try
{
    // The second directory mimics an existing profile from the previous launcher.
    Directory.CreateDirectory(Path.Combine(roaming, "ClaudePerfis-Conta 2"));
    var store = new ProfileStore(roaming);
    var third = store.Create("Projeto São Paulo");
    var profiles = store.List();
    Check(profiles.Select(p => p.Name).SequenceEqual(["Principal", "Conta 2", third.Name]), "reads existing/new profiles");
    Check(Rejects(() => store.Create("conta 2")), "blocks duplicate names on Windows");
    Check(Rejects(() => store.Create("../Principal")), "rejects invalid names");

    var executable = Desktop.FindExecutable();
    const string callback = "claude://claude.ai/magic-link?test=one%20two&state=lab#synthetic:data";
    var launch = Desktop.BuildStart(executable, third, callback);
    Check(launch.ArgumentList.SequenceEqual([$"--user-data-dir={third.Directory}", "--", callback]), "keeps path and URI in separate arguments");
    Check(launch.Environment["CLAUDE_CONFIG_DIR"] == Path.Combine(third.Directory!, "code-config"), "assigns per-profile Code directory");
    var primary = Desktop.BuildStart(executable, ProfileStore.Primary, callback);
    Check(primary.ArgumentList.SequenceEqual(["--", callback]), "uses existing default profile for Principal");
    Check(Desktop.BuildStart(executable, profiles[1], null).ArgumentList.Single() == $"--user-data-dir={profiles[1].Directory}", "regular launch uses the selected profile");
    Check(!Desktop.IsValidLink("https://claude.ai/") && !Desktop.IsValidLink("claude://claude.ai/\" --startup"), "rejects malformed links");
    Console.WriteLine($"Discovered installed package: {Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(executable)))}");
    CheckLocalHistory(roaming, third);
    CheckAutomaticHistory(roaming);
}
finally
{
    Directory.Delete(roaming, recursive: true);
}

static void Check(bool passed, string description)
{
    if (!passed)
        throw new InvalidOperationException(description);
    Console.WriteLine($"PASS {description}");
}

static bool Rejects(Action operation)
{
    try { operation(); return false; }
    catch (Exception error) when (error is IOException or ArgumentException) { return true; }
}

static void CheckLocalHistory(string lab, Profile destination)
{
    var original = Directory.CreateDirectory(Path.Combine(lab, "original")).FullName;
    var originalProjects = Directory.CreateDirectory(Path.Combine(lab, "original-projects")).FullName;
    var account = Guid.NewGuid().ToString();
    var organization = Guid.NewGuid().ToString();
    var originalScope = Directory.CreateDirectory(Path.Combine(original, "claude-code-sessions", account, organization)).FullName;
    var otherOrg = Directory.CreateDirectory(Path.Combine(original, "claude-code-sessions", account, Guid.NewGuid().ToString())).FullName;
    var otherAccount = Directory.CreateDirectory(Path.Combine(original, "claude-code-sessions", Guid.NewGuid().ToString(), organization)).FullName;
    var profileScope = Directory.CreateDirectory(Path.Combine(destination.Directory!, "claude-code-sessions", account, organization)).FullName;
    File.WriteAllText(Path.Combine(profileScope, "scheduled-tasks.json"), "[]");
    var project = Directory.CreateDirectory(Path.Combine(originalProjects, "C--Project Aliases")).FullName;
    var active = MakeSession(originalScope, project, false);
    var support = Directory.CreateDirectory(Path.Combine(project, Path.GetFileNameWithoutExtension(active.Transcript), "tool-results"));
    File.WriteAllText(Path.Combine(support.FullName, "fixture.txt"), "saved tool result");
    var archived = MakeSession(originalScope, project, true);
    var conflict = MakeSession(originalScope, project, false);
    var missing = MakeSession(originalScope, project, false, false);
    var otherOrgRecord = MakeSession(otherOrg, project, false);
    var otherAccountRecord = MakeSession(otherAccount, project, false);
    var existing = Path.Combine(profileScope, conflict.Name);
    File.WriteAllText(existing, "profile-owned metadata");

    var history = new LocalHistory(original, originalProjects);
    Check(history.Recover(destination) == (1, 0), "copies only missing active records from the identical account and organization");
    Check(File.ReadAllText(existing) == "profile-owned metadata", "does not overwrite a session in the destination");
    Check(new[] { archived, missing, otherOrgRecord, otherAccountRecord }.All(session => !File.Exists(Path.Combine(profileScope, session.Name))),
        "does not import archived, incomplete, or other-account sessions");
    var targetTranscript = Path.Combine(destination.Directory!, "code-config", "projects", Path.GetFileName(project), active.Transcript);
    Check(File.ReadAllText(targetTranscript) == File.ReadAllText(Path.Combine(project, active.Transcript)), "preserves the local transcript");
    Check(File.ReadAllText(Path.Combine(Path.ChangeExtension(targetTranscript, null), "tool-results", "fixture.txt")) == "saved tool result",
        "preserves saved tool results referenced by the transcript");
    using var restored = JsonDocument.Parse(File.ReadAllText(Path.Combine(profileScope, active.Name)));
    Check(!restored.RootElement.GetProperty("remoteControlUserEnabled").GetBoolean()
        && !restored.RootElement.TryGetProperty("bridgeSessionIds", out _)
        && !restored.RootElement.TryGetProperty("alwaysAllowedReasons", out _)
        && !restored.RootElement.TryGetProperty("pendingSystemReminder", out _), "does not replay bridge state, approvals, or pending work");
    using var originalRecord = JsonDocument.Parse(File.ReadAllText(Path.Combine(originalScope, active.Name)));
    Check(originalRecord.RootElement.GetProperty("remoteControlUserEnabled").GetBoolean(), "leaves the original session intact");
    var child = MakeSession(originalScope, project, false);
    var detached = MakeSession(originalScope, project, false);
    var foreign = MakeSession(originalScope, project, false);
    var fresh = MakeSession(originalScope, project, false);
    SetParent(child.Name, active.Name);
    SetParent(detached.Name, active.Name);
    SetParent(foreign.Name, otherOrgRecord.Name);
    SetParent(fresh.Name, child.Name);
    foreach (var item in new[] { child, detached })
    {
        var session = JsonNode.Parse(File.ReadAllText(Path.Combine(originalScope, item.Name)))!.AsObject();
        session.Remove("spawnedFrom");
        session.Remove("startChain");
        session["title"] = "Edited in the destination";
        if (item == detached)
            session["lineageDetached"] = true;
        File.WriteAllText(Path.Combine(profileScope, item.Name), session.ToJsonString());
    }

    using (File.Open(Path.Combine(destination.Directory!, "lockfile"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        try { history.Recover(destination); throw new Exception("recovery must not write while Claude holds its lock"); }
        catch (InvalidOperationException) { Console.WriteLine("PASS refuses to change the index while the profile is running"); }
    }
    Check(history.Recover(destination) == (2, 2), "restores both existing and newly imported session hierarchies");
    var patched = JsonNode.Parse(File.ReadAllText(Path.Combine(profileScope, child.Name)))!;
    Check(patched["spawnedFrom"]?["sessionId"]?.GetValue<string>() == Path.GetFileNameWithoutExtension(active.Name)
        && patched["startChain"]?["depth"]?.GetValue<int>() == 1
        && patched["spawnedFrom"]?["wakeParent"] is null
        && patched["title"]?.GetValue<string>() == "Edited in the destination", "adds verified lineage while preserving destination metadata and omitting wake state");
    var detachedRecord = JsonNode.Parse(File.ReadAllText(Path.Combine(profileScope, detached.Name)))!;
    var foreignRecord = JsonNode.Parse(File.ReadAllText(Path.Combine(profileScope, foreign.Name)))!;
    var freshRecord = JsonNode.Parse(File.ReadAllText(Path.Combine(profileScope, fresh.Name)))!;
    Check(detachedRecord["spawnedFrom"] is null && foreignRecord["spawnedFrom"] is null, "preserves detach and rejects an out-of-scope parent");
    Check(freshRecord["spawnedFrom"]?["sessionId"]?.GetValue<string>() == Path.GetFileNameWithoutExtension(child.Name), "preserves multi-level parent references");
    var backupPath = Directory.EnumerateFiles(Path.Combine(destination.Directory!, "recovery-backups"), child.Name, SearchOption.AllDirectories).Single();
    Check(JsonNode.Parse(File.ReadAllText(backupPath))!["spawnedFrom"] is null, "backs up the prior record");
    Check(history.Recover(destination) == (0, 0), "can repeat recovery without duplicate conversations or links");

    void SetParent(string file, string parent)
    {
        var path = Path.Combine(originalScope, file);
        var record = JsonNode.Parse(File.ReadAllText(path))!;
        var parentId = Path.GetFileNameWithoutExtension(parent);
        record["spawnedFrom"] = JsonSerializer.SerializeToNode(new { sessionId = parentId, sideSession = true, wakeParent = true });
        record["startChain"] = JsonSerializer.SerializeToNode(new { firstSessionId = parentId, depth = 1 });
        File.WriteAllText(path, record.ToJsonString());
    }
}

static (string Name, string Transcript) MakeSession(string scope, string project, bool archived, bool hasTranscript = true)
{
    var session = $"local_{Guid.NewGuid():D}";
    var cli = Guid.NewGuid().ToString();
    var name = session + ".json";
    File.WriteAllText(Path.Combine(scope, name), JsonSerializer.Serialize(new
    {
        sessionId = session, cliSessionId = cli, cwd = @"C:\Project Aliases", originCwd = @"C:\Project Aliases",
        title = "Laboratório", isArchived = archived, remoteControlUserEnabled = true,
        bridgeSessionIds = new[] { "remote-test" }, alwaysAllowedReasons = new[] { "fixture" },
        pendingSystemReminder = "do not copy"
    }));
    var transcript = cli + ".jsonl";
    if (hasTranscript)
        File.WriteAllText(Path.Combine(project, transcript), "{\"type\":\"fixture\"}\n");
    return (name, transcript);
}

static void CheckAutomaticHistory(string lab)
{
    var store = new ProfileStore(lab);
    var profile = store.Create("Primeiro login");
    var directory = profile.Directory!;
    var account = Guid.NewGuid().ToString();
    var org = Guid.NewGuid().ToString();
    var original = Directory.CreateDirectory(Path.Combine(lab, "auto-original")).FullName;
    var projects = Directory.CreateDirectory(Path.Combine(lab, "auto-projects")).FullName;
    var originalScope = Directory.CreateDirectory(Path.Combine(original, LocalHistory.IndexDirectory, account, org)).FullName;
    var project = Directory.CreateDirectory(Path.Combine(projects, "C--First Login")).FullName;
    var first = MakeSession(originalScope, project, false);
    var history = new LocalHistory(original, projects);
    var canClose = 0;
    var reopen = 0;
    bool Close() { canClose++; return true; }
    void Reopen() => reopen++;
    Check(!AutomaticHistory.FinishFirstLogin(profile, history, Close, Reopen) && canClose == 0 && reopen == 0,
        "does nothing before the profile reveals its signed-in account and organization");
    var scope = Directory.CreateDirectory(Path.Combine(directory, LocalHistory.IndexDirectory, account, org)).FullName;
    Check(!history.HasPendingHistory(profile), "a bare directory is not a sign-in signal");
    File.WriteAllText(Path.Combine(scope, "scheduled-tasks.json"), "[]");
    Check(!AutomaticHistory.FinishFirstLogin(profile, history, () => false, Reopen) && !File.Exists(Path.Combine(scope, first.Name)),
        "does not write or reopen if the first-login window cannot exit gracefully");
    using (File.Open(Path.Combine(directory, "lockfile"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
    {
        AutomaticHistory.Prepare(profile, history);
        Check(!File.Exists(Path.Combine(scope, first.Name)) && history.HasPendingHistory(profile), "defers an already open profile without marking it complete");
    }
    Check(AutomaticHistory.FinishFirstLogin(profile, history, Close, Reopen) && canClose == 1 && reopen == 1
        && File.Exists(Path.Combine(scope, first.Name)), "first login automatically imports before reopening the same profile");
    File.Delete(Path.Combine(scope, first.Name));
    AutomaticHistory.Prepare(profile, history);
    Check(!history.HasPendingHistory(profile) && !File.Exists(Path.Combine(scope, first.Name)), "does not resurrect a conversation intentionally removed after first recovery");

    var busy = store.Create("Perfil com trabalho");
    var busyScope = Directory.CreateDirectory(Path.Combine(busy.Directory!, LocalHistory.IndexDirectory, account, org)).FullName;
    MakeSession(busyScope, project, false, false);
    Check(!AutomaticHistory.FinishFirstLogin(busy, history, Close, Reopen) && canClose == 1, "does not close a profile containing local work");
    AutomaticHistory.Prepare(busy, history);
    Check(File.Exists(Path.Combine(busyScope, first.Name)), "imports automatically before a later normal launch of a signed-in profile");
}
