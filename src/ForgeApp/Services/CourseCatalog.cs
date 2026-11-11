using System.Text.RegularExpressions;
using Markdig;
namespace ForgeApp.Services;

public sealed record CourseLesson(int Number, string Title, string Path, IReadOnlyList<string> Labs);
public sealed class CourseCatalog
{
    public string Root { get; }
    public string RepositoryRoot { get; }
    public IReadOnlyList<CourseLesson> Lessons { get; }
    public static readonly string[] AllowedLabs = ["browse", "paths", "read", "write", "types", "custom-types", "ranges", "model", "methods", "method-errors", "errors", "subscribe", "events", "forgesim"];
    private static readonly string[][] Labs = [ ["browse"], ["read"], ["browse", "paths"], ["read", "write", "errors"], ["model", "ranges"], ["methods", "method-errors"], ["subscribe"], ["types"], ["custom-types"], ["events"], ["read"], ["subscribe"], ["errors"], ["events"], ["read"], ["custom-types"], ["browse"], ["custom-types"], ["forgesim"], ["forgesim"], ["forgesim"] ];
    public CourseCatalog(StudioRuntime runtime, IConfiguration configuration) : this(configuration["Course:Root"] ?? System.IO.Path.Combine(Directory.GetParent(runtime.OpsRoot)!.FullName, "docs", "opcua-course", "lessons")) { }
    public CourseCatalog(string root)
    {
        Root = System.IO.Path.GetFullPath(root);
        RepositoryRoot = System.IO.Path.GetFullPath(System.IO.Path.Combine(Root, "../../.."));
        if (!Directory.Exists(Root)) throw new DirectoryNotFoundException("Course lessons missing. Set --Course:Root=<lessons directory>.");
        Lessons = Directory.GetFiles(Root, "*.md").Select(path => (Path:path, Match:Regex.Match(System.IO.Path.GetFileName(path), @"^(\d{2})-"))).Where(x => x.Match.Success)
            .Select(x => { var number=int.Parse(x.Match.Groups[1].Value); var title=File.ReadLines(x.Path).FirstOrDefault(l=>l.StartsWith("# "))?[2..] ?? System.IO.Path.GetFileNameWithoutExtension(x.Path); var namedLabs=Regex.Matches(File.ReadAllText(x.Path), @"course client ([a-z-]+)").Select(m=>m.Groups[1].Value).Where(l=>AllowedLabs.Contains(l,StringComparer.Ordinal)).Distinct().ToArray(); return new CourseLesson(number,title,x.Path,namedLabs.Length>0 ? namedLabs : number <= Labs.Length ? Labs[number-1] : []); }).OrderBy(x=>x.Number).ToArray();
    }
    public string Render(CourseLesson lesson)
    {
        var markdown = File.ReadAllText(lesson.Path);
        markdown = Regex.Replace(markdown, @"(?<prefix>\]\()(?<url>[^\s)]+)", m => "](" + ResolveLink(lesson, m.Groups["url"].Value));
        return Markdown.ToHtml(markdown, new MarkdownPipelineBuilder().UseAdvancedExtensions().DisableHtml().Build());
    }
    private string ResolveLink(CourseLesson lesson, string url)
    {
        if (url.StartsWith('#') || Uri.TryCreate(url, UriKind.Absolute, out _)) return url;
        var pieces=url.Split('#',2); var file=System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(lesson.Path)!, Uri.UnescapeDataString(pieces[0])));
        var target=Lessons.FirstOrDefault(x=>x.Path.Equals(file,StringComparison.OrdinalIgnoreCase));
        if(target is not null) return $"/course/{target.Number}" + (pieces.Length>1 ? "#"+pieces[1] : "");
        return "/course/source?path="+Uri.EscapeDataString(System.IO.Path.GetRelativePath(RepositoryRoot,file));
    }
    public string ReadSource(string relative)
    {
        var path=System.IO.Path.GetFullPath(System.IO.Path.Combine(RepositoryRoot,relative));
        var root=System.IO.Path.TrimEndingDirectorySeparator(RepositoryRoot)+System.IO.Path.DirectorySeparatorChar;
        if(relative.Split(['/', '\\']).Any(part => part.StartsWith('.'))) throw new UnauthorizedAccessException("Hidden paths and traversal are not course sources.");
        if(!path.StartsWith(root, OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal) || !new[]{".cs",".razor",".md",".m",".svg"}.Contains(System.IO.Path.GetExtension(path),StringComparer.OrdinalIgnoreCase)) throw new UnauthorizedAccessException("Only course-linked text sources inside the checkout are available.");
        if(new FileInfo(path).Length>1024*1024) throw new IOException("Source exceeds 1 MiB.");
        return File.ReadAllText(path);
    }
}
