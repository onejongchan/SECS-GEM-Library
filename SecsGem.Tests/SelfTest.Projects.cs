using System.IO.Compression;
using SecsGem.Simulation;
using SecsGem.Simulation.Scenarios;

namespace SecsGem.Tests;

// 고객사별 프로젝트 폴더와, 다른 프로젝트의 시나리오 가져오기
internal sealed partial class Checks
{
    public Task Projects()
    {
        var root = Directory.CreateTempSubdirectory("secsgem-").FullName;
        try { Folders(root); }
        finally { Directory.Delete(root, recursive: true); }

        MessagePreset Start(string name, string lot, int version = 1) => new()
        {
            Name = name, Stream = 2, Function = 41, Wait = true, Version = version, Body = new PresetItem { Format = SecsFormat.A, Value = lot },
        };
        var theirs = new[] { Start("START", "LOT-9"), Start("STOP", "X", 7), Start("NEW", "Y"), Start("unused", "Z") };
        var mine = new[] { Start("START", "LOT-1"), Start("STOP", "X") };
        ScenarioStep Send(string id, string message) => new() { Id = id, Kind = StepKind.Send, Message = message };
        var from = new Scenario { Name = "공정", Version = 5, Steps = { Send("01", "START"), Send("02", "STOP"), Send("03", "NEW"), Send("04", "START"), Send("05", "lost"), End("06", EndResult.Pass) } };
        string Sent(Scenario s) => string.Join(", ", s.Steps.Where(step => step.Kind == StepKind.Send).Select(step => step.Message));
        var (scenario, messages) = ScenarioImport.Fit(from, theirs, new[] { new Scenario { Name = "공정" } }, mine);
        Check(scenario is { Name: "공정 (2)", Version: 0 } && Sent(scenario) == "START (2), STOP, NEW, START (2), lost" && string.Join(", ", messages.Select(m => $"{m.Name}={m.Body!.Value}")) == "START (2)=LOT-9, NEW=Y",
              $"a scenario brings its messages: the same one is not added twice, another one of the same name gets a number ({Sent(scenario)})");
        var (again, more) = ScenarioImport.Fit(from, theirs, Array.Empty<Scenario>(), mine.Concat(messages).ToList());
        Check(more.Count == 0 && again.Name == "공정" && Sent(again) == Sent(scenario) && Sent(from).StartsWith("START, STOP"), "bringing it again uses what is there, and leaves the original alone");
        return Task.CompletedTask;
    }

    private void Folders(string root)
    {
        void Write(string path, string text)
        {
            var file = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
        }
        string Tree(string folder) => string.Join(" ", Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')).Order(StringComparer.Ordinal));
        foreach (var path in new[] { "settings.json", "list.csv", "other.txt", "messages/a.json", "messages/deleted/b.json", "jobs/j.json", "equipments/e.json", "runs/RUN-001.json", "jobruns/log/JOBRUN-001.json" }) Write(path, path);

        var projects = ProjectFolders.From(new[] { "--DATA", root });
        Check(projects.Names.SequenceEqual(new[] { "기본" }) && projects.Last == "기본" && projects.PathOf("기본") == root && !Directory.Exists(Path.Combine(root, "projects")), "the base folder is the first project");
        projects.Create("고객사 A", "기본");
        projects.Create("고객사 B");
        projects.Last = "고객사 A";
        Check(Tree(projects.PathOf("고객사 A")) == "equipments/e.json jobs/j.json list.csv messages/a.json settings.json" && Tree(projects.PathOf("고객사 B")) == "", $"a copy takes the settings and what was made, not the results ({Tree(projects.PathOf("고객사 A"))})");
        var client = new ProjectFolders(root);
        Check(client.Names.SequenceEqual(new[] { "기본", "고객사 A", "고객사 B" }) && client.Last == "고객사 A", "another program sees the projects and which one is open");
        foreach (var bad in new[] { "", "기본", "고객사 a", "A/B", "..", "A." }) Throws<InvalidOperationException>(() => projects.Create(bad), $"'{bad}' cannot be the name of a new project");

        var zip = Path.Combine(root, "고객사 A.zip");
        projects.Export("기본", zip);
        Check(projects.Import(zip) == "고객사 A (2)" && Tree(projects.PathOf("고객사 A (2)")) == "equipments/e.json jobruns/log/JOBRUN-001.json jobs/j.json list.csv messages/a.json runs/RUN-001.json settings.json",
              $"a project goes to another PC as one file, with its results ({Tree(projects.PathOf("고객사 A (2)"))})");
        Directory.Delete(projects.PathOf("고객사 A"), recursive: true);
        Check(client.Last == "기본", "a project that is gone is not opened again");
        foreach (var (entry, what) in new[] { ("readme.txt", "a zip of something else"), ("messages/../../../evil.json", "a zip that writes outside its folder") })
        {
            using (var other = ZipFile.Open(Path.Combine(root, "bad.zip"), ZipArchiveMode.Create)) using (var text = new StreamWriter(other.CreateEntry(entry).Open())) text.Write("x");
            if (entry == "readme.txt") Throws<InvalidDataException>(() => projects.Import(Path.Combine(root, "bad.zip")), $"{what} is refused");
            else Throws<IOException>(() => projects.Import(Path.Combine(root, "bad.zip")), $"{what} is refused");
            File.Delete(Path.Combine(root, "bad.zip"));
        }
        Check(!projects.Names.Contains("bad") && !File.Exists(Path.Combine(root, "evil.json")), "and leaves nothing behind");
    }
}
