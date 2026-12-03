using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ClaudePerfis;

internal sealed class LocalHistory(string original, string originalProjects)
{
    internal const string IndexDirectory = "claude-code-sessions";
    private const string AutoImportMarker = ".claude-perfis-history-v1";
    private static readonly string[] DisplayFields =
        ["sessionId", "cliSessionId", "cwd", "originCwd", "title", "createdAt", "lastActivityAt", "model", "isStarred"];

    internal static LocalHistory ForCurrentUser() => new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Claude-Data", Desktop.Family),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects"));

    internal (int Conversations, int Hierarchies) Recover(Profile profile, bool automatic = false)
    {
        if (profile.Directory is not { } destination || !ProfileStore.IsPlainDirectory(destination))
            throw new InvalidOperationException("Escolha um perfil extra para recuperar o histórico.");

        var sourceIndex = Path.Combine(original, IndexDirectory);
        var targetIndex = Path.Combine(destination, IndexDirectory);
        if (!ProfileStore.IsPlainDirectory(original) || !ProfileStore.IsPlainDirectory(sourceIndex) ||
            !ProfileStore.IsPlainDirectory(targetIndex) || !ProfileStore.IsPlainDirectory(originalProjects))
            return default;

        using var profileLock = LockClosedProfile(destination);

        var scopes = SignedInScopes(destination).Where(scope => !automatic || !File.Exists(Path.Combine(scope, AutoImportMarker))).ToArray();
        var candidates = FindSessions(sourceIndex, scopes).ToArray();

        var missing = candidates.Where(session => !Path.Exists(session.Target)).ToArray();
        var transcriptIds = missing.Select(session => session.TranscriptId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var transcripts = Children(originalProjects)
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*.jsonl"))
            .Where(file => transcriptIds.Contains(Path.GetFileNameWithoutExtension(file)) && IsPlainFile(file))
            .ToLookup(file => Path.GetFileNameWithoutExtension(file), StringComparer.OrdinalIgnoreCase);

        var recovered = 0;
        string? targetProjects = null;
        foreach (var session in missing)
        {
            var matches = transcripts[session.TranscriptId].Take(2).ToArray();
            if (matches.Length != 1)
                continue;

            var transcript = matches[0];
            targetProjects ??= EnsureDirectory(EnsureDirectory(destination, "code-config"), "projects");
            var project = EnsureDirectory(targetProjects, Path.GetFileName(Path.GetDirectoryName(transcript)!));
            if (!CopyFile(transcript, Path.Combine(project, Path.GetFileName(transcript))) ||
                !CopySupportFiles(transcript, project))
                continue;

            if (WriteNew(session.Target, stream => JsonSerializer.Serialize(stream, session.Record)))
                recovered++;
        }
        var hierarchies = RestoreHierarchy(destination, candidates);
        if (automatic)
            foreach (var scope in scopes)
                WriteNew(Path.Combine(scope, AutoImportMarker), _ => { });
        return (recovered, hierarchies);
    }

    internal static string[] SignedInScopes(string directory)
    {
        var index = Path.Combine(directory, IndexDirectory);
        return !ProfileStore.IsPlainDirectory(index) ? [] : Children(index).Where(IsScope)
            .SelectMany(account => Children(account).Where(IsScope))
            .Where(scope => File.Exists(Path.Combine(scope, "scheduled-tasks.json")) || Directory.EnumerateFiles(scope, "local_*.json").Any())
            .ToArray();
    }

    internal bool HasPendingHistory(Profile profile) => profile.Directory is { } directory
        && SignedInScopes(directory).Any(scope => !File.Exists(Path.Combine(scope, AutoImportMarker))
            && FindSessions(Path.Combine(original, IndexDirectory), [scope]).Any());

    internal static bool HasLocalWork(string directory) => SignedInScopes(directory)
        .Any(scope => Directory.EnumerateFiles(scope, "local_*.json").Any())
        || ProfileStore.IsPlainDirectory(Path.Combine(directory, "local-agent-mode-sessions"))
        && Directory.EnumerateDirectories(Path.Combine(directory, "local-agent-mode-sessions"))
            .SelectMany(account => Children(account))
            .Any(scope => Directory.EnumerateFiles(scope, "local_*.json").Any());

    private static FileStream LockClosedProfile(string destination)
    {
        var path = Path.Combine(destination, "lockfile");
        if (Path.Exists(path) && !IsPlainFile(path))
            throw new IOException("O bloqueio do perfil precisa ser um arquivo local.");
        try
        {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException error) when (IsSharingError(error))
        {
            throw new ProfileInUseException(error);
        }
    }

    internal static bool IsInUse(string directory)
    {
        var path = Path.Combine(directory, "lockfile");
        try
        {
            using var handle = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return false;
        }
        catch (FileNotFoundException) { return false; }
        catch (IOException error) when (IsSharingError(error)) { return true; }
    }

    private static bool IsSharingError(IOException error) => (error.HResult & 0xffff) is 32 or 33;

    internal sealed class ProfileInUseException(IOException cause)
        : InvalidOperationException("O Claude Desktop ainda está usando este perfil.", cause);

    private static int RestoreHierarchy(string destination, Session[] sessions)
    {
        var existing = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        foreach (var session in sessions)
        {
            if (Path.Exists(session.Target) && IsPlainFile(session.Target) &&
                ReadRecord(session.Target) is { } current &&
                GetText(current, "sessionId") == Path.GetFileNameWithoutExtension(session.Target) &&
                GetText(current, "cliSessionId") == session.TranscriptId)
                existing.Add(session.Target, current);
        }

        string? backups = null;
        var restored = 0;
        foreach (var session in sessions)
        {
            if (!existing.TryGetValue(session.Target, out var current))
                continue;

            var scope = Path.GetDirectoryName(session.Target)!;
            bool HasSession(string? id) => id is not null && id.StartsWith("local_", StringComparison.Ordinal)
                && Guid.TryParseExact(id[6..], "D", out _)
                && !id.Equals(Path.GetFileNameWithoutExtension(session.Target), StringComparison.OrdinalIgnoreCase)
                && existing.ContainsKey(Path.Combine(scope, id + ".json"));

            var changed = false;
            if (current["spawnedFrom"] is null && !current.ContainsKey("lineageDetached") &&
                session.Source["spawnedFrom"] is JsonObject parent && HasSession(GetText(parent, "sessionId")))
            {
                current["spawnedFrom"] = CopyScalars(parent, ["sessionId", "taskId", "title", "sideSession", "sharedFolder", "name", "userFork", "btw"]);
                if (session.Source["lineageDetached"] is JsonValue detached && detached.TryGetValue<bool>(out _))
                    current["lineageDetached"] = detached.DeepClone();
                changed = true;
            }
            if (current["forkedFromSessionId"] is null && !current.ContainsKey("lineageDetached") &&
                HasSession(GetText(session.Source, "forkedFromSessionId")))
            {
                current["forkedFromSessionId"] = GetText(session.Source, "forkedFromSessionId");
                changed = true;
            }
            if (changed && current["startChain"] is null && session.Source["startChain"] is JsonObject chain &&
                HasSession(GetText(chain, "firstSessionId")))
                current["startChain"] = CopyScalars(chain, ["firstSessionId", "depth"]);

            if (changed)
            {
                backups ??= EnsureDirectory(EnsureDirectory(destination, "recovery-backups"), Guid.NewGuid().ToString("N"));
                var accountBackup = EnsureDirectory(backups, Path.GetFileName(Path.GetDirectoryName(scope)!));
                var backup = Path.Combine(EnsureDirectory(accountBackup, Path.GetFileName(scope)), Path.GetFileName(session.Target));
                ReplaceRecord(session.Target, backup, current);
                restored++;
            }
        }
        return restored;
    }

    private static IEnumerable<Session> FindSessions(string sourceIndex, IEnumerable<string> scopes)
    {
        if (!ProfileStore.IsPlainDirectory(sourceIndex))
            yield break;

        foreach (var organization in scopes)
        {
            var sourceAccount = Path.Combine(sourceIndex, Path.GetFileName(Path.GetDirectoryName(organization)!));
            if (!ProfileStore.IsPlainDirectory(sourceAccount))
                continue;
            var source = Path.Combine(sourceAccount, Path.GetFileName(organization));
            if (!ProfileStore.IsPlainDirectory(source))
                continue;

            foreach (var file in Directory.EnumerateFiles(source, "local_*.json").Where(IsPlainFile))
            {
                var target = Path.Combine(organization, Path.GetFileName(file));
                if (ReadSession(file, target) is { } session)
                    yield return session;
            }
        }
    }

    private static Session? ReadSession(string file, string target)
    {
        var id = Path.GetFileNameWithoutExtension(file);
        if (!id.StartsWith("local_", StringComparison.Ordinal) || !Guid.TryParseExact(id[6..], "D", out _))
            return null;

        if (ReadRecord(file) is not { } source || GetText(source, "sessionId") != id
                || GetText(source, "cliSessionId") is not { } transcriptId || !Guid.TryParseExact(transcriptId, "D", out _)
                || GetText(source, "cwd") is not { } cwd || !Path.IsPathFullyQualified(cwd)
                || GetText(source, "originCwd") != cwd || source["sshConfig"] is not null
                || source["isArchived"] is not JsonValue archived || !archived.TryGetValue<bool>(out var isArchived) || isArchived)
            return null;

        // Restore a local conversation without carrying permissions, pending work, or remote-control identity.
        var record = CopyScalars(source, DisplayFields);
        record["isArchived"] = false;
        record["permissionMode"] = "default";
        record["remoteControlUserEnabled"] = false;
        return new Session(target, transcriptId, record, source);
    }

    private static JsonObject? ReadRecord(string path)
    {
        if (new FileInfo(path).Length > 4 * 1024 * 1024)
            return null;
        try
        {
            using var content = File.OpenRead(path);
            return JsonNode.Parse(content) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonObject CopyScalars(JsonObject source, string[] fields)
    {
        var target = new JsonObject();
        foreach (var field in fields)
            if (source[field] is JsonValue value)
                target[field] = value.DeepClone();
        return target;
    }

    private static void ReplaceRecord(string target, string backup, JsonObject record)
    {
        var temporary = target + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                JsonSerializer.Serialize(output, record);
            File.Replace(temporary, target, backup);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static bool CopySupportFiles(string transcript, string destinationProject)
    {
        var source = Path.ChangeExtension(transcript, null);
        if (!ProfileStore.IsPlainDirectory(source))
            return true;

        foreach (var name in new[] { "subagents", "tool-results" })
        {
            var folder = Path.Combine(source, name);
            if (!ProfileStore.IsPlainDirectory(folder))
                continue;

            var destination = EnsureDirectory(destinationProject, Path.GetFileName(source));
            if (!CopyTree(folder, EnsureDirectory(destination, name)))
                return false;
        }
        return true;
    }

    private static bool CopyTree(string source, string destination)
    {
        return Directory.EnumerateFiles(source).Where(IsPlainFile)
            .All(file => CopyFile(file, Path.Combine(destination, Path.GetFileName(file))))
            && Children(source).All(child => CopyTree(child, EnsureDirectory(destination, Path.GetFileName(child))));
    }

    private static bool CopyFile(string from, string to)
    {
        if (Path.Exists(to))
        {
            if (!IsPlainFile(to) || new FileInfo(from).Length != new FileInfo(to).Length)
                return false;
            using var original = File.OpenRead(from);
            using var copy = File.OpenRead(to);
            return SHA256.HashData(original).SequenceEqual(SHA256.HashData(copy));
        }
        return WriteNew(to, output =>
        {
            using var input = File.OpenRead(from);
            input.CopyTo(output);
        });
    }

    private static bool WriteNew(string target, Action<Stream> write)
    {
        var temporary = target + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                write(output);
            File.Move(temporary, target, overwrite: false);
            return true;
        }
        catch (IOException) when (Path.Exists(target))
        {
            return false;
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static string EnsureDirectory(string parent, string name)
    {
        var path = Path.Combine(parent, name);
        Directory.CreateDirectory(path);
        return ProfileStore.IsPlainDirectory(path) ? path : throw new IOException("A pasta de histórico precisa ser local.");
    }

    private static string? GetText(JsonObject data, string key) =>
        data[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static IEnumerable<string> Children(string folder) =>
        Directory.EnumerateDirectories(folder).Where(ProfileStore.IsPlainDirectory);

    private static bool IsScope(string path) => Guid.TryParseExact(Path.GetFileName(path), "D", out _);

    private static bool IsPlainFile(string path) =>
        (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0;

    private sealed record Session(string Target, string TranscriptId, JsonObject Record, JsonObject Source);
}
