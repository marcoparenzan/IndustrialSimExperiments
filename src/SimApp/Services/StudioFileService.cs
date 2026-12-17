using System.Collections.Concurrent;
using System.Net;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Xml;
using MatSharpLib.Lexing;
using MatSharpLib.Parsing;

namespace SimApp.Services;

public sealed record FileDiagnostic(string Path, int? Line, int? Column, string Message);
public sealed record StudioFile(string Path, long Size);
public sealed record FileSaveResult(bool Saved, bool Reloaded, IReadOnlyList<FileDiagnostic> Errors);

/// <summary>Edits existing UTF-8 ops files only. Scripts are parsed, never executed for validation.
/// Reparse points are rejected (including links which happen to target inside ops).
/// This is not a sandbox against a privileged local process racing filesystem operations.</summary>
public sealed class StudioFileService
{
    public const int MaximumBytes = 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase) { ".m", ".json", ".svg", ".md" };
    private readonly string root;
    private readonly Func<CancellationToken, Task> reload;
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly SemaphoreSlim gate;
    public bool CanEdit { get; }

    // Register scoped: retain the initial request's permission for the interactive circuit;
    // IHttpContextAccessor.HttpContext need not exist during later circuit events.
    public StudioFileService(StudioRuntime runtime, IConfiguration configuration, IHttpContextAccessor accessor)
        : this(runtime.OpsRoot, EditingAllowed(accessor.HttpContext, configuration), token => runtime.Host.ReloadAsync(token)) { }

    public StudioFileService(string opsRoot, bool canEdit, Func<CancellationToken, Task> reload)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(opsRoot));
        this.reload = reload;
        gate = Gates.GetOrAdd(root, _ => new(1, 1));
        CanEdit = canEdit;
        CheckLinks(root);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
    }

    public static bool EditingAllowed(HttpContext? context, IConfiguration configuration)
    {
        if (configuration.GetValue<bool>("Ops:AllowRemoteEditing")) return true;
        if (context is null || !Loopback(context.Connection.RemoteIpAddress) || !Loopback(context.Connection.LocalIpAddress)) return false;
        // If explicitly configured, reject wildcard/LAN listeners, even for a local caller.
        var urls = configuration["urls"] ?? configuration["ASPNETCORE_URLS"];
        return string.IsNullOrWhiteSpace(urls) || urls.Split(';', StringSplitOptions.RemoveEmptyEntries).All(url =>
            Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                || IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip) && Loopback(ip)));
    }
    private static bool Loopback(IPAddress? ip) => ip is not null && IPAddress.IsLoopback(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip);
    private void DemandAccess() { if (!CanEdit) throw new SecurityException("File editing and script reloading are disabled for non-loopback requests."); }

    public IReadOnlyList<StudioFile> List(string machine)
    {
        DemandAccess();
        if (string.IsNullOrWhiteSpace(machine) || machine.IndexOfAny(['/', '\\', ':']) >= 0 || machine is "." or "..")
            throw new SecurityException("Invalid machine name.");
        var result = new List<StudioFile>();
        Walk(Path.Combine(root, "machines", machine.ToLowerInvariant()));
        // ScriptedMachine currently loads all component folders, not a dependency manifest.
        Walk(Path.Combine(root, "components"));
        Walk(Path.Combine(root, "scenarios", machine.ToLowerInvariant()));
        return result.OrderBy(file => file.Path, StringComparer.Ordinal).ToArray();
        void Walk(string directory)
        {
            CheckLinks(directory);
            if (!Directory.Exists(directory)) return;
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            {
                if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0) continue;
                if (Directory.Exists(entry)) Walk(entry);
                else if (Extensions.Contains(Path.GetExtension(entry)))
                {
                    var relative = Path.GetRelativePath(root, entry).Replace('\\', '/');
                    CheckLinks(entry);
                    result.Add(new(relative, new FileInfo(entry).Length));
                }
            }
        }
    }

    public async Task<string> OpenAsync(string path, CancellationToken cancellationToken = default)
    {
        DemandAccess();
        var resolved = Resolve(path);
        await using var stream = new FileStream(resolved, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, true);
        if (stream.Length > MaximumBytes) throw new InvalidDataException($"File exceeds {MaximumBytes} bytes.");
        using var buffer = new MemoryStream();
        var bytes = new byte[8192];
        int count;
        while ((count = await stream.ReadAsync(bytes, cancellationToken)) > 0)
        {
            if (buffer.Length + count > MaximumBytes) throw new InvalidDataException($"File exceeds {MaximumBytes} bytes.");
            buffer.Write(bytes, 0, count);
        }
        var text = Utf8.GetString(buffer.ToArray());
        return text.TrimStart('\uFEFF');
    }

    public IReadOnlyList<FileDiagnostic> Validate(string path, string text)
    {
        DemandAccess();
        Resolve(path);
        if (Utf8.GetByteCount(text) > MaximumBytes) return [new(path, null, null, $"Content exceeds {MaximumBytes} UTF-8 bytes.")];
        try
        {
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".m": Parser.Parse(text, path); break;
                case ".json": using (JsonDocument.Parse(text)) { } break;
                case ".svg":
                    using (var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                        while (reader.Read()) { }
                    break;
            }
            return [];
        }
        catch (MatSyntaxError ex) { return [new(path, ex.Line, null, ex.Message)]; }
        catch (JsonException ex) { return [new(path, checked((int)(ex.LineNumber ?? 0) + 1), checked((int)(ex.BytePositionInLine ?? 0) + 1), ex.Message)]; }
        catch (XmlException ex) { return [new(path, ex.LineNumber, ex.LinePosition, ex.Message)]; }
    }

    public async Task<FileSaveResult> SaveAsync(string path, string text, CancellationToken cancellationToken = default)
    {
        DemandAccess();
        await gate.WaitAsync(cancellationToken);
        string? temporary = null;
        try
        {
            var errors = Validate(path, text);
            if (errors.Count != 0) return new(false, false, errors);
            var destination = Resolve(path);
            temporary = Path.Combine(Path.GetDirectoryName(destination)!, $".sim-{Guid.NewGuid():N}.tmp");
            CheckLinks(temporary);
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true))
            {
                await stream.WriteAsync(Utf8.GetBytes(text), cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            // Recheck after awaits: a previously approved path is never cached for mutation.
            destination = Resolve(path);
            CheckLinks(temporary);
            File.Move(temporary, destination, overwrite: true);
            temporary = null;
            try { await reload(cancellationToken); return new(true, true, []); }
            catch (Exception ex) { return new(true, false, [new(path, null, null, $"Saved, but reload failed: {ex.Message}")]); }
        }
        finally
        {
            try { if (temporary is not null) { CheckLinks(temporary); File.Delete(temporary); } }
            finally { gate.Release(); }
        }
    }

    public async Task ReloadAsync(CancellationToken cancellationToken = default)
    {
        DemandAccess();
        await gate.WaitAsync(cancellationToken);
        try { CheckLinks(root); await reload(cancellationToken); }
        finally { gate.Release(); }
    }

    private string Resolve(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var normal = path.Replace('\\', '/');
        if (Path.IsPathRooted(normal) || normal.StartsWith('/') || normal.Contains(':') || normal.Contains('\0')
            || normal.Split('/').Any(part => part is ".." or "." || part.Length == 0 || part.EndsWith(' ') || part.EndsWith('.')))
            throw new SecurityException("Only relative contained ops paths are allowed.");
        if (!Extensions.Contains(Path.GetExtension(normal))) throw new SecurityException("Unsupported file extension.");
        var full = Path.GetFullPath(Path.Combine(root, normal));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, comparison)) throw new SecurityException("Path escapes OpsRoot.");
        CheckLinks(full);
        if (!File.Exists(full)) throw new FileNotFoundException("Only existing files can be edited.", path);
        if (new FileInfo(full).Length > MaximumBytes) throw new InvalidDataException($"File exceeds {MaximumBytes} bytes.");
        return full;
    }

    private static void CheckLinks(string path)
    {
        var full = Path.GetFullPath(path);
        var current = Path.GetPathRoot(full)!;
        foreach (var part in full[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new SecurityException("Symlinks and junctions are not editable.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }
}
