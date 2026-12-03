using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Windows.Management.Deployment;

namespace ClaudePerfis;

internal sealed record Profile(string Name, string? Directory)
{
    public bool IsPrimary => Directory is null;
    public string Description => IsPrimary ? "Conta já usada neste computador" : "Sessão própria do Claude Desktop";
}

internal sealed class ProfileStore(string roaming)
{
    internal const string Prefix = "ClaudePerfis-";
    internal static readonly Profile Primary = new("Principal", null);

    internal IReadOnlyList<Profile> List() => new[] { Primary }
        .Concat(Directory.EnumerateDirectories(roaming, Prefix + "*")
            .Where(path => IsPlainDirectory(path) && IsValidName(Path.GetFileName(path)[Prefix.Length..]))
            .Select(path => new Profile(Path.GetFileName(path)[Prefix.Length..], path))
            .OrderBy(profile => profile.Name, StringComparer.CurrentCultureIgnoreCase))
        .ToArray();

    internal Profile Create(string name)
    {
        name = name.Trim().Normalize();
        if (!IsValidName(name))
            throw new ArgumentException("Use de 1 a 48 letras, números, espaços, hífens ou sublinhados. Principal é reservado.");

        var path = Path.Combine(roaming, Prefix + name);
        var result = CreateDirectory(path, IntPtr.Zero);
        if (!result)
        {
            if (Marshal.GetLastWin32Error() == 183)
                throw new IOException("Já existe um perfil com esse nome.");
            throw new IOException("Não foi possível criar a pasta do perfil.");
        }
        return new Profile(name, path);
    }

    internal static bool IsPlainDirectory(string path) => Directory.Exists(path)
        && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;

    private static bool IsValidName(string name) => name.Length is > 0 and <= 48
        && char.IsLetterOrDigit(name[0]) && name.Trim() == name
        && !name.Equals(Primary.Name, StringComparison.OrdinalIgnoreCase)
        && name.All(character => char.IsLetterOrDigit(character) || character is ' ' or '-' or '_');

    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectory(string name, IntPtr securityAttributes);
}

internal static class Desktop
{
    internal const string Family = "Claude_pzs8sxrjxfjjc";
    internal const string LinkHandler = "AIBrain.ClaudePerfis.Url";

    internal static void Open(Profile profile, string? link)
    {
        var firstLogin = profile.Directory is { } directory && link is null &&
            !LocalHistory.IsInUse(directory) && LocalHistory.SignedInScopes(directory).Length == 0;
        if (!profile.IsPrimary)
            AutomaticHistory.Prepare(profile, LocalHistory.ForCurrentUser());

        using var process = Start(profile, link);
        if (!profile.IsPrimary)
            AutomaticHistory.StartWatcher(profile, process, firstLogin);
    }

    internal static Process Start(Profile profile, string? link) => Process.Start(BuildStart(FindExecutable(), profile, link))
        ?? throw new InvalidOperationException("Não foi possível iniciar o Claude Desktop.");

    internal static string FindExecutable()
    {
        var executables = new PackageManager().FindPackagesForUser(string.Empty, Family)
            .Where(package => !package.IsResourcePackage && !package.IsFramework)
            .OrderByDescending(package => package.Id.Version.Major)
            .ThenByDescending(package => package.Id.Version.Minor)
            .ThenByDescending(package => package.Id.Version.Build)
            .ThenByDescending(package => package.Id.Version.Revision)
            .Select(package => Path.Combine(package.InstalledPath, "app", "Claude.exe"));

        return executables.FirstOrDefault(File.Exists)
            ?? throw new InvalidOperationException("Instale o Claude Desktop oficial para Windows e abra este aplicativo novamente.");
    }

    internal static ProcessStartInfo BuildStart(string executable, Profile profile, string? link)
    {
        if (link is not null && !IsValidLink(link))
            throw new ArgumentException("O Windows enviou um link que o Claude Perfis não reconhece.");

        var start = new ProcessStartInfo(executable) { UseShellExecute = false };
        if (profile.Directory is { } directory)
        {
            if (!ProfileStore.IsPlainDirectory(directory))
                throw new IOException("A pasta do perfil não está disponível.");

            var code = Path.Combine(directory, "code-config");
            Directory.CreateDirectory(code);
            if (!ProfileStore.IsPlainDirectory(code))
                throw new IOException("O Claude Code precisa de uma pasta de configuração local neste perfil.");

            start.ArgumentList.Add($"--user-data-dir={directory}");
            start.Environment["CLAUDE_CONFIG_DIR"] = code;
            start.Environment.Remove("ANTHROPIC_API_KEY");
            start.Environment.Remove("ANTHROPIC_AUTH_TOKEN");
            start.Environment.Remove("CLAUDE_CODE_OAUTH_TOKEN");
        }

        if (link is not null)
        {
            start.ArgumentList.Add("--");
            start.ArgumentList.Add(link);
        }
        return start;
    }

    internal static bool IsValidLink(string link)
    {
        if (link.Length > 16384 || !link.StartsWith("claude://", StringComparison.OrdinalIgnoreCase)
            || link.Any(character => char.IsWhiteSpace(character) || char.IsControl(character) || character is '\\' or '"')
            || !Uri.TryCreate(link, UriKind.Absolute, out var uri))
            return false;

        return uri.HostNameType == UriHostNameType.Dns && uri.IsDefaultPort && uri.UserInfo.Length == 0;
    }

    internal static bool OwnsLinks()
    {
        const uint isProtocol = 0x1000;
        const uint progId = 20;
        uint size = 256;
        var output = new StringBuilder((int)size);
        return AssocQueryString(isProtocol, progId, "claude", null, output, ref size) == 0
            && string.Equals(output.ToString(), LinkHandler, StringComparison.OrdinalIgnoreCase);
    }

    internal static void OpenLinkSettings() => Process.Start(new ProcessStartInfo(
        "ms-settings:defaultapps?registeredAppUser=Claude%20Perfis") { UseShellExecute = true });

    [DllImport("shlwapi.dll", EntryPoint = "AssocQueryStringW", CharSet = CharSet.Unicode)]
    private static extern int AssocQueryString(uint flags, uint kind, string association,
        string? extra, StringBuilder output, ref uint size);
}
