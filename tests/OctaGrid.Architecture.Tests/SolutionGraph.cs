using System.Xml.Linq;

namespace OctaGrid.Architecture.Tests;

/// <summary>
/// The project references of the solution, read from <c>OctaGrid.slnx</c> and the project files, so a new
/// project or reference is checked without changing the tests.
/// </summary>
internal sealed class SolutionGraph
{
    private const string SolutionFile = "OctaGrid.slnx";

    private readonly Dictionary<string, SolutionProject> _projects;

    private SolutionGraph(Dictionary<string, SolutionProject> projects)
    {
        _projects = projects;
    }

    public static SolutionGraph Instance { get; } = Load();

    public IReadOnlyCollection<SolutionProject> Projects => _projects.Values;

    public bool Contains(string name) => _projects.ContainsKey(name);

    public IReadOnlySet<string> DirectReferences(string name) => _projects[name].References;

    public IReadOnlySet<string> AllReferences(string name)
    {
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>(_projects[name].References);
        while (pending.TryPop(out var next))
        {
            if (reached.Add(next) && _projects.TryGetValue(next, out var project))
            {
                foreach (var reference in project.References)
                {
                    pending.Push(reference);
                }
            }
        }

        return reached;
    }

    private static SolutionGraph Load()
    {
        var root = FindRepositoryRoot();
        var solution = XDocument.Load(Path.Combine(root, SolutionFile));
        var projects = solution.Descendants("Project")
            .Select(p => (string)p.Attribute("Path")!)
            .Select(path => ReadProject(root, path))
            .ToDictionary(p => p.Name, StringComparer.Ordinal);

        return new SolutionGraph(projects);
    }

    private static SolutionProject ReadProject(string root, string relativePath)
    {
        var path = Path.GetFullPath(Path.Combine(root, relativePath));
        var directory = Path.GetDirectoryName(path)!;
        var references = XDocument.Load(path).Descendants("ProjectReference")
            .Select(r => ProjectName(((string)r.Attribute("Include")!).Replace('\\', '/')))
            .ToHashSet(StringComparer.Ordinal);

        return new SolutionProject(
            ProjectName(path),
            Path.GetRelativePath(root, directory).Replace('\\', '/'),
            references);
    }

    private static string ProjectName(string path) => Path.GetFileNameWithoutExtension(path);

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, SolutionFile)))
            {
                return directory.FullName;
            }
        }

        throw new FileNotFoundException($"{SolutionFile} was not found above {AppContext.BaseDirectory}.");
    }
}

/// <summary>A project of the solution and the projects it references directly.</summary>
/// <param name="Name">The project file name without its extension, such as <c>OctaGrid.Client</c>.</param>
/// <param name="Directory">The project's folder relative to the repository root, with forward slashes.</param>
/// <param name="References">The names of the projects it references directly.</param>
internal sealed record SolutionProject(string Name, string Directory, IReadOnlySet<string> References)
{
    public bool IsBuiltInConnector => Directory.StartsWith("src/Connectors/", StringComparison.Ordinal);

    public bool IsProduct => Directory.StartsWith("src/", StringComparison.Ordinal);
}
