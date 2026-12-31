using System.IO.Compression;
using System.Text;

namespace SecsGem.Simulation;

/// <summary>
/// 고객사나 장비마다 따로 두는 프로젝트의 폴더들. 바탕 폴더가 첫 프로젝트("기본")이고, 더 만든 것은 그 아래 projects\이름이다.
/// SECS-GEM_Host가 만들고 열며, SECS-GEM_Client는 Host가 마지막으로 연 것을 따라간다.
/// </summary>
public sealed class ProjectFolders
{
    /// <summary>바탕 폴더에 있는 프로젝트의 이름.</summary>
    public const string First = "기본";

    private static readonly string[] Made = { "messages", "scenarios", "suites", "lines", "jobs", "equipments" };
    private static readonly string[] Results = { "runs", "suiteruns", "jobruns" };

    public ProjectFolders(string root) => Root = Path.GetFullPath(root);

    /// <summary>바탕 폴더는 실행할 때 준 --data 폴더, 없으면 문서\SECS-GEM_Host.</summary>
    public static ProjectFolders From(string[] args)
    {
        int i = Array.FindIndex(args, a => a.Equals("--data", StringComparison.OrdinalIgnoreCase));
        return new(i >= 0 && i + 1 < args.Length ? args[i + 1] : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "SECS-GEM_Host"));
    }

    public string Root { get; }

    private string More => Path.Combine(Root, "projects");

    private string LastFile => Path.Combine(More, "last.txt");

    /// <summary>"기본"이 앞이고, 나머지는 이름 순서.</summary>
    public IReadOnlyList<string> Names => Directory.Exists(More)
        ? Directory.GetDirectories(More).Select(folder => Path.GetFileName(folder)).Order(StringComparer.CurrentCulture).Prepend(First).ToArray()
        : new[] { First };

    public string PathOf(string name) => name == First ? Root : Path.Combine(More, name);

    /// <summary>마지막으로 연 프로젝트. 폴더가 없어졌으면 "기본".</summary>
    public string Last
    {
        get
        {
            try { return File.ReadAllText(LastFile) is var name && Names.Contains(name) ? name : First; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return First; }
        }
        set
        {
            if (value == Last) return;
            Directory.CreateDirectory(More);
            File.WriteAllText(LastFile, value);
        }
    }

    /// <summary>
    /// 새 프로젝트의 폴더를 만든다. from을 주면 그 프로젝트의 설정과 만든 것(메시지, 시나리오, 연속 실행, 장비 구성, Job)을 복사하고 결과는 두고 온다.
    /// 쓸 수 없는 이름이면 InvalidOperationException.
    /// </summary>
    public void Create(string name, string? from = null)
    {
        if (name.Length == 0) throw new InvalidOperationException("프로젝트 이름을 넣으세요.");
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith('.')) throw new InvalidOperationException($"'{name}'은(는) 폴더 이름으로 쓸 수 없습니다.");
        if (Exists(name)) throw new InvalidOperationException($"'{name}' 프로젝트가 이미 있습니다.");
        var target = PathOf(name);
        Directory.CreateDirectory(target);
        foreach (var (path, inside) in from == null ? Enumerable.Empty<(string, string)>() : Files(from, Made))
        {
            var copy = Path.Combine(target, inside);
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(path, copy);
        }
    }

    /// <summary>프로젝트를 결과까지 zip 파일 하나로 저장한다. 지운 것(deleted)은 넣지 않는다.</summary>
    public void Export(string name, string file)
    {
        using var stream = File.Create(file);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false, Encoding.UTF8);
        foreach (var (path, inside) in Files(name, Made.Concat(Results))) zip.CreateEntryFromFile(path, inside.Replace('\\', '/'));
    }

    /// <summary>내보낸 zip을 새 프로젝트로 풀고 그 이름을 돌려준다. 이름은 파일 이름이고, 있으면 번호를 붙인다. 프로젝트가 아니면 InvalidDataException.</summary>
    public string Import(string file)
    {
        const string Other = "[내보내기]로 저장한 프로젝트가 아닙니다.";
        ZipArchive zip;
        try { zip = ZipFile.OpenRead(file); }
        catch (InvalidDataException ex) { throw new InvalidDataException(Other, ex); }
        using var opened = zip;
        if (!zip.Entries.Any(entry => Made.Any(part => entry.FullName.StartsWith(part + "/", StringComparison.OrdinalIgnoreCase)))) throw new InvalidDataException(Other);
        var (stem, name) = (Path.GetFileNameWithoutExtension(file).Trim().TrimEnd('.'), "");
        for (int i = 1; name.Length == 0 || Exists(name); i++) name = i == 1 ? stem : $"{stem} ({i})";
        var target = PathOf(name);
        try { zip.ExtractToDirectory(target); } // 폴더 밖에 쓰려는 zip은 여기서 거절된다
        catch
        {
            if (Directory.Exists(target)) Directory.Delete(target, recursive: true); // 풀다 만 것
            throw;
        }
        return name;
    }

    private bool Exists(string name) => Names.Contains(name, StringComparer.OrdinalIgnoreCase);

    // 설정과 기준 목록(csv), 그리고 parts 폴더의 파일들: (경로, 프로젝트 안의 경로)
    private IEnumerable<(string Path, string Inside)> Files(string name, IEnumerable<string> parts)
    {
        var folder = PathOf(name);
        return Directory.EnumerateFiles(folder, "settings.json").Concat(Directory.EnumerateFiles(folder, "*.csv"))
            .Concat(parts.Select(part => Path.Combine(folder, part)).Where(Directory.Exists).SelectMany(part => Directory.EnumerateFiles(part, "*", SearchOption.AllDirectories)))
            .Select(path => (path, Path.GetRelativePath(folder, path)))
            .Where(file => !file.Item2.Split(Path.DirectorySeparatorChar).Contains("deleted"));
    }
}
